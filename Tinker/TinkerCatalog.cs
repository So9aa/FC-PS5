using System;
using System.Collections.Generic;

namespace Arise_RTM
{
    /// <summary>One of the ReN_Properties string-stat pairs (a name split over two 10-char stats).</summary>
    public sealed class TinkerProperty
    {
        public string Key;
        public string Label;
        public string Stat1;
        public string Stat2;

        public TinkerProperty(string key, string label, string stat1, string stat2)
        {
            Key = key;
            Label = label;
            Stat1 = stat1;
            Stat2 = stat2;
        }
    }

    /// <summary>One tattoo of a body part: the stat that stores it and the bit/value inside it.</summary>
    public sealed class TinkerTattooEntry
    {
        public string Stat;
        public int Value;
        public string Name;

        public TinkerTattooEntry(string stat, int value, string name)
        {
            Stat = stat;
            Value = value;
            Name = name;
        }
    }

    /// <summary>One body-part tattoo table for one gender.</summary>
    public sealed class TinkerTattooPart
    {
        public string Gender;
        public string Key;
        public string Name;
        public TinkerTattooEntry[] Entries;

        public TinkerTattooPart(string gender, string name, TinkerTattooEntry[] entries)
        {
            Gender = gender;
            Name = name;
            Key = KeyOf(name);
            Entries = entries;
        }

        public static string KeyOf(string name)
        {
            return (name ?? string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
        }
    }

    /// <summary>
    /// Static catalog of the Tinker page. Only features that are driven by stats, packed stats or
    /// tunables are listed here: the old script-global/memory-scan entries were removed because
    /// their offsets do not survive a build change.
    /// </summary>
    public static class TinkerCatalog
    {
        public static readonly string[] Categories =
        {
            "Renamer", "Properties", "Character", "Heists", "Unlocks", "Businesses", "Gun Van", "Tattoos", "Settings"
        };

        // ---- ReN_Properties -------------------------------------------------------------

        public static readonly TinkerProperty[] Properties =
        {
            new TinkerProperty("office", "Office", "MPX_GB_OFFICE_NAME", "MPX_GB_OFFICE_NAME2"),
            new TinkerProperty("org", "Organization", "MPX_GB_GANG_NAME", "MPX_GB_GANG_NAME2"),
            new TinkerProperty("clubhouse", "MC Clubhouse", "MPX_MC_CLBHOSE_NAME", "MPX_MC_CLBHOSE_NAME2"),
            new TinkerProperty("mcclub", "MC Club", "MPX_MC_GANG_NAME", "MPX_MC_GANG_NAME2"),
            new TinkerProperty("yacht", "Yacht", "MPX_YACHT_NAME", "MPX_YACHT_NAME2"),
            new TinkerProperty("nightclub", "Nightclub", "MPX_NIGHTCLUB_NAME", "MPX_NIGHTCLUB_NAME2"),
            new TinkerProperty("acidlab", "Acid Lab", "MPX_ACID_LAB_NAME", "MPX_ACID_LAB_NAME2"),
            new TinkerProperty("acidproduct", "Acid Lab Product", "MPX_ACIDLAB_PRODUCT_NAME", "MPX_ACIDLAB_PRODUCT_NAME2"),
            new TinkerProperty("dog", "Mansion Dog", "MPX_MANSION_DOG_NAME1", "MPX_MANSION_DOG_NAME2"),
            new TinkerProperty("cat", "Mansion Cat", "MPX_MANSION_CAT_NAME1", "MPX_MANSION_CAT_NAME2")
        };

        // ---- Property families (ownership stats) ----------------------------------------

