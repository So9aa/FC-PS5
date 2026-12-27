using System;
using System.Collections.Generic;
using System.Linq;

namespace Arise_RTM
{
    internal sealed partial class CoreServer
    {
        private PlayerKill playerKill;

        /// <summary>
        /// Forces one session player to kill another (players_force_kill). Both are picked by
        /// their session index; the killer becomes the source of the weapon-damage event, so the
        /// kill is credited to them. A fresh roster is read when either index is not in the last
        /// snapshot, so the command works without pressing Refresh first.
        /// </summary>
        private Dictionary<string, object> PlayersForceKill(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (roster == null)
                roster = new PlayerRoster(engine, Log);

            int killerIndex = (int)Num(a, "killer", -1);
            int targetIndex = (int)Num(a, "target", -1);

            SessionPlayer killer = lastPlayers.FirstOrDefault(p => p.Index == killerIndex);
            SessionPlayer target = lastPlayers.FirstOrDefault(p => p.Index == targetIndex);
            if (killer == null || target == null || killer.Ped == 0 || target.Ped == 0)
            {
                lastPlayers = roster.Read();
                killer = lastPlayers.FirstOrDefault(p => p.Index == killerIndex);
                target = lastPlayers.FirstOrDefault(p => p.Index == targetIndex);
            }

            if (killer == null || target == null)
                return Reply(false, "The selected player is not in the session; refresh the roster.");
            if (killer.Ped == 0 || target.Ped == 0)
                return Reply(false, "one of the players has no ped in the session; refresh the roster.");
            if (killer.Ped == target.Ped)
                return Reply(false, "The killer and the target must be different players.");

            if (playerKill == null)
                playerKill = new PlayerKill(engine, Log);
            PlayerKill tool = playerKill;
            SessionPlayer local = lastPlayers.FirstOrDefault(p => p.Local);

            return RunOption(
                $"Force {killer.Title} to kill {target.Title}", a,
                new string[0], new string[0],
                context =>
                {
                    context.Tick(0, 1);
                    bool ok = tool.ForceKill(killer, target, local, out string note);
                    context.Tick(1, 1);

                    return new OptionResult
                    {
                        Written = ok ? 1 : 0,
                        Note = note
                    };
                },
                changesStats: false, needsCharacter: false);
        }

        /// <summary>
        /// Credits one player for killing another with a proxy ped this console owns
        /// (players_proxy_kill). The killer may be any player in the session; the victim defaults
        /// to the local player. Reply carries <c>credited</c>: the player index
        /// NETWORK_GET_KILLER_OF_PLAYER reports when the victim is local.
        /// </summary>
        private Dictionary<string, object> PlayersProxyKill(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (roster == null)
                roster = new PlayerRoster(engine, Log);

            int killerIndex = (int)Num(a, "killer", -1);
            int victimIndex = (int)Num(a, "victim", -1);

            SessionPlayer killer = lastPlayers.FirstOrDefault(p => p.Index == killerIndex);
            SessionPlayer victim = victimIndex >= 0
                ? lastPlayers.FirstOrDefault(p => p.Index == victimIndex)
                : lastPlayers.FirstOrDefault(p => p.Local);

            if (killer == null || victim == null || victim.Ped == 0)
            {
                lastPlayers = roster.Read();
                killer = lastPlayers.FirstOrDefault(p => p.Index == killerIndex);
                victim = victimIndex >= 0
                    ? lastPlayers.FirstOrDefault(p => p.Index == victimIndex)
                    : lastPlayers.FirstOrDefault(p => p.Local);
            }

            if (killer == null)
                return Reply(false, "The killer is not in the session; refresh the roster.");
            if (victim == null)
                return Reply(false, "The victim is not in the session; refresh the roster.");
            if (killer.Index == victim.Index)
                return Reply(false, "The killer and the victim must be different players.");

            if (playerKill == null)
                playerKill = new PlayerKill(engine, Log);

            // Creating a networked ped with CREATE_PED crashed GTA V twice on this build, so the
            // command refuses unless the caller explicitly accepts that risk.
            if (!Bool(a, "experimental"))
                return Reply(false, "players_proxy_kill is disabled: creating a ped crashes the " +
                                    "live session on this build. Pass experimental=true to try it anyway.");

            bool dry = Bool(a, "dry");
            bool networked = Bool(a, "network", true);
            int stage = (int)Num(a, "stage", 4);
            uint model = (uint)Num(a, "model", PlayerKill.ProxyModel);
            int pedType = (int)Num(a, "pedType", PlayerKill.ProxyPedType);

            bool ok = playerKill.ProxyKill(killer, victim, !dry, networked, stage, model, pedType,
                out string note, out int credited);
            Dictionary<string, object> reply = Reply(ok, note);
            reply["credited"] = credited;
            reply["stage"] = stage;
            return reply;
        }

        /// <summary>
        /// Reports why NETWORK_SET_ATTRIBUTE_DAMAGE_TO_PLAYER refuses a player ped
        /// (players_attrib_gate). Read-only: it inspects the flags the native tests.
        /// </summary>
        private Dictionary<string, object> PlayersAttribGate(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (roster == null)
                roster = new PlayerRoster(engine, Log);

            int index = (int)Num(a, "player", -1);
            SessionPlayer player = lastPlayers.FirstOrDefault(p => p.Index == index);
            if (player == null)
            {
                lastPlayers = roster.Read();
                player = lastPlayers.FirstOrDefault(p => p.Index == index);
            }

            if (player == null)
                return Reply(false, "The selected player is not in the session; refresh the roster.");

            if (playerKill == null)
                playerKill = new PlayerKill(engine, Log);

            string report = playerKill.DescribeAttributionGate(player);
            Log("Players: attribution gate for " + player.Title + ": " + report);
            return Reply(true, report);
        }

        /// <summary>
        /// Reads who the game credits with a player's death (players_killer_of). This is the field
        /// the wasted screen and the kill feed use, so it is how the CLI checks a forced kill
        /// without anyone looking at the console's screen.
        /// </summary>
        private Dictionary<string, object> PlayersKillerOf(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (roster == null)
                roster = new PlayerRoster(engine, Log);

            int index = (int)Num(a, "player", -1);
            SessionPlayer player = lastPlayers.FirstOrDefault(p => p.Index == index);
            if (player == null)
            {
                lastPlayers = roster.Read();
                player = lastPlayers.FirstOrDefault(p => p.Index == index);
            }

            if (player == null)
                return Reply(false, "The selected player is not in the session; refresh the roster.");

            if (playerKill == null)
                playerKill = new PlayerKill(engine, Log);

            int source = playerKill.SourceOfDeathHandle(player);
            SessionPlayer killer = source == 0
                ? null
                : lastPlayers.FirstOrDefault(p => p.Index != player.Index && playerKill.HandleOf(p) == source);

            string message = source == 0
                ? $"The game reports no source of death for {player.Title} (alive, or the field is empty)."
                : killer != null
                    ? $"{player.Title} is reported as killed by {killer.Title} (entity 0x{source:X})."
                    : $"{player.Title} is reported as killed by entity 0x{source:X}.";

            Dictionary<string, object> reply = Reply(true, message);
            reply["source"] = source;
            reply["killer"] = killer != null ? killer.Index : -1;
            reply["killerName"] = killer != null ? killer.Title : string.Empty;
            reply["health"] = player.Health;
            return reply;
        }
    }
}
