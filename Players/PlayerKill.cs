using System;
using System.Collections.Generic;
using System.Threading;

namespace Arise_RTM
{
    /// <summary>
    /// Makes one player kill another player.
    ///
    /// A remote ped's health is owned by the console that simulates it, so a local memory write is
    /// reverted by the next sync and never shows up in the kill feed. The game itself applies real
    /// hits through <c>TriggerWeaponDamageEvent</c>: it queues a <c>CWeaponDamageEvent</c> carrying a
    /// <em>source</em> ped and a <em>target</em> ped, and every console that receives it credits the
    /// damage (and the resulting kill) to the source. This class builds that event with the chosen
    /// killer as the source, so the victim dies and the kill is credited to the other player.
    ///
    /// The function takes eighteen arguments (six registers plus eleven stack slots and an xmm0
    /// override-damage), which ps4debug's <c>proc_call</c> cannot express. A tiny shellcode
    /// trampoline is allocated in the game process to fill the stack arguments and xmm0 and call
    /// the function; the arguments it needs arrive in the six registers ps4debug does support.
    ///
    /// Addresses are the confirmed GTA V PS4 1.57 values (image-relative, base 0x400000), the same
    /// build the roster, stat engine and Tinker natives target.
    /// </summary>
    public sealed class PlayerKill
    {
        // Entity pool: pointer -> handle. Confirmed in gtadump (root 0x42B2BE0, byte flags at +0x8,
        // count +0x10, stride +0x14, item pointer at +0x8). handle = (index << 8) | guid.
        // These are linked VAs (base 0x400000), i.e. what GlobalAddress consumes.
        private const ulong EntityPoolRoot = 0x42B2BE0UL;
        private const int PoolBase = 0x0;
        private const int PoolFlags = 0x8;
        private const int PoolCount = 0x10;
        private const int PoolStride = 0x14;
        private const int PoolHeader = 0x18;
        private const int PoolItemPointer = 0x8;
        private const int PoolMax = 4096;

        // TriggerWeaponDamageEvent(source, target, position, hit_component, override, weapon,
        // xmm0 damage, then eleven stack arguments) - 0x1AB9380 on 1.57.
        private const ulong TriggerWeaponDamageEvent = 0x1AB9380UL;

        // Byte that disables weapon damage events when it is nonzero.
        private const ulong DamageEventsDisabled = 0x3C5F4B3UL;

        private const int TrampolineSize = 0x200;
        private const int PositionSize = 0x40;
        private const int PedPosition = 0x90;
        private const int PedHealth = 0x250;

        // Values yemi-ps4's live-tested implementation passes (the same ones YimMenu uses from
        // Entity::Kill): tire index 2, flags (1 << 4) | 0x80000, silenced/unk = 1.
        private const int DamageTireIndex = 2;
        private const int DamageEventFlags = (1 << 4) | 0x80000;
        private const int DamageSilenced = 1;
        private const int DamageUnk = 1;
        private const float DamageOverride = 9999.9f;

        public const uint WeaponExplosion = 0x2024F4E8;   // WEAPON_EXPLOSION
        public const uint WeaponCarbine = 0x83BF0278;     // WEAPON_CARBINERIFLE

        private const int SettleMilliseconds = 750;

        private const string ShootBulletHandler = "tinker_shoot_single_bullet_between_coords";
        private const string AttributeDamageHandler = "tinker_network_set_attribute_damage_to_player";
        private const string SourceOfDeathHandler = "tinker_get_ped_source_of_death";
        private const string KillerOfPlayerHandler = "tinker_network_get_killer_of_player";
        private const string CreatePedHandler = "tinker_create_ped";
        private const string RequestModelHandler = "tinker_request_model";
        private const string HasModelLoadedHandler = "tinker_has_model_loaded";
        private const string ReleaseModelHandler = "tinker_set_model_as_no_longer_needed";
        private const string DeleteEntityHandler = "tinker_delete_entity";

        // Handle -> CPed*: an internal resolver (VA 0x22E5180), so it is called with the raw
        // register ABI rather than the NativeArg_s convention.
        private const ulong GetPedFromHandle = 0x22E5180UL;

        private const int KillerOfPlayerScratch = 0x300;
        public const int ProxyPedType = 4;              // PED_TYPE_CIVMALE
        public const uint ProxyModel = 0xC1C46677;     // a_m_y_skater_01
        private const int ProxyModelTimeout = 60;       // 60 x 50 ms

        private const int BulletDamage = 1000;
        private const float BulletSpeed = 1000f;
        private const int BurstShots = 8;
        private const int RetryShots = 4;

        private static readonly byte[] EntryPrologue = { 0x55, 0x48, 0x89, 0xE5 };

        private readonly StatEngine engine;
        private readonly Action<string> log;
        private readonly Dictionary<ulong, int> handleCache = new Dictionary<ulong, int>();

        private ulong trampoline;
        private ulong positionBuffer;
        private bool damageEventFailed;
        private bool disabledWarningLogged;

        /// <summary>Weapon hash carried by the damage event (explosion by default, like yemi-ps4).</summary>
        public uint Weapon = WeaponExplosion;

        public PlayerKill(StatEngine engine, Action<string> log)
        {
            this.engine = engine;
            this.log = log;
        }

        /// <summary>Forces <paramref name="killer"/> to kill <paramref name="target"/> (both are live session players).</summary>
        public bool ForceKill(SessionPlayer killer, SessionPlayer target, SessionPlayer localPlayer,
            out string message)
        {
            message = string.Empty;

            if (engine == null || !engine.IsReady)
            {
                message = "the game is not ready";
                return false;
            }

            if (killer == null || target == null)
            {
                message = "choose a killer and a target";
                return false;
            }

            if (!IsValidPed(killer.Ped) || !IsValidPed(target.Ped))
            {
                message = "one of the players has no ped in the session";
                return false;
            }

            if (killer.Ped == target.Ped)
            {
                message = "the killer and the target must be different players";
                return false;
            }

            if (!engine.IsPs5 && !EnsureDamageEvent(out message))
                return false;

            int targetHandle = ResolvePlayerHandle(target);
            int killerHandle = ResolvePlayerHandle(killer);

            string killerName = DisplayName(killer);
            string targetName = DisplayName(target);

            log($"Players: force kill {killerName} -> {targetName} (killer ped 0x{killer.Ped:X}, " +
                $"handle 0x{killerHandle:X}; target ped 0x{target.Ped:X}, handle 0x{targetHandle:X}).");

            // A menu or script may have flagged the target as invincible; clear it exactly like a
            // normal weapon hit would have to.
            if (targetHandle != 0 && engine.IsAvailable("tinker_set_entity_invincible"))
            {
                try { engine.Call("tinker_set_entity_invincible", unchecked((uint)targetHandle), 0UL); }
                catch (Exception) { }
            }

            // The projectile burst also reaches the local player when the victim is close, so hold
            // the local player invincible for the duration and restore the previous flag afterwards
            // (exactly like the verified yemi-ps4 kill does). Targeting yourself skips this, or the
            // kill could never apply.
            bool wasInvincible = false;
            int guardPlayer = -1;
            if (!target.Local)
                guardPlayer = GuardLocalPlayer(out wasInvincible);
            try
            {
                return TryKill(killer, target, killerHandle, targetHandle, killerName, targetName,
                    localPlayer, out message);
            }
            finally
            {
                if (guardPlayer >= 0)
                    RestoreLocalPlayer(guardPlayer, wasInvincible);
            }
        }