        /// <summary>
        /// Every property family the unlocker can own, in the game's own catalogue order.
        ///
        /// Ground truth: the decompiled 1.57 purchase flow and the build's stat id to
        /// character-stat name table (property_house 1279, property_house_new 1484,
        /// multi_property_1 1878, ...). Ids are the game's property catalogue: apartments
        /// 1..85, executive offices 87..90, clubhouses 91..102, office garages 103..114,
        /// then one id per family through the mansion at 129.
        ///
        /// A family whose Owner is null has no name in the local table on this build; it is
        /// reached through the game's live index handler instead (see TinkerRuntime).
        /// </summary>
        public static readonly TinkerPropertyFamily[] PropertyFamilies =
        {
            new TinkerPropertyFamily
            {
                Key = "house", Label = "Apartment / house", Owner = "property_house",
                OwnerExtra = "property_house_new", Value = "property_house_new_value",
                Time = "property_house_time", TimeExtra = "property_house_new_time",
                IdFrom = 1, IdTo = 85, UnlockId = 85, Apartment = true,
                Note = "Dynasty 8 order id. The in-game cap is five apartments."
            },
            new TinkerPropertyFamily
            {
                Key = "multi1", Label = "Second home 1", Owner = "multi_property_1",
                Value = "multi_property_value_1", IdFrom = 1, IdTo = 85, UnlockId = 5, Apartment = true,
                Note = "Second ownership slot of the same apartment catalogue."
            },
            new TinkerPropertyFamily
            {
                Key = "multi2", Label = "Second home 2", Owner = "multi_property_2",
                Value = "multi_property_value_2", IdFrom = 1, IdTo = 85, UnlockId = 45, Apartment = true,
                Note = "Second ownership slot of the same apartment catalogue."
            },
            new TinkerPropertyFamily
            {
                Key = "multi3", Label = "Second home 3", Owner = "multi_property_3",
                Value = "multi_property_value_3", IdFrom = 1, IdTo = 85, UnlockId = 44, Apartment = true,
                Note = "Second ownership slot of the same apartment catalogue."
            },
            new TinkerPropertyFamily
            {
                Key = "multi4", Label = "Second home 4", Owner = "multi_property_4",
                Value = "multi_property_value_4", IdFrom = 1, IdTo = 85, UnlockId = 46, Apartment = true,
                Note = "Second ownership slot of the same apartment catalogue."
            },
            new TinkerPropertyFamily
            {
                Key = "multi5", Label = "Second home 5", Owner = "multi_property_5",
                Value = "multi_property_value_5", IdFrom = 1, IdTo = 85, UnlockId = 51, Apartment = true,
                Note = "Second ownership slot of the same apartment catalogue."
            },
            new TinkerPropertyFamily
            {
                Key = "multi6", Label = "Second home 6", Owner = "multi_property_6",
                Value = "multi_property_value_6", IdFrom = 1, IdTo = 85, UnlockId = 49, Apartment = true,
                Note = "Second ownership slot of the same apartment catalogue."
            },
            new TinkerPropertyFamily
            {
                Key = "multi7", Label = "Second home 7", Owner = "multi_property_7",
                Value = "multi_property_value_7", IdFrom = 1, IdTo = 85, UnlockId = 29, Apartment = true,
                Note = "Second ownership slot of the same apartment catalogue."
            },
            new TinkerPropertyFamily
            {
                Key = "multi8", Label = "Second home 8", Owner = "multi_property_8",
                Value = "multi_property_value_8", IdFrom = 1, IdTo = 85, UnlockId = 48, Apartment = true,
                Note = "Verified live on 1.57 (stat index 10442)."
            },
            new TinkerPropertyFamily
            {
                Key = "multi9", Label = "Second home 9", Owner = "multi_property_9",
                Value = "multi_property_value_9", IdFrom = 1, IdTo = 85, UnlockId = 31, Apartment = true,
                Note = "Verified live on 1.57 (stat index 10445)."
            },
            new TinkerPropertyFamily
            {
                Key = "office", Label = "Executive office", Owner = "prop_office",
                Value = "prop_office_value", IdFrom = 87, IdTo = 90, UnlockId = 90,
                Edits = new[]
                {
                    new TinkerPropertyEdit("prop_office_var", 2),
                    new TinkerPropertyEdit("prop_office_name_id", 0),
                    new TinkerPropertyEdit("prop_office_personnel", 1),
                    new TinkerPropertyEdit("prop_office_locker_gun", 1),
                    new TinkerPropertyEdit("prop_office_locker_cash", 1),
                    new TinkerPropertyEdit("prop_office_accommodation", 1),
                    new TinkerPropertyEdit("prop_office_modshop", 4)
                },
                Note = "Maze Bank West (87), Arcadius (88), Lombank (89), Maze Bank Tower (90)."
            },
            new TinkerPropertyFamily
            {
                Key = "clubhouse", Label = "MC clubhouse", Owner = "prop_clubhouse",
                Value = "prop_clubhouse_value", IdFrom = 91, IdTo = 102, UnlockId = 93,
                Edits = new[]
                {
                    new TinkerPropertyEdit("prop_clubhouse_var", 5),
                    new TinkerPropertyEdit("prop_clbhose_var", 0),
                    new TinkerPropertyEdit("prop_clbhose_name_id", 0)
                },
                Note = "Clubhouses 91..102."
            },
            new TinkerPropertyFamily
            {
                Key = "offgar1", Label = "Office garage 1", Owner = "prop_office_gar1",
                Value = "prop_office_gar1_value", IdFrom = 103, IdTo = 112, UnlockId = 103,
                Ids = new[] { 103, 106, 109, 112 },
                Edits = new[]
                {
                    new TinkerPropertyEdit("prop_office_gar1_var", 3),
                    new TinkerPropertyEdit("prop_office_gar1_lighting", 8),
                    new TinkerPropertyEdit("prop_office_gar1_numbering", 6)
                },
                Note = "One id per office: 103/106/109/112."
            },
            new TinkerPropertyFamily
            {
                Key = "offgar2", Label = "Office garage 2", Owner = "prop_office_gar2",
                Value = "prop_office_gar2_value", IdFrom = 104, IdTo = 113, UnlockId = 104,
                Ids = new[] { 104, 107, 110, 113 },
                Edits = new[]
                {
                    new TinkerPropertyEdit("prop_office_gar2_var", 3),
                    new TinkerPropertyEdit("prop_office_gar2_lighting", 8),
                    new TinkerPropertyEdit("prop_office_gar2_numbering", 6)
                },
                Note = "One id per office: 104/107/110/113."
            },
            new TinkerPropertyFamily
            {
                Key = "offgar3", Label = "Office garage 3", Owner = "prop_office_gar3",
                Value = "prop_office_gar3_value", IdFrom = 105, IdTo = 114, UnlockId = 105,
                Ids = new[] { 105, 108, 111, 114 },
                Edits = new[]
                {
                    new TinkerPropertyEdit("prop_office_gar3_var", 3),
                    new TinkerPropertyEdit("prop_office_gar3_lighting", 7),
                    new TinkerPropertyEdit("prop_office_gar3_numbering", 6)
                },
                Note = "One id per office: 105/108/111/114."
            },
            new TinkerPropertyFamily
            {
                Key = "iewarehouse", Label = "Vehicle warehouse", Owner = "prop_ie_warehouse",
                Value = "prop_ie_warehouse_value", IdFrom = 115, IdTo = 115, UnlockId = 115,
                Note = "Import/Export vehicle cargo warehouse."
            },
            new TinkerPropertyFamily
            {
                Key = "hangar", Label = "Hangar", Owner = "prop_hangar",
                Value = "prop_hangar_value", IdFrom = 116, IdTo = 116, UnlockId = 116,
                Edits = new[]
                {
                    new TinkerPropertyEdit("prop_hangar_var", 0),
                    new TinkerPropertyEdit("prop_hangar_value_valid", 2),
                    new TinkerPropertyEdit("hangar_owned", 2),
                    new TinkerPropertyEdit("hangar_modshop", 1),
                    new TinkerPropertyEdit("hangar_floor_decal", 2),
                    new TinkerPropertyEdit("hangar_colour", 8),
                    new TinkerPropertyEdit("hangar_lighting", 2),
                    new TinkerPropertyEdit("hangar_savebed", 2),
                    new TinkerPropertyEdit("hangar_furniture", 2)
                },
                Note = "LSIA or Fort Zancudo."
            },
            new TinkerPropertyFamily
            {
                Key = "facility", Label = "Facility (Doomsday)", Owner = "prop_defuncbase",
                Value = "prop_defuncbase_value", IdFrom = 117, IdTo = 117, UnlockId = 117,
                Edits = new[]
                {
                    new TinkerPropertyEdit("prop_defuncbase_var", 0),
                    new TinkerPropertyEdit("dbase_owned", 6),
                    new TinkerPropertyEdit("dbase_facility_style", 1),
                    new TinkerPropertyEdit("dbase_facility_graphic", 2)
                },
                Note = "Doomsday Heist facility."
            },
            new TinkerPropertyFamily
            {
                Key = "nightclub", Label = "Nightclub", Owner = "prop_nightclub",
                Value = "prop_nightclub_value", IdFrom = 118, IdTo = 118, UnlockId = 118,
                Edits = new[]
                {
                    new TinkerPropertyEdit("prop_nightclub_var", 0),
                    new TinkerPropertyEdit("prop_nightclub_name_id", 8),
                    new TinkerPropertyEdit("nightclub_owned", 3),
                    new TinkerPropertyEdit("nightclub_style", 2),
                    new TinkerPropertyEdit("nightclub_lighting", 4),
                    new TinkerPropertyEdit("nightclub_djchoice", 0),
                    new TinkerPropertyEdit("nightclub_mod_4", 7),
                    new TinkerPropertyEdit("nightclub_mod_5", 0),
                    new TinkerPropertyEdit("nightclub_mod_6", 0),
                    new TinkerPropertyEdit("nightclub_mod_7", 0)
                },
                Note = "Nightclub. Rockstar validates this one server-side in a shared session."
            },
            new TinkerPropertyFamily
            {
                Key = "nclubgar1", Label = "Nightclub garage 1", Owner = "prop_megaware_gar1",
                Value = "prop_megaware_gar1_value", IdFrom = 119, IdTo = 119, UnlockId = 119,
                Note = "Nightclub garage floor 1."
            },
            new TinkerPropertyFamily
            {
                Key = "nclubgar2", Label = "Nightclub garage 2", Owner = "prop_megaware_gar2",
                Value = "prop_megaware_gar2_value", IdFrom = 120, IdTo = 120, UnlockId = 120,
                Note = "Nightclub garage floor 2."
            },
            new TinkerPropertyFamily
            {
                Key = "nclubgar3", Label = "Nightclub garage 3", Owner = "prop_megaware_gar3",
                Value = "prop_megaware_gar3_value", IdFrom = 121, IdTo = 121, UnlockId = 121,
                Note = "Nightclub garage floor 3."
            },
            new TinkerPropertyFamily
            {
                Key = "arenagar1", Label = "Arena garage 1", Owner = "prop_arenawars_gar1",
                Value = "prop_arenawars_gar1_value", IdFrom = 122, IdTo = 122, UnlockId = 122,
                Edits = new[] { new TinkerPropertyEdit("arenagarage_owned", 1) },
                Note = "Arena workshop garage floor 1."
            },
            new TinkerPropertyFamily
            {
                Key = "arenagar2", Label = "Arena garage 2", Owner = "prop_arenawars_gar2",
                Value = "prop_arenawars_gar2_value", IdFrom = 123, IdTo = 123, UnlockId = 123,
                Note = "Arena workshop garage floor 2."
            },
            new TinkerPropertyFamily
            {
                Key = "arenagar3", Label = "Arena garage 3", Owner = "prop_arenawars_gar3",
                Value = "prop_arenawars_gar3_value", IdFrom = 124, IdTo = 124, UnlockId = 124,
                Note = "Arena workshop garage floor 3."
            },
            new TinkerPropertyFamily
            {
                Key = "casino", Label = "Casino garage", Owner = "prop_casino_gar1",
                Value = "prop_casino_gar1_value", IdFrom = 125, IdTo = 125, UnlockId = 125,
                Edits = new[] { new TinkerPropertyEdit("casinoapt_owned", 1) },
                Note = "Penthouse garage; the penthouse flag rides along with it."
            },
            new TinkerPropertyFamily
            {
                Key = "arcade", Label = "Arcade", Owner = "prop_arcade_gar1",
                Value = "prop_arcade_gar1_value", IdFrom = 126, IdTo = 126, UnlockId = 126,
                Note = "The purchase writes 126 into the arcade ownership stat."
            },
            new TinkerPropertyFamily
            {
                Key = "autoshop", Label = "Auto shop", Owner = "prop_auto_shop",
                Value = "prop_auto_shop_value", IdFrom = 127, IdTo = 127, UnlockId = 127,
                Edits = new[]
                {
                    new TinkerPropertyEdit("auto_shop_owned", 2),
                    new TinkerPropertyEdit("auto_shop_wall", 8),
                    new TinkerPropertyEdit("auto_shop_staff_one", 1),
                    new TinkerPropertyEdit("auto_shop_staff_two", 1),
                    new TinkerPropertyEdit("auto_shop_car_lift", 1),
                    new TinkerPropertyEdit("auto_shop_personal_quarters", 1),
                    new TinkerPropertyEdit("auto_shop_tint", 2),
                    new TinkerPropertyEdit("auto_shop_emblem", 0)
                },
                Note = "Los Santos Tuners auto shop."
            },
            new TinkerPropertyFamily
            {
                // The ownership stat has no name in the local table on 1.57, so it is written
                // through the game's live index handler. The value is an owned flag, not a
                // catalogue id: am_mp_mansion.c accepts exactly 1 and the session mirror
                // shows the fixed id 129 for it.
                Key = "mansion", Label = "Mansion", OwnerIndex = 10876, OwnedValue = 1,
                IdFrom = 129, IdTo = 129, UnlockId = 129,
                UpgradeIndexes = new[]
                {
                    10877, 10878, 10879, 10880, 10881, 10882, 10883, 10884, 10885, 10886
                },
                Note = "Hash-only on this build: written by stat index, not by name."
            }
        };

