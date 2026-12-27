using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Arise_RTM
{
    /// <summary>
    /// Runtime for the Tinker menu. The feature list lives in <see cref="TinkerCatalog"/>; this class
    /// owns the live state, applies a feature action, and runs the looped features once per UI tick.
    /// Everything executes on the core worker thread, so no call here runs concurrently with another
    /// game access.
    ///
    /// Only stats, packed stats and tunables are written. The script-global/memory-scan features of
    /// the original TinkerScripts menu were removed because their offsets do not survive a build
    /// change; the remaining features all go through the game's own stat handlers.
    /// </summary>
    public sealed class TinkerRuntime
    {
        // ---- tunable hash tables (from TinkerScripts Recovery+) --------------------------

        private static readonly uint[][] McProdTunables =
        {
            new[] { 1370024930u, 1944848251u, 1577999189u, 1678460062u },
            new[] { unchecked((uint)-635596193), unchecked((uint)-1694873660), 1575359233u, 102029883u },
            new[] { 702413484u, 2070857577u, unchecked((uint)-1539796661), 396217128u },
            new[] { 1310272402u, 1690071006u, unchecked((uint)-1454958662), unchecked((uint)-1913260493) },
            new[] { unchecked((uint)-959721585), 1672482518u, unchecked((uint)-518264160), 489023341u },
            new[] { 215868155u, 631477612u, 818645907u }
        };
        private static readonly uint[][] McCostTunables =
        {
            new[] { unchecked((uint)-730135062), unchecked((uint)-660914094) },
            new[] { unchecked((uint)-373027461), 1195564032u },
            new[] { unchecked((uint)-161187879), 1500658261u },
            new[] { 631857857u, unchecked((uint)-891680742) },
            new[] { unchecked((uint)-1839004359), unchecked((uint)-192060672) },
            new[] { unchecked((uint)-1652502760), 1647327744u }
        };
        private static readonly uint[] AcidProdTunables = { unchecked((uint)-672998848), 494316332u, unchecked((uint)-40235252) };
        private static readonly uint[] AcidCostTunables = { unchecked((uint)-1506354854), unchecked((uint)-993236072) };
        private static readonly uint[] NightclubProdTunables =
        {
            unchecked((uint)-147565853), unchecked((uint)-1390027611), unchecked((uint)-1292210552),
            1007184806u, 18969287u, unchecked((uint)-863328938), 1607981264u
        };
        private static readonly uint[] SalvageClaimableTunables =
        {
            unchecked((uint)-1700733442), unchecked((uint)-1547046832), 1830093543u
        };
        private static readonly uint[] SalvageSlotTunables = { 1152433341u, 852564222u, 552662330u };
        private const uint SalvageTowCooldownTunable = 1521767918u;
        private const uint McRestockTunable = 728170457u;
        private const uint McRestockTunable2 = unchecked((uint)-2094564985);
        private const uint McResupplyTunable = 1712674055u;

        private static readonly uint[] MinPayoutIntTunables = { unchecked((uint)-268882405), 1312791102u };
        private const uint MinPayoutDivTunable = unchecked((uint)-1244930138);
        private static readonly uint[] MinPayoutFlagTunables =
        {
            unchecked((uint)-578005226), 1957048982u, 1424087600u, 595756597u, unchecked((uint)-150996699),
            unchecked((uint)-1592895685), unchecked((uint)-892967027), unchecked((uint)-181908601),
            unchecked((uint)-1317337001), 1225778387u, unchecked((uint)-658150922), unchecked((uint)-1817092145),
            2099720891u, 876224738u, 50165909u, unchecked((uint)-933403272), unchecked((uint)-934443667),
            unchecked((uint)-560105293), 1196094314u, 1239120893u, unchecked((uint)-397217433), 103951584u,
            unchecked((uint)-953814516), unchecked((uint)-1917315321), 240235414u, 878296414u, 1047150785u, 1116015813u
        };
        private static readonly float[] MinPayoutFlagValues =
        {
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1
        };

        private static readonly uint SnowOnTunable = unchecked((uint)-1146554960);
        private static readonly uint SnowOffTunable = unchecked((uint)-1195222077);

        // Kortz Center setup bit -> extra bits on the General stat.
        private static readonly int[][] KortzSetupSecond =
        {
            null, null, null, null, null, null, null, new[] { 9, 10, 11 }, null, null,
            new[] { 17, 18, 19, 20 }, new[] { 8 }, null, new[] { 5 }, new[] { 6 }, new[] { 7 }
        };
        private static readonly int[] KortzOthersBits = { 4, 12, 13, 14, 15, 16, 23, 27 };

        // Ranks 1..98 from Rplus_Ranks.To98; higher ranks use the quadratic fallback.
        private static readonly int[] RankTo98 =
        {
            0, 800, 2100, 3800, 6100, 9500, 12500, 16000, 19800, 24000, 28500, 33400, 38700, 44200,
            50200, 56400, 63000, 69900, 77100, 84700, 92500, 100700, 109200, 118000, 127100, 136500,
            146200, 156200, 166500, 177100, 188000, 199200, 210700, 222400, 234500, 246800, 259400,
            272300, 285500, 299000, 312700, 326800, 341000, 355600, 370500, 385600, 401000, 416600,
            432600, 448800, 465200, 482000, 499000, 516300, 533800, 551600, 569600, 588000, 606500,
            625400, 644500, 663800, 683400, 703300, 723400, 743800, 764500, 785400, 806500, 827900,
            849600, 871500, 893600, 916000, 938700, 961600, 984700, 1008100, 1031800, 1055700,
            1079800, 1104200, 1128800, 1153700, 1178800, 1204200, 1229800, 1255600, 1281700, 1308100,
            1334600, 1361400, 1388500, 1415800, 1443300, 1471100, 1499100, 1527300
        };

        private readonly StatEngine engine;
        private PlayerRoster roster;
        private readonly Action<string> log;
        private readonly TinkerNatives natives;
        private readonly TinkerTunables tunables;

        private readonly Dictionary<string, bool> toggles = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> choices = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> texts = new Dictionary<string, string>(StringComparer.Ordinal);

        private int lastMinPayoutAt;

        public TinkerRuntime(StatEngine engine, PlayerRoster roster, Action<string> log)
        {
            this.engine = engine;
            this.roster = roster;
            this.log = log;
            natives = new TinkerNatives(engine);
            tunables = new TinkerTunables(engine, log);
            SeedDefaults();
        }

        public string SettingsPath { get; set; } = string.Empty;
        public TinkerTunables Tunables { get { return tunables; } }
        public TinkerNatives Natives { get { return natives; } }

        /// <summary>Updated by the core when a session connects, because the roster is recreated per session.</summary>
        public PlayerRoster Roster
        {
            get { return roster; }
            set { roster = value; }
        }

        /// <summary>MP character slot the UI is targeting (0 = MP0, 1 = MP1).</summary>
        public int Slot { get; set; }

        private void SeedDefaults()
        {
            foreach (TinkerFeature feature in TinkerCatalog.Features)
            {
                switch (feature.Kind)
                {
                    case TinkerKind.Toggle: toggles[feature.Id] = feature.DefaultOn; break;
                    case TinkerKind.Choice: choices[feature.Id] = feature.DefaultValue; break;
                    case TinkerKind.Number: numbers[feature.Id] = feature.DefaultValue; break;
                    case TinkerKind.Text: texts[feature.Id] = feature.DefaultText ?? string.Empty; break;
                }
            }
        }

        public bool GetBool(string id) { return toggles.TryGetValue(id, out bool v) && v; }
        public int GetNumber(string id) { return numbers.TryGetValue(id, out int v) ? v : 0; }
        public int GetChoice(string id) { return choices.TryGetValue(id, out int v) ? v : 0; }
        public string GetText(string id) { return texts.TryGetValue(id, out string v) ? v : string.Empty; }

        /// <summary>All text-field values, so the UI can refresh its edit boxes (e.g. after "Load current names").</summary>
        public Dictionary<string, string> SnapshotTexts()
        {
            Dictionary<string, string> map = new Dictionary<string, string>();
            foreach (TinkerFeature feature in TinkerCatalog.Features)
            {
                if (feature.Kind == TinkerKind.Text)
                    map[feature.Id] = GetText(feature.Id);
            }
            return map;
        }

        // ---- entry points ---------------------------------------------------------------

        public bool Action(string id, object value, out string message)
        {
            message = null;
            TinkerFeature feature = TinkerCatalog.Find(id);
            if (feature == null)
            {
                message = "Unknown Tinker feature: " + id;
                return false;
            }

            if (engine == null || !engine.IsReady)
            {
                message = "Connect to the PS5 and to GTAV first.";
                return false;
            }

            engine.CharacterSlot = Slot;

            try
            {
                switch (feature.Kind)
                {
                    case TinkerKind.Toggle:
                    {
                        bool on = ToBool(value);
                        toggles[id] = on;
                        return ApplyToggle(id, on, out message);
                    }
                    case TinkerKind.Choice:
                    {
                        int index = ToInt(value);
                        choices[id] = index;
                        return ApplyChoice(id, index, out message);
                    }
                    case TinkerKind.Number:
                    {
                        int number = ToInt(value);
                        numbers[id] = number;
                        return ApplyNumber(id, number, out message);
                    }
                    case TinkerKind.Text:
                    {
                        string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                        texts[id] = text;
                        return ApplyText(id, text, out message);
                    }
                    default:
                        return RunButton(id, out message);
                }
            }
            catch (Exception ex)
            {
                message = ex.Message;
                log("Tinker '" + id + "' failed: " + ex.Message);
                return false;
            }
        }

        public void Tick()
        {
            if (engine == null || !engine.IsReady)
                return;

            engine.CharacterSlot = Slot;

            try
            {
                // The original menu runs the minimum-payout command as a loop; tunable writes are
                // cheap but not free, so refresh it every couple of seconds instead of every frame.
                if (GetBool("biz.minpayout"))
                {
                    int now = Environment.TickCount;
                    if (unchecked(now - lastMinPayoutAt) >= 2000 || lastMinPayoutAt == 0)
                    {
                        lastMinPayoutAt = now;
                        string ignored;
                        ApplyMinPayout(GetNumber("biz.payout"), out ignored);
                    }
                }
            }
            catch (Exception ex)
            {
                log("Tinker tick: " + ex.Message);
            }
        }

        // ---- toggles --------------------------------------------------------------------

        private bool ApplyToggle(string id, bool on, out string message)
        {
            message = null;

            switch (id)
            {
                case "heist.k26.hard":
                    return Masked("MPX_K26_GENERAL_BS", 28, on, "Hard mode", out message);
                case "heist.k26.weak":
                    return Masked("MPX_K26_GENERAL_BS", 31, on, "Weak guards", out message);

                case "heist.oscar.hard":
                    return Packed("Hard mode", on, out message, 51272);
                case "heist.oscar.mogul":
                    return Packed("Setup: Mogul", on, out message, 51265, 51266);
                case "heist.oscar.ironmule":
                    return Packed("Setup: Iron Mule", on, out message, 51264, 51268, 51269, 51270, 51271);
                case "heist.oscar.ammo":
                    return Packed("Setup: Ammunition", on, out message, 51260, 51261, 51262, 51263);

                case "heist.cm":
                    ApplyCriminalMastermind(on);
                    message = on ? "Criminal Mastermind bonus enabled." : "Criminal Mastermind bonus disabled.";
                    return true;

                case "char.fastrun":
                    for (int i = 1; i <= 3; i++)
                        engine.SetInt("MPX_CHAR_FM_ABILITY_" + i + "_UNLCK", on ? -1 : 0);
                    SaveStats();
                    message = on ? "Fast run enabled. Change sessions to apply." : "Fast run disabled. Change sessions to apply.";
                    return true;

                case "biz.minpayout":
                    if (!on)
                    {
                        message = "Minimum payout disabled. The last values stay in memory until the game rewrites them.";
                        return true;
                    }
                    return ApplyMinPayout(GetNumber("biz.payout"), out message);

                case "biz.independence":
                    return ApplySeasonal("Independence Day", TinkerTunableData.IndependenceDayOn, TinkerTunableData.IndependenceDayOff, on, out message);
                case "biz.halloween":
                    return ApplySeasonal("Halloween", TinkerTunableData.HalloweenOn, TinkerTunableData.HalloweenOff, on, out message);
                case "biz.christmas":
                    return ApplySeasonal("Christmas", TinkerTunableData.ChristmasOn, TinkerTunableData.ChristmasOff, on, out message);
                case "biz.snow":
                    return ApplySnow(on, out message);

                case "unl.lscmrep":
                    message = on ? "The next Los Santos Car Meet unlock also sets rep level 1000." : "LSCM rep level is left alone.";
                    return true;

                case "set.loadstartup":
                    message = on ? "Settings will load on the next start." : "Settings will not load on startup.";
                    return true;
            }

            if (id.StartsWith("heist.k26.setup", StringComparison.Ordinal))
                return ApplyKortzSetup(id, on, out message);

            message = "This toggle has no stat handler.";
            return false;
        }

        // ---- choices --------------------------------------------------------------------

        private bool ApplyChoice(string id, int index, out string message)
        {
            message = null;

            switch (id)
            {
                case "heist.cbr.approach":
                    engine.SetPackedBool(42108, index == 1, 0);
                    message = "Approach set to " + OptionName(id, index) + ".";
                    return true;
                case "heist.cbr.weapons":
                    engine.SetPackedInt(51019, index, 0);
                    message = "Weapons set to " + OptionName(id, index) + ".";
                    return true;
                case "heist.cbr.gear":
                    engine.SetPackedInt(51021, index, 0);
                    message = "Gear set to " + OptionName(id, index) + ".";
                    return true;
                case "heist.cbr.getaway":
                    engine.SetPackedInt(51023, index, 0);
                    message = "Getaway vehicle set to " + OptionName(id, index) + ".";
                    return true;

                case "heist.fib.file":
                    engine.SetInt("MPX_HACKER24_ACTIVE_ROB", index >= TinkerCatalog.FibFiles.Length - 1 ? -1 : index);
                    message = "Active FIB file: " + OptionName(id, index) + ".";
                    return true;

                case "heist.salv.robbery":
                    engine.SetInt("MPX_SALV23_VEH_ROB", index);
                    message = "Current salvage robbery: " + OptionName(id, index) + ".";
                    return true;

                case "heist.bounty.mw":
                    engine.SetPackedInt(19014, index, 0);
                    message = "Most wanted target: " + OptionName(id, index) + ".";
                    return true;

                case "heist.autoshop.contract":
                    engine.SetInt("MPX_TUNER_CURRENT", index >= TinkerCatalog.AutoShopContracts.Length - 1 ? -1 : index);
                    SaveStats();
                    message = "Active Auto Shop contract: " + OptionName(id, index) + ".";
                    return true;

                case "gunvan.location":
                    message = "Teleport target: " + OptionName(id, index) + ".";
                    return true;
            }

            if (id.StartsWith("heist.salv.slot", StringComparison.Ordinal))
            {
                int slot;
                if (int.TryParse(id.Substring("heist.salv.slot".Length), out slot) && slot >= 0 && slot < SalvageSlotTunables.Length)
                {
                    if (!tunables.TrySetInt(SalvageSlotTunables[slot], index, out message))
                        return false;
                    message = "Salvage robbery slot " + (slot + 1) + " set to " + OptionName(id, index) + ".";
                    return true;
                }
            }

            if (id.StartsWith("heist.bounty.mission", StringComparison.Ordinal))
            {
                int slot;
                if (int.TryParse(id.Substring("heist.bounty.mission".Length), out slot))
                {
                    engine.SetInt("MPX_BOUNTY24_STD_TARG_MIS_" + slot, index);
                    message = "Bounty target " + (slot + 1) + " mission: " + OptionName(id, index) + ".";
                    return true;
                }
            }

            if (id.StartsWith("gunvan.weapon", StringComparison.Ordinal))
            {
                int slot;
                if (int.TryParse(id.Substring("gunvan.weapon".Length), out slot))
                {
                    int hash = index >= 0 && index < TinkerGunVanData.GunVanWeapons.Length
                        ? TinkerGunVanData.GunVanWeapons[index].Hash : 0;
                    if (!tunables.TrySetInt(JenkinsHash.Joaat("XM22_GUN_VAN_SLOT_WEAPON_TYPE_" + slot), hash, out message))
                        return false;
                    message = "Weapon slot " + (slot + 1) + " set to " + OptionName(id, index) + ".";
                    return true;
                }
            }

            if (id.StartsWith("gunvan.throw", StringComparison.Ordinal))
            {
                int slot;
                if (int.TryParse(id.Substring("gunvan.throw".Length), out slot))
                {
                    int hash = index >= 0 && index < TinkerGunVanData.GunVanThrowables.Length
                        ? TinkerGunVanData.GunVanThrowables[index].Hash : 0;
                    if (!tunables.TrySetInt(JenkinsHash.Joaat("XM22_GUN_VAN_SLOT_THROWABLE_TYPE_" + slot), hash, out message))
                        return false;
                    message = "Throwable slot " + (slot + 1) + " set to " + OptionName(id, index) + ".";
                    return true;
                }
            }

            message = "Selection saved.";
            return true;
        }

        // ---- numbers --------------------------------------------------------------------

        private bool ApplyNumber(string id, int value, out string message)
        {
            message = null;

            if (id.StartsWith("heist.bounty.target", StringComparison.Ordinal))
            {
                int slot;
                if (int.TryParse(id.Substring("heist.bounty.target".Length), out slot))
                {
                    engine.SetInt("MPX_BOUNTY24_STD_TARG_TAR_" + slot, value);
                    message = "Bounty target " + (slot + 1) + " variant set to " + value + ".";
                    return true;
                }
            }

            if (id == "biz.payout" && GetBool("biz.minpayout"))
                return ApplyMinPayout(value, out message);

            message = "Value saved.";
            return true;
        }

        // ---- text -----------------------------------------------------------------------

        private bool ApplyText(string id, string text, out string message)
        {
            message = "Text saved. Press the matching Apply button to write it.";
            return true;
        }

        // ---- buttons --------------------------------------------------------------------

        private bool RunButton(string id, out string message)
        {
            message = null;

            // ---- renamer ---------------------------------------------------------------
            if (id == "ren.load")
                return LoadPropertyNames(out message);
            if (id.StartsWith("ren.", StringComparison.Ordinal) && id.EndsWith(".apply", StringComparison.Ordinal))
            {
                string key = id.Substring(4, id.Length - 4 - 6);
                return ApplyProperty(key, out message);
            }

            // ---- properties ------------------------------------------------------------
            if (id == "prop.all")
                return OwnEveryProperty(out message);
            if (id == "prop.clear")
                return ClearEveryProperty(out message);
            if (id.StartsWith("prop.", StringComparison.Ordinal) &&
                id.EndsWith(".unlock", StringComparison.Ordinal))
            {
                string key = id.Substring(5, id.Length - 5 - 7);
                return OwnOneProperty(key, out message);
            }

            switch (id)
            {
                // ---- character ---------------------------------------------------------
                case "char.setrank":
                {
                    int rank = GetNumber("char.rank");
                    engine.SetInt("MPX_CHAR_SET_RP_GIFT_ADMIN", QuadraPoly(rank));
                    SaveStats();
                    message = "Rank " + rank + " RP written. Change sessions to apply.";
                    return true;
                }
                case "char.setcrew":
                {
                    int written = 0;
                    for (int i = 0; i < 5; i++)
                    {
                        if (!engine.TryGetInt("MPPLY_CREW_" + i + "_ID", out int crewId) || crewId == 0)
                            continue;
                        engine.SetInt("MPPLY_CREW_LOCAL_XP_" + i, QuadraPoly(GetNumber("char.crew" + i)));
                        written++;
                    }
                    SaveStats();
                    message = written > 0
                        ? "Crew rank written for " + written + " crew slot(s)."
                        : "No crew slot has a crew id.";
                    return written > 0;
                }
                case "char.maxskills":
                    engine.SetInt("MPX_SCRIPT_INCREASE_STAM", 100);
                    engine.SetInt("MPX_SCRIPT_INCREASE_STRN", 100);
                    engine.SetInt("MPX_SCRIPT_INCREASE_DRIV", 100);
                    engine.SetInt("MPX_SCRIPT_INCREASE_FLY", 100);
                    engine.SetInt("MPX_SCRIPT_INCREASE_STL", 100);
                    engine.SetInt("MPX_SCRIPT_INCREASE_LUNG", 100);
                    engine.SetInt("MPX_SCRIPT_INCREASE_SHO", 100);
                    engine.SetInt("MPX_CHAR_FM_HEALTH_1_UNLCK", -1);
                    engine.SetInt("MPX_CHAR_FM_HEALTH_2_UNLCK", -1);
                    SaveStats();
                    message = "All character skills maxed.";
                    return true;
                case "char.setkd":
                {
                    int kd = GetNumber("char.kd");
                    engine.SetInt("MPPLY_KILLS_PLAYERS", kd * 10000000);
                    engine.SetInt("MPPLY_DEATHS_PLAYER", 10000000);
                    SaveStats();
                    message = "Frozen " + kd + ".00 K/D applied.";
                    return true;
                }
                case "char.setkdstats":
                    engine.SetInt("MPPLY_KILLS_PLAYERS", GetNumber("char.kills"));
                    engine.SetInt("MPPLY_DEATHS_PLAYER", GetNumber("char.deaths"));
                    SaveStats();
                    message = "Kills and deaths written.";
                    return true;
                case "char.badsport":
                    engine.SetFloat("MPPLY_OVERALL_BADSPORT", 50f);
                    SaveStats();
                    message = "Bad sport applied.";
                    return true;
                case "char.removebadsport":
                    engine.SetFloat("MPPLY_OVERALL_BADSPORT", 0f);
                    engine.SetInt("MPPLY_BECAME_BADSPORT_NUM", 0);
                    engine.SetInt("MPPLY_BADSPORT_MESSAGE", 0);
                    engine.SetBool("MPPLY_CHAR_IS_BADSPORT", false);
                    SaveStats();
                    message = "Bad sport removed.";
                    return true;
                case "char.setarchenemy":
                    engine.SetString("MPX_ARCHENEMY_NAME", GetText("char.archenemy"));
                    engine.SetInt("MPX_ARCHENEMY_KILLS", GetNumber("char.archenemy_kills"));
                    SaveStats();
                    message = "Archenemy written.";
                    return true;
                case "char.setvictim":
                    engine.SetString("MPX_BIGGEST_VICTIM_NAME", GetText("char.victim"));
                    engine.SetInt("MPX_BIGGEST_VICTIM_KILLS", GetNumber("char.victim_kills"));
                    SaveStats();
                    message = "Biggest victim written.";
                    return true;

                // ---- heists ------------------------------------------------------------
                case "heist.k26.skip":
                    engine.SetInt("MPX_K26_GENERAL_BS", 266338303);
                    engine.SetInt("MPX_K26_ROBBERY_PROG", 65535);
                    engine.SetInt("MPX_K26_SCOPING_BS", -1);
                    engine.SetInt("MPX_K26_POI_BS", -1);
                    SaveStats();
                    message = "Kortz Center preps skipped.";
                    return true;
                case "heist.k26.others":
                {
                    int written = 0;
                    foreach (int bit in KortzOthersBits)
                        if (engine.SetMaskedBool("MPX_K26_GENERAL_BS", bit, true)) written++;
                    message = written == KortzOthersBits.Length
                        ? "Other Kortz setups unlocked."
                        : "Unlocked " + written + " of " + KortzOthersBits.Length + " setup bits.";
                    return written > 0;
                }
                case "heist.k26.stolen":
                    engine.SetInt("MPX_K26_STOLENLAST_BS", 0);
                    message = "Stolen targets reset.";
                    return true;

                case "heist.cbr.skip":
                    engine.SetInt("MPX_SALV23_INST_PROG", 31);
                    SaveStats();
                    message = "Cluckin' Bell preps skipped.";
                    return true;

                case "heist.fib.skip":
                    engine.SetInt("MPX_HACKER24_GEN_BS", -1);
                    SaveStats();
                    message = "FIB file preps skipped.";
                    return true;

                case "heist.oscar.skip":
                    engine.SetInt("MPX_HACKER24_INST_BS", -1);
                    SaveStats();
                    message = "Oscar Guzman preps skipped.";
                    return true;

                case "heist.salv.skip":
                    engine.SetInt("MPX_SALV23_GEN_BS", -1);
                    engine.SetInt("MPX_SALV23_SCOPE_BS", -1);
                    engine.SetInt("MPX_SALV23_FM_PROG", -1);
                    SaveStats();
                    message = "Salvage Yard robbery skipped.";
                    return true;
                case "heist.salv.fix":
                    engine.SetInt("MPX_SALV23_GEN_BS", -2123778);
                    SaveStats();
                    message = "Salvage Yard PC fixed. Leave and re-enter the Salvage Yard.";
                    return true;
                case "heist.salv.resetstatus":
                    engine.SetInt("MPX_SALV23_VEHROB_STATUS0", 0);
                    engine.SetInt("MPX_SALV23_VEHROB_STATUS1", 0);
                    engine.SetInt("MPX_SALV23_VEHROB_STATUS2", 0);
                    SaveStats();
                    message = "Vehicle status reset.";
                    return true;
                case "heist.salv.claimable":
                {
                    int written = 0;
                    foreach (uint hash in SalvageClaimableTunables)
                        if (tunables.TrySetInt(hash, 1, out message)) written++;
                    message = written == SalvageClaimableTunables.Length
                        ? "All salvage vehicles are claimable."
                        : "Set " + written + " of " + SalvageClaimableTunables.Length + " claimable tunables (see tunables.ini).";
                    return written > 0;
                }
                case "heist.salv.towcd":
                    if (!tunables.TrySetInt(SalvageTowCooldownTunable, 1, out message))
                        return false;
                    message = "Tow truck cooldown removed.";
                    return true;

                case "heist.bounty.dialogue":
                {
                    int written = 0;
                    for (int i = 51192; i <= 51195; i++)
                    {
                        engine.SetPackedBool(i, true, 0);
                        written++;
                    }
                    message = "Jenette dialogues skipped for " + written + " target(s).";
                    return true;
                }

                case "heist.autoshop.skip":
                    engine.SetInt("MPX_TUNER_GEN_BS", -1);
                    SaveStats();
                    message = "Auto Shop contract preps skipped.";
                    return true;

                case "heist.dre.skip":
                    engine.SetInt("MPX_FIXER_STORY_BS", 4095);
                    SaveStats();
                    message = "Don't F* With Dre preps skipped.";
                    return true;
                case "heist.knoway.skip":
                    engine.SetInt("MPX_M25_AVI_MISSION_CURRENT", 4);
                    SaveStats();
                    message = "KnoWay Out preps skipped.";
                    return true;

                case "heist.weeklyboost":
                    engine.SetInt("MPX_WEEKLY_BOOST_BS", 0);
                    SaveStats();
                    message = "Weekly boost reset.";
                    return true;
                case "heist.casino.poi":
                    engine.SetInt("MPX_H3OPT_POI", 0);
                    engine.SetInt("MPX_H3OPT_ACCESSPOINTS", 0);
                    SaveStats();
                    message = "Casino heist P.O.I and access points reset.";
                    return true;
                case "heist.casino.extras":
                    engine.SetInt("MPX_CAS_HEIST_FLOW", -1610744001);
                    SaveStats();
                    message = "Casino heist keypad and vault replicas reset.";
                    return true;

                // ---- unlocks -----------------------------------------------------------
                case "unl.clothing":
                    return OpsButton("All clothing", out message,
                        TinkerUnlockData.ClothingCommon, TinkerUnlockData.ClothingMale, TinkerUnlockData.ClothingFemale);
                case "unl.bunker":
                    return OpsButton("Bunker research & content", out message, TinkerUnlockData.Bunker);
                case "unl.collectibles":
                    return OpsButton("Collectibles", out message, TinkerUnlockData.Collectibles);
                case "unl.tattoos":
                    return OpsButton("Tattoo unlocks", out message, TinkerUnlockData.Tattoos);
                case "unl.mansion":
                    return OpsButton("Mansion trophies", out message, TinkerUnlockData.MansionTrophies);
                case "unl.lscm":
                {
                    int applied = ApplyOps(TinkerUnlockData.Lscm);
                    if (GetBool("unl.lscmrep"))
                        engine.SetInt("MPX_CAR_CLUB_REP", 997430);
                    message = "Los Santos Car Meet unlocked (" + applied + " stats).";
                    return true;
                }
                case "unl.lscustoms":
                    return OpsButton("Los Santos Customs", out message, TinkerUnlockData.Lscustoms);
                case "unl.arena":
                    return OpsButton("Arena War", out message,
                        TinkerUnlockData.ArenaRanges, TinkerUnlockData.ArenaCommon,
                        TinkerUnlockData.ArenaTier, TinkerUnlockData.ArenaStats);
                case "unl.career":
                    return OpsButton("Career progress", out message, TinkerUnlockData.CareerProgress);
                case "unl.awards":
                    return OpsButton("Awards", out message, TinkerUnlockData.Awards);
                case "unl.achievements":
                    return UnlockAchievements(out message);
                case "unl.devshirts":
                {
                    int written = 0;
                    for (int bit = 29; bit <= 31; bit++)
                        if (engine.SetMaskedBool("MPX_TATTOO_FM_UNLOCKS_8", bit, true)) written++;
                    for (int bit = 10; bit <= 12; bit++)
                        if (engine.SetMaskedBool("MPX_TATTOO_FM_UNLOCKS_9", bit, true)) written++;
                    SaveStats();
                    message = "Dev shirts unlocked (" + written + " bits).";
                    return written > 0;
                }
                case "unl.halloweenpaints":
                    for (int i = 4270; i <= 4299; i++)
                        engine.SetPackedBool(i, true, 0);
                    message = "Halloween face paints unlocked.";
                    return true;
                case "unl.lscmprize":
                    if (engine.TryGetBool("MPX_CARMEET_PV_CLMED", out bool claimed) && claimed)
                    {
                        message = "This week's prize ride has already been claimed.";
                        return false;
                    }
                    engine.SetBool("MPX_CARMEET_PV_CHLLGE_CMPLT", true);
                    SaveStats();
                    message = "Weekly prize ride is ready to claim.";
                    return true;

                // ---- businesses --------------------------------------------------------
                case "biz.mc_restock":
                    return McRestock(out message);
                case "biz.nc_restock":
                {
                    engine.SetInt("MPX_CLUB_POPULARITY", 1000);
                    int written = 0;
                    foreach (uint hash in NightclubProdTunables)
                        if (tunables.TrySetInt(hash, 100, out message)) written++;
                    SaveStats();
                    message = "Nightclub popularity maxed; " + written + " of " + NightclubProdTunables.Length + " goods tunables written.";
                    return written > 0;
                }
                case "biz.hangar_restock":
                    engine.SetPackedBool(15966, true, 0);
                    engine.SetPackedBool(36828, true, 0);
                    SaveStats();
                    message = "Hangar restocked.";
                    return true;
                case "biz.warehouse_restock":
                    for (int i = 32359; i <= 32363; i++)
                        engine.SetPackedBool(i, true, 0);
                    SaveStats();
                    message = "Warehouses restocked.";
                    return true;
                case "biz.nc_popularity":
                    engine.SetInt("MPX_CLUB_POPULARITY", 1000);
                    SaveStats();
                    message = "Nightclub popularity maxed.";
                    return true;
                case "biz.salvage_popularity":
                    engine.SetPackedInt(51051, 100, 0);
                    SaveStats();
                    message = "Salvage Yard popularity maxed.";
                    return true;
                case "biz.mf_heat":
                    for (int i = 24924; i <= 24926; i++)
                        engine.SetPackedInt(i, 0, 0);
                    SaveStats();
                    message = "Money Fronts heat removed.";
                    return true;

                // ---- gun van -----------------------------------------------------------
                case "gunvan.tp":
                    return TeleportGunVan(out message);
                case "gunvan.reload":
                    return ReloadGunVanSlots(out message);
                case "gunvan.unlock_wm29":
                    return Masked("MPX_CHAR_WEAP_FM_PURCHASE3", 31, 1, out message, "WM29 Pistol");
                case "gunvan.unlock_golf":
                    engine.SetInt("MPX_GCLUB_FM_AMMO_BOUGHT", 1);
                    SaveStats();
                    message = "Golf Club unlocked.";
                    return true;
                case "gunvan.unlock_hatchet":
                    engine.SetPackedInt(7315, 6, 0);
                    engine.SetPackedBool(22073, true, 0);
                    SaveStats();
                    message = "Stone Hatchet unlocked.";
                    return true;
                case "gunvan.unlock_atomizer":
                    engine.SetPackedBool(25002, true, 0);
                    message = "Up-n-Atomizer unlocked.";
                    return true;
                case "gunvan.unlock_carbine":
                    engine.SetPackedBool(32318, true, 0);
                    message = "Service Carbine unlocked.";
                    return true;
                case "gunvan.unlock_snowball":
                    engine.SetPackedBool(42148, true, 0);
                    message = "Snowball Launcher unlocked.";
                    return true;
                case "gunvan.unlock_candy":
                    engine.SetPackedBool(42249, true, 0);
                    message = "Candy Cane unlocked.";
                    return true;
                case "gunvan.unlock_shocker":
                    engine.SetPackedBool(51196, true, 0);
                    message = "The Shocker unlocked.";
                    return true;
                case "gunvan.liveries":
                    for (int i = 36789; i <= 36808; i++)
                        engine.SetPackedBool(i, true, 0);
                    message = "Bat and knife liveries enabled.";
                    return true;

                // ---- tattoos -----------------------------------------------------------
                case "tat.unlockall":
                    for (int i = 0; i < 54; i++)
                        engine.SetInt("MPX_TATTOO_FM_CURRENT_" + i, -1);
                    SaveStats();
                    message = "All tattoos unlocked.";
                    return true;
                case "tat.removeall":
                    for (int i = 0; i < 54; i++)
                        engine.SetInt("MPX_TATTOO_FM_CURRENT_" + i, 0);
                    SaveStats();
                    message = "All tattoos removed.";
                    return true;

                // ---- settings ----------------------------------------------------------
                case "set.save":
                    return Save(out message);
                case "set.load":
                    return Load(out message);
            }

            if (id.StartsWith("tat.", StringComparison.Ordinal) &&
                (id.EndsWith(".apply", StringComparison.Ordinal) || id.EndsWith(".remove", StringComparison.Ordinal)))
            {
                return ApplyTattoo(id, out message);
            }

            message = "This button has no stat handler.";
            return false;
        }

        // ---- renamer --------------------------------------------------------------------

        private bool ApplyProperty(string key, out string message)
        {
            message = null;
            TinkerProperty property = TinkerCatalog.FindProperty(key);
            if (property == null)
            {
                message = "Unknown property: " + key;
                return false;
            }

            string name = GetText("ren." + key) ?? string.Empty;
            name = name.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();

            // Split by text elements, not UTF-16 units, so symbols outside the BMP and
            // combining marks are never cut in half. Each half is capped at 10 characters.
            int[] starts = StringInfo.ParseCombiningCharacters(name);
            if (starts.Length > 20)
            {
                name = name.Substring(0, starts[20]);
                starts = StringInfo.ParseCombiningCharacters(name);
            }

            int cut = starts.Length > 10 ? starts[10] : name.Length;
            string first = name.Substring(0, cut);
            string second = name.Substring(cut);

            if (!engine.SetString(property.Stat1, first) || !engine.SetString(property.Stat2, second))
            {
                message = "The game rejected the property name write (the stat was not found on this build).";
                return false;
            }

            SaveStats();
            message = property.Label + " renamed.";
            return true;
        }

        private bool LoadPropertyNames(out string message)
        {
            message = null;
            int loaded = 0;
            foreach (TinkerProperty property in TinkerCatalog.Properties)
            {
                string first, second;
                if (!engine.TryGetString(property.Stat1, out first))
                    first = string.Empty;
                if (!engine.TryGetString(property.Stat2, out second))
                    second = string.Empty;

                if (first.Length > 0 || second.Length > 0)
                    loaded++;

                texts["ren." + property.Key] = (first + second).TrimEnd();
            }

            if (!engine.IsAvailable(HandlerKeys.StatGetString))
            {
                message = "The string read handler is not available on this build.";
                return false;
            }

            message = "Read " + loaded + " property name(s).";
            return true;
        }

        // ---- property ownership ---------------------------------------------------------

        /// <summary>
        /// Owns one family at the id its number field carries.
        /// </summary>
        private bool OwnOneProperty(string key, out string message)
        {
            TinkerPropertyFamily family = TinkerCatalog.FindPropertyFamily(key);
            if (family == null)
            {
                message = "Unknown property family: " + key;
                return false;
            }

            int wanted = GetNumber("prop." + key + ".id");
            int id = family.HashOnly ? family.OwnedValue : family.Clamp(wanted);
            if (!family.HashOnly && id != wanted)
                log("Property: " + family.Label + " id " + wanted + " is not in the catalogue; using " + id + ".");

            int written;
            int failed;
            WriteFamily(family, id, false, GetBool("prop.max"), out written, out failed);
            CommitPropertyWrites();

            int readback;
            bool read = TryReadOwner(family, out readback);
            message = Describe(family, id, written, failed, read, readback);
            return failed == 0 && (!read || readback == id);
        }

        /// <summary>
        /// Owns every family at its verified catalogue id. No value stat is ever written, so the
        /// unlock costs nothing; the apartment cap is bypassed the same way the reference
        /// account carries ten apartment slots at once.
        /// </summary>
        private bool OwnEveryProperty(out string message)
        {
            bool maxed = GetBool("prop.max");
            int families = 0;
            int written = 0;
            int failed = 0;
            List<string> misses = new List<string>();

            foreach (TinkerPropertyFamily family in TinkerCatalog.PropertyFamilies)
            {
                int id = family.HashOnly ? family.OwnedValue : family.UnlockId;
                int w, f;
                WriteFamily(family, id, false, maxed, out w, out f);
                written += w;
                failed += f;
                families++;
                if (f > 0)
                    misses.Add(family.Label);
            }

            CommitPropertyWrites();

            if (families == 0)
            {
                message = "The property catalogue is empty.";
                return false;
            }

            if (failed == 0)
            {
                message = "Owned " + families + " propert" + (families == 1 ? "y" : "ies") +
                          " (" + written + " stats). Change session or restart the game so the " +
                          "ownership is picked up.";
                return true;
            }

            message = "Owned " + families + " families, " + written + " stats written, " +
                      failed + " stat(s) rejected on: " + string.Join(", ", misses.ToArray()) + ".";
            return false;
        }

        /// <summary>
        /// Clears every ownership stat. The deed value and purchase date are left untouched:
        /// a cleared family only gets 0 in the stat the game reads as "owned".
        /// </summary>
        private bool ClearEveryProperty(out string message)
        {
            int written = 0;
            int failed = 0;
            List<string> misses = new List<string>();

            foreach (TinkerPropertyFamily family in TinkerCatalog.PropertyFamilies)
            {
                int w, f;
                WriteFamily(family, 0, true, false, out w, out f);
                written += w;
                failed += f;
                if (f > 0)
                    misses.Add(family.Label);
            }

            CommitPropertyWrites();

            if (failed == 0)
            {
                message = "Cleared every property (" + written + " stats).";
                return true;
            }

            message = "Cleared " + written + " stat(s), " + failed + " rejected on: " +
                      string.Join(", ", misses.ToArray()) + ".";
            return false;
        }

        /// <summary>
        /// Writes one family: the ownership stat, its second ownership stat when the purchase
        /// flow has one, and either the deed satellites (never on a clear) or the decor and
        /// upgrade values the richest purchase sets.
        /// </summary>
        private void WriteFamily(TinkerPropertyFamily family, int id, bool clear, bool maxed,
            out int written, out int failed)
        {
            written = 0;
            failed = 0;

            if (family.HashOnly)
            {
                uint hash;
                if (engine.EnsureLiveHash(family.OwnerIndex, Slot, out hash) && hash != 0)
                {
                    if (engine.SetIntByHash(hash, id))
                        written++;
                    else
                        failed++;
                }
                else
                {
                    failed++;
                }

                if (maxed && family.UpgradeIndexes != null)
                {
                    foreach (int index in family.UpgradeIndexes)
                    {
                        uint upgradeHash;
                        if (!engine.EnsureLiveHash(index, Slot, out upgradeHash) || upgradeHash == 0)
                        {
                            failed++;
                            continue;
                        }
                        if (engine.SetIntByHash(upgradeHash, clear ? 0 : 1))
                            written++;
                        else
                            failed++;
                    }
                }
                return;
            }

            WriteStat(family.Owner, id, ref written, ref failed);
            if (!string.IsNullOrEmpty(family.OwnerExtra))
                WriteStat(family.OwnerExtra, id, ref written, ref failed);

            if (clear)
                return;

            if (!string.IsNullOrEmpty(family.Value))
                WriteStat(family.Value, 0, ref written, ref failed);

            int now = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!string.IsNullOrEmpty(family.Time))
                WriteStat(family.Time, now, ref written, ref failed);
            if (!string.IsNullOrEmpty(family.TimeExtra))
                WriteStat(family.TimeExtra, now, ref written, ref failed);

            if (!maxed)
                return;

            if (family.Edits != null)
            {
                foreach (TinkerPropertyEdit edit in family.Edits)
                    WriteStat(edit.Stat, edit.Value, ref written, ref failed);
            }
            else if (family.Upgrades != null)
            {
                foreach (string upgrade in family.Upgrades)
                    WriteStat(upgrade, 1, ref written, ref failed);
            }
        }

        private void WriteStat(string suffix, int value, ref int written, ref int failed)
        {
            if (engine.SetInt("MPX_" + suffix, value))
                written++;
            else
                failed++;
        }

        private void CommitPropertyWrites()
        {
            if (GetBool("prop.save"))
                SaveStats();
        }

        private bool TryReadOwner(TinkerPropertyFamily family, out int value)
        {
            if (family.HashOnly)
            {
                uint hash;
                if (engine.EnsureLiveHash(family.OwnerIndex, Slot, out hash) && hash != 0)
                    return engine.TryGetIntByHash(hash, out value);
                value = 0;
                return false;
            }

            return engine.TryGetInt("MPX_" + family.Owner, out value);
        }

        private static string Describe(TinkerPropertyFamily family, int id, int written, int failed,
            bool read, int readback)
        {
            string stat = family.HashOnly
                ? "stat[" + family.OwnerIndex + "]"
                : "MPX_" + family.Owner;

            if (failed > 0 && written == 0)
                return family.Label + ": the game rejected the write (" + stat + "). Check the connection and the character slot.";

            if (read)
            {
                if (readback == id)
                    return family.Label + ": owned, " + stat + " reads " + readback + " (" + written + " stats).";

                return family.Label + ": wrote " + id + " but " + stat + " still reads " + readback +
                       ". Change session so the ownership is picked up, then try again.";
            }

            return family.Label + ": wrote " + id + " into " + written + " stat(s); the read-back handler is unavailable.";
        }

        // ---- unlocks --------------------------------------------------------------------

        private bool OpsButton(string label, out string message, params string[] scripts)
        {
            int applied = 0;
            foreach (string script in scripts)
                applied += ApplyOps(script);
            SaveStats();
            message = label + " applied (" + applied + " stats).";
            return applied > 0;
        }

        private bool UnlockAchievements(out string message)
        {
            int unlocked = 0;
            int total = 0;
            foreach (string raw in TinkerUnlockData.Achievements.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0)
                    continue;

                int bar = line.IndexOf('|');
                if (bar <= 0)
                    continue;

                int id;
                if (!int.TryParse(line.Substring(0, bar), out id))
                    continue;

                total++;
                if (natives.HasAchievementBeenPassed(id))
                    continue;

                natives.GiveAchievementToPlayer(id);
                unlocked++;
            }

            message = unlocked > 0
                ? "Unlocked " + unlocked + " of " + total + " achievement(s)."
                : "All " + total + " achievements were already unlocked (or the native is missing).";
            return unlocked > 0;
        }

        /// <summary>
        /// Applies one compact op-script generated from the upstream Unlocks.lua:
        /// <c>p from to 0|1</c>, <c>pi index value</c>, <c>i name value</c>, <c>b name 0|1</c>,
        /// <c>f name value</c>, <c>mb name bit 0|1</c>, <c>mi name mask shift value</c>.
        /// Packed and int writes are batched; the others go through the direct handlers.
        /// </summary>
        private int ApplyOps(string script)
        {
            int applied = 0;
            List<StatEngine.BatchCall> batch = new List<StatEngine.BatchCall>();

            void Flush()
            {
                if (batch.Count == 0)
                    return;
                try
                {
                    engine.CallBatch(batch);
                    applied += batch.Count;
                }
                catch (Exception ex)
                {
                    log("Tinker batch: " + ex.Message);
                }
                batch.Clear();
            }

            foreach (string raw in (script ?? string.Empty).Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;

                string[] f = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (f.Length < 2)
                    continue;

                switch (f[0])
                {
                    case "p":
                    {
                        int from, to;
                        if (f.Length < 4 || !int.TryParse(f[1], out from) || !int.TryParse(f[2], out to) ||
                            !engine.IsAvailable(HandlerKeys.PackedSetBool))
                            continue;
                        bool value = f[3] == "1";
                        for (int i = from; i <= to; i++)
                        {
                            batch.Add(engine.PackedBoolCall(i, value, 0));
                            if (batch.Count >= StatEngine.BatchMax)
                                Flush();
                        }
                        break;
                    }
                    case "pi":
                    {
                        int index, value;
                        if (f.Length < 3 || !int.TryParse(f[1], out index) || !int.TryParse(f[2], out value) ||
                            !engine.IsAvailable(HandlerKeys.PackedSetInt))
                            continue;
                        batch.Add(engine.PackedIntCall(index, value, 0));
                        if (batch.Count >= StatEngine.BatchMax)
                            Flush();
                        break;
                    }
                    case "i":
                    {
                        int value;
                        if (f.Length < 3 || !int.TryParse(f[2], out value))
                            continue;
                        batch.Add(engine.SetIntCall(f[1], value));
                        if (batch.Count >= StatEngine.BatchMax)
                            Flush();
                        break;
                    }
                    case "b":
                    {
                        if (f.Length < 3 || !engine.IsAvailable(HandlerKeys.StatSetBool))
                            continue;
                        engine.SetBool(f[1], f[2] == "1");
                        applied++;
                        break;
                    }
                    case "f":
                    {
                        float value;
                        if (f.Length < 3 || !float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                            !engine.IsAvailable(HandlerKeys.StatSetFloat))
                            continue;
                        engine.SetFloat(f[1], value);
                        applied++;
                        break;
                    }
                    case "mb":
                    {
                        int bit;
                        if (f.Length < 4 || !int.TryParse(f[2], out bit) || !engine.IsAvailable(HandlerKeys.StatSetMaskedInt))
                            continue;
                        engine.SetMaskedBool(f[1], bit, f[3] == "1");
                        applied++;
                        break;
                    }
                    case "mi":
                    {
                        int mask, shift, value;
                        if (f.Length < 5 || !int.TryParse(f[2], out mask) || !int.TryParse(f[3], out shift) ||
                            !int.TryParse(f[4], out value) || !engine.IsAvailable(HandlerKeys.StatSetMaskedInt))
                            continue;
                        engine.SetMaskedInt(f[1], value, shift, mask);
                        applied++;
                        break;
                    }
                }
            }

            Flush();
            return applied;
        }

        // ---- businesses -----------------------------------------------------------------

        private bool McRestock(out string message)
        {
            int written = 0;
            string ignored;

            foreach (uint[] group in McProdTunables)
                foreach (uint hash in group)
                    if (tunables.TrySetInt(hash, 1, out ignored)) written++;

            foreach (uint[] group in McCostTunables)
                foreach (uint hash in group)
                    if (tunables.TrySetInt(hash, 1, out ignored)) written++;

            foreach (uint hash in AcidProdTunables)
                if (tunables.TrySetInt(hash, 1, out ignored)) written++;

            foreach (uint hash in AcidCostTunables)
                if (tunables.TrySetInt(hash, 1, out ignored)) written++;

            if (tunables.TrySetInt(McRestockTunable, 1, out ignored)) written++;
            if (tunables.TrySetInt(McRestockTunable2, 1, out ignored)) written++;
            if (tunables.TrySetInt(McResupplyTunable, 1, out ignored)) written++;

            SaveStats();
            message = written > 0
                ? "MC production timers reset (" + written + " tunables). Check the MCT."
                : "No MC tunables are in tunables.ini; nothing was written.";
            return written > 0;
        }

        private bool ApplyMinPayout(int payout, out string message)
        {
            if (payout < 0)
                payout = 0;

            int written = 0;
            string ignored;

            foreach (uint hash in MinPayoutIntTunables)
                if (tunables.TrySetInt(hash, payout, out ignored)) written++;
            if (tunables.TrySetInt(MinPayoutDivTunable, payout / 100, out ignored)) written++;

            for (int i = 0; i < MinPayoutFlagTunables.Length && i < MinPayoutFlagValues.Length; i++)
                if (tunables.TrySetFloat(MinPayoutFlagTunables[i], MinPayoutFlagValues[i], out ignored)) written++;

            int total = MinPayoutIntTunables.Length + 1 + MinPayoutFlagTunables.Length;
            message = written == total
                ? "Minimum payout set to $" + payout + "."
                : "Set " + written + " of " + total + " payout tunables; add the rest to tunables.ini.";
            return written > 0;
        }

        private bool ApplySeasonal(string label, uint[] on, uint[] off, bool enable, out string message)
        {
            int written = 0;
            string ignored;

            foreach (uint hash in on)
                if (tunables.TrySetBool(hash, enable, out ignored)) written++;
            foreach (uint hash in off)
                if (tunables.TrySetBool(hash, !enable, out ignored)) written++;

            int total = on.Length + off.Length;
            message = written == total
                ? label + " content " + (enable ? "enabled" : "disabled") + "."
                : label + ": set " + written + " of " + total + " tunables; add the rest to tunables.ini.";
            return written > 0;
        }

        private bool ApplySnow(bool on, out string message)
        {
            bool first = tunables.TrySetBool(SnowOnTunable, on, out message);
            bool second = tunables.TrySetBool(SnowOffTunable, !on, out message);
            if (!first && !second)
                return false;

            message = on ? "Snow enabled." : "Snow disabled.";
            return true;
        }

        // ---- gun van --------------------------------------------------------------------

        private bool TeleportGunVan(out string message)
        {
            message = null;
            int index = GetChoice("gunvan.location");
            if (index < 0 || index >= TinkerGunVanData.GunVanLocations.Length)
                index = 0;

            TinkerLocation location = TinkerGunVanData.GunVanLocations[index];
            natives.SetPedCoordsKeepVehicle(Ped, location.X, location.Y, location.Z + 1f);
            message = "Teleported to the gun van (" + location.Name + ").";
            return true;
        }

        private bool ReloadGunVanSlots(out string message)
        {
            int loaded = 0;
            for (int i = 0; i < 10; i++)
            {
                int value;
                if (!tunables.TryGetInt(JenkinsHash.Joaat("XM22_GUN_VAN_SLOT_WEAPON_TYPE_" + i), out value))
                    continue;

                choices["gunvan.weapon" + i] = IndexOfWeapon(TinkerGunVanData.GunVanWeapons, value);
                loaded++;
            }

            for (int i = 0; i < 3; i++)
            {
                int value;
                if (!tunables.TryGetInt(JenkinsHash.Joaat("XM22_GUN_VAN_SLOT_THROWABLE_TYPE_" + i), out value))
                    continue;

                choices["gunvan.throw" + i] = IndexOfWeapon(TinkerGunVanData.GunVanThrowables, value);
                loaded++;
            }

            message = loaded > 0
                ? "Reloaded " + loaded + " gun van slot(s)."
                : "Gun van slot tunables are not in tunables.ini.";
            return loaded > 0;
        }

        private static int IndexOfWeapon(TinkerWeapon[] weapons, int hash)
        {
            for (int i = 0; i < weapons.Length; i++)
                if (weapons[i].Hash == hash)
                    return i;
            return 0;
        }

        // ---- tattoos --------------------------------------------------------------------

        private bool ApplyTattoo(string id, out string message)
        {
            message = null;
            bool remove = id.EndsWith(".remove", StringComparison.Ordinal);
            string body = id.Substring(4, id.Length - 4 - (remove ? 7 : 6));

            int dot = body.IndexOf('.');
            if (dot <= 0)
            {
                message = "Unknown tattoo feature: " + id;
                return false;
            }

            string gender = body.Substring(0, dot) == "m" ? "M" : "F";
            string key = body.Substring(dot + 1);

            TinkerTattooPart part = TinkerCatalog.FindTattooPart(gender, key);
            if (part == null)
            {
                message = "Unknown tattoo part: " + body;
                return false;
            }

            string prefix = "tat." + gender.ToLowerInvariant() + "." + key;
            int choice = GetChoice(prefix + ".choice");
            if (choice <= 0 || choice > part.Entries.Length)
            {
                message = "Select a " + part.Name + " tattoo first.";
                return false;
            }

            TinkerTattooEntry entry = part.Entries[choice - 1];
            if (!engine.SetMaskedBool(entry.Stat, entry.Value, !remove))
            {
                message = "The game rejected the masked stat write (the stat was not found on this build).";
                return false;
            }

            SaveStats();
            message = (remove ? "Removed " : "Applied ") + entry.Name + ".";
            return true;
        }

        // ---- helpers --------------------------------------------------------------------

        private int Ped
        {
            get
            {
                int ped = roster != null ? (int)(uint)roster.ReadLocalPed() : 0;
                if (ped == 0)
                    ped = natives.PlayerPedId();
                return ped;
            }
        }

        private bool Masked(string stat, int bit, bool on, string label, out string message)
        {
            if (!engine.SetMaskedBool(stat, bit, on))
            {
                message = "The game rejected the masked stat write (the stat was not found on this build).";
                return false;
            }

            message = label + (on ? " enabled." : " disabled.");
            return true;
        }

        private bool Masked(string stat, int value, int bits, out string message, string label)
        {
            if (!engine.SetMaskedInt(stat, value, 0, bits))
            {
                message = "The game rejected the masked stat write (the stat was not found on this build).";
                return false;
            }

            message = label + " unlocked.";
            return true;
        }

        private bool Packed(string label, bool on, out string message, params int[] indices)
        {
            int written = 0;
            foreach (int index in indices)
            {
                engine.SetPackedBool(index, on, 0);
                written++;
            }

            message = label + (on ? " enabled." : " disabled.");
            return written > 0;
        }

        private bool ApplyKortzSetup(string id, bool on, out string message)
        {
            message = null;
            int index;
            if (!int.TryParse(id.Substring("heist.k26.setup".Length), out index) ||
                index < 0 || index >= KortzSetupSecond.Length)
            {
                message = "Unknown Kortz setup: " + id;
                return false;
            }

            if (!engine.SetMaskedBool("MPX_K26_ROBBERY_PROG", index, on))
            {
                message = "The game rejected the masked stat write (the stat was not found on this build).";
                return false;
            }

            int[] second = KortzSetupSecond[index];
            if (second != null)
                foreach (int bit in second)
                    engine.SetMaskedBool("MPX_K26_GENERAL_BS", bit, on);

            message = "Kortz setup " + (index + 1) + (on ? " enabled." : " disabled.");
            return true;
        }

        private void ApplyCriminalMastermind(bool on)
        {
            engine.SetInt("MPPLY_HEISTFLOWORDERPROGRESS", on ? 268435455 : -1);
            engine.SetInt("MPPLY_HEISTTEAMPROGRESSBITSET", on ? 268435455 : -1);
            engine.SetInt("MPPLY_HEISTNODEATHPROGREITSET", on ? 268435455 : -1);
            engine.SetBool("MPPLY_AWD_HST_ORDER", !on);
            engine.SetBool("MPPLY_AWD_HST_SAME_TEAM", !on);
            engine.SetBool("MPPLY_AWD_HST_ULT_CHAL", !on);
            SaveStats();
        }

        private void SaveStats()
        {
            if (engine.IsAvailable(HandlerKeys.StatSave))
                engine.SaveStats();
        }

        private static int QuadraPoly(int rank)
        {
            if (rank >= 1 && rank <= RankTo98.Length)
                return RankTo98[rank - 1];
            return 25 * rank * rank + 23575 * rank - 1023150;
        }

        private static string OptionName(string id, int index)
        {
            TinkerFeature feature = TinkerCatalog.Find(id);
            if (feature == null || feature.Options == null || index < 0 || index >= feature.Options.Length)
                return index.ToString(CultureInfo.InvariantCulture);
            return feature.Options[index];
        }

        private static int ToInt(object value)
        {
            if (value == null)
                return 0;
            if (value is int i) return i;
            if (value is long l) return (int)l;
            if (value is bool b) return b ? 1 : 0;
            int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out int result);
            return result;
        }

        private static bool ToBool(object value)
        {
            if (value == null)
                return false;
            if (value is bool b)
                return b;
            if (value is int i)
                return i != 0;
            if (value is long l)
                return l != 0;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            return text == "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
        }

        // ---- settings persistence --------------------------------------------------------

        public bool Save(out string message)
        {
            message = null;
            if (string.IsNullOrEmpty(SettingsPath))
            {
                message = "No settings path is configured.";
                return false;
            }

            try
            {
                StringBuilder text = new StringBuilder();
                text.AppendLine("# Tinker settings, written by Arise - RTM");
                foreach (TinkerFeature feature in TinkerCatalog.Features)
                {
                    switch (feature.Kind)
                    {
                        case TinkerKind.Toggle:
                            text.AppendLine(feature.Id + "=" + (GetBool(feature.Id) ? "1" : "0"));
                            break;
                        case TinkerKind.Choice:
                        case TinkerKind.Number:
                            text.AppendLine(feature.Id + "=" + (feature.Kind == TinkerKind.Choice ? GetChoice(feature.Id) : GetNumber(feature.Id)));
                            break;
                        case TinkerKind.Text:
                            text.AppendLine(feature.Id + "=" + GetText(feature.Id).Replace("\r", " ").Replace("\n", " "));
                            break;
                    }
                }

                File.WriteAllText(SettingsPath, text.ToString());
                message = "Tinker settings saved to " + Path.GetFileName(SettingsPath) + ".";
                return true;
            }
            catch (Exception ex)
            {
                message = "Could not save Tinker settings: " + ex.Message;
                return false;
            }
        }

        public bool Load(out string message)
        {
            message = null;
            if (string.IsNullOrEmpty(SettingsPath) || !File.Exists(SettingsPath))
            {
                message = "No saved Tinker settings found.";
                return false;
            }

            try
            {
                int applied = 0;
                foreach (string raw in File.ReadAllLines(SettingsPath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#')
                        continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    string id = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1);
                    TinkerFeature feature = TinkerCatalog.Find(id);
                    if (feature == null)
                        continue;

                    switch (feature.Kind)
                    {
                        case TinkerKind.Toggle: toggles[id] = value == "1" || value == "true"; break;
                        case TinkerKind.Choice: choices[id] = ToInt(value); break;
                        case TinkerKind.Number: numbers[id] = ToInt(value); break;
                        case TinkerKind.Text: texts[id] = value; break;
                    }
                    applied++;
                }

                message = $"Loaded {applied} Tinker setting(s).";
                return true;
            }
            catch (Exception ex)
            {
                message = "Could not load Tinker settings: " + ex.Message;
                return false;
            }
        }
    }
}
