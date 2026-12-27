using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using libdebug;

namespace Arise_RTM
{
    /// <summary>
    /// Headless worker for the ImGui front end (<c>Arise - RTM.exe --core</c>). Speaks one JSON object per line:
    /// requests {"id":1,"cmd":"..",...} on stdin, replies {"ev":"result","id":1,...} and events {"ev":"log"|"progress"|"state"} on stdout.
    /// All PS4 / stat / outfit logic is the same code the WinForms window used.
    /// </summary>
    internal sealed partial class CoreServer
    {
        private const string TargetGameVersion = "1.11";
        private const string GameProcessName = "eboot.bin";
        private const int ConnectionTimeoutMs = 10000;

        private readonly string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
        private readonly PS4Connection connection = new PS4Connection();
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private readonly BlockingCollection<Dictionary<string, object>> queue = new BlockingCollection<Dictionary<string, object>>();
        private readonly object writeLock = new object();
        private readonly TextWriter stdout;

        private GameProfile profile;
        private StatEngine engine;
        private GTAOutfits outfits;
        private PlayerRoster roster;
        private int gamePid = -1;
        private bool gameReady;
        private bool outfitBaseResolved;
        private volatile bool busy;
        private string operationTitle = string.Empty;
        private string firmware = "N/D", titleId = "N/D", patch = "N/D", preflight = "Preflight not run";
        private CancellationTokenSource cancellation;
        private int lastProgressTick;

        public CoreServer(TextWriter protocolOut)
        {
            stdout = protocolOut;
        }

        // ---- loop ---------------------------------------------------------------------

        public int Run()
        {
            LogFile.Start(baseDirectory);
            LogFile.Write("Core started.");
            InitializeEngine();

            Thread worker = new Thread(Worker) { IsBackground = true, Name = "core-worker" };
            worker.Start();
            SendState();

            StreamReader input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Length == 0)
                    continue;

                Dictionary<string, object> request;
                try { request = json.Deserialize<Dictionary<string, object>>(line); }
                catch (Exception ex) { Log("Bad request: " + ex.Message); continue; }

                if (Str(request, "cmd") == "cancel")
                {
                    try { cancellation?.Cancel(); } catch { }
                    continue;
                }

                queue.Add(request);
            }