        public static TinkerPropertyFamily FindPropertyFamily(string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;
            foreach (TinkerPropertyFamily family in PropertyFamilies)
                if (family.Key == key)
                    return family;
            return null;
        }

        // ---- Heist choice data ----------------------------------------------------------

        public static readonly string[] CluckinBellApproach = { "Sneaky Approach", "Aggressive Approach" };

        public static readonly string[] CluckinBellWeapons =
        {
            "Marabunta Grande", "The Professionals", "Unnamed Militia"
        };

        public static readonly string[] CluckinBellGear = CluckinBellWeapons;

        public static readonly string[] CluckinBellGetaway =
        {
            "Declasse Tulip", "Declasse Moonbeam Custom", "Declasse Impaler LX",
            "Ocelot Jugular", "Dinka Sugoi", "Coil Raiden",
            "Mammoth Patriot Mil-Spec", "Canis Terminus", "Mammoth Squaddie"
        };

        public static readonly string[] FibFiles =
        {
            "The Black Box File", "The Brute Force File", "The Fine Art File",
            "The Project Breakaway File", "None"
        };

        public static readonly string[] SalvageRobberies =
        {
            "The Cargo Ship Robbery", "The Gangbanger Robbery", "The Duggan Robbery",
            "The Podium Robbery", "The McTony Robbery"
        };

