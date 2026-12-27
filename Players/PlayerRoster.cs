using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Arise_RTM
{
    /// <summary>One player in the live GTA V session, read from the game's player manager.</summary>
    public sealed class SessionPlayer
    {
        public int Index = -1;
        public ulong PlayerPointer;
        public ulong Ped;
        public bool Local;
        public string Name = string.Empty;
        public float Health;
        public float MaxHealth;
        public float X, Y, Z;
        public float Distance;

        public ulong VehiclePointer;
        public uint VehicleHash;
        public string VehicleModel = string.Empty;
        public string VehicleDisplay = string.Empty;
        public string VehicleClass = string.Empty;

        public bool InVehicle
        {
            get { return VehiclePointer != 0; }
        }

        public string Title
        {
            get { return string.IsNullOrWhiteSpace(Name) ? (Index >= 0 ? "player " + Index : "player") : Name; }
        }

        public string IndexText
        {
            get { return Index >= 0 ? Index.ToString() : "-"; }
        }

        public string VehicleTitle
        {
            get
            {
                if (!InVehicle)
                    return "on foot";
                if (!string.IsNullOrWhiteSpace(VehicleDisplay))
                    return VehicleDisplay;
                if (!string.IsNullOrWhiteSpace(VehicleModel))
                    return VehicleModel;
                return VehicleHash != 0 ? "vehicle 0x" + VehicleHash.ToString("X8") : "unknown vehicle";
            }
        }

        public override string ToString()
        {
            return Title + " (#" + IndexText + ")" + (Local ? "  (you)" : string.Empty);
        }
    }

    /// <summary>
    /// Reads the live session roster the same way the game's own scripts do: the player manager
    /// holds one CNetGamePlayer per session slot, each slot exposes its ped, and the ped points at
    /// the vehicle it is using. Everything here is read-only; player names are the only native call
    /// and are optional (the list still works when the handler is unavailable).
    /// </summary>
    public sealed class PlayerRoster
    {
        // GTA V PS4 1.57 addresses (image-relative, base 0x400000).
        private const ulong PlayerFactoryRoot = 0x3678708UL; // player.factory -> local ped at +0x8
        private const int FactoryPed = 0x8;

        private const ulong LocalIndexRoot = 0x3480BF0UL;
        private const int LocalIndexHolder = 0x108;
        private const int LocalIndexOffset = 0x31;

        private const ulong PlayerManagerRoot = 0x3C9FEF0UL;
        private const int ManagerArray = 0x1A8;
        private const int ManagerStride = 0x8;
        private const int ManagerMax = 32;

        private const int EntryPedHolder = 0xB0;
        private const int EntryInfo = 0xB0;   // CNetGamePlayer -> player-info object (the ped holder)
        private const int EntryPed = 0x280;

        // The name block behind GET_PLAYER_NAME / NETWORK_PLAYER_GET_NAME:
        //   name = [[CNetGamePlayer + 0xB0] + 0x13C]
        // The same name is mirrored in two cached copies inside the player-info object.
        private const int InfoName = 0x13C;
        private const int InfoNameCached1 = 0x40;
        private const int InfoNameCached2 = 0x118;
        private const int NameFieldBytes = 16;
        private const int NameWriteMax = 15;

        private const int PedType = 0x28;
        private const int PedPosition = 0x90;
        private const int PedHealth = 0x250;
        private const int PedMaxHealth = 0x254;
        private const int PedVehicle = 0x14B0;
        private const int PedBlock = 0x14B8;

        private const int VehicleType = 0x28;
        private const int VehicleModelInfo = 0x20;
        private const int VehicleBlock = 0xA0;
        private const int ModelHash = 0x18;

        private const int EntityTypePed = 4;
        private const int EntityTypeVehicle = 3;

        private const string PlayerNameHandler = "player_get_name";
        private const int NameBudget = 12;
        private const int NameRead = 32;
        private const int NameMax = 32;
        private const double NameTtlSeconds = 300.0;
        private const double NameRetrySeconds = 15.0;

        private static readonly HashSet<string> InvalidNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "", "invalid", "**invalid**", "*****"
        };

        private sealed class CachedName
        {
            public string Name;
            public DateTime At;
        }

        private readonly StatEngine engine;
        private readonly Action<string> log;
        private readonly Dictionary<ulong, CachedName> names = new Dictionary<ulong, CachedName>();
        private int nameBudget;
        private bool nameWarningLogged;

        public PlayerRoster(StatEngine engine, Action<string> log)
        {
            this.engine = engine;
            this.log = log;
        }

        /// <summary>Forgets every cached name (used after a reconnect).</summary>
        public void Reset()
        {
            names.Clear();
            nameWarningLogged = false;
        }

        /// <summary>Reads every player slot that currently has a ped.</summary>
        public List<SessionPlayer> Read()
        {
            if (engine != null && engine.IsReady && engine.IsPs5)
                return ReadPs5();

            List<SessionPlayer> players = new List<SessionPlayer>();
            if (engine == null || !engine.IsReady)
                return players;

            nameBudget = NameBudget;

            int localIndex = ReadLocalIndex();
            ulong localPed = ReadLocalPed();

            HashSet<ulong> seenPeds = new HashSet<ulong>();
            HashSet<ulong> seenNameKeys = new HashSet<ulong>();

            ulong array = engine.GlobalAddress(PlayerManagerRoot) + (ulong)ManagerArray;
            byte[] entries = engine.ReadGameMemory(array, ManagerMax * ManagerStride);
            if (entries == null || entries.Length < ManagerMax * ManagerStride)
            {
                log("Players: the session player manager could not be read; showing only the local player.");
            }
            else
            {
                for (int index = 0; index < ManagerMax; index++)
                {
                    ulong entry = BitConverter.ToUInt64(entries, index * ManagerStride);
                    if (!LooksLikePointer(entry))
                        continue;

                    ulong holder = ReadQword(entry + (ulong)EntryPedHolder);
                    ulong ped = LooksLikePointer(holder) ? ReadQword(holder + (ulong)EntryPed) : 0;
                    if (!LooksLikePointer(ped) && index == localIndex && LooksLikePointer(localPed))
                        ped = localPed;
                    if (!LooksLikePointer(ped) || !seenPeds.Add(ped))
                        continue;

                    SessionPlayer player = ReadPlayer(index, entry, ped, localPed, localIndex, seenNameKeys);
                    if (player != null)
                        players.Add(player);
                }
            }

            // The local slot can be unreadable while a session is joining; the factory pointer still
            // gives the local ped, so add it rather than showing an empty roster.
            if (LooksLikePointer(localPed) && !seenPeds.Contains(localPed))
            {
                SessionPlayer local = ReadPlayer(localIndex, 0, localPed, localPed, localIndex, seenNameKeys);
                if (local != null)
                {
                    local.Local = true;
                    players.Add(local);
                }
            }

            // Drop cached names for slots that are gone, so a reused pointer cannot show the old
            // player's name after they leave and someone else joins.
            List<ulong> stale = names.Keys.Where(key => !seenNameKeys.Contains(key)).ToList();
            foreach (ulong key in stale)
                names.Remove(key);

            players.Sort((a, b) =>
            {
                if (a.Local != b.Local)
                    return a.Local ? -1 : 1;
                return a.Index.CompareTo(b.Index);
            });

            SessionPlayer me = players.FirstOrDefault(player => player.Local);
            if (me != null)
            {
                foreach (SessionPlayer player in players)
                {
                    if (player == me)
                    {
                        player.Distance = 0f;
                        continue;
                    }

                    float dx = player.X - me.X, dy = player.Y - me.Y, dz = player.Z - me.Z;
                    player.Distance = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
            }

            return players;
        }

        /// <summary>
        /// PS5 path: the 1.11 roster is read through the game's own natives (player index,
        /// active flag, ped handle, ped health, coordinates, vehicle and name pointer). The
        /// PS4 1.57 player-manager anchors do not exist on the Enhanced build.
        /// </summary>
        private List<SessionPlayer> ReadPs5()
        {
            List<SessionPlayer> players = TryReadPs5Batch();
            if (players == null)
                players = ReadPs5Sequential();

            players.Sort((a, b) =>
            {
                if (a.Local != b.Local)
                    return a.Local ? -1 : 1;
                return a.Index.CompareTo(b.Index);
            });

            SessionPlayer me = players.FirstOrDefault(player => player.Local);
            if (me != null)
            {
                foreach (SessionPlayer player in players)
                {
                    if (player == me)
                    {
                        player.Distance = 0f;
                        continue;
                    }

                    float dx = player.X - me.X, dy = player.Y - me.Y, dz = player.Z - me.Z;
                    player.Distance = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
            }

            return players;
        }

        /// <summary>
        /// PS5 batched roster read: three game-thread lane jobs cover every slot's flags, ped,
        /// health, coords, vehicle and name pointer, plus one for vehicle models. Returns null
        /// when the lane is unavailable so the caller falls back to the single-call loop.
        /// </summary>
        private List<SessionPlayer> TryReadPs5Batch()
        {
            if (!engine.IsAvailable(HandlerKeys.PlayerId) ||
                !engine.IsAvailable(HandlerKeys.PlayerPedId) ||
                !engine.IsAvailable(HandlerKeys.PlayerIsActive) ||
                !engine.IsAvailable(HandlerKeys.PlayerGetPed))
                return null;

            // Stage 1: local id/ped + every slot's active flag and ped.
            List<StatEngine.NativeBatchRead> stage1 = new List<StatEngine.NativeBatchRead>(2 + ManagerMax * 2);
            stage1.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerId, 0));
            stage1.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerPedId, 0));
            for (int i = 0; i < ManagerMax; i++)
            {
                stage1.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerIsActive, 1, (ulong)i));
                stage1.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerGetPed, 1, (ulong)i));
            }

            byte[][] r1;
            if (!engine.TryReadNativeBatch(stage1, out r1) || r1 == null || r1.Length < stage1.Count)
                return null;

            int localIndex = unchecked((int)BitConverter.ToUInt64(r1[0], 0));
            ulong localPed = BitConverter.ToUInt64(r1[1], 0);

            ulong[] peds = new ulong[ManagerMax];
            List<int> slots = new List<int>();
            for (int i = 0; i < ManagerMax; i++)
            {
                bool active = BitConverter.ToUInt64(r1[2 + i * 2], 0) != 0;
                ulong ped = BitConverter.ToUInt64(r1[2 + i * 2 + 1], 0);
                if (!active && ped == 0)
                    continue;
                if (ped == 0 && i == localIndex)
                    ped = localPed;
                if (ped == 0)
                    continue;
                peds[i] = ped;
                slots.Add(i);
            }

            bool canHealth = engine.IsAvailable(HandlerKeys.PlayerEntityHealth);
            bool canMaxHealth = engine.IsAvailable(HandlerKeys.PlayerMaxHealth);
            bool canCoords = engine.IsAvailable(HandlerKeys.PlayerEntityCoords);
            bool canVehIn = engine.IsAvailable(HandlerKeys.PlayerVehiclePedIn);
            bool canVehUsing = engine.IsAvailable(HandlerKeys.PlayerVehiclePedUsing);
            bool canModel = engine.IsAvailable(HandlerKeys.PlayerEntityModel);
            bool canNames = engine.IsAvailable(PlayerNameHandler);

            int[] healthAt = new int[ManagerMax];
            int[] maxHealthAt = new int[ManagerMax];
            int[] coordsAt = new int[ManagerMax];
            int[] vehInAt = new int[ManagerMax];
            int[] vehUsingAt = new int[ManagerMax];
            int[] nameAt = new int[ManagerMax];
            for (int i = 0; i < ManagerMax; i++)
                healthAt[i] = maxHealthAt[i] = coordsAt[i] = vehInAt[i] = vehUsingAt[i] = nameAt[i] = -1;

            // Stage 2: per-slot metrics; uncached names within the same budget as ReadName.
            List<StatEngine.NativeBatchRead> stage2 = new List<StatEngine.NativeBatchRead>();
            foreach (int i in slots)
            {
                ulong ped = peds[i];
                if (canHealth) { healthAt[i] = stage2.Count; stage2.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerEntityHealth, 1, ped)); }
                if (canMaxHealth) { maxHealthAt[i] = stage2.Count; stage2.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerMaxHealth, 1, ped)); }
                if (canCoords) { coordsAt[i] = stage2.Count; stage2.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerEntityCoords, 2, ped, 1UL)); }
                if (canVehIn) { vehInAt[i] = stage2.Count; stage2.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerVehiclePedIn, 2, ped, 0UL)); }
                if (canVehUsing) { vehUsingAt[i] = stage2.Count; stage2.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerVehiclePedUsing, 1, ped)); }
            }

            List<int> pendingNames = new List<int>();
            int budget = NameBudget;
            if (canNames)
            {
                foreach (int i in slots)
                {
                    ulong key = 0x5000000000000000UL | (ulong)i;
                    bool needsQuery = true;
                    CachedName cached;
                    if (names.TryGetValue(key, out cached))
                    {
                        double age = (DateTime.UtcNow - cached.At).TotalSeconds;
                        double ttl = string.IsNullOrEmpty(cached.Name) ? NameRetrySeconds : NameTtlSeconds;
                        if (age < ttl)
                            needsQuery = false;
                    }
                    if (!needsQuery || budget <= 0)
                        continue;
                    budget--;
                    pendingNames.Add(i);
                    nameAt[i] = stage2.Count;
                    stage2.Add(new StatEngine.NativeBatchRead(PlayerNameHandler, 1, unchecked((uint)i)));
                }
            }

            byte[][] r2 = new byte[0][];
            if (stage2.Count > 0 &&
                (!engine.TryReadNativeBatch(stage2, out r2) || r2 == null || r2.Length < stage2.Count))
                return null;

            if (pendingNames.Count > 0)
            {
                foreach (int i in pendingNames)
                {
                    ulong key = 0x5000000000000000UL | (ulong)i;
                    string name = string.Empty;
                    try
                    {
                        ulong pointer = BitConverter.ToUInt64(r2[nameAt[i]], 0);
                        if (pointer != 0)
                        {
                            byte[] raw = engine.ReadGameMemory(pointer, NameRead);
                            name = DecodeName(raw);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!nameWarningLogged)
                        {
                            log("Players: could not read session names (the player list still works): " + ex.Message);
                            nameWarningLogged = true;
                        }
                        name = string.Empty;
                    }
                    names[key] = new CachedName { Name = name, At = DateTime.UtcNow };
                }
            }
            nameBudget = budget;

            List<SessionPlayer> players = new List<SessionPlayer>();
            foreach (int i in slots)
            {
                ulong ped = peds[i];
                SessionPlayer player = new SessionPlayer
                {
                    Index = i,
                    Ped = ped,
                    Local = i == localIndex || ped == localPed,
                    Name = ReadName(0x5000000000000000UL | (ulong)i, i)
                };

                if (healthAt[i] >= 0)
                    player.Health = (float)BitConverter.ToUInt64(r2[healthAt[i]], 0);
                if (maxHealthAt[i] >= 0)
                    player.MaxHealth = (float)BitConverter.ToUInt64(r2[maxHealthAt[i]], 0);

                if (coordsAt[i] >= 0)
                {
                    byte[] raw = r2[coordsAt[i]];
                    float x = BitConverter.ToSingle(raw, 0);
                    float y = BitConverter.ToSingle(raw, 8);
                    float z = BitConverter.ToSingle(raw, 16);
                    if (!float.IsNaN(x) && !float.IsNaN(y) && !float.IsNaN(z) &&
                        !float.IsInfinity(x) && !float.IsInfinity(y) && !float.IsInfinity(z))
                    {
                        player.X = x;
                        player.Y = y;
                        player.Z = z;
                    }
                }

                ulong vehicle = 0;
                if (vehInAt[i] >= 0)
                    vehicle = BitConverter.ToUInt64(r2[vehInAt[i]], 0);
                if (vehicle == 0 && vehUsingAt[i] >= 0)
                    vehicle = BitConverter.ToUInt64(r2[vehUsingAt[i]], 0);
                if (vehicle != 0)
                {
                    player.VehiclePointer = vehicle;
                    player.VehicleHash = 0;
                }
                players.Add(player);
            }

            // Stage 3: model hash for every occupied vehicle.
            if (canModel)
            {
                List<int> modelPlayers = new List<int>();
                List<StatEngine.NativeBatchRead> stage3 = new List<StatEngine.NativeBatchRead>();
                for (int p = 0; p < players.Count; p++)
                {
                    if (players[p].VehiclePointer == 0)
                        continue;
                    modelPlayers.Add(p);
                    stage3.Add(new StatEngine.NativeBatchRead(HandlerKeys.PlayerEntityModel, 1, players[p].VehiclePointer));
                }
                if (stage3.Count > 0)
                {
                    byte[][] r3;
                    if (!engine.TryReadNativeBatch(stage3, out r3) || r3 == null || r3.Length < stage3.Count)
                        return null;

                    for (int k = 0; k < modelPlayers.Count; k++)
                    {
                        SessionPlayer player = players[modelPlayers[k]];
                        uint hash = unchecked((uint)BitConverter.ToUInt64(r3[k], 0));
                        player.VehicleHash = hash;
                        VehicleInfo info;
                        if (hash != 0 && VehicleCatalog.TryGetHash(hash, out info))
                        {
                            player.VehicleModel = info.Model;
                            player.VehicleDisplay = info.Display;
                            player.VehicleClass = info.ClassName;
                        }
                    }
                }
            }

            return players;
        }

        private List<SessionPlayer> ReadPs5Sequential()
        {
            List<SessionPlayer> players = new List<SessionPlayer>();
            nameBudget = NameBudget;
            int localIndex = ReadLocalIndex();
            ulong localPed = ReadLocalPed();

            for (int i = 0; i < ManagerMax; i++)
            {
                bool active = true;
                if (engine.IsAvailable(HandlerKeys.PlayerIsActive))
                    active = engine.Call(HandlerKeys.PlayerIsActive, (ulong)i) != 0;

                ulong ped = 0;
                if (engine.IsAvailable(HandlerKeys.PlayerGetPed))
                    ped = engine.Call(HandlerKeys.PlayerGetPed, (ulong)i);
                if (!active && ped == 0)
                    continue;
                if (ped == 0 && i == localIndex)
                    ped = localPed;
                if (ped == 0)
                    continue;

                SessionPlayer player = new SessionPlayer
                {
                    Index = i,
                    Ped = ped,
                    Local = i == localIndex || ped == localPed,
                    Name = ReadName(0x5000000000000000UL | (ulong)i, i)
                };

                if (engine.IsAvailable(HandlerKeys.PlayerEntityHealth))
                    player.Health = engine.Call(HandlerKeys.PlayerEntityHealth, ped);
                if (engine.IsAvailable(HandlerKeys.PlayerMaxHealth))
                    player.MaxHealth = engine.Call(HandlerKeys.PlayerMaxHealth, ped);

                if (engine.IsAvailable(HandlerKeys.PlayerEntityCoords))
                {
                    float x, y, z;
                    if (engine.TryCallVec3(HandlerKeys.PlayerEntityCoords, out x, out y, out z, ped, 1))
                    {
                        player.X = x;
                        player.Y = y;
                        player.Z = z;
                    }
                }

                ulong vehicle = 0;
                if (engine.IsAvailable(HandlerKeys.PlayerVehiclePedIn))
                    vehicle = engine.Call(HandlerKeys.PlayerVehiclePedIn, ped, 0);
                if (vehicle == 0 && engine.IsAvailable(HandlerKeys.PlayerVehiclePedUsing))
                    vehicle = engine.Call(HandlerKeys.PlayerVehiclePedUsing, ped);
                if (vehicle != 0)
                {
                    player.VehiclePointer = vehicle;
                    uint hash = 0;
                    if (engine.IsAvailable(HandlerKeys.PlayerEntityModel))
                        hash = (uint)engine.Call(HandlerKeys.PlayerEntityModel, vehicle);
                    player.VehicleHash = hash;

                    VehicleInfo info;
                    if (hash != 0 && VehicleCatalog.TryGetHash(hash, out info))
                    {
                        player.VehicleModel = info.Model;
                        player.VehicleDisplay = info.Display;
                        player.VehicleClass = info.ClassName;
                    }
                }

                players.Add(player);
            }

            return players;
        }

        private SessionPlayer ReadPlayer(int index, ulong entry, ulong ped, ulong localPed,
            int localIndex, HashSet<ulong> seenNameKeys)
        {
            byte[] data = engine.ReadGameMemory(ped, PedBlock);
            if (data == null || data.Length < PedBlock)
                return null;

            if (data[PedType] != EntityTypePed)
                return null;

            SessionPlayer player = new SessionPlayer
            {
                Index = index,
                PlayerPointer = entry,
                Ped = ped,
                Local = ped == localPed || (localIndex >= 0 && index == localIndex),
                Health = ReadFloat(data, PedHealth),
                MaxHealth = ReadFloat(data, PedMaxHealth),
                X = ReadFloat(data, PedPosition),
                Y = ReadFloat(data, PedPosition + 4),
                Z = ReadFloat(data, PedPosition + 8)
            };

            ulong vehicle = BitConverter.ToUInt64(data, PedVehicle);
            if (LooksLikePointer(vehicle))
                ReadVehicle(player, vehicle);

            ulong nameKey = entry != 0 ? entry : ped;
            seenNameKeys.Add(nameKey);
            player.Name = ReadName(nameKey, index);
            return player;
        }

        private void ReadVehicle(SessionPlayer player, ulong vehicle)
        {
            byte[] block = engine.ReadGameMemory(vehicle, VehicleBlock);
            if (block == null || block.Length < VehicleBlock || block[VehicleType] != EntityTypeVehicle)
                return;

            ulong modelInfo = BitConverter.ToUInt64(block, VehicleModelInfo);
            uint hash = LooksLikePointer(modelInfo) ? ReadUInt32(modelInfo + (ulong)ModelHash) : 0;

            player.VehiclePointer = vehicle;
            player.VehicleHash = hash;

            VehicleInfo info;
            if (hash != 0 && VehicleCatalog.TryGetHash(hash, out info))
            {
                player.VehicleModel = info.Model;
                player.VehicleDisplay = info.Display;
                player.VehicleClass = info.ClassName;
            }
        }

        /// <summary>The local player's ped (PS4: CPed pointer; PS5: script handle from PLAYER_PED_ID).</summary>
        public ulong ReadLocalPed()
        {
            if (engine.IsPs5)
                return engine.IsAvailable(HandlerKeys.PlayerPedId) ? engine.Call(HandlerKeys.PlayerPedId) : 0;

            ulong factory = ReadQword(engine.GlobalAddress(PlayerFactoryRoot));
            if (!LooksLikePointer(factory))
                return 0;

            ulong ped = ReadQword(factory + (ulong)FactoryPed);
            return LooksLikePointer(ped) ? ped : 0;
        }

        /// <summary>Reads the local ped's world position (read-only).</summary>
        public bool TryReadLocalPosition(out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (engine.IsPs5)
            {
                ulong handle = ReadLocalPed();
                if (handle == 0 || !engine.IsAvailable(HandlerKeys.PlayerEntityCoords))
                    return false;

                float vx, vy, vz;
                if (!engine.TryCallVec3(HandlerKeys.PlayerEntityCoords, out vx, out vy, out vz, handle, 1))
                    return false;
                x = vx;
                y = vy;
                z = vz;
                return true;
            }

            ulong ped = ReadLocalPed();
            if (!LooksLikePointer(ped))
                return false;

            byte[] raw = engine.ReadGameMemory(ped + (ulong)PedPosition, 12);
            if (raw == null || raw.Length < 12)
                return false;

            x = ReadFloat(raw, 0);
            y = ReadFloat(raw, 4);
            z = ReadFloat(raw, 8);
            return true;
        }

        /// <summary>Reads the local ped's heading in degrees (read-only).</summary>
        public bool TryReadLocalHeading(out float heading)
        {
            heading = 0f;
            if (engine.IsPs5)
            {
                ulong handle = ReadLocalPed();
                if (handle == 0 || !engine.IsAvailable(HandlerKeys.PlayerEntityHeading))
                    return false;

                uint bits = (uint)engine.Call(HandlerKeys.PlayerEntityHeading, handle);
                float value = BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
                if (float.IsNaN(value) || float.IsInfinity(value))
                    return false;
                heading = value;
                return true;
            }

            ulong ped = ReadLocalPed();
            if (!LooksLikePointer(ped))
                return false;

            byte[] raw = engine.ReadGameMemory(ped + (ulong)PedPosition, 16);
            if (raw == null || raw.Length < 16)
                return false;

            heading = ReadFloat(raw, 12);
            return true;
        }

        /// <summary>Writes the local ped's world position directly (confirmed ped layout).</summary>
        public bool WriteLocalPosition(float x, float y, float z)
        {
            if (engine.IsPs5)
                return false;

            ulong ped = ReadLocalPed();
            if (!LooksLikePointer(ped))
                return false;

            byte[] raw = new byte[12];
            Buffer.BlockCopy(BitConverter.GetBytes(x), 0, raw, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(y), 0, raw, 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(z), 0, raw, 8, 4);
            engine.WriteGameMemory(ped + (ulong)PedPosition, raw);
            return true;
        }

        /// <summary>The local ped's current vehicle (PS4: pointer; PS5: script handle; 0 on foot).</summary>
        public ulong ReadLocalVehicle()
        {
            if (engine.IsPs5)
            {
                ulong handle = ReadLocalPed();
                if (handle == 0)
                    return 0;
                ulong vehicle = 0;
                if (engine.IsAvailable(HandlerKeys.PlayerVehiclePedIn))
                    vehicle = engine.Call(HandlerKeys.PlayerVehiclePedIn, handle, 0);
                if (vehicle == 0 && engine.IsAvailable(HandlerKeys.PlayerVehiclePedUsing))
                    vehicle = engine.Call(HandlerKeys.PlayerVehiclePedUsing, handle);
                return vehicle;
            }

            ulong ped = ReadLocalPed();
            if (!LooksLikePointer(ped))
                return 0;

            ulong mounted = ReadQword(ped + (ulong)PedVehicle);
            return LooksLikePointer(mounted) ? mounted : 0;
        }

        public int ReadLocalIndex()
        {
            if (engine.IsPs5)
                return engine.IsAvailable(HandlerKeys.PlayerId) ? (int)engine.Call(HandlerKeys.PlayerId) : -1;

            ulong root = engine.GlobalAddress(LocalIndexRoot);
            ulong holder = ReadQword(root);
            if (!LooksLikePointer(holder))
                return -1;

            ulong thing = ReadQword(holder + (ulong)LocalIndexHolder);
            if (!LooksLikePointer(thing))
                return -1;

            byte[] raw = engine.ReadGameMemory(thing + (ulong)LocalIndexOffset, 1);
            return raw != null && raw.Length == 1 ? raw[0] : -1;
        }

        /// <summary>
        /// Rewrites the local player's network name in the live player-info object. The buffer at
        /// <c>info + 0x13C</c> is the one both GET_PLAYER_NAME and NETWORK_PLAYER_GET_NAME return;
        /// the two mirrored copies at +0x40 and +0x118 can be updated as well so the local scoreboard,
        /// tag and scripts all agree. No game code is called for the write.
        /// </summary>
        public bool SetLocalName(string name, bool updateCopies, out string applied, out string message)
        {
            applied = string.Empty;
            message = string.Empty;

            if (engine == null || !engine.IsReady)
            {
                message = "The game is not ready.";
                return false;
            }

            name = (name ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                message = "Enter a name first.";
                return false;
            }

            if (name.Length > NameWriteMax)
                name = name.Substring(0, NameWriteMax);

            foreach (char c in name)
            {
                if (c < 0x20 || c > 0x7E)
                {
                    message = "Use printable ASCII characters only.";
                    return false;
                }
            }

            if (engine.IsPs5)
            {
                message = "Name editing is not available on PS5 yet.";
                return false;
            }

            int index = ReadLocalIndex();
            if (index < 0)
            {
                message = "The local player index could not be read; join a session first.";
                return false;
            }

            ulong array = engine.GlobalAddress(PlayerManagerRoot) + (ulong)ManagerArray;
            ulong entry = ReadQword(array + (ulong)(index * ManagerStride));
            if (!LooksLikePointer(entry))
            {
                message = "The local player slot is empty; join a session first.";
                return false;
            }

            ulong info = ReadQword(entry + (ulong)EntryInfo);
            if (!LooksLikePointer(info))
            {
                message = "The local player name block could not be resolved.";
                return false;
            }

            byte[] payload = new byte[NameFieldBytes];
            byte[] raw = Encoding.ASCII.GetBytes(name);
            Array.Copy(raw, payload, Math.Min(raw.Length, NameFieldBytes - 1));

            try
            {
                engine.WriteGameMemory(info + (ulong)InfoName, payload);
                if (updateCopies)
                {
                    engine.WriteGameMemory(info + (ulong)InfoNameCached1, payload);
                    engine.WriteGameMemory(info + (ulong)InfoNameCached2, payload);
                }
            }
            catch (Exception ex)
            {
                message = "The name write failed: " + ex.Message;
                return false;
            }

            string readback = ParseName(engine.ReadGameMemory(info + (ulong)InfoName, NameFieldBytes));
            applied = readback;
            if (!string.Equals(readback, name, StringComparison.Ordinal))
            {
                message = readback.Length == 0
                    ? "The name was written but could not be read back."
                    : "The write did not stick; the game reports '" + readback + "'.";
                return false;
            }

            // Keep the roster cache in sync so the Players tab shows the new name immediately.
            names[entry] = new CachedName { Name = readback, At = DateTime.UtcNow };
            message = "Player name set to '" + readback + "'.";
            return true;
        }

        private static string ParseName(byte[] raw)
        {
            if (raw == null || raw.Length == 0)
                return string.Empty;

            int length = Array.IndexOf(raw, (byte)0);
            if (length < 0)
                length = raw.Length;
            if (length == 0)
                return string.Empty;

            return Encoding.UTF8.GetString(raw, 0, length).Trim();
        }

        private string ReadName(ulong key, int index)
        {
            if (index < 0)
                return string.Empty;

            CachedName cached;
            if (names.TryGetValue(key, out cached))
            {
                double age = (DateTime.UtcNow - cached.At).TotalSeconds;
                double ttl = string.IsNullOrEmpty(cached.Name) ? NameRetrySeconds : NameTtlSeconds;
                if (age < ttl)
                    return cached.Name;
            }

            if (nameBudget <= 0 || !engine.IsAvailable(PlayerNameHandler))
                return cached != null ? cached.Name : string.Empty;

            nameBudget--;
            string name = QueryName(index);
            names[key] = new CachedName { Name = name, At = DateTime.UtcNow };
            return name;
        }

        private static string DecodeName(byte[] raw)
        {
            if (raw == null || raw.Length == 0)
                return string.Empty;
            int length = Array.IndexOf(raw, (byte)0);
            if (length < 0)
                length = raw.Length;
            if (length == 0)
                return string.Empty;

            string name = Encoding.UTF8.GetString(raw, 0, length);
            StringBuilder clean = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (!char.IsControl(c))
                    clean.Append(c);
            }

            name = clean.ToString().Trim();
            if (InvalidNames.Contains(name))
                return string.Empty;
            return name.Length > NameMax ? name.Substring(0, NameMax) : name;
        }

        private string QueryName(int index)
        {
            try
            {
                ulong pointer = engine.Call(PlayerNameHandler, unchecked((uint)index));
                if (pointer == 0)
                    return string.Empty;
                return DecodeName(engine.ReadGameMemory(pointer, NameRead));
            }
            catch (Exception ex)
            {
                if (!nameWarningLogged)
                {
                    log("Players: could not read session names (the player list still works): " + ex.Message);
                    nameWarningLogged = true;
                }

                return string.Empty;
            }
        }

        private ulong ReadQword(ulong address)
        {
            byte[] data = engine.ReadGameMemory(address, 8);
            return data != null && data.Length >= 8 ? BitConverter.ToUInt64(data, 0) : 0;
        }

        private uint ReadUInt32(ulong address)
        {
            byte[] data = engine.ReadGameMemory(address, 4);
            return data != null && data.Length >= 4 ? BitConverter.ToUInt32(data, 0) : 0;
        }

        private static float ReadFloat(byte[] data, int offset)
        {
            if (data == null || offset < 0 || offset + 4 > data.Length)
                return 0f;

            float value = BitConverter.ToSingle(data, offset);
            return float.IsNaN(value) || float.IsInfinity(value) ? 0f : value;
        }

        private static bool LooksLikePointer(ulong value)
        {
            return value > 0x10000 && value < 0x0000800000000000UL;
        }
    }
}