            try { cancellation?.Cancel(); } catch { }
            ResetSession();
            return 0;
        }

        private void Worker()
        {
            foreach (Dictionary<string, object> request in queue.GetConsumingEnumerable())
            {
                int id = (int)Num(request, "id");
                string cmd = Str(request, "cmd");
                try
                {
                    Dictionary<string, object> reply = Dispatch(cmd, request) ?? new Dictionary<string, object>();
                    if (!reply.ContainsKey("ok"))
                        reply["ok"] = true;
                    reply["ev"] = "result";
                    reply["id"] = id;
                    reply["cmd"] = cmd;
                    Send(reply);
                }
                catch (Exception ex)
                {
                    LogFile.Write($"Command '{cmd}' failed: {ex}");
                    Send(new Dictionary<string, object> { { "ev", "result" }, { "id", id }, { "cmd", cmd }, { "ok", false }, { "msg", ex.Message } });
                }

                SendState();
            }
        }

        private Dictionary<string, object> Dispatch(string cmd, Dictionary<string, object> a)
        {
            switch (cmd)
            {
                case "hello": return Reply(true, "ready");
                case "connect_ps4": return ConnectPs4(Str(a, "ip"), (int)Num(a, "payload", 744));
                case "connect_game": return ConnectGame(Str(a, "ip"), (int)Num(a, "ftp", 2121), Bool(a, "assume"));
                case "disconnect": ResetSession(); return Reply(true, "Disconnected.");
                case "run_list": return RunList(a);
                case "stat_set": return StatSet(a);
                case "stat_get": return StatGet(a);
                case "packed_get": return PackedGet(a);
                case "fast_run": return RunOption("Fast run", a, new[] { HandlerKeys.StatSetInt }, new[] { HandlerKeys.StatGetInt, HandlerKeys.StatSave }, new FastRunOption().Run, true, true);
                case "kd": return Kd(a);
                case "teleport_shop": return RunOption("Teleport to clothing shop", a, ClothingShopTeleportOption.RequiredHandlerKeys, ClothingShopTeleportOption.OptionalHandlerKeys, ClothingShopTeleportOption.Apply, false, false);
                case "outfit_list": return OutfitList();
                case "outfit_get": return OutfitGet((int)Num(a, "slot"));
                case "outfit_set_name": return OutfitSetName((int)Num(a, "slot"), Str(a, "name"));
                case "outfit_set": return OutfitSet(a);
                case "outfit_import": return OutfitImportCmd(a);
                case "players": return Players();
                case "player_name_set": return PlayerNameSet(a);
                case "players_force_kill": return PlayersForceKill(a);
                case "players_proxy_kill": return PlayersProxyKill(a);
                case "players_attrib_gate": return PlayersAttribGate(a);
                case "players_killer_of": return PlayersKillerOf(a);
                case "unlocker_info": return UnlockerInfo();
                case "unlocker_run": return UnlockerRun(a);
                case "garage_zones": return GarageZonesCmd(a);
                case "garage_read": return GarageRead(a);
                case "veh_list": return VehicleList(a);
                case "veh_read": return VehicleRead(a);
                case "veh_apply": return VehicleApply(a);
                case "veh_apply_all": return VehicleApplyAll(a);
                case "veh_create": return VehicleCreate(a);
                case "veh_duplicate": return VehicleDuplicate(a);
                case "veh_delete": return VehicleDelete(a);
                case "pack_export": return PackExport(a);
                case "pack_inject": return PackInject(a);
                case "players_copy": return PlayersCopy(a);
                case "prop_own": return PropOwners(a);
                case "prop_unlock": return PropUnlock(a);
                case "prop_unlock_all": return PropUnlockAll(a);
                case "prop_dump": return PropDump(a);
                case "overlay_colours": return OverlayColoursCmd();
                case "overlay_apply": return OverlayApplyCmd(a);
                case "overlay_restore": return OverlayRestoreCmd();
                case "banner_scan": return BannerScanCmd(a);
                case "banner_state": return BannerStateCmd();
                case "banner_apply": return BannerApplyCmd(a);
                case "banner_restore": return BannerRestoreCmd();
                case "text_scan": return TextScanCmd(a);
                case "text_patch": return TextPatchCmd(a);
                case "text_restore": return TextRestoreCmd();
                case "tinker_catalog": return TinkerCatalogCmd();
                case "tinker_action": return TinkerActionCmd(a);
                case "tinker_tick": return TinkerTickCmd(a);
                case "tinker_save": return TinkerSaveCmd();
                case "tinker_load": return TinkerLoadCmd();
                default: return Reply(false, "Unknown command: " + cmd);
            }
        }

        // ---- output -------------------------------------------------------------------

        private void Send(Dictionary<string, object> message)
        {
            string text = json.Serialize(message);
            lock (writeLock)
            {
                stdout.WriteLine(text);
                stdout.Flush();
            }
        }

        private void Log(string message)
        {
            LogFile.Write(message);
            Send(new Dictionary<string, object> { { "ev", "log" }, { "msg", message } });
        }

        private void SendState()
        {
            Send(new Dictionary<string, object>
            {
                { "ev", "state" },
                { "ps4", connection.IsConnected },
                { "game", gameReady },
                { "busy", busy },
                { "title", operationTitle },
                { "fw", firmware },
                { "titleId", titleId },
                { "patch", patch },
                { "preflight", preflight },
                { "pid", gamePid }
            });
        }

        private static Dictionary<string, object> Reply(bool ok, string msg)
        {
            return new Dictionary<string, object> { { "ok", ok }, { "msg", msg } };
        }

        // ---- argument helpers ---------------------------------------------------------

        private static string Str(Dictionary<string, object> a, string key, string fallback = "")
        {
            return a != null && a.TryGetValue(key, out object v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : fallback;
        }

        private static double Num(Dictionary<string, object> a, string key, double fallback = 0)
        {
            if (a == null || !a.TryGetValue(key, out object v) || v == null)
                return fallback;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        private static bool Bool(Dictionary<string, object> a, string key, bool fallback = false)
        {
            if (a == null || !a.TryGetValue(key, out object v) || v == null)
                return fallback;
            if (v is bool b)
                return b;
            string s = Convert.ToString(v, CultureInfo.InvariantCulture).ToLowerInvariant();
            return s == "1" || s == "true";
        }

        // ---- setup / connection -------------------------------------------------------

        private void InitializeEngine()
        {
            try
            {
                profile = GameProfile.Load(Path.Combine(baseDirectory, "profile.ini"), TargetGameVersion);
                engine = new StatEngine(connection, profile, new SignatureStore(Path.Combine(baseDirectory, "signatures.ini")), Log);
                outfits = new GTAOutfits(connection);
                if (JenkinsHash.Joaat("adder") != 0xB779A091)
                    throw new InvalidOperationException("Hash self-test failed.");

                Log($"Profile {profile.GameVersion} loaded ({profile.Handlers.Count} handlers).");
                try { LoadVehicleCatalogs(); }
                catch (Exception ex) { Log("Vehicle catalogs: " + ex.Message); }
                try { OutfitOffsets.Load(TargetGameVersion); }
                catch (Exception ex) { Log("Outfits disabled: " + ex.Message); }
            }
            catch (Exception ex)
            {
                Log("Configuration error: " + ex.Message);
            }
        }

        private static T WithTimeout<T>(Func<T> op, int ms, out bool timedOut)
        {
            Task<T> task = Task.Run(op);
            timedOut = !task.Wait(ms);
            return timedOut ? default(T) : task.Result;
        }

        private Dictionary<string, object> ConnectPs4(string ip, int payloadPort)
        {
            if (string.IsNullOrWhiteSpace(ip))
                return Reply(false, "Enter the PS5 IP address.");
            if (connection.IsConnected)
                ResetSession();

            bool timeout;
            bool active = WithTimeout(() => connection.IsDebugActive(ip), ConnectionTimeoutMs, out timeout);
            if (timeout)
                return Reply(false, "Debug check timeout.");

            if (!active)
            {
                Log("ps4debug not running: sending the payload.");
                string payloadPath = Path.Combine(baseDirectory, "ps4debug.bin");
                bool sent = WithTimeout(() => connection.InjectPayload(ip, payloadPath, payloadPort), ConnectionTimeoutMs, out timeout);
                if (timeout || !sent)
                    return Reply(false, "Payload unreachable. Enable \"PayLoader Server\" in the GoldHEN settings (port " + payloadPort + ").");
                Thread.Sleep(1200);
            }

            bool connected = WithTimeout(() => { connection.Connect(ip); return connection.IsConnected; }, ConnectionTimeoutMs, out timeout);
            if (timeout || !connected)
                return Reply(false, "PS5 connection timeout.");

            try { connection.Notify("Arise - RTM: Connected to PS5!"); } catch { }
            firmware = "FW " + connection.GetConsoleFirmwareText();
            Log($"Connected to {ip}.");
            return Reply(true, "Connected to PS5. Now connect to GTAV.");
        }

        private Dictionary<string, object> ConnectGame(string ip, int ftpPort, bool assumeVersion)
        {
            if (!connection.IsConnected)
                return Reply(false, "Connect to the PS5 first.");

            int pid = connection.FindProcessID(GameProcessName);
            if (pid <= 0)
                return Reply(false, "GTAV not found - start the game.");

            string id = "N/D";
            if (connection.TryGetProcessInfo(pid, out ProcessInfo info))
                id = string.IsNullOrWhiteSpace(info.titleid) ? "N/D" : info.titleid.Trim().TrimEnd('\0');
            titleId = $"{id} ({RegionOf(id)})";

            bool timeout;
            string app = WithTimeout(() => connection.TryGetGamePatchVersionFromFtp(ip, id, out string appVersion, out _, out _, out _, ftpPort) ? appVersion : string.Empty,
                ConnectionTimeoutMs, out timeout);
            string detected = timeout ? string.Empty : NormalizeVersion(app);

            if (detected.Length == 0)
            {
                if (!assumeVersion)
                {
                    Dictionary<string, object> need = Reply(false, $"The game version could not be read via FTP. Is this GTA V {profile.GameVersion}?");
                    need["needAssume"] = true;
                    return need;
                }

                detected = profile.GameVersion;
                Log($"Game version confirmed manually: {detected}.");
            }

            patch = detected;
            if (detected != profile.GameVersion)
                return Reply(false, $"Game version {detected} is not supported (expected {profile.GameVersion}).");

            preflight = "Preflight running...";
            SendState();
            string failure;
            bool passed;
            try { passed = engine.Preflight(pid, id, out failure); }
            catch (Exception ex) { passed = false; failure = ex.Message; }

            if (!passed)
            {
                preflight = "Preflight FAILED";
                Log("PREFLIGHT FAILED: " + failure);
                return Reply(false, "Preflight failed: " + failure);
            }

            ResetVehicleState();
            gamePid = pid;
            gameReady = true;
            preflight = "Preflight OK";
            outfits.SetProcess(pid);
            roster = null;
            playerKill = null;
            try { connection.Notify("Arise - RTM: GTAV connected"); } catch { }

            bool coreVerified = HandlerKeys.Core.All(engine.IsVerified);
            string verified = coreVerified ? "core verified" : "core UNVERIFIED (first run on this build)";
            Log($"GTA V {detected} {id} PID {pid}: preflight passed, {verified}.");
            return Reply(true, $"GTA V found (PID {pid}) - {verified}.");
        }

        private void ResetSession()
        {
            // Restore the game-thread hook and release its process allocation before the link drops.
            engine?.Reset();
            try { connection.Disconnect(); } catch { }
            gameReady = false;
            gamePid = -1;
            outfitBaseResolved = false;
            OutfitOffsets.ClearResolvedBase();
            roster = null;
            tinker = null;
            playerKill = null;
            ResetVehicleState();
            firmware = "N/D";
            titleId = "N/D";
            patch = "N/D";
            preflight = "Preflight not run";
        }

        // ---- guarded stat operations --------------------------------------------------

        /// <summary>Same checks the WinForms RunAsync did: game ready, character chosen, handlers present, game still alive.</summary>
        private Dictionary<string, object> RunOption(string title, Dictionary<string, object> a, IEnumerable<string> required, IEnumerable<string> optional,
            Func<OptionContext, OptionResult> work, bool changesStats, bool needsCharacter)
        {
            if (!gameReady)
                return Reply(false, $"'{title}' not started: connect to the PS5 and to GTAV first.");

            int slot = (int)Num(a, "slot", -1);
            if (needsCharacter && slot < 0)
                return Reply(false, "Choose Character 1 or Character 2 first.");

            string missing = required.FirstOrDefault(handler => !engine.IsAvailable(handler));
            if (missing != null)
                return Reply(false, $"'{title}' needs the handler '{missing}', which is unavailable on this build.");

            busy = true;
            operationTitle = title;
            cancellation = new CancellationTokenSource();
            SendState();
            try
            {
                if (connection.FindProcessID(GameProcessName) != gamePid)
                {
                    ResetSession();
                    return Reply(false, "The GTA V process changed or closed. Connect to the game again.");
                }

                OptionContext context = new OptionContext
                {
                    Engine = engine,
                    Slot = slot,
                    Verify = Bool(a, "verify"),
                    Save = Bool(a, "save", true),
                    Log = Log,
                    Progress = ReportProgress,
                    Cancel = cancellation.Token
                };

                Log(slot >= 0 ? $"Running '{title}' on MP{slot}, verify={context.Verify}, save={context.Save}." : $"Running '{title}'.");
                OptionResult result = work(context);
                Log($"'{title}' done: {result.Summary}.");

                if (result.IsClean)
                {
                    engine.CommitSignatures();
                    if (changesStats)
                        try { connection.Notify($"Arise - RTM: {title}"); } catch { }
                }

                Dictionary<string, object> reply = Reply(result.IsClean || (!changesStats && result.Written > 0), result.IsClean ? $"'{title}' applied" : $"'{title}' finished: {result.Summary}");
                reply["written"] = result.Written;
                reply["failed"] = result.Failed;
                reply["skipped"] = result.Skipped;
                return reply;
            }
            catch (OperationCanceledException)
            {
                Log($"'{title}' cancelled. What is already written stays written.");
                return Reply(false, $"'{title}' cancelled");
            }
            finally
            {
                busy = false;
                operationTitle = string.Empty;
                cancellation?.Dispose();
                cancellation = null;
            }
        }

        private void ReportProgress(int done, int total)
        {
            int now = Environment.TickCount;
            if (done < total && now - lastProgressTick < 80)
                return;

            lastProgressTick = now;
            Send(new Dictionary<string, object> { { "ev", "progress" }, { "done", done }, { "total", total }, { "title", operationTitle } });
        }

        private Dictionary<string, object> RunList(Dictionary<string, object> a)
        {
            StatListParseResult parsed = StatList.Parse(Str(a, "text"));
            if (parsed.Entries.Count == 0)
            {
                string why = parsed.Errors.Count > 0 ? parsed.Errors[0] : "The list is empty.";
                return Reply(false, why);
            }

            List<StatEntry> entries = parsed.Entries;
            bool turbo = Bool(a, "turbo", true);
            string title = Str(a, "title", "Stat list") + $" ({entries.Count:N0} writes)";
            Dictionary<string, object> reply = RunOption(title, a, StatList.RequiredHandlers(entries), StatList.OptionalHandlers,
                ctx => turbo && !ctx.Verify ? StatList.RunTurbo(ctx, entries) : StatList.Run(ctx, entries), true, true);
            reply["ignored"] = parsed.Errors.Count;
            return reply;
        }

        private static string ResolveStat(Dictionary<string, object> a)
        {
            string name = Str(a, "name").Trim();
            switch (Str(a, "scope", "char"))
            {
                case "account": return "MPPLY_" + name;
                case "exact": return name;
                default: return "MP" + (int)Num(a, "slot") + "_" + name;
            }
        }

        private Dictionary<string, object> StatSet(Dictionary<string, object> a)
        {
            string stat = ResolveStat(a);
            string kind = Str(a, "kind", "int");
            string value = Str(a, "value");
            bool needsChar = Str(a, "scope", "char") == "char";
            Func<OptionContext, OptionResult> work = ctx =>
            {
                OptionResult result = new OptionResult();
                if (kind == "bool")
                    ctx.WriteBool(result, stat, value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
                else if (kind == "float")
                    ctx.WriteFloat(result, stat, float.Parse(value, CultureInfo.InvariantCulture));
                else
                    ctx.WriteInt(result, stat, int.Parse(value, CultureInfo.InvariantCulture));
                ctx.SaveIfRequested(result);
                return result;
            };
            string handler = kind == "bool" ? HandlerKeys.StatSetBool : kind == "float" ? HandlerKeys.StatSetFloat : HandlerKeys.StatSetInt;
            return RunOption("Set " + stat, a, new[] { handler }, new[] { HandlerKeys.StatGetInt, HandlerKeys.StatSave }, work, true, needsChar);
        }

        private Dictionary<string, object> StatGet(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (Str(a, "scope", "char") == "char" && Num(a, "slot", -1) < 0)
                return Reply(false, "Choose Character 1 or Character 2 first.");

            string stat = ResolveStat(a);
            string kind = Str(a, "kind", "int");
            string text;
            bool ok;
            if (kind == "bool") { ok = engine.TryGetBool(stat, out bool b); text = b ? "true" : "false"; }
            else if (kind == "float") { ok = engine.TryGetFloat(stat, out float f); text = f.ToString("R", CultureInfo.InvariantCulture); }
            else { ok = engine.TryGetInt(stat, out int i); text = i.ToString(CultureInfo.InvariantCulture); }

            Dictionary<string, object> reply = Reply(ok, ok ? $"{stat} = {text}" : $"Could not read {stat}.");
            reply["value"] = text;
            return reply;
        }

        private Dictionary<string, object> PackedGet(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            int slot = (int)Num(a, "slot", -1);
            if (slot < 0)
                return Reply(false, "Choose Character 1 or Character 2 first.");

            int index = (int)Num(a, "index");
            engine.TryGetPackedBool(index, slot, out bool value);
            Dictionary<string, object> reply = Reply(true, $"Packed flag {index} = {(value ? "true" : "false")}");
            reply["value"] = value ? "true" : "false";
            return reply;
        }

        private Dictionary<string, object> Kd(Dictionary<string, object> a)
        {
            string mode = Str(a, "mode", "ratio");
            double value = Num(a, "value");
            return RunOption("K/D " + mode, a, KdOption.HandlerKeysUsed, new[] { HandlerKeys.StatGetInt, HandlerKeys.StatSave },
                ctx => mode == "kills" ? KdOption.ApplyKills(ctx, (long)value)
                     : mode == "deaths" ? KdOption.ApplyDeaths(ctx, (long)value)
                     : KdOption.ApplyRatio(ctx, value), true, false);
        }

        // ---- outfits -----------------------------------------------------------------

        private static readonly string[] PartOrder =
        {
            "Mask", "Hair", "Gloves", "Legs", "Bag", "Shoes", "Misc", "Undershirt", "Armor", "Decals", "Top",
            "Hat", "Glasses", "Earring", "Watches", "Bracelets"
        };

        /// <summary>
        /// PS5 1.11: the outfit arrays sit inside the script-global blocks, whose table is
        /// heap-allocated and moves per session. Resolve the name base lazily once per session.
        /// </summary>
        private bool EnsureOutfitBase()
        {
            if (!gameReady)
                return false;
            if (outfitBaseResolved || OutfitOffsets.Ready)
            {
                outfitBaseResolved = OutfitOffsets.Ready;
                return outfitBaseResolved;
            }
            if (engine == null || !engine.IsReady)
                return false;

            ScriptGlobals globals = new ScriptGlobals(engine, Log);
            if (globals.Locate() && OutfitOffsets.ResolveFromGlobals(globals, Log))
            {
                outfitBaseResolved = true;
                return true;
            }
            return false;
        }

        private Dictionary<string, object> OutfitList()
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (!EnsureOutfitBase())
            {
                Dictionary<string, object> missing = Reply(false, "Outfit slots are not located yet (script globals unavailable).");
                missing["names"] = new List<string>();
                return missing;
            }
            List<string> names = outfits.ReadNames().Select(n => (n ?? string.Empty).Trim()).ToList();
            Dictionary<string, object> reply = Reply(true, $"{names.Count} outfit slots.");
            reply["names"] = names;
            return reply;
        }

        private static int[] Flatten(GTAOutfits.OutfitComponents c)
        {
            return new[]
            {
                c.Mask, c.MaskTex, c.Hair, c.HairTex, c.Gloves, c.GlovesTex, c.Legs, c.LegsTex, c.Bag, c.BagTex, c.Shoes, c.ShoesTex,
                c.Misc, c.MiscTex, c.Undershirt, c.UndershirtTex, c.Armor, c.ArmorTex, c.Decals, c.DecalsTex, c.Top, c.TopTex,
                c.Hat, c.HatTex, c.Glasses, c.GlassesTex, c.Earring, c.EarringTex, c.Watches, c.WatchesTex, c.Bracelets, c.BraceletsTex
            };
        }

        private static GTAOutfits.OutfitComponents Unflatten(IList<int> v)
        {
            return new GTAOutfits.OutfitComponents
            {
                Mask = v[0], MaskTex = v[1], Hair = v[2], HairTex = v[3], Gloves = v[4], GlovesTex = v[5], Legs = v[6], LegsTex = v[7],
                Bag = v[8], BagTex = v[9], Shoes = v[10], ShoesTex = v[11], Misc = v[12], MiscTex = v[13], Undershirt = v[14], UndershirtTex = v[15],
                Armor = v[16], ArmorTex = v[17], Decals = v[18], DecalsTex = v[19], Top = v[20], TopTex = v[21],
                Hat = v[22], HatTex = v[23], Glasses = v[24], GlassesTex = v[25], Earring = v[26], EarringTex = v[27],
                Watches = v[28], WatchesTex = v[29], Bracelets = v[30], BraceletsTex = v[31]
            };
        }

        private Dictionary<string, object> OutfitGet(int slot)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (!EnsureOutfitBase())
                return Reply(false, "Outfit slots are not located yet (script globals unavailable).");
            Dictionary<string, object> reply = Reply(true, $"Slot {slot + 1} read.");
            reply["parts"] = Flatten(outfits.ReadComponents(slot));
            reply["order"] = PartOrder;
            return reply;
        }

        private Dictionary<string, object> OutfitSetName(int slot, string name)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (!EnsureOutfitBase())
                return Reply(false, "Outfit slots are not located yet (script globals unavailable).");
            int limit = Math.Max(1, OutfitOffsets.SlotSize - 1);
            if (Encoding.UTF8.GetByteCount(name) > limit)
                return Reply(false, $"Name too long: {Encoding.UTF8.GetByteCount(name)}/{limit} bytes. Nothing was written.");
            outfits.WriteName(slot, name);
            try { connection.Notify($"Slot {slot + 1} name saved!"); } catch { }
            Log($"Outfit slot {slot + 1}: name saved.");
            return Reply(true, $"Slot {slot + 1} name saved.");
        }

        private Dictionary<string, object> OutfitSet(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (!EnsureOutfitBase())
                return Reply(false, "Outfit slots are not located yet (script globals unavailable).");
            int slot = (int)Num(a, "slot");
            ArrayList list = a.ContainsKey("parts") ? a["parts"] as ArrayList : null;
            if (list == null || list.Count < 32)
                return Reply(false, "Expected 32 values (16 parts x draw/texture).");
            int[] values = list.Cast<object>().Select(o => Convert.ToInt32(o, CultureInfo.InvariantCulture)).ToArray();
            outfits.WriteComponents(slot, Unflatten(values));
            try { connection.Notify($"Slot {slot + 1} components saved!"); } catch { }
            Log($"Outfit slot {slot + 1}: components saved.");
            return Reply(true, $"Slot {slot + 1} components saved.");
        }

        private Dictionary<string, object> OutfitImportCmd(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (!EnsureOutfitBase())
                return Reply(false, "Outfit slots are not located yet (script globals unavailable).");
            int slot = (int)Num(a, "slot");
            if (!OutfitImport.TryParse(Str(a, "text"), out OutfitImport.ImportedOutfit imported, out string error))
                return Reply(false, error);

            int limit = Math.Max(1, OutfitOffsets.SlotSize - 1);
            if (imported.Name != null && Encoding.UTF8.GetByteCount(imported.Name) > limit)
                return Reply(false, $"Name too long: {Encoding.UTF8.GetByteCount(imported.Name)}/{limit} bytes. Nothing was written.");

            if (imported.Name != null)
                outfits.WriteName(slot, imported.Name);
            if (imported.Parts.Count > 0)
                outfits.WriteComponents(slot, OutfitImport.ApplyTo(imported, outfits.ReadComponents(slot)));

            try { connection.Notify($"Outfit {slot + 1} imported!"); } catch { }
            Log($"Outfit slot {slot + 1}: imported.");
            return Reply(true, $"Slot {slot + 1} imported ({imported.Parts.Count} parts).");
        }

        // ---- players -----------------------------------------------------------------

        private Dictionary<string, object> Players()
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (roster == null)
                roster = new PlayerRoster(engine, Log);

            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            lastPlayers = roster.Read();
            foreach (SessionPlayer p in lastPlayers)
            {
                rows.Add(new Dictionary<string, object>
                {
                    { "index", p.Index }, { "name", p.Name }, { "local", p.Local }, { "health", p.Health }, { "maxHealth", p.MaxHealth },
                    { "x", p.X }, { "y", p.Y }, { "z", p.Z }, { "distance", p.Distance }, { "vehicle", p.VehicleDisplay }, { "vehicleClass", p.VehicleClass }
                });
            }

            Dictionary<string, object> reply = Reply(true, $"{rows.Count} players.");
            reply["players"] = rows;
            return reply;
        }

        /// <summary>
        /// Rewrites the local player's network name. The canonical buffer is the one
        /// GET_PLAYER_NAME / NETWORK_PLAYER_GET_NAME return; the optional copies keep the
        /// local tag/scoreboard mirrors in sync. Read-only verification follows the write.
        /// </summary>
        private Dictionary<string, object> PlayerNameSet(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            if (roster == null)
                roster = new PlayerRoster(engine, Log);

            string applied;
            string message;
            bool ok = roster.SetLocalName(Str(a, "name"), Bool(a, "copies"), out applied, out message);
            Dictionary<string, object> reply = Reply(ok, message);
            reply["name"] = applied;
            return reply;
        }

        // ---- unlocker (the Lua script is embedded in the exe) --------------------------------

        private LuaImportResult unlocker;

        private LuaImportResult Unlocker()
        {
            if (unlocker != null)
                return unlocker;
            using (System.IO.Stream stream = typeof(CoreServer).Assembly.GetManifestResourceStream("unlocker.lua"))
            {
                if (stream == null)
                    return unlocker = new LuaImportResult();
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    return unlocker = LuaImport.Parse(reader.ReadToEnd());
            }
        }

        private Dictionary<string, object> UnlockerInfo()
        {
            LuaImportResult r = Unlocker();
            Dictionary<string, object> reply = Reply(true, $"{r.Entries.Count:N0} writes embedded.");
            reply["int"] = r.Entries.Count(e => e.Kind == StatEntryKind.Int);
            reply["bool"] = r.Entries.Count(e => e.Kind == StatEntryKind.Bool);
            reply["float"] = r.Entries.Count(e => e.Kind == StatEntryKind.Float);
            reply["pbool"] = r.Entries.Count(e => e.Kind == StatEntryKind.PackedBool);
            reply["pint"] = r.Entries.Count(e => e.Kind == StatEntryKind.PackedInt);
            reply["notes"] = r.Notes;
            return reply;
        }

        private Dictionary<string, object> UnlockerRun(Dictionary<string, object> a)
        {
            LuaImportResult r = Unlocker();
            bool wInt = Bool(a, "int", true), wBool = Bool(a, "bool", true), wPBool = Bool(a, "pbool", true), wPInt = Bool(a, "pint", true), wFloat = Bool(a, "float", true);
            List<StatEntry> entries = r.Entries.Where(e =>
                (e.Kind == StatEntryKind.Int && wInt) || (e.Kind == StatEntryKind.Bool && wBool) || (e.Kind == StatEntryKind.Float && wFloat) ||
                (e.Kind == StatEntryKind.PackedBool && wPBool) || (e.Kind == StatEntryKind.PackedInt && wPInt)).ToList();
            if (entries.Count == 0)
                return Reply(false, "Nothing selected.");
            bool turbo = Bool(a, "turbo", true);
            return RunOption($"Unlocker ({entries.Count:N0} writes)", a, StatList.RequiredHandlers(entries), StatList.OptionalHandlers,
                ctx => turbo && !ctx.Verify ? StatList.RunTurbo(ctx, entries) : StatList.Run(ctx, entries), true, true);
        }

        // ---- misc --------------------------------------------------------------------

        private static string NormalizeVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;
            string[] parts = raw.Trim().Split('.');
            if (parts.Length >= 2 && int.TryParse(parts[0], out int major) && int.TryParse(parts[1], out int minor))
                return $"{major}.{minor:00}";
            return raw.Trim();
        }

        private static string RegionOf(string id)
        {
            switch (id.ToUpperInvariant())
            {
                case "CUSA00419": return "US";
                case "CUSA00411": return "EU";
                case "CUSA00880": return "JP";
                case "PPSA01721": return "EU";
                default: return "UNKNOWN";
            }
        }
    }
}