        public static readonly string[] BountyMissions =
        {
            "Arcade", "CCTV", "Clubhouse", "Mansion Intimidation", "Prison Bus", "Bank Robbery"
        };

        public static readonly string[] MostWantedTargets =
        {
            "Grace Whitney", "Chaz Lieberman", "Leroy O'Neil",
            "Brock Thompson", "Cleo Song", "Omar Garcia"
        };

        public static readonly string[] AutoShopContracts =
        {
            "The Union Depository", "The Superdollar Deal", "The Bank Contract",
            "The E.C.U Job", "The Prison Contract", "The Agency Deal",
            "The LOST Contract", "The Data Contract", "None"
        };

        // ---- Tattoos --------------------------------------------------------------------

        public static readonly TinkerTattooPart[] TattooParts = BuildTattooParts();

        // ---- Feature registry -----------------------------------------------------------

        public static readonly TinkerFeature[] Features = Build();

        private static readonly Dictionary<string, TinkerFeature> Index = BuildIndex();

        public static TinkerFeature Find(string id)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            return Index.TryGetValue(id, out TinkerFeature feature) ? feature : null;
        }

        public static TinkerProperty FindProperty(string key)
        {
            foreach (TinkerProperty property in Properties)
                if (property.Key == key)
                    return property;
            return null;
        }