        private bool TryKill(SessionPlayer killer, SessionPlayer target, int killerHandle,
            int targetHandle, string killerName, string targetName, SessionPlayer localPlayer,
            out string message)
        {
            message = string.Empty;

            if (engine.IsPs5)
                return TryKillPs5(killer, target, killerHandle, targetHandle, killerName, targetName,
                    localPlayer, out message);

            // A damage event is only plausible to the victim's client when the attacker could
            // really have hit them, so the distance between the two peds is worth knowing.
            float distance = PlayerDistance(killer, target);
            log($"Players: {killerName} and {targetName} are " +
                (distance >= 0f ? $"{distance:0.0} m apart." : "at an unknown distance."));

            // The victim is this console's own ped, so this client is the authority on its death.
            // It can name any player as the instigator; no session validation is involved.
            if (target.Local)
                return KillLocal(killerHandle, killer.Ped, target.Ped, targetHandle,
                    killerName, distance, out message);

            // Another player cannot be the attacker in an event this console sends, because the
            // victim's client requires the attacker's console to be the sender. The game can
            // however attribute the damage this console deals to another player; if it accepts
            // that, hit the victim with our own ped and let the event name the killer.
            int localHandle = localPlayer != null ? ResolvePlayerHandle(localPlayer) : 0;
            if (localPlayer == null || localHandle == 0)
            {
                message = "the local player is not in the roster";
                log("Players: " + message);
                return false;
            }

            if (!killer.Local && !SetDamageAttribution(localHandle, killer.Index))
            {
                // Every remote-killer vector has now been tried and refused: a damage event naming
                // them is dropped by the owner's console, ADD_OWNED_EXPLOSION produces nothing for
                // a ped this client does not control, and the attribution native refuses the call.
                message = $"{killerName} -> {targetName}: not possible from this console. " +
                          $"{targetName}'s client only accepts a hit from the console that sent it, " +
                          $"so it can never report them as killed by {killerName}. Use the local " +
                          "player as the killer, or select yourself as the victim.";
                log("Players: " + message);
                return false;
            }

            bool blamed = !killer.Local;
            ulong attackerPed = blamed ? localPlayer.Ped : killer.Ped;
            int attackerHandle = blamed ? localHandle : killerHandle;
            if (blamed)
                log($"Players: this console's damage is being attributed to {killerName}.");

            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    float x, y, z;
                    if (!TryReadPedPosition(target.Ped, out x, out y, out z))
                    {
                        x = target.X;
                        y = target.Y;
                        z = target.Z;
                    }

                    if (!WritePosition(x, y, z))
                    {
                        message = "the damage-event position could not be written";
                        return false;
                    }

                    // Projectiles owned by the attacker give the game a real weapon hit to credit
                    // (this is what the verified "kill as me" path does); the damage event then
                    // makes the death stick on the console that owns the victim.
                    int shots = ShootBurst(attackerHandle, x, y, z, attempt == 0 ? BurstShots : RetryShots);

                    if (!SendDamageEvent(attackerPed, target.Ped, out message))
                        return false;

                    log($"Players: queued a damage event from {killerName} to {targetName}" +
                        (shots > 0 ? $" with {shots} owned projectile(s)" : "") +
                        (attempt == 0 ? "." : " (retry)."));

                    Thread.Sleep(SettleMilliseconds);

                    float health;
                    bool dead = IsDead(target.Ped, targetHandle, out health);
                    if (dead)
                    {
                        // Wait for the owner's sync so a local-only "death" that the session does
                        // not accept is not reported as a success.
                        Thread.Sleep(1400);
                        dead = IsDead(target.Ped, targetHandle, out health);
                    }

                    if (dead)
                    {
                        message = health >= 0f
                            ? $"forced {killerName} to kill {targetName} (health {health:0})."
                            : $"forced {killerName} to kill {targetName}.";
                        log("Players: " + message);
                        return true;
                    }

                    log($"Players: {targetName} is still alive after attempt {attempt + 1}" +
                        (health >= 0f ? $" (health {health:0})" : "") + ".");

                    if (attempt == 0)
                        Thread.Sleep(250);
                }
            }
            finally
            {
                // Put the attribution back so the player's own kills are credited normally again.
                if (blamed)
                    SetDamageAttribution(localHandle, localPlayer.Index);
            }

            message = killer.Local
                ? $"{killerName} -> {targetName}: the damage event was sent but no death was " +
                  "confirmed. The target may be out of streaming range, invincible, or the " +
                  "session may have damage events disabled."
                : $"{killerName} -> {targetName}: the attributed hit was sent but no death was " +
                  $"confirmed. {targetName}'s console may still have refused it.";
            log("Players: " + message);
            return false;
        }

        /// <summary>
        /// PS5 path. The roster holds 32-bit script handles, not CPed pointers, so every step goes
        /// through the game's own natives: the health setter for the local victim, and owned
        /// projectiles plus the health setter for a remote victim.
        /// </summary>
        private bool TryKillPs5(SessionPlayer killer, SessionPlayer target, int killerHandle,
            int targetHandle, string killerName, string targetName, SessionPlayer localPlayer,
            out string message)
        {
            message = string.Empty;

            float distance = PlayerDistance(killer, target);
            log($"Players: {killerName} and {targetName} are " +
                (distance >= 0f ? $"{distance:0.0} m apart." : "at an unknown distance."));

            if (target.Local)
                return KillLocalPs5(killerHandle, target.Ped, targetHandle, killerName, out message);

            int localHandle = localPlayer != null ? ResolvePlayerHandle(localPlayer) : 0;
            if (localPlayer == null || localHandle == 0)
            {
                message = "the local player is not in the roster";
                log("Players: " + message);
                return false;
            }

            if (!killer.Local && !SetDamageAttribution(localHandle, killer.Index))
            {
                message = $"{killerName} -> {targetName}: not possible from this console. " +
                          $"{targetName}'s client only accepts a hit from the console that sent it, " +
                          $"so it can never report them as killed by {killerName}. Use the local " +
                          "player as the killer, or select yourself as the victim.";
                log("Players: " + message);
                return false;
            }

            bool blamed = !killer.Local;
            int attackerHandle = blamed ? localHandle : killerHandle;
            if (blamed)
                log($"Players: this console's damage is being attributed to {killerName}.");

            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    float x, y, z;
                    if (!TryReadPedPosition(target.Ped, out x, out y, out z))
                    {
                        x = target.X;
                        y = target.Y;
                        z = target.Z;
                    }

                    int shots = ShootBurst(attackerHandle, x, y, z, attempt == 0 ? BurstShots : RetryShots);

                    bool healthSent = false;
                    if (targetHandle != 0 && engine.IsAvailable("tinker_set_entity_health"))
                    {
                        try
                        {
                            engine.Call("tinker_set_entity_health",
                                unchecked((uint)targetHandle),
                                0UL,
                                unchecked((uint)attackerHandle),
                                WeaponCarbine);
                            healthSent = true;
                        }
                        catch (Exception ex)
                        {
                            log("Players: the PS5 health setter failed: " + ex.Message);
                        }
                    }

                    log($"Players: sent {shots} owned projectile(s)" +
                        (healthSent ? " and the health setter" : "") +
                        $" from {killerName} to {targetName}" +
                        (attempt == 0 ? "." : " (retry)."));

                    Thread.Sleep(SettleMilliseconds);

                    float health;
                    bool dead = IsDead(target.Ped, targetHandle, out health);
                    if (dead)
                    {
                        Thread.Sleep(1400);
                        dead = IsDead(target.Ped, targetHandle, out health);
                    }

                    if (dead)
                    {
                        message = health >= 0f
                            ? $"forced {killerName} to kill {targetName} (health {health:0})."
                            : $"forced {killerName} to kill {targetName}.";
                        log("Players: " + message);
                        return true;
                    }

                    log($"Players: {targetName} is still alive after attempt {attempt + 1}" +
                        (health >= 0f ? $" (health {health:0})" : "") + ".");

                    if (attempt == 0)
                        Thread.Sleep(250);
                }
            }
            finally
            {
                if (blamed)
                    SetDamageAttribution(localHandle, localPlayer.Index);
            }

            message = $"{killerName} -> {targetName}: the hit was sent but no death was confirmed. " +
                      $"{targetName}'s console owns their health and may have refused it.";
            log("Players: " + message);
            return false;
        }

        private bool KillLocalPs5(int killerHandle, ulong targetPed, int targetHandle, string killerName, out string message)
        {
            message = string.Empty;
            int restoreId = ClearLocalInvincibility();
            try
            {
                if (TryAttributedKill(killerHandle, targetPed, targetHandle, killerName, out message))
                    return true;

                message = $"could not kill you: the health setter with {killerName} as the instigator " +
                          "was refused or did not report a death.";
                log("Players: " + message);
                return false;
            }
            finally
            {
                if (restoreId >= 0)
                    RestoreLocalPlayer(restoreId, true);
            }
        }

        /// <summary>
        /// Kills this console's own ped. Because the ped belongs to us its death is authoritative
        /// here, so <c>SET_ENTITY_HEALTH</c> can name the chosen killer as the instigator and the
        /// death is reported as their kill. The raw health write is kept as a last resort, which
        /// the session records as a suicide.
        /// </summary>
        private bool KillLocal(int killerHandle, ulong killerPed, ulong targetPed, int targetHandle,
            string killerName, float distance, out string message)
        {
            message = string.Empty;

            if (engine.IsPs5)
                return KillLocalPs5(killerHandle, targetPed, targetHandle, killerName, out message);

            // A menu may have flagged the local player invincible; the health setter is ignored
            // while that flag is on, so drop it for the kill and put it back afterwards.
            int restoreId = ClearLocalInvincibility();
            try
            {
                // When the killer's ped is standing next to you, a weapon-damage event from them is
                // a plausible shot, so try it first: if the session accepts it, this is a real
                // weapon kill. When they are far away only an instigator attribution can work.
                if (distance >= 0f && distance <= 20f)
                {
                    float x, y, z;
                    if (TryReadPedPosition(targetPed, out x, out y, out z) && WritePosition(x, y, z))
                    {
                        try
                        {
                            SendDamageEvent(killerPed, targetPed, out message);
                            Thread.Sleep(650);
                            float health;
                            if (IsDead(targetPed, targetHandle, out health))
                            {
                                message = health >= 0f
                                    ? $"forced {killerName} to kill you (health {health:0})."
                                    : $"forced {killerName} to kill you.";
                                log("Players: " + message);
                                return true;
                            }

                            log($"Players: the damage event from {killerName} was not applied to you " +
                                $"at {distance:0.0} m.");
                        }
                        catch (Exception ex)
                        {
                            log("Players: the local damage event failed: " + ex.Message);
                        }
                    }
                }

                if (TryAttributedKill(killerHandle, targetPed, targetHandle, killerName, out message))
                    return true;

                try
                {
                    byte[] zero = BitConverter.GetBytes(0f);
                    engine.WriteGameMemory(targetPed + (ulong)PedHealth, zero);
                    Thread.Sleep(300);
                    float health;
                    if (IsDead(targetPed, targetHandle, out health))
                    {
                        int source = ReadSourceOfDeath(targetHandle);
                        string credit = source == 0
                            ? "the game reported no source of death (a suicide)"
                            : source == killerHandle
                                ? $"the game credits the death to entity 0x{source:X}, which is {killerName}"
                                : $"the game credits the death to entity 0x{source:X}, not {killerName}";
                        message = $"killed you directly; {credit}.";
                        log("Players: " + message);
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    log("Players: local kill fallback failed: " + ex.Message);
                }

                message = $"could not kill you: the health setter with {killerName} as the instigator " +
                          "was refused and the raw write did not take effect.";
                log("Players: " + message);
                return false;
            }
            finally
            {
                if (restoreId >= 0)
                    RestoreLocalPlayer(restoreId, true);
            }
        }

        /// <summary>
        /// Clears the local player's invincibility when a menu set it, because the game ignores a
        /// health setter on an invincible player. Returns the player id when it must be restored.
        /// </summary>
        private int ClearLocalInvincibility()
        {
            if (!engine.IsAvailable("tinker_player_id") ||
                !engine.IsAvailable("tinker_get_player_invincible") ||
                !engine.IsAvailable("tinker_set_player_invincible"))
                return -1;

            try
            {
                int id = (int)(uint)engine.Call("tinker_player_id");
                if (id < 0 || id > 31)
                    return -1;

                if ((engine.Call("tinker_get_player_invincible", unchecked((uint)id)) & 0xFF) == 0)
                    return -1;

                engine.Call("tinker_set_player_invincible", unchecked((uint)id), 0UL);
                log("Players: the local player was invincible; dropped it so the kill can apply.");
                return id;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // ---- damage event ---------------------------------------------------------------

        private bool SendDamageEvent(ulong sourcePed, ulong targetPed, out string message)
        {
            message = string.Empty;
            if (engine.IsPs5)
            {
                // TriggerWeaponDamageEvent is an internal PS4 1.57 function; the PS5 1.11 build
                // exposes only script natives and takes ped handles, not CPed pointers.
                message = "the raw weapon-damage event is not available on the PS5 build";
                return false;
            }
            try
            {
                engine.CallRaw(trampoline,
                    sourcePed,
                    targetPed,
                    positionBuffer,
                    0UL,                    // hit component
                    1UL,                    // override damage
                    Weapon);
                return true;
            }
            catch (Exception ex)
            {
                message = "the damage event could not be sent: " + ex.Message;
                log("Players: " + message);
                return false;
            }
        }

        /// <summary>
        /// Fires a short burst at the target with the killer's ped as the projectile owner, the
        /// same visual/credit path the verified "kill as me" action uses. Returns how many
        /// projectiles were sent (0 when the native is unavailable, e.g. an old profile.ini).
        /// </summary>
        private int ShootBurst(int ownerHandle, float x, float y, float z, int shots)
        {
            if (ownerHandle == 0 || shots <= 0 || engine == null || !engine.IsAvailable(ShootBulletHandler))
                return 0;

            float[] heights = { 1.55f, 1.15f, 1.35f, 0.95f, 1.65f, 1.05f, 1.45f, 0.85f };
            float[] angles = { 0f, (float)(Math.PI / 2), (float)Math.PI, (float)(3 * Math.PI / 2) };

            int sent = 0;
            for (int i = 0; i < shots; i++)
            {
                float height = heights[i % heights.Length];
                float startX, startY, startZ;
                if (i % 3 == 0)
                {
                    startX = x;
                    startY = y;
                    startZ = z + 2.6f;
                }
                else
                {
                    float angle = angles[i % angles.Length];
                    startX = x + (float)Math.Cos(angle) * 2f;
                    startY = y + (float)Math.Sin(angle) * 2f;
                    startZ = z + height;
                }

                try
                {
                    engine.Call(ShootBulletHandler,
                        F(startX), F(startY), F(startZ),
                        F(x), F(y), F(z + height),
                        (ulong)BulletDamage,
                        B(true),
                        (ulong)WeaponCarbine,
                        unchecked((uint)ownerHandle),
                        B(true),
                        B(false),
                        F(BulletSpeed));
                    sent++;
                }
                catch (Exception ex)
                {
                    log("Players: the owned projectile could not be fired: " + ex.Message);
                    break;
                }
            }

            return sent;
        }

        /// <summary>
        /// Kills the local player through <c>SET_ENTITY_HEALTH</c> with the chosen killer's ped as
        /// the instigator. This client owns its ped, so the death it reports can carry the killer,
        /// which a weapon-damage event from a remote source can never do.
        /// </summary>
        private bool TryAttributedKill(int killerHandle, ulong targetPed, int targetHandle,
            string killerName, out string message)
        {
            message = string.Empty;
            if (engine == null || killerHandle == 0 || targetHandle == 0 ||
                !engine.IsAvailable("tinker_set_entity_health"))
                return false;

            try
            {
                engine.Call("tinker_set_entity_health",
                    unchecked((uint)targetHandle),
                    0UL,                            // health
                    unchecked((uint)killerHandle),  // instigator: the ped the death is credited to
                    WeaponCarbine);
                Thread.Sleep(450);

                float health;
                if (!IsDead(targetPed, targetHandle, out health))
                    return false;

                // GET_PED_SOURCE_OF_DEATH is the field the wasted screen and the kill feed use, so
                // reading it proves who the game will name without having to look at the screen.
                int source = ReadSourceOfDeath(targetHandle);
                string credit = source == 0
                    ? "the game reported no source of death"
                    : source == killerHandle
                        ? $"the game credits the death to entity 0x{source:X}, which is {killerName}"
                        : $"the game credits the death to entity 0x{source:X}, not {killerName}";

                message = $"killed you through the game's health setter with {killerName} as the " +
                          $"instigator; {credit}.";
                log("Players: " + message);
                return true;
            }
            catch (Exception ex)
            {
                log("Players: the attributed kill could not be applied: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Attributes the damage this ped deals to another player. The game stores the attribution
        /// on the ped and copies it into the damage event it builds, so the victim's console can
        /// credit the chosen player even though this console is the attacker. Returns false when
        /// the native is unavailable or refuses the ped/player.
        /// </summary>
        private bool SetDamageAttribution(int pedHandle, int playerIndex)
        {
            if (pedHandle == 0 || playerIndex < 0 || engine == null ||
                !engine.IsAvailable(AttributeDamageHandler))
                return false;

            try
            {
                return engine.Call(AttributeDamageHandler,
                    unchecked((uint)pedHandle), unchecked((uint)playerIndex)) != 0;
            }
            catch (Exception ex)
            {
                log("Players: the damage attribution could not be set: " + ex.Message);
                return false;
            }
        }

        private bool EnsureDamageEvent(out string message)
        {
            message = string.Empty;
            if (engine.IsPs5)
            {
                message = "the raw weapon-damage event helper is not available on the PS5 build";
                return false;
            }
            if (trampoline != 0 && positionBuffer != 0)
                return true;

            if (damageEventFailed)
            {
                message = "the damage-event helper could not be installed (see the log)";
                return false;
            }

            try
            {
                ulong flagAddress = engine.GlobalAddress(DamageEventsDisabled);
                byte[] flag = engine.ReadGameMemory(flagAddress, 1);
                if (flag != null && flag.Length == 1 && flag[0] != 0 && !disabledWarningLogged)
                {
                    disabledWarningLogged = true;
                    log($"Players: damage events are flagged off in this session (0x{flagAddress:X} = 0x{flag[0]:X2}); the kill may not apply.");
                }

                ulong trigger = engine.GlobalAddress(TriggerWeaponDamageEvent);
                byte[] code = BuildTrampoline(trigger);
                if (code == null || code.Length < EntryPrologue.Length ||
                    !StartsWith(code, EntryPrologue))
                {
                    throw new InvalidOperationException("the trampoline code was built incorrectly");
                }

                ulong stub = engine.AllocateBuffer(TrampolineSize);
                ulong position = engine.AllocateBuffer(PositionSize);
                engine.WriteGameMemory(stub, code);
                engine.WriteGameMemory(position, new byte[12]);

                byte[] check = engine.ReadGameMemory(stub, code.Length);
                if (check == null || check.Length != code.Length || !StartsWith(check, EntryPrologue))
                    throw new InvalidOperationException("the trampoline code could not be verified in the game process");

                trampoline = stub;
                positionBuffer = position;
                log($"Players: force-kill damage helper installed at 0x{stub:X}, events at 0x{trigger:X}.");
                return true;
            }
            catch (Exception ex)
            {
                damageEventFailed = true;
                message = "the damage-event helper could not be installed: " + ex.Message;
                log("Players: " + message);
                return false;
            }
        }

        /// <summary>
        /// Shellcode that calls TriggerWeaponDamageEvent with the eleven stack arguments and the
        /// xmm0 override damage it needs. On entry ps4debug has loaded rdi/rsi/rdx/rcx/r8/r9 with
        /// source, target, position, hit component, override flag and weapon. Stack layout at
        /// <c>[rsp]</c> when the game function is entered (SysV): tire, suspension, flags,
        /// action_result_hash, action_result_id, action_unk, hit_weapon, hit_weapon_ammo,
        /// silenced, unk, impact_direction.
        /// </summary>
        private static byte[] BuildTrampoline(ulong trigger)
        {
            List<byte> code = new List<byte>();

            code.AddRange(new byte[] { 0x55, 0x48, 0x89, 0xE5 });        // push rbp; mov rbp, rsp
            code.AddRange(new byte[] { 0x48, 0x83, 0xE4, 0xF0 });        // and rsp, -16
            code.AddRange(new byte[] { 0x48, 0x83, 0xEC, 0x60 });        // sub rsp, 0x60
            code.AddRange(new byte[] { 0x31, 0xC0 });                    // xor eax, eax

            for (int offset = 0x00; offset < 0x58; offset += 8)
            {
                code.AddRange(new byte[] { 0x48, 0x89, 0x44, 0x24, (byte)offset }); // mov [rsp+off], rax
            }

            AddDword(code, 0x00, (uint)DamageTireIndex);
            AddDword(code, 0x10, (uint)DamageEventFlags);
            AddDword(code, 0x40, (uint)DamageSilenced);
            AddDword(code, 0x48, (uint)DamageUnk);

            uint damageBits = BitConverter.ToUInt32(BitConverter.GetBytes(DamageOverride), 0);
            code.Add(0xB8);                                               // mov eax, imm32
            code.AddRange(BitConverter.GetBytes(damageBits));
            code.AddRange(new byte[] { 0x66, 0x0F, 0x6E, 0xC0 });         // movd xmm0, eax

            code.AddRange(new byte[] { 0x48, 0xB8 });                     // mov rax, imm64
            code.AddRange(BitConverter.GetBytes(trigger));
            code.AddRange(new byte[] { 0xFF, 0xD0 });                     // call rax

            code.AddRange(new byte[] { 0x48, 0x89, 0xEC });               // mov rsp, rbp
            code.AddRange(new byte[] { 0x5D, 0xC3 });                     // pop rbp; ret

            return code.ToArray();
        }

        private static void AddDword(List<byte> code, int stackOffset, uint value)
        {
            code.AddRange(new byte[] { 0xC7, 0x44, 0x24, (byte)stackOffset }); // mov dword [rsp+off], imm32
            code.AddRange(BitConverter.GetBytes(value));
        }

        // ---- source of death ------------------------------------------------------------

        /// <summary>
        /// The entity handle the game credits with <paramref name="player"/>'s death
        /// (<c>GET_PED_SOURCE_OF_DEATH</c>), or 0 when the ped is alive, the field is empty, or the
        /// handler is unavailable. This is the field the wasted screen and the kill feed read, so
        /// it is the honest way to check whether a forced kill was credited.
        /// </summary>
        public int SourceOfDeathHandle(SessionPlayer player)
        {
            if (player == null || !IsValidPed(player.Ped) || engine == null)
                return 0;

            int handle = ResolvePlayerHandle(player);
            return handle == 0 ? 0 : ReadSourceOfDeath(handle);
        }

        /// <summary>The script handle of a session player's ped, for comparing with a death source.</summary>
        public int HandleOf(SessionPlayer player)
        {
            return player == null ? 0 : ResolvePlayerHandle(player);
        }

        private int ReadSourceOfDeath(int pedHandle)
        {
            if (pedHandle == 0 || engine == null || !engine.IsAvailable(SourceOfDeathHandler))
                return 0;

            try
            {
                return (int)(uint)engine.Call(SourceOfDeathHandler, unchecked((uint)pedHandle));
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // ---- proxy ped ------------------------------------------------------------------

        /// <summary>
        /// Credits <paramref name="killer"/> for killing <paramref name="victim"/> with a ped this
        /// console owns. A damage event can only name an attacker this console controls, so instead
        /// of naming the killer's ped directly, a networked proxy ped is spawned beside the victim,
        /// the game is told to attribute that ped's damage to the killer
        /// (<c>NETWORK_SET_ATTRIBUTE_DAMAGE_TO_PLAYER</c>), and the proxy deals the hit. The event
        /// is then authored by the console that owns the attacker, which is what the victim's
        /// client requires, while the credit follows the attribution.
        /// <paramref name="creditedPlayer"/> receives what <c>NETWORK_GET_KILLER_OF_PLAYER</c>
        /// says when the victim is local, or -1 otherwise.
        /// </summary>
        public bool ProxyKill(SessionPlayer killer, SessionPlayer victim, bool sendDamage,
            bool networked, int stage, uint model, int pedType,
            out string message, out int creditedPlayer)
        {
            message = string.Empty;
            creditedPlayer = -1;

            if (engine == null || !engine.IsReady)
            {
                message = "the game is not ready";
                return false;
            }

            if (killer == null || victim == null)
            {
                message = "choose a killer and a victim";
                return false;
            }

            if (engine.IsPs5)
            {
                message = "the proxy kill path relies on the PS4 damage-event trampoline and is not available on the PS5 build";
                return false;
            }

            if (!IsValidPed(victim.Ped))
            {
                message = "the victim has no ped in the session";
                return false;
            }

            log($"Players: proxy start: killer={DisplayName(killer)} [index {killer.Index}], " +
                $"victim={DisplayName(victim)}, stage={stage}, model=0x{model:X}, pedType={pedType}, " +
                $"networked={networked}, sendDamage={sendDamage}.");

            if (!ValidateProxyModel(model))
            {
                message = $"model 0x{model:X} is not a usable ped model";
                return false;
            }

            if (stage <= 1)
            {
                message = $"stage 1: model 0x{model:X} is a valid ped model.";
                return true;
            }

            if (!LoadProxyModel(model))
            {
                message = $"model 0x{model:X} did not finish streaming";
                return false;
            }

            if (stage == 2)
            {
                message = $"stage 2: model 0x{model:X} loaded.";
                return true;
            }

            int targetHandle = ResolvePlayerHandle(victim);
            int restoreId = -1;
            int proxyHandle = 0;
            try
            {
                if (victim.Local)
                    restoreId = ClearLocalInvincibility();

                float x, y, z;
                if (!TryReadPedPosition(victim.Ped, out x, out y, out z))
                {
                    x = victim.X;
                    y = victim.Y;
                    z = victim.Z;
                }

                log($"Players: proxy spawn position {x:0.00}, {y:0.00}, {z:0.00} " +
                    $"(victim ped 0x{victim.Ped:X}, handle 0x{targetHandle:X}).");

                // Spawn beside the victim so the victim's console streams the proxy too.
                proxyHandle = CreateProxyPed(model, pedType, x + 1.2f, y + 1.2f, z, networked);
                if (proxyHandle == 0)
                {
                    message = "the proxy ped could not be created";
                    return false;
                }

                log($"Players: proxy created, handle 0x{proxyHandle:X}.");

                if (stage == 3)
                {
                    message = $"stage 3: proxy ped 0x{proxyHandle:X} created.";
                    log("Players: " + message);
                    return true;
                }

                log("Players: resolving the proxy ped pointer...");
                ulong proxyPed = engine.CallRaw(GetPedFromHandle, unchecked((uint)proxyHandle));
                log($"Players: proxy ped pointer 0x{proxyPed:X}.");
                if (!LooksLikePointer(proxyPed))
                {
                    message = "the proxy ped could not be resolved to an entity";
                    return false;
                }

                log("Players: calling NETWORK_SET_ATTRIBUTE_DAMAGE_TO_PLAYER...");
                bool attributed = SetDamageAttribution(proxyHandle, killer.Index);
                log($"Players: attribution result={attributed}.");
                log($"Players: proxy ped 0x{proxyHandle:X} at 0x{proxyPed:X} spawned next to " +
                    $"{DisplayName(victim)} (networked={networked}); the game " + (attributed
                        ? $"attributed its damage to {DisplayName(killer)}."
                        : $"refused to attribute its damage to {DisplayName(killer)}."));

                if (!sendDamage)
                {
                    message = $"proxy ped 0x{proxyHandle:X} created (networked={networked}); the game " +
                              (attributed
                                  ? $"attributed its damage to {DisplayName(killer)}."
                                  : "refused the damage attribution.");
                    return attributed;
                }

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (!WritePosition(x, y, z))
                    {
                        message = "the damage-event position could not be written";
                        return false;
                    }

                    log($"Players: sending the proxy damage event (attempt {attempt + 1})...");
                    int started = Environment.TickCount;
                    if (!SendDamageEvent(proxyPed, victim.Ped, out message))
                        return false;
                    log($"Players: damage event queued after {Environment.TickCount - started} ms.");

                    Thread.Sleep(SettleMilliseconds);

                    float health;
                    bool dead = IsDead(victim.Ped, targetHandle, out health);
                    log($"Players: victim dead={dead}, health={(health >= 0f ? $"{health:0}" : "unknown")}.");
                    if (dead)
                    {
                        if (victim.Local)
                            creditedPlayer = ReadKillerOfPlayer(victim.Index);

                        message = health >= 0f
                            ? $"the proxy ped killed {DisplayName(victim)} (health {health:0}); " +
                              $"damage attributed to {DisplayName(killer)}" +
                              (creditedPlayer >= 0
                                  ? $", and the game credits the kill to player {creditedPlayer}."
                                  : ".")
                            : $"the proxy ped killed {DisplayName(victim)}; damage attributed to " +
                              $"{DisplayName(killer)}.";
                        log("Players: " + message);
                        return true;
                    }

                    log($"Players: {DisplayName(victim)} is still alive after proxy attempt " +
                        (attempt + 1) + (health >= 0f ? $" (health {health:0})." : "."));

                    if (attempt == 0)
                        Thread.Sleep(250);
                }

                message = $"the proxy ped dealt no damage to {DisplayName(victim)}; the attribution " +
                          "was not applied by the session.";
                log("Players: " + message);
                return false;
            }
            finally
            {
                if (proxyHandle != 0)
                {
                    log($"Players: deleting proxy ped 0x{proxyHandle:X}...");
                    DeleteEntity(proxyHandle);
                    log("Players: proxy ped deleted.");
                }

                if (restoreId >= 0)
                    RestoreLocalPlayer(restoreId, true);
            }
        }

        /// <summary>
        /// Explains why <c>NETWORK_SET_ATTRIBUTE_DAMAGE_TO_PLAYER</c> refuses a ped, by reading the
        /// three gates the native checks (ped+0x1020 bit 2, the pointer at ped+0xd0, and the byte at
        /// that pointer +0x4b) without changing anything. A player ped fails the call in game, so
        /// this says which gate is responsible and whether an AI ped would pass.
        /// </summary>
        public string DescribeAttributionGate(SessionPlayer player)
        {
            if (player == null || !IsValidPed(player.Ped) || engine == null)
                return "the player has no ped in the session";
            if (engine.IsPs5)
                return $"ped handle 0x{player.Ped:X}: PS5 script handles cannot be read at raw ped offsets; " +
                       "NETWORK_SET_ATTRIBUTE_DAMAGE_TO_PLAYER decides the attribution.";

            try
            {
                byte[] flags = engine.ReadGameMemory(player.Ped + 0x1020, 1);
                byte[] managerRaw = engine.ReadGameMemory(player.Ped + 0xd0, 8);
                ulong manager = managerRaw != null && managerRaw.Length == 8
                    ? BitConverter.ToUInt64(managerRaw, 0)
                    : 0;

                byte[] blocker = LooksLikePointer(manager)
                    ? engine.ReadGameMemory(manager + 0x4b, 1)
                    : null;

                bool playerFlag = flags != null && flags.Length == 1 && (flags[0] & 2) != 0;
                bool present = LooksLikePointer(manager);
                bool blocked = blocker != null && blocker.Length == 1 && blocker[0] != 0;

                return $"ped 0x{player.Ped:X}: +0x1020 bit 1={(playerFlag ? "SET" : "clear")}, " +
                       $"+0xd0={(present ? $"0x{manager:X}" : "null")}, " +
                       $"+0x4b={(blocked ? "nonzero" : "0")} -> " +
                       (!playerFlag && present && !blocked ? "gates pass" : "gates block");
            }
            catch (Exception ex)
            {
                return "the attribution gate could not be read: " + ex.Message;
            }
        }

        /// <summary>
        /// Checks a hash is a streamed ped model without touching the world. Every native call is
        /// logged before and after, so when a call takes the console down the last line names it.
        /// </summary>
        private bool ValidateProxyModel(uint model)
        {
            if (engine == null)
                return false;

            try
            {
                bool valid = true;
                if (engine.IsAvailable("vehicle_is_model_valid"))
                {
                    log($"Players: IS_MODEL_VALID(0x{model:X})...");
                    valid = (engine.Call("vehicle_is_model_valid", model) & 0xFF) != 0;
                    log($"Players: IS_MODEL_VALID -> {valid}.");
                }

                bool pedModel = true;
                if (engine.IsAvailable("tinker_is_model_a_ped"))
                {
                    log($"Players: IS_MODEL_A_PED(0x{model:X})...");
                    pedModel = (engine.Call("tinker_is_model_a_ped", model) & 0xFF) != 0;
                    log($"Players: IS_MODEL_A_PED -> {pedModel}.");
                }

                log($"Players: proxy model 0x{model:X}: valid={valid}, ped={pedModel}.");
                return valid && pedModel;
            }
            catch (Exception ex)
            {
                log("Players: the proxy model could not be validated: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Streams the proxy model. Logs the request and the first status, then stays quiet until the
        /// model arrives so the log is not flooded with one line per poll.
        /// </summary>
        private bool LoadProxyModel(uint model)
        {
            if (engine == null || !engine.IsAvailable(HasModelLoadedHandler))
                return false;

            try
            {
                for (int i = 0; i < ProxyModelTimeout; i++)
                {
                    log($"Players: HAS_MODEL_LOADED(0x{model:X}) poll {i}...");
                    bool loaded = (engine.Call(HasModelLoadedHandler, model) & 0xFF) != 0;
                    log($"Players: HAS_MODEL_LOADED -> {loaded}.");

                    if (loaded)
                        return true;

                    log($"Players: REQUEST_MODEL(0x{model:X})...");
                    engine.Call(RequestModelHandler, model);
                    log("Players: REQUEST_MODEL returned.");
                    Thread.Sleep(50);
                }

                log($"Players: model 0x{model:X} never loaded after {ProxyModelTimeout} polls.");
                return false;
            }
            catch (Exception ex)
            {
                log("Players: the proxy model could not be streamed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// The single CREATE_PED call, with every argument logged first so a crash here can be
        /// reproduced exactly (model, type, flags, position) from logs.txt alone.
        /// </summary>
        private int CreateProxyPed(uint model, int pedType, float x, float y, float z, bool networked)
        {
            if (engine == null || !engine.IsAvailable(CreatePedHandler))
            {
                log("Players: CREATE_PED is not available on this build.");
                return 0;
            }

            ulong net = networked ? 1UL : 0UL;
            try
            {
                log($"Players: CREATE_PED(pedType={pedType}, model=0x{model:X}, " +
                    $"x={x:0.00}, y={y:0.00}, z={z:0.00}, heading=0.00, isNetwork={net}, " +
                    $"bScriptHostPed={net})...");

                int handle = (int)(uint)engine.Call(CreatePedHandler,
                    (ulong)pedType, model,
                    F(x), F(y), F(z), F(0f),
                    net, net);

                log($"Players: CREATE_PED returned handle 0x{handle:X}.");

                try
                {
                    log($"Players: releasing model 0x{model:X}...");
                    engine.Call(ReleaseModelHandler, model);
                    log("Players: model released.");
                }
                catch (Exception ex)
                {
                    log("Players: the model could not be released: " + ex.Message);
                }

                return handle;
            }
            catch (Exception ex)
            {
                log("Players: the proxy ped could not be created: " + ex.Message);
                return 0;
            }
        }

        private void DeleteEntity(int handle)
        {
            if (handle == 0 || engine == null || !engine.IsAvailable(DeleteEntityHandler))
                return;

            try { engine.Call(DeleteEntityHandler, unchecked((uint)handle)); }
            catch (Exception) { }
        }

        /// <summary>
        /// The player index the game credits with <paramref name="playerIndex"/>'s death
        /// (<c>NETWORK_GET_KILLER_OF_PLAYER</c>), or -1 when nobody is credited. Only meaningful
        /// while the ped is dead.
        /// </summary>
        public int ReadKillerOfPlayer(int playerIndex)
        {
            if (playerIndex < 0 || engine == null || !engine.IsAvailable(KillerOfPlayerHandler))
                return -1;

            try
            {
                ulong output = engine.NativeScratch(KillerOfPlayerScratch);
                engine.WriteGameMemory(output, new byte[8]);

                int killer = (int)(uint)engine.Call(KillerOfPlayerHandler,
                    unchecked((uint)playerIndex), output);

                byte[] raw = engine.ReadGameMemory(output, 4);
                if (raw != null && raw.Length == 4)
                    log($"Players: NETWORK_GET_KILLER_OF_PLAYER({playerIndex}) -> {killer} " +
                        $"(weapon 0x{BitConverter.ToUInt32(raw, 0):X8}).");

                return killer;
            }
            catch (Exception ex)
            {
                log("Players: the credited killer could not be read: " + ex.Message);
                return -1;
            }
        }

        // ---- entity pool ----------------------------------------------------------------

        /// <summary>
        /// The script handle for a session player's ped. The game's own GET_PLAYER_PED is exact
        /// and cheap, so it is tried first; the entity pool is the fallback when that handler is
        /// unavailable on the build.
        /// </summary>
        private int ResolvePlayerHandle(SessionPlayer player)
        {
            if (player == null)
                return 0;
            if (engine.IsPs5)
                return IsValidPed(player.Ped) ? unchecked((int)(uint)player.Ped) : 0;

            if (player.Index < 0)
            {
                int unused;
                return TryGetEntityHandle(player.Ped, out unused) ? unused : 0;
            }

            if (engine.IsAvailable("tinker_get_player_ped"))
            {
                try
                {
                    int handle = (int)(uint)engine.Call("tinker_get_player_ped", unchecked((uint)player.Index));
                    if (handle != 0)
                        return handle;
                }
                catch (Exception)
                {
                    // Fall through to the pool.
                }
            }

            int fromPool;
            return TryGetEntityHandle(player.Ped, out fromPool) ? fromPool : 0;
        }

        /// <summary>Resolves the game's 32-bit script handle for an entity pointer (cached per pointer).</summary>
        public bool TryGetEntityHandle(ulong pointer, out int handle)
        {
            handle = 0;
            if (engine == null || !engine.IsReady)
                return false;
            if (engine.IsPs5)
            {
                // On PS5 the value already is the 32-bit script handle, not a CPed pointer.
                handle = unchecked((int)(uint)pointer);
                return handle != 0 && pointer <= 0xFFFFFFFFUL;
            }
            if (!LooksLikePointer(pointer))
                return false;

            int cached;
            if (handleCache.TryGetValue(pointer, out cached) && cached != 0)
            {
                handle = cached;
                return true;
            }

            try
            {
                ulong root = engine.GlobalAddress(EntityPoolRoot);
                byte[] rootRaw = engine.ReadGameMemory(root, 8);
                if (rootRaw == null || rootRaw.Length < 8)
                    return false;

                ulong pool = BitConverter.ToUInt64(rootRaw, 0);
                if (!LooksLikePointer(pool))
                    return false;

                byte[] header = engine.ReadGameMemory(pool, PoolHeader);
                if (header == null || header.Length < PoolHeader)
                    return false;

                ulong itemBase = BitConverter.ToUInt64(header, PoolBase);
                ulong flagsPointer = BitConverter.ToUInt64(header, PoolFlags);
                int count = BitConverter.ToInt32(header, PoolCount);
                int stride = BitConverter.ToInt32(header, PoolStride);

                if (!LooksLikePointer(itemBase) || count <= 0 || stride <= 0)
                    return false;

                count = Math.Min(count, PoolMax);
                int index = FindPoolIndex(itemBase, count, stride, pointer);
                if (index < 0)
                    return false;

                int guid = 0;
                if (LooksLikePointer(flagsPointer))
                {
                    byte[] guidRaw = engine.ReadGameMemory(flagsPointer + (ulong)index, 1);
                    if (guidRaw != null && guidRaw.Length == 1)
                        guid = guidRaw[0];
                }

                handle = (index << 8) | guid;
                if (handle != 0)
                    handleCache[pointer] = handle;
                return handle != 0;
            }
            catch (Exception ex)
            {
                log("Players: the entity handle could not be resolved: " + ex.Message);
                return false;
            }
        }

        private int FindPoolIndex(ulong itemBase, int count, int stride, ulong pointer)
        {
            long total = (long)count * stride;
            if (total <= 0 || total > 0x200000)
                return -1;

            byte[] block = engine.ReadGameMemory(itemBase, (int)total);
            if (block != null && block.Length >= total)
            {
                for (int i = 0; i < count; i++)
                {
                    int at = i * stride + PoolItemPointer;
                    if (at + 8 > block.Length)
                        break;
                    if (BitConverter.ToUInt64(block, at) == pointer)
                        return i;
                }
                return -1;
            }

            for (int i = 0; i < count; i++)
            {
                byte[] raw = engine.ReadGameMemory(itemBase + (ulong)(i * stride + PoolItemPointer), 8);
                if (raw == null || raw.Length < 8)
                    continue;
                if (BitConverter.ToUInt64(raw, 0) == pointer)
                    return i;
            }

            return -1;
        }

        // ---- helpers --------------------------------------------------------------------

        private bool TryReadPedPosition(ulong ped, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (engine.IsPs5)
            {
                if (!IsValidPed(ped))
                    return false;
                try
                {
                    if (engine.IsAvailable(HandlerKeys.PlayerEntityCoords) &&
                        engine.TryCallVec3(HandlerKeys.PlayerEntityCoords, out x, out y, out z, ped, 1UL))
                        return true;
                    if (engine.IsAvailable("tinker_get_entity_coords") &&
                        engine.TryCallVec3("tinker_get_entity_coords", out x, out y, out z, ped, 1UL))
                        return true;
                }
                catch (Exception)
                {
                    // Fall through to the PS4 raw read below only if this is not PS5 data.
                }
                x = y = z = 0f;
                return false;
            }
            try
            {
                byte[] raw = engine.ReadGameMemory(ped + (ulong)PedPosition, 12);
                if (raw == null || raw.Length < 12)
                    return false;

                x = BitConverter.ToSingle(raw, 0);
                y = BitConverter.ToSingle(raw, 4);
                z = BitConverter.ToSingle(raw, 8);
                return IsFinite(x) && IsFinite(y) && IsFinite(z);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool WritePosition(float x, float y, float z)
        {
            try
            {
                byte[] raw = new byte[12];
                Buffer.BlockCopy(BitConverter.GetBytes(x), 0, raw, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(y), 0, raw, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(z), 0, raw, 8, 4);
                engine.WriteGameMemory(positionBuffer, raw);
                return true;
            }
            catch (Exception ex)
            {
                log("Players: the damage-event position could not be written: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Makes the local player invincible while the kill is being sent, so the burst fired at a
        /// nearby victim cannot kill the operator. Returns the local player id (or -1 when the
        /// handlers are unavailable and nothing was changed).
        /// </summary>
        private int GuardLocalPlayer(out bool wasInvincible)
        {
            wasInvincible = false;
            if (!engine.IsAvailable("tinker_player_id") ||
                !engine.IsAvailable("tinker_get_player_invincible") ||
                !engine.IsAvailable("tinker_set_player_invincible"))
                return -1;

            try
            {
                int playerId = (int)(uint)engine.Call("tinker_player_id");
                if (playerId < 0 || playerId > 31)
                    return -1;

                wasInvincible = (engine.Call("tinker_get_player_invincible", unchecked((uint)playerId)) & 0xFF) != 0;
                engine.Call("tinker_set_player_invincible", unchecked((uint)playerId), 1UL);
                return playerId;
            }
            catch (Exception ex)
            {
                log("Players: the local invincibility guard could not be enabled: " + ex.Message);
                return -1;
            }
        }

        private void RestoreLocalPlayer(int playerId, bool wasInvincible)
        {
            try
            {
                engine.Call("tinker_set_player_invincible", unchecked((uint)playerId), wasInvincible ? 1UL : 0UL);
            }
            catch (Exception ex)
            {
                log("Players: the local invincibility flag could not be restored: " + ex.Message);
            }
        }

        /// <summary>Distance between two players' peds, or -1 when either position cannot be read.</summary>
        private float PlayerDistance(SessionPlayer a, SessionPlayer b)
        {
            float ax, ay, az, bx, by, bz;
            if (!TryReadPedPosition(a.Ped, out ax, out ay, out az) ||
                !TryReadPedPosition(b.Ped, out bx, out by, out bz))
                return -1f;

            double dx = ax - bx, dy = ay - by, dz = az - bz;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private bool IsDead(ulong ped, int handle, out float health)
        {
            health = ReadPedHealth(ped);

            if (handle != 0 && engine.IsAvailable("tinker_is_entity_dead"))
            {
                try
                {
                    if ((engine.Call("tinker_is_entity_dead", unchecked((uint)handle)) & 0xFF) != 0)
                        return true;
                }
                catch (Exception)
                {
                    // A failed read is not a death; the health below decides.
                }
            }

            return health >= 0f && health <= 0f;
        }

        private float ReadPedHealth(ulong ped)
        {
            if (engine.IsPs5)
            {
                if (!IsValidPed(ped))
                    return -1f;
                try
                {
                    ulong raw = 0;
                    if (engine.IsAvailable(HandlerKeys.PlayerEntityHealth))
                        raw = engine.Call(HandlerKeys.PlayerEntityHealth, ped);
                    else if (engine.IsAvailable("tinker_get_entity_health"))
                        raw = engine.Call("tinker_get_entity_health", ped);
                    else
                        return -1f;
                    float health = unchecked((int)(uint)raw);
                    return IsFinite(health) ? health : -1f;
                }
                catch (Exception)
                {
                    return -1f;
                }
            }
            try
            {
                byte[] raw = engine.ReadGameMemory(ped + (ulong)PedHealth, 4);
                if (raw == null || raw.Length < 4)
                    return -1f;

                float health = BitConverter.ToSingle(raw, 0);
                return IsFinite(health) ? health : -1f;
            }
            catch (Exception)
            {
                return -1f;
            }
        }

        private static string DisplayName(SessionPlayer player)
        {
            if (player == null)
                return "player";
            if (!string.IsNullOrWhiteSpace(player.Name))
                return player.Name + (player.Local ? " (you)" : string.Empty);
            return (player.Local ? "you" : "player " + player.IndexText);
        }

        private static bool StartsWith(byte[] data, byte[] prefix)
        {
            if (data == null || prefix == null || data.Length < prefix.Length)
                return false;

            for (int i = 0; i < prefix.Length; i++)
            {
                if (data[i] != prefix[i])
                    return false;
            }

            return true;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static ulong F(float value)
        {
            return BitConverter.ToUInt32(BitConverter.GetBytes(value), 0);
        }

        private static ulong B(bool value)
        {
            return value ? 1UL : 0UL;
        }

        private bool IsValidPed(ulong ped)
        {
            if (engine != null && engine.IsPs5)
                return ped != 0 && ped <= 0xFFFFFFFFUL;
            return LooksLikePointer(ped);
        }

        private static bool LooksLikePointer(ulong value)
        {
            return value > 0x10000 && value < 0x0000800000000000UL;
        }
    }
}