        public static TinkerTattooPart FindTattooPart(string gender, string key)
        {
            foreach (TinkerTattooPart part in TattooParts)
                if (part.Gender == gender && part.Key == key)
                    return part;
            return null;
        }

        private static Dictionary<string, TinkerFeature> BuildIndex()
        {
            Dictionary<string, TinkerFeature> index = new Dictionary<string, TinkerFeature>(StringComparer.Ordinal);
            foreach (TinkerFeature feature in Features)
                index[feature.Id] = feature;
            return index;
        }

        private static TinkerFeature[] Build()
        {
            List<TinkerFeature> list = new List<TinkerFeature>();

            void Add(TinkerFeature f) { list.Add(f); }

            void Button(string id, string cat, string group, string label, string hint = "")
            {
                Add(new TinkerFeature { Id = id, Category = cat, Group = group, Label = label, Hint = hint, Kind = TinkerKind.Button });
            }

            void Toggle(string id, string cat, string group, string label, bool on, string hint = "")
            {
                Add(new TinkerFeature { Id = id, Category = cat, Group = group, Label = label, Hint = hint, Kind = TinkerKind.Toggle, DefaultOn = on });
            }

            void Choice(string id, string cat, string group, string label, string[] options, int def, string hint = "")
            {
                Add(new TinkerFeature { Id = id, Category = cat, Group = group, Label = label, Hint = hint, Kind = TinkerKind.Choice, Options = options, DefaultValue = def });
            }

            void Number(string id, string cat, string group, string label, int min, int max, int def, string hint = "")
            {
                Add(new TinkerFeature { Id = id, Category = cat, Group = group, Label = label, Hint = hint, Kind = TinkerKind.Number, Min = min, Max = max, DefaultValue = def });
            }

            void Text(string id, string cat, string group, string label, string def, string hint = "")
            {
                Add(new TinkerFeature { Id = id, Category = cat, Group = group, Label = label, Hint = hint, Kind = TinkerKind.Text, DefaultText = def });
            }

            // ---- Renamer ---------------------------------------------------------------
            foreach (TinkerProperty property in Properties)
            {
                Text("ren." + property.Key, "Renamer", property.Label, property.Label + " name", string.Empty,
                    "Up to 20 characters. Press Apply to write the two 10-character stats.");
                Button("ren." + property.Key + ".apply", "Renamer", property.Label, "Apply " + property.Label);
            }
            Button("ren.load", "Renamer", "Tools", "Load current names",
                "Reads every property name back from its two string stats.");

            // ---- Properties -------------------------------------------------------------
            // One number + one button per family, so a single property can be owned without
            // taking the rest of the catalogue. The id is the game's own property id.
            foreach (TinkerPropertyFamily family in PropertyFamilies)
            {
                int[] ids = family.ValidIds();
                int lo = ids.Length > 0 ? ids[0] : family.IdFrom;
                int hi = ids.Length > 0 ? ids[ids.Length - 1] : family.IdTo;
                if (ids.Length > 1)
                {
                    lo = int.MaxValue;
                    hi = int.MinValue;
                    foreach (int id in ids)
                    {
                        if (id < lo) lo = id;
                        if (id > hi) hi = id;
                    }
                }
                Number("prop." + family.Key + ".id", "Properties", family.Label,
                    family.Label + " id", lo, hi, family.UnlockId, family.Note ?? string.Empty);
                Button("prop." + family.Key + ".unlock", "Properties", family.Label,
                    "Own " + family.Label, family.Note ?? string.Empty);
            }

            Toggle("prop.max", "Properties", "All", "Max upgrades", true,
                "Writes the decor, personnel and workshop values the priciest purchase sets.");
            Toggle("prop.save", "Properties", "All", "Save stats after writing", true,
                "Calls the stat save handler so the write is committed before you change session.");
            Button("prop.all", "Properties", "All", "Own every property",
                "One id per family, no money spent. Apartments are capped in game at five.");
            Button("prop.clear", "Properties", "All", "Clear every property",
                "Writes 0 into every ownership stat. Value and date stats are left alone.");

            // ---- Character -------------------------------------------------------------
            Number("char.rank", "Character", "Rank", "Player rank", 1, 8000, 120);
            Button("char.setrank", "Character", "Rank", "Set player rank");
            for (int i = 0; i < 5; i++)
                Number("char.crew" + i, "Character", "Crew rank", "Crew slot " + (i + 1) + " rank", 1, 8000, 1);
            Button("char.setcrew", "Character", "Crew rank", "Set crew ranks",
                "Only crew slots that have a crew id are written.");

            Button("char.maxskills", "Character", "Skills", "Max out all skills");
            Toggle("char.fastrun", "Character", "Skills", "Fast run", false,
                "Unlocks the three freemode run abilities. Change sessions afterwards.");

            Number("char.kd", "Character", "K/D editor", "Frozen K/D", 1, 9, 5);
            Button("char.setkd", "Character", "K/D editor", "Apply frozen K/D");
            Number("char.kills", "Character", "K/D editor", "Kills", -1000000000, 1000000000, 0);
            Number("char.deaths", "Character", "K/D editor", "Deaths", -1000000000, 1000000000, 0);
            Button("char.setkdstats", "Character", "K/D editor", "Apply kills / deaths");
            Button("char.badsport", "Character", "K/D editor", "Become bad sport");
            Button("char.removebadsport", "Character", "K/D editor", "Remove bad sport");

            Text("char.archenemy", "Character", "Archenemy & victim", "Archenemy name", string.Empty);
            Number("char.archenemy_kills", "Character", "Archenemy & victim", "Archenemy kills", 0, 1000000000, 0);
            Button("char.setarchenemy", "Character", "Archenemy & victim", "Set archenemy");
            Text("char.victim", "Character", "Archenemy & victim", "Biggest victim name", string.Empty);
            Number("char.victim_kills", "Character", "Archenemy & victim", "Victim kills", 0, 1000000000, 0);
            Button("char.setvictim", "Character", "Archenemy & victim", "Set biggest victim");

            // ---- Heists ----------------------------------------------------------------
            Toggle("heist.k26.hard", "Heists", "Kortz Center", "Hard mode", false);
            Toggle("heist.k26.weak", "Heists", "Kortz Center", "Weak guards", false);
            string[] kortzSetups =
            {
                "Scope Out Kortz Center", "Alpha Mail Disguise", "Hazmat Suit", "Staff Key Card",
                "Tactical Equipment", "Hacking Device", "Access Code", "Unmarked Weapons",
                "Armored Caracara", "Annihilator Stealth", "Manchez", "EMP Charges",
                "Guard Shipments", "Guard Routes", "Glass Cutter", "Power Drills"
            };
            for (int i = 0; i < kortzSetups.Length; i++)
                Toggle("heist.k26.setup" + i, "Heists", "Kortz Center setups", kortzSetups[i], false);
            Button("heist.k26.skip", "Heists", "Kortz Center", "Skip: all preps");
            Button("heist.k26.others", "Heists", "Kortz Center", "Unlock: other setups",
                "All entry points, manhole key, vault keypad and advanced avionics.");
            Button("heist.k26.stolen", "Heists", "Kortz Center", "Reset stolen targets",
                "Removes the On Loan signs.");

            Choice("heist.cbr.approach", "Heists", "Cluckin' Bell", "Approach", CluckinBellApproach, 0);
            Choice("heist.cbr.weapons", "Heists", "Cluckin' Bell", "Weapons", CluckinBellWeapons, 0);
            Choice("heist.cbr.gear", "Heists", "Cluckin' Bell", "Gear", CluckinBellGear, 0);
            Choice("heist.cbr.getaway", "Heists", "Cluckin' Bell", "Getaway vehicle", CluckinBellGetaway, 0);
            Button("heist.cbr.skip", "Heists", "Cluckin' Bell", "Skip: Scene of the Crime");

            Choice("heist.fib.file", "Heists", "FIB Files", "Active file", FibFiles, 0);
            Button("heist.fib.skip", "Heists", "FIB Files", "Skip: active file");

            Toggle("heist.oscar.hard", "Heists", "Oscar Guzman", "Hard mode", false);
            Toggle("heist.oscar.mogul", "Heists", "Oscar Guzman", "Setup: Mogul", false);
            Toggle("heist.oscar.ironmule", "Heists", "Oscar Guzman", "Setup: Iron Mule", false);
            Toggle("heist.oscar.ammo", "Heists", "Oscar Guzman", "Setup: Ammunition", false);
            Button("heist.oscar.skip", "Heists", "Oscar Guzman", "Skip: The Titan Job");

            Choice("heist.salv.robbery", "Heists", "Salvage Yard", "Current robbery", SalvageRobberies, 0);
            Button("heist.salv.skip", "Heists", "Salvage Yard", "Skip: active robbery");
            Button("heist.salv.fix", "Heists", "Salvage Yard", "Fix Salvage Yard PC");
            Button("heist.salv.resetstatus", "Heists", "Salvage Yard", "Reset vehicle status");
            Button("heist.salv.claimable", "Heists", "Salvage Yard", "Set all vehicles as claimable",
                "Needs tunables.ini.");
            for (int i = 0; i < 3; i++)
                Choice("heist.salv.slot" + i, "Heists", "Salvage Yard", "Robbery slot " + (i + 1), SalvageRobberies, 0,
                    "Needs tunables.ini.");
            Button("heist.salv.towcd", "Heists", "Salvage Yard", "Remove tow truck cooldown",
                "Needs tunables.ini.");

            for (int i = 0; i < 3; i++)
                Choice("heist.bounty.mission" + i, "Heists", "Bounty targets", "Target " + (i + 1) + " mission", BountyMissions, 0);
            for (int i = 0; i < 3; i++)
                Number("heist.bounty.target" + i, "Heists", "Bounty targets", "Target " + (i + 1) + " variant", 0, 2, 0);
            Choice("heist.bounty.mw", "Heists", "Bounty targets", "Most wanted target", MostWantedTargets, 0);
            Button("heist.bounty.dialogue", "Heists", "Bounty targets", "Skip: Jenette dialogues");

            Choice("heist.autoshop.contract", "Heists", "Auto Shop", "Active contract", AutoShopContracts, 0);
            Button("heist.autoshop.skip", "Heists", "Auto Shop", "Skip: active contract");

            Button("heist.dre.skip", "Heists", "Other missions", "Skip: Don't F* With Dre");
            Button("heist.knoway.skip", "Heists", "Other missions", "Skip: A Clean Break");

            Button("heist.weeklyboost", "Heists", "Casino heist", "Reset weekly boost");
            Button("heist.casino.poi", "Heists", "Casino heist", "Reset P.O.I and access points");
            Button("heist.casino.extras", "Heists", "Casino heist", "Reset keypad / vault replicas");
            Toggle("heist.cm", "Heists", "Casino heist", "Criminal Mastermind bonus", false);

            // ---- Unlocks ---------------------------------------------------------------
            Button("unl.clothing", "Unlocks", "Recovery +", "All clothing",
                "Applies the common list plus both the male and female lists.");
            Button("unl.bunker", "Unlocks", "Recovery +", "Bunker research & content");
            Button("unl.collectibles", "Unlocks", "Recovery +", "All collectibles");
            Button("unl.tattoos", "Unlocks", "Recovery +", "All tattoo unlocks");
            Button("unl.mansion", "Unlocks", "Recovery +", "Mansion trophies");
            Button("unl.lscm", "Unlocks", "Recovery +", "Los Santos Car Meet");
            Toggle("unl.lscmrep", "Unlocks", "Recovery +", "LSCM rep level 1000", false,
                "When on, the Los Santos Car Meet unlock also sets the rep level to 1000.");
            Button("unl.lscustoms", "Unlocks", "Recovery +", "Los Santos Customs");
            Button("unl.arena", "Unlocks", "Recovery +", "Arena War",
                "Ranges, common stats, AP tier and Arena stats.");
            Button("unl.career", "Unlocks", "Recovery +", "Complete all challenges");
            Button("unl.awards", "Unlocks", "Recovery +", "All awards",
                "Applies every award category in the upstream list.");
            Button("unl.achievements", "Unlocks", "Recovery +", "All achievements");
            Button("unl.devshirts", "Unlocks", "Recovery +", "All R* dev shirts");
            Button("unl.halloweenpaints", "Unlocks", "Recovery +", "Halloween face paints");
            Button("unl.lscmprize", "Unlocks", "Recovery +", "LSCM prize ride");

            // ---- Businesses ------------------------------------------------------------
            Button("biz.mc_restock", "Businesses", "MC businesses", "Restock MC businesses",
                "Resets the production timers through tunables.ini. Acid Lab included.");
            Button("biz.nc_restock", "Businesses", "Nightclub", "Restock nightclub goods",
                "Maxes popularity and sets the goods tunables. Needs tunables.ini.");
            Button("biz.hangar_restock", "Businesses", "Hangar & warehouse", "Restock hangar");
            Button("biz.warehouse_restock", "Businesses", "Hangar & warehouse", "Restock warehouses");
            Button("biz.nc_popularity", "Businesses", "Nightclub", "Max nightclub popularity");
            Button("biz.salvage_popularity", "Businesses", "Salvage Yard", "Max salvage yard popularity");
            Button("biz.mf_heat", "Businesses", "Money Fronts", "Remove Money Fronts heat");

            Toggle("biz.minpayout", "Businesses", "Payouts", "Minimum mission payout", false,
                "Needs tunables.ini.");
            Number("biz.payout", "Businesses", "Payouts", "Payout", 0, 100000, 15000);

            Toggle("biz.independence", "Businesses", "Seasonal content", "Independence Day", false,
                "Needs tunables.ini.");
            Toggle("biz.halloween", "Businesses", "Seasonal content", "Halloween", false,
                "Needs tunables.ini.");
            Toggle("biz.christmas", "Businesses", "Seasonal content", "Christmas", false,
                "Needs tunables.ini.");
            Toggle("biz.snow", "Businesses", "Seasonal content", "Enable snow", false,
                "Needs tunables.ini.");

            // ---- Gun Van ---------------------------------------------------------------
            string[] gunVanLocations = LocationNames(TinkerGunVanData.GunVanLocations);
            Choice("gunvan.location", "Gun Van", "Location", "Gun van location", gunVanLocations, 0);
            Button("gunvan.tp", "Gun Van", "Location", "Teleport to gun van");

            string[] weaponNames = WeaponNames(TinkerGunVanData.GunVanWeapons);
            string[] throwNames = WeaponNames(TinkerGunVanData.GunVanThrowables);
            for (int i = 0; i < 10; i++)
                Choice("gunvan.weapon" + i, "Gun Van", "Weapon slots", "Weapon slot " + (i + 1), weaponNames, 0,
                    "Needs tunables.ini.");
            for (int i = 0; i < 3; i++)
                Choice("gunvan.throw" + i, "Gun Van", "Throwable slots", "Throwable slot " + (i + 1), throwNames, 0,
                    "Needs tunables.ini.");
            Button("gunvan.reload", "Gun Van", "Weapon slots", "Reload slots",
                "Re-reads the slot tunables through tunables.ini.");

            Button("gunvan.unlock_wm29", "Gun Van", "Unlocks", "WM29 Pistol");
            Button("gunvan.unlock_golf", "Gun Van", "Unlocks", "Golf Club");
            Button("gunvan.unlock_hatchet", "Gun Van", "Unlocks", "Stone Hatchet");
            Button("gunvan.unlock_atomizer", "Gun Van", "Unlocks", "Up-n-Atomizer");
            Button("gunvan.unlock_carbine", "Gun Van", "Unlocks", "Service Carbine");
            Button("gunvan.unlock_snowball", "Gun Van", "Unlocks", "Snowball Launcher");
            Button("gunvan.unlock_candy", "Gun Van", "Unlocks", "Candy Cane");
            Button("gunvan.unlock_shocker", "Gun Van", "Unlocks", "The Shocker");
            Button("gunvan.liveries", "Gun Van", "Unlocks", "Enable bat & knife liveries");

            // ---- Tattoos ---------------------------------------------------------------
            Button("tat.unlockall", "Tattoos", "Tools", "Unlock all tattoos");
            Button("tat.removeall", "Tattoos", "Tools", "Remove all tattoos");
            foreach (TinkerTattooPart part in TattooParts)
            {
                string cat = part.Gender == "M" ? "Male" : "Female";
                string[] options = new string[part.Entries.Length + 1];
                options[0] = "Select...";
                for (int i = 0; i < part.Entries.Length; i++)
                    options[i + 1] = part.Entries[i].Name;

                string prefix = "tat." + part.Gender.ToLowerInvariant() + "." + part.Key;
                Choice(prefix + ".choice", "Tattoos", cat, part.Name, options, 0);
                Button(prefix + ".apply", "Tattoos", cat, "Apply " + part.Name);
                Button(prefix + ".remove", "Tattoos", cat, "Remove " + part.Name);
            }

            // ---- Settings --------------------------------------------------------------
            Button("set.save", "Settings", "Submenu settings", "Save current settings");
            Button("set.load", "Settings", "Submenu settings", "Load saved settings");
            Toggle("set.loadstartup", "Settings", "Submenu settings", "Load saved settings on startup", false);

            return list.ToArray();
        }

        private static TinkerTattooPart[] BuildTattooParts()
        {
            List<TinkerTattooPart> parts = new List<TinkerTattooPart>();
            AddParts(parts, "M", TinkerTattooData.Male);
            AddParts(parts, "F", TinkerTattooData.Female);
            return parts.ToArray();
        }

        private static void AddParts(List<TinkerTattooPart> parts, string gender, string data)
        {
            List<TinkerTattooEntry> entries = null;
            string partName = null;

            foreach (string raw in data.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0)
                    continue;

                if (line.StartsWith("##", StringComparison.Ordinal))
                {
                    if (entries != null && partName != null)
                        parts.Add(new TinkerTattooPart(gender, partName, entries.ToArray()));

                    partName = line.Substring(2).Trim();
                    entries = new List<TinkerTattooEntry>();
                    continue;
                }

                if (entries == null)
                    continue;

                string[] fields = line.Split('|');
                if (fields.Length != 3)
                    continue;

                int value;
                if (!int.TryParse(fields[1], out value))
                    continue;

                entries.Add(new TinkerTattooEntry(fields[0], value, fields[2]));
            }

            if (entries != null && partName != null)
                parts.Add(new TinkerTattooPart(gender, partName, entries.ToArray()));
        }

        private static string[] LocationNames(TinkerLocation[] locations)
        {
            string[] names = new string[locations.Length];
            for (int i = 0; i < locations.Length; i++)
                names[i] = locations[i].Name;
            return names;
        }

        private static string[] WeaponNames(TinkerWeapon[] weapons)
        {
            string[] names = new string[weapons.Length];
            for (int i = 0; i < weapons.Length; i++)
                names[i] = weapons[i].Name;
            return names;
        }
    }
}
