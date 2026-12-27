using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Arise_RTM
{
    /// <summary>
    /// Property ownership, working from the game's own live data instead of a text list.
    ///
    /// Ground truth for every id, name and satellite stat in this file:
    ///   - decompiled GTA V 1.57 (build 2372) "am_mp_property_ext.c" purchase flow and the
    ///     ownership getters (property type -&gt; numeric stat id),
    ///   - the same-build stat id &lt;-&gt; character-stat name table the game's init script uses
    ///     (numeric 1279 "property_house", 1484 "property_house_new", 1878 "multi_property_1", ...).
    /// The property ids (1..115) are the game's own property catalog (apartments, executive
    /// offices, clubhouses, office garages, the import/export vehicle warehouse).
    ///
    /// What this does:
    ///   prop_own     reads the ownership stats of every family on the chosen character and
    ///                shows which property each family currently points at, plus the session
    ///                mirror (Global_1845298[pid /*881*/].f_260[]) read straight out of the
    ///                script globals - the same memory the vehicle editor already reads.
    ///   prop_unlock  replays the exact stat writes the in-game purchase performs (ownership id,
    ///                deed value stat, purchase-time stat) for one property of one family - no
    ///                money leaves the account because the purchase transactions never run.
    ///                The catalog id travels as "prop_id": "id" is reserved for the request id
    ///                and the front end overwrites it.
    ///   prop_unlock with clear=1 writes 0 into the ownership stats of the family.
    ///
    /// Rockstar validates shared-session ownership server-side, so a remote-owned lobby can
    /// push back on the newest property types; apartments, offices, clubhouses, executive
    /// garages and the vehicle warehouse hold in-session on this build.
    /// </summary>
    internal sealed partial class CoreServer
    {
        private sealed class PropFamily
        {
            public string Key;          // id used by the UI
            public string Label;        // shown in the UI
            public string Owner;        // MPx_ stat name that stores the owned property id
            public string OwnerExtra;   // second ownership stat the purchase writes (null = none)
            public string Value;        // deed value satellite (null = none)
            public string Time;         // purchase time satellite (null = none)
            public string TimeExtra;    // second purchase time satellite (null = none)
            public int IdFrom, IdTo;    // valid owned id range for this family
            public int[] Ids;           // explicit valid ids when they are not contiguous (office garages)
            public bool Apartment;      // apartment slot (subject to the max-5 cap)
            public string[] Upgrades;   // satellite stats a "full upgrades" unlock maxes out
            public PropEdit[] Edits;    // explicit edit values (decor, personnel, name, upgrades) from the rich account
            public string Note;         // one-line meaning of the id range

            // ---- hash-only family (Owner == null): the stat is not named in the local table,
            // so it is reached through the game's live index handler by stat index instead.
            public int OwnerIndex;      // live character-stat index of the ownership stat
            public int OwnedValue;      // the only nonzero value the game counts as owned
            public int[] UpgradeIndexes; // hash-only upgrade indexes a "full upgrades" unlock maxes out

            public int UnlockId;        // verified catalog id used by the "unlock all" template
        }

        /// <summary>An explicit "edit" stat value (decor, personnel, name, upgrade) copied from the rich account.</summary>
        private sealed class PropEdit
        {
            public string Stat;         // character-stat suffix (MPx_ is prepended at write time)
            public int Value;           // value the rich account carries / the purchase menu writes

            public PropEdit(string stat, int value)
            {
                Stat = stat;
                Value = value;
            }
        }

        /// <summary>One character stat in the index dump (ownership, deed, decor or upgrade).</summary>
        private sealed class PropStatRef
        {
            public string Family;       // group key
            public string Role;         // owner / value / decor / upgrade / ...
            public string Mp0;          // full MP0_ stat name (MP1_ is derived by prefix swap)
            public int RefIndex;        // index in the 1.73 reference table, -1 = unknown

            public bool HashOnly;       // no known MPx_ stat name: the hash is resolved by live index
        }

        // ---- verified stat names for build 2372 -------------------------------------
        private static readonly PropFamily[] Families =
        {
            new PropFamily
            {
                Key = "house", Label = "Apartment / house", Owner = "property_house",
                OwnerExtra = "property_house_new", Value = "property_house_new_value",
                Time = "property_house_time", TimeExtra = "property_house_new_time",
                IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 85,
                Note = "Property id = the Dynasty 8 order id (apartments, penthouses, stilt houses)."
            },
            new PropFamily
            {
                Key = "multi1", Label = "Second home 1", Owner = "multi_property_1",
                Value = "multi_property_value_1", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 5,
                Note = "Second ownership slot of the same apartment id range."
            },
            new PropFamily
            {
                Key = "multi2", Label = "Second home 2", Owner = "multi_property_2",
                Value = "multi_property_value_2", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 45,
                Note = "Second ownership slot of the same apartment id range."
            },
            new PropFamily
            {
                Key = "multi3", Label = "Second home 3", Owner = "multi_property_3",
                Value = "multi_property_value_3", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 44,
                Note = "Second ownership slot of the same apartment id range."
            },
            new PropFamily
            {
                Key = "multi4", Label = "Second home 4", Owner = "multi_property_4",
                Value = "multi_property_value_4", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 46,
                Note = "Second ownership slot of the same apartment id range."
            },
            new PropFamily
            {
                Key = "multi5", Label = "Second home 5", Owner = "multi_property_5",
                Value = "multi_property_value_5", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 51,
                Note = "Second ownership slot of the same apartment id range."
            },
            new PropFamily
            {
                Key = "multi6", Label = "Second home 6", Owner = "multi_property_6",
                Value = "multi_property_value_6", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 49,
                Note = "Second ownership slot of the same apartment id range."
            },
            new PropFamily
            {
                Key = "multi7", Label = "Second home 7", Owner = "multi_property_7",
                Value = "multi_property_value_7", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 29,
                Note = "Second ownership slot of the same apartment id range."
            },
            new PropFamily
            {
                Key = "multi8", Label = "Second home 8", Owner = "multi_property_8",
                Value = "multi_property_value_8", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 48,
                Note = "Second ownership slot of the same apartment id range (verified live on 1.57)."
            },
            new PropFamily
            {
                Key = "multi9", Label = "Second home 9", Owner = "multi_property_9",
                Value = "multi_property_value_9", IdFrom = 1, IdTo = 85, Apartment = true, UnlockId = 31,
                Note = "Second ownership slot of the same apartment id range (verified live on 1.57)."
            },
            new PropFamily
            {
                Key = "office", Label = "Executive office", Owner = "prop_office",
                Value = "prop_office_value", IdFrom = 87, IdTo = 90, UnlockId = 90,
                // Rich-account values (live MP0 dump 17:09). The purchase menu writes:
                // decor var, name id, personnel/locker_gun/locker_cash/accommodation = 1,
                // modshop = chosen level (4 = full). Personnel is set to 1 (owned).
                Edits = new[]
                {
                    new PropEdit("prop_office_var", 2),          // decor theme
                    new PropEdit("prop_office_name_id", 0),      // organization name preset (0 = default)
                    new PropEdit("prop_office_personnel", 1),    // personnel / staff
                    new PropEdit("prop_office_locker_gun", 1),   // gun locker
                    new PropEdit("prop_office_locker_cash", 1),  // safe / cash locker
                    new PropEdit("prop_office_accommodation", 1),// accommodation
                    new PropEdit("prop_office_modshop", 4)       // vehicle workshop level
                },
                Note = "MP Prop off1..off4 (Maze Bank West, Arcadius, etc.)."
            },
            new PropFamily
            {
                Key = "clubhouse", Label = "Clubhouse", Owner = "prop_clubhouse",
                Value = "prop_clubhouse_value", IdFrom = 91, IdTo = 102, UnlockId = 93,
                Edits = new[]
                {
                    new PropEdit("prop_clubhouse_var", 5),       // decor theme
                    new PropEdit("prop_clbhose_var", 0),         // clubhouse variant
                    new PropEdit("prop_clbhose_name_id", 0)      // club name preset
                },
                Note = "MP Prop clubh1..clubh12."
            },
            new PropFamily
            {
                Key = "offgar1", Label = "Office garage 1", Owner = "prop_office_gar1",
                Value = "prop_office_gar1_value", IdFrom = 103, IdTo = 112, UnlockId = 103,
                Ids = new[] { 103, 106, 109, 112 },
                Edits = new[]
                {
                    new PropEdit("prop_office_gar1_var", 3),
                    new PropEdit("prop_office_gar1_lighting", 8),
                    new PropEdit("prop_office_gar1_numbering", 6)
                },
                Note = "Garage 1 of executive offices (ids 103/106/109/112, one per office)."
            },
            new PropFamily
            {
                Key = "offgar2", Label = "Office garage 2", Owner = "prop_office_gar2",
                Value = "prop_office_gar2_value", IdFrom = 104, IdTo = 113, UnlockId = 104,
                Ids = new[] { 104, 107, 110, 113 },
                Edits = new[]
                {
                    new PropEdit("prop_office_gar2_var", 3),
                    new PropEdit("prop_office_gar2_lighting", 8),
                    new PropEdit("prop_office_gar2_numbering", 6)
                },
                Note = "Garage 2 of executive offices (ids 104/107/110/113, one per office)."
            },
            new PropFamily
            {
                Key = "offgar3", Label = "Office garage 3", Owner = "prop_office_gar3",
                Value = "prop_office_gar3_value", IdFrom = 105, IdTo = 114, UnlockId = 105,
                Ids = new[] { 105, 108, 111, 114 },
                Edits = new[]
                {
                    new PropEdit("prop_office_gar3_var", 3),
                    new PropEdit("prop_office_gar3_lighting", 7),
                    new PropEdit("prop_office_gar3_numbering", 6)
                },
                Note = "Garage 3 of executive offices (ids 105/108/111/114, one per office)."
            },
            new PropFamily
            {
                Key = "iewarehouse", Label = "Vehicle warehouse (Import/Export)",
                Owner = "prop_ie_warehouse", Value = "prop_ie_warehouse_value",
                IdFrom = 115, IdTo = 115, UnlockId = 115,
                Note = "The Vehicle Cargo warehouse (one of them on this build)."
            },
            new PropFamily
            {
                Key = "hangar", Label = "Hangar", Owner = "prop_hangar",
                Value = "prop_hangar_value", IdFrom = 116, IdTo = 116, UnlockId = 116,
                Edits = new[]
                {
                    new PropEdit("prop_hangar_var", 0),
                    new PropEdit("prop_hangar_value_valid", 2),
                    new PropEdit("hangar_owned", 2),
                    new PropEdit("hangar_modshop", 1),
                    new PropEdit("hangar_floor_decal", 2),
                    new PropEdit("hangar_colour", 8),
                    new PropEdit("hangar_lighting", 2),
                    new PropEdit("hangar_savebed", 2),
                    new PropEdit("hangar_furniture", 2)
                },
                Note = "The personal hangar id (LSIA / Fort Zancudo on this build)."
            },
            new PropFamily
            {
                Key = "facility", Label = "Facility (Doomsday bunker)", Owner = "prop_defuncbase",
                Value = "prop_defuncbase_value", IdFrom = 117, IdTo = 117, UnlockId = 117,
                Edits = new[]
                {
                    new PropEdit("prop_defuncbase_var", 0),
                    new PropEdit("dbase_owned", 6),
                    new PropEdit("dbase_facility_style", 1),
                    new PropEdit("dbase_facility_graphic", 2)
                },
                Note = "The Doomsday facility id."
            },
            new PropFamily
            {
                Key = "nightclub", Label = "Nightclub", Owner = "prop_nightclub",
                Value = "prop_nightclub_value", IdFrom = 118, IdTo = 118, UnlockId = 118,
                Edits = new[]
                {
                    new PropEdit("prop_nightclub_var", 0),
                    new PropEdit("prop_nightclub_name_id", 8),
                    new PropEdit("nightclub_owned", 3),
                    new PropEdit("nightclub_style", 2),
                    new PropEdit("nightclub_lighting", 4),
                    new PropEdit("nightclub_djchoice", 0),
                    new PropEdit("nightclub_mod_4", 7),
                    new PropEdit("nightclub_mod_5", 0),
                    new PropEdit("nightclub_mod_6", 0),
                    new PropEdit("nightclub_mod_7", 0)
                },
                Note = "The nightclub id."
            },
            new PropFamily
            {
                Key = "nclubgar1", Label = "Nightclub garage 1", Owner = "prop_megaware_gar1",
                Value = "prop_megaware_gar1_value", IdFrom = 119, IdTo = 119, UnlockId = 119,
                Note = "Nightclub garage floor 1 (one id per floor on this build)."
            },
            new PropFamily
            {
                Key = "nclubgar2", Label = "Nightclub garage 2", Owner = "prop_megaware_gar2",
                Value = "prop_megaware_gar2_value", IdFrom = 120, IdTo = 120, UnlockId = 120,
                Note = "Nightclub garage floor 2."
            },
            new PropFamily
            {
                Key = "nclubgar3", Label = "Nightclub garage 3", Owner = "prop_megaware_gar3",
                Value = "prop_megaware_gar3_value", IdFrom = 121, IdTo = 121, UnlockId = 121,
                Note = "Nightclub garage floor 3."
            },
            new PropFamily
            {
                Key = "arenagar1", Label = "Arena garage 1", Owner = "prop_arenawars_gar1",
                Value = "prop_arenawars_gar1_value", IdFrom = 122, IdTo = 122, UnlockId = 122,
                Edits = new[] { new PropEdit("arenagarage_owned", 1) },
                Note = "Arena workshop garage floor 1."
            },
            new PropFamily
            {
                Key = "arenagar2", Label = "Arena garage 2", Owner = "prop_arenawars_gar2",
                Value = "prop_arenawars_gar2_value", IdFrom = 123, IdTo = 123, UnlockId = 123,
                Note = "Arena workshop garage floor 2."
            },
            new PropFamily
            {
                Key = "arenagar3", Label = "Arena garage 3", Owner = "prop_arenawars_gar3",
                Value = "prop_arenawars_gar3_value", IdFrom = 124, IdTo = 124, UnlockId = 124,
                Note = "Arena workshop garage floor 3."
            },
            new PropFamily
            {
                Key = "casino", Label = "Casino garage", Owner = "prop_casino_gar1",
                Value = "prop_casino_gar1_value", IdFrom = 125, IdTo = 125, UnlockId = 125,
                Edits = new[] { new PropEdit("casinoapt_owned", 1) }, // penthouse owned flag
                Note = "The Casino penthouse garage (the penthouse itself is a separate owned flag)."
            },
            new PropFamily
            {
                // The 1.73 purchase flow writes 126 into stat index 8537 (named
                // prop_arcade_gar1 in the reference table) and the price into 8538.
                Key = "arcade", Label = "Arcade", Owner = "prop_arcade_gar1",
                Value = "prop_arcade_gar1_value", IdFrom = 126, IdTo = 126, UnlockId = 126,
                Note = "The Arcade id (the purchase writes 126 into the arcade ownership stat)."
            },
            new PropFamily
            {
                Key = "autoshop", Label = "Auto shop", Owner = "prop_auto_shop",
                Value = "prop_auto_shop_value", IdFrom = 127, IdTo = 127, UnlockId = 127,
                Edits = new[]
                {
                    new PropEdit("auto_shop_owned", 2),
                    new PropEdit("auto_shop_wall", 8),
                    new PropEdit("auto_shop_staff_one", 1),
                    new PropEdit("auto_shop_staff_two", 1),
                    new PropEdit("auto_shop_car_lift", 1),
                    new PropEdit("auto_shop_personal_quarters", 1),
                    new PropEdit("auto_shop_tint", 2),
                    new PropEdit("auto_shop_emblem", 0)
                },
                Note = "The Los Santos Tuners auto shop id."
            },
            new PropFamily
            {
                // Hash-only: the ownership stat (1.57 index 10876) has no known MPx_ stat name
                // in the local table, so writes go through the game's live index handler. The
                // stat is an owned flag, not a catalog id: am_mp_mansion.c func_2282 accepts
                // exactly 1, and the session mirror shows the fixed mansion id 129 for it.
                // Mirror slot -> f_260[31] = 129 on the 1.57 layout when this stat is nonzero.
                Key = "mansion", Label = "Mansion", OwnerIndex = 10876,
                OwnedValue = 1, IdFrom = 129, IdTo = 129, UnlockId = 129,
                UpgradeIndexes = new[] { 10877, 10878, 10879, 10880, 10881,
                                         10882, 10883, 10884, 10885, 10886 },
                Note = "Stat index 10876 = 1 means a mansion is owned (mirror id 129; Tongva Hills / West Vinewood / East Vinewood are the three interiors)."
            }
        };

        // ---- index dump ---------------------------------------------------------------
        // Every character stat that belongs to a property, including the families the
        // unlocker does not write (hangar, facility, bunker, nightclub, arena, casino,
        // arcade, auto shop). RefIndex is the index in the 1.73 reference table; the dump
        // also locates the live 1.57 table and reports the true index for this build.
        private static readonly PropStatRef[] DumpStats =
        {
            // ---- house ----
            new PropStatRef { Family = "house", Role = "owner", Mp0 = "MP0_property_house_new", RefIndex = 1484 },
            new PropStatRef { Family = "house", Role = "owner_legacy", Mp0 = "MP0_property_house", RefIndex = 1279 },
            new PropStatRef { Family = "house", Role = "value", Mp0 = "MP0_property_house_new_value", RefIndex = 1486 },
            new PropStatRef { Family = "house", Role = "time", Mp0 = "MP0_property_house_new_time", RefIndex = 1485 },
            new PropStatRef { Family = "house", Role = "time_legacy", Mp0 = "MP0_property_house_time", RefIndex = 1487 },
            // ---- multi1 ----
            new PropStatRef { Family = "multi1", Role = "owner", Mp0 = "MP0_multi_property_1", RefIndex = 1878 },
            new PropStatRef { Family = "multi1", Role = "value", Mp0 = "MP0_multi_property_value_1", RefIndex = 1879 },
            // ---- multi2 ----
            new PropStatRef { Family = "multi2", Role = "owner", Mp0 = "MP0_multi_property_2", RefIndex = 2269 },
            new PropStatRef { Family = "multi2", Role = "value", Mp0 = "MP0_multi_property_value_2", RefIndex = 2270 },
            // ---- multi3 ----
            new PropStatRef { Family = "multi3", Role = "owner", Mp0 = "MP0_multi_property_3", RefIndex = 2932 },
            new PropStatRef { Family = "multi3", Role = "value", Mp0 = "MP0_multi_property_value_3", RefIndex = 2933 },
            // ---- multi4 ----
            new PropStatRef { Family = "multi4", Role = "owner", Mp0 = "MP0_multi_property_4", RefIndex = 3061 },
            new PropStatRef { Family = "multi4", Role = "value", Mp0 = "MP0_multi_property_value_4", RefIndex = 3062 },
            // ---- multi5 ----
            new PropStatRef { Family = "multi5", Role = "owner", Mp0 = "MP0_multi_property_5", RefIndex = 3235 },
            new PropStatRef { Family = "multi5", Role = "value", Mp0 = "MP0_multi_property_value_5", RefIndex = 3236 },
            // ---- multi6 ----
            new PropStatRef { Family = "multi6", Role = "owner", Mp0 = "MP0_multi_property_6", RefIndex = 8980 },
            new PropStatRef { Family = "multi6", Role = "value", Mp0 = "MP0_multi_property_value_6", RefIndex = 8981 },
            // ---- multi7 ----
            new PropStatRef { Family = "multi7", Role = "owner", Mp0 = "MP0_multi_property_7", RefIndex = 8983 },
            new PropStatRef { Family = "multi7", Role = "value", Mp0 = "MP0_multi_property_value_7", RefIndex = 8984 },
            // ---- multi8 / multi9 (verified LIVE on 1.57: the handler resolves these exact
            //      indices and the rich account reads 48/31500 and 31/25000) ----
            new PropStatRef { Family = "multi8", Role = "owner", Mp0 = "MP0_multi_property_8", RefIndex = 10442 },
            new PropStatRef { Family = "multi8", Role = "value", Mp0 = "MP0_multi_property_value_8", RefIndex = 10443 },
            new PropStatRef { Family = "multi9", Role = "owner", Mp0 = "MP0_multi_property_9", RefIndex = 10445 },
            new PropStatRef { Family = "multi9", Role = "value", Mp0 = "MP0_multi_property_value_9", RefIndex = 10446 },
            // ---- office ----
            new PropStatRef { Family = "office", Role = "owner", Mp0 = "MP0_prop_office", RefIndex = 3230 },
            new PropStatRef { Family = "office", Role = "value", Mp0 = "MP0_prop_office_value", RefIndex = 3231 },
            new PropStatRef { Family = "office", Role = "decor", Mp0 = "MP0_prop_office_var", RefIndex = 3224 },
            new PropStatRef { Family = "office", Role = "name_id", Mp0 = "MP0_prop_office_name_id", RefIndex = 3229 },
            new PropStatRef { Family = "office", Role = "upgrade", Mp0 = "MP0_prop_office_personnel", RefIndex = 3225 },
            new PropStatRef { Family = "office", Role = "upgrade", Mp0 = "MP0_prop_office_locker_gun", RefIndex = 3226 },
            new PropStatRef { Family = "office", Role = "upgrade", Mp0 = "MP0_prop_office_locker_cash", RefIndex = 3227 },
            new PropStatRef { Family = "office", Role = "upgrade", Mp0 = "MP0_prop_office_accommodation", RefIndex = 3228 },
            new PropStatRef { Family = "office", Role = "upgrade", Mp0 = "MP0_prop_office_modshop", RefIndex = 5314 },
            // ---- clubhouse ----
            new PropStatRef { Family = "clubhouse", Role = "owner", Mp0 = "MP0_prop_clubhouse", RefIndex = 3233 },
            new PropStatRef { Family = "clubhouse", Role = "value", Mp0 = "MP0_prop_clubhouse_value", RefIndex = 3234 },
            new PropStatRef { Family = "clubhouse", Role = "decor", Mp0 = "MP0_prop_clubhouse_var", RefIndex = 3232 },
            new PropStatRef { Family = "clubhouse", Role = "clubhouse_var", Mp0 = "MP0_prop_clbhose_var", RefIndex = 3833 },
            new PropStatRef { Family = "clubhouse", Role = "name_id", Mp0 = "MP0_prop_clbhose_name_id", RefIndex = 3834 },
            // ---- offgar1 ----
            new PropStatRef { Family = "offgar1", Role = "owner", Mp0 = "MP0_prop_office_gar1", RefIndex = 4023 },
            new PropStatRef { Family = "offgar1", Role = "value", Mp0 = "MP0_prop_office_gar1_value", RefIndex = 4024 },
            new PropStatRef { Family = "offgar1", Role = "decor", Mp0 = "MP0_prop_office_gar1_var", RefIndex = 4022 },
            new PropStatRef { Family = "offgar1", Role = "lighting", Mp0 = "MP0_prop_office_gar1_lighting", RefIndex = 5308 },
            new PropStatRef { Family = "offgar1", Role = "numbering", Mp0 = "MP0_prop_office_gar1_numbering", RefIndex = 5309 },
            // ---- offgar2 ----
            new PropStatRef { Family = "offgar2", Role = "owner", Mp0 = "MP0_prop_office_gar2", RefIndex = 4026 },
            new PropStatRef { Family = "offgar2", Role = "value", Mp0 = "MP0_prop_office_gar2_value", RefIndex = 4027 },
            new PropStatRef { Family = "offgar2", Role = "decor", Mp0 = "MP0_prop_office_gar2_var", RefIndex = 4025 },
            new PropStatRef { Family = "offgar2", Role = "lighting", Mp0 = "MP0_prop_office_gar2_lighting", RefIndex = 5310 },
            new PropStatRef { Family = "offgar2", Role = "numbering", Mp0 = "MP0_prop_office_gar2_numbering", RefIndex = 5311 },
            // ---- offgar3 ----
            new PropStatRef { Family = "offgar3", Role = "owner", Mp0 = "MP0_prop_office_gar3", RefIndex = 4029 },
            new PropStatRef { Family = "offgar3", Role = "value", Mp0 = "MP0_prop_office_gar3_value", RefIndex = 4030 },
            new PropStatRef { Family = "offgar3", Role = "decor", Mp0 = "MP0_prop_office_gar3_var", RefIndex = 4028 },
            new PropStatRef { Family = "offgar3", Role = "lighting", Mp0 = "MP0_prop_office_gar3_lighting", RefIndex = 5312 },
            new PropStatRef { Family = "offgar3", Role = "numbering", Mp0 = "MP0_prop_office_gar3_numbering", RefIndex = 5313 },
            // ---- iewarehouse ----
            new PropStatRef { Family = "iewarehouse", Role = "owner", Mp0 = "MP0_prop_ie_warehouse", RefIndex = 4032 },
            new PropStatRef { Family = "iewarehouse", Role = "value", Mp0 = "MP0_prop_ie_warehouse_value", RefIndex = 4033 },
            new PropStatRef { Family = "iewarehouse", Role = "decor", Mp0 = "MP0_prop_ie_warehouse_var", RefIndex = 4031 },
            new PropStatRef { Family = "iewarehouse", Role = "version", Mp0 = "MP0_prop_ie_warehouse_ver", RefIndex = 6396 },
            // ---- hangar ----
            new PropStatRef { Family = "hangar", Role = "owner", Mp0 = "MP0_prop_hangar", RefIndex = 6113 },
            new PropStatRef { Family = "hangar", Role = "value", Mp0 = "MP0_prop_hangar_value", RefIndex = 6114 },
            new PropStatRef { Family = "hangar", Role = "decor", Mp0 = "MP0_prop_hangar_var", RefIndex = 6112 },
            new PropStatRef { Family = "hangar", Role = "value_valid", Mp0 = "MP0_prop_hangar_value_valid", RefIndex = 6397 },
            new PropStatRef { Family = "hangar", Role = "owned", Mp0 = "MP0_hangar_owned", RefIndex = 6103 },
            new PropStatRef { Family = "hangar", Role = "upgrade", Mp0 = "MP0_hangar_modshop", RefIndex = 6111 },
            new PropStatRef { Family = "hangar", Role = "upgrade", Mp0 = "MP0_hangar_floor_decal", RefIndex = 6106 },
            new PropStatRef { Family = "hangar", Role = "upgrade", Mp0 = "MP0_hangar_colour", RefIndex = 6107 },
            new PropStatRef { Family = "hangar", Role = "upgrade", Mp0 = "MP0_hangar_lighting", RefIndex = 6108 },
            new PropStatRef { Family = "hangar", Role = "upgrade", Mp0 = "MP0_hangar_savebed", RefIndex = 6109 },
            new PropStatRef { Family = "hangar", Role = "upgrade", Mp0 = "MP0_hangar_furniture", RefIndex = 6110 },
            // ---- facility ----
            new PropStatRef { Family = "facility", Role = "owner", Mp0 = "MP0_prop_defuncbase", RefIndex = 6171 },
            new PropStatRef { Family = "facility", Role = "value", Mp0 = "MP0_prop_defuncbase_value", RefIndex = 6172 },
            new PropStatRef { Family = "facility", Role = "decor", Mp0 = "MP0_prop_defuncbase_var", RefIndex = 6170 },
            new PropStatRef { Family = "facility", Role = "owned", Mp0 = "MP0_dbase_owned", RefIndex = 6160 },
            new PropStatRef { Family = "facility", Role = "upgrade", Mp0 = "MP0_dbase_facility_style", RefIndex = 6163 },
            new PropStatRef { Family = "facility", Role = "upgrade", Mp0 = "MP0_dbase_facility_graphic", RefIndex = 6164 },
            // ---- bunker ----
            new PropStatRef { Family = "bunker", Role = "owner", Mp0 = "MP0_prop_businesshub", RefIndex = 6536 },
            new PropStatRef { Family = "bunker", Role = "value", Mp0 = "MP0_prop_businesshub_value", RefIndex = 6537 },
            new PropStatRef { Family = "bunker", Role = "decor", Mp0 = "MP0_prop_businesshub_var", RefIndex = 6535 },
            new PropStatRef { Family = "bunker", Role = "owned", Mp0 = "MP0_businesshub_owned", RefIndex = 6538 },
            new PropStatRef { Family = "bunker", Role = "upgrade", Mp0 = "MP0_businesshub_mod_1", RefIndex = 6541 },
            new PropStatRef { Family = "bunker", Role = "upgrade", Mp0 = "MP0_businesshub_mod_2", RefIndex = 6542 },
            new PropStatRef { Family = "bunker", Role = "upgrade", Mp0 = "MP0_businesshub_mod_3", RefIndex = 6543 },
            new PropStatRef { Family = "bunker", Role = "upgrade", Mp0 = "MP0_businesshub_mod_4", RefIndex = 6544 },
            new PropStatRef { Family = "bunker", Role = "upgrade", Mp0 = "MP0_businesshub_mod_5", RefIndex = 6545 },
            new PropStatRef { Family = "bunker", Role = "upgrade", Mp0 = "MP0_businesshub_mod_6", RefIndex = 6546 },
            new PropStatRef { Family = "bunker", Role = "upgrade", Mp0 = "MP0_businesshub_mod_7", RefIndex = 6547 },
            // ---- nightclub ----
            new PropStatRef { Family = "nightclub", Role = "owner", Mp0 = "MP0_prop_nightclub", RefIndex = 6549 },
            new PropStatRef { Family = "nightclub", Role = "value", Mp0 = "MP0_prop_nightclub_value", RefIndex = 6550 },
            new PropStatRef { Family = "nightclub", Role = "decor", Mp0 = "MP0_prop_nightclub_var", RefIndex = 6548 },
            new PropStatRef { Family = "nightclub", Role = "name_id", Mp0 = "MP0_prop_nightclub_name_id", RefIndex = 7215 },
            new PropStatRef { Family = "nightclub", Role = "owned", Mp0 = "MP0_nightclub_owned", RefIndex = 6551 },
            new PropStatRef { Family = "nightclub", Role = "upgrade", Mp0 = "MP0_nightclub_style", RefIndex = 6554 },
            new PropStatRef { Family = "nightclub", Role = "upgrade", Mp0 = "MP0_nightclub_lighting", RefIndex = 6555 },
            new PropStatRef { Family = "nightclub", Role = "upgrade", Mp0 = "MP0_nightclub_djchoice", RefIndex = 6556 },
            new PropStatRef { Family = "nightclub", Role = "upgrade", Mp0 = "MP0_nightclub_mod_4", RefIndex = 6557 },
            new PropStatRef { Family = "nightclub", Role = "upgrade", Mp0 = "MP0_nightclub_mod_5", RefIndex = 6558 },
            new PropStatRef { Family = "nightclub", Role = "upgrade", Mp0 = "MP0_nightclub_mod_6", RefIndex = 6559 },
            new PropStatRef { Family = "nightclub", Role = "upgrade", Mp0 = "MP0_nightclub_mod_7", RefIndex = 6560 },
            // ---- nclubgar1 ----
            new PropStatRef { Family = "nclubgar1", Role = "owner", Mp0 = "MP0_prop_megaware_gar1", RefIndex = 6562 },
            new PropStatRef { Family = "nclubgar1", Role = "value", Mp0 = "MP0_prop_megaware_gar1_value", RefIndex = 6563 },
            new PropStatRef { Family = "nclubgar1", Role = "decor", Mp0 = "MP0_prop_megaware_gar1_var", RefIndex = 6561 },
            // ---- nclubgar2 ----
            new PropStatRef { Family = "nclubgar2", Role = "owner", Mp0 = "MP0_prop_megaware_gar2", RefIndex = 6565 },
            new PropStatRef { Family = "nclubgar2", Role = "value", Mp0 = "MP0_prop_megaware_gar2_value", RefIndex = 6566 },
            new PropStatRef { Family = "nclubgar2", Role = "decor", Mp0 = "MP0_prop_megaware_gar2_var", RefIndex = 6564 },
            // ---- nclubgar3 ----
            new PropStatRef { Family = "nclubgar3", Role = "owner", Mp0 = "MP0_prop_megaware_gar3", RefIndex = 6568 },
            new PropStatRef { Family = "nclubgar3", Role = "value", Mp0 = "MP0_prop_megaware_gar3_value", RefIndex = 6569 },
            new PropStatRef { Family = "nclubgar3", Role = "decor", Mp0 = "MP0_prop_megaware_gar3_var", RefIndex = 6567 },
            // ---- arenagar1 ----
            new PropStatRef { Family = "arenagar1", Role = "owner", Mp0 = "MP0_prop_arenawars_gar1", RefIndex = 7286 },
            new PropStatRef { Family = "arenagar1", Role = "value", Mp0 = "MP0_prop_arenawars_gar1_value", RefIndex = 7287 },
            new PropStatRef { Family = "arenagar1", Role = "owned", Mp0 = "MP0_arenagarage_owned", RefIndex = 7855 },
            // ---- arenagar2 ----
            new PropStatRef { Family = "arenagar2", Role = "owner", Mp0 = "MP0_prop_arenawars_gar2", RefIndex = 7288 },
            new PropStatRef { Family = "arenagar2", Role = "value", Mp0 = "MP0_prop_arenawars_gar2_value", RefIndex = 7289 },
            // ---- arenagar3 ----
            new PropStatRef { Family = "arenagar3", Role = "owner", Mp0 = "MP0_prop_arenawars_gar3", RefIndex = 7290 },
            new PropStatRef { Family = "arenagar3", Role = "value", Mp0 = "MP0_prop_arenawars_gar3_value", RefIndex = 7291 },
            // ---- casino ----
            new PropStatRef { Family = "casino", Role = "garage", Mp0 = "MP0_prop_casino_gar1", RefIndex = 8013 },
            new PropStatRef { Family = "casino", Role = "garage_value", Mp0 = "MP0_prop_casino_gar1_value", RefIndex = 8014 },
            new PropStatRef { Family = "casino", Role = "penthouse_owned", Mp0 = "MP0_casinoapt_owned", RefIndex = 8252 },
            // ---- arcade ----
            new PropStatRef { Family = "arcade", Role = "garage", Mp0 = "MP0_prop_arcade_gar1", RefIndex = 8537 },
            new PropStatRef { Family = "arcade", Role = "garage_value", Mp0 = "MP0_prop_arcade_gar1_value", RefIndex = 8538 },
            new PropStatRef { Family = "arcade", Role = "value", Mp0 = "MP0_prop_arcade_value", RefIndex = 8716 },
            new PropStatRef { Family = "arcade", Role = "owned", Mp0 = "MP0_arcade_owned", RefIndex = 8717 },
            // ---- autoshop ----
            new PropStatRef { Family = "autoshop", Role = "owner", Mp0 = "MP0_prop_auto_shop", RefIndex = 9624 },
            new PropStatRef { Family = "autoshop", Role = "value", Mp0 = "MP0_prop_auto_shop_value", RefIndex = 9625 },
            new PropStatRef { Family = "autoshop", Role = "owned", Mp0 = "MP0_auto_shop_owned", RefIndex = 9613 },
            new PropStatRef { Family = "autoshop", Role = "upgrade", Mp0 = "MP0_auto_shop_wall", RefIndex = 9626 },
            new PropStatRef { Family = "autoshop", Role = "upgrade", Mp0 = "MP0_auto_shop_staff_one", RefIndex = 9627 },
            new PropStatRef { Family = "autoshop", Role = "upgrade", Mp0 = "MP0_auto_shop_staff_two", RefIndex = 9628 },
            new PropStatRef { Family = "autoshop", Role = "upgrade", Mp0 = "MP0_auto_shop_car_lift", RefIndex = 9629 },
            new PropStatRef { Family = "autoshop", Role = "upgrade", Mp0 = "MP0_auto_shop_personal_quarters", RefIndex = 9630 },
            new PropStatRef { Family = "autoshop", Role = "upgrade", Mp0 = "MP0_auto_shop_tint", RefIndex = 9863 },
            new PropStatRef { Family = "autoshop", Role = "upgrade", Mp0 = "MP0_auto_shop_emblem", RefIndex = 9864 },
            // ---- newer ----
            new PropStatRef { Family = "newer", Role = "fixer_hq", Mp0 = "MP0_prop_fixer_hq", RefIndex = 10280 },
            new PropStatRef { Family = "newer", Role = "fixer_hq_value", Mp0 = "MP0_prop_fixer_hq_value", RefIndex = 9914 },
            new PropStatRef { Family = "newer", Role = "security_office_gar", Mp0 = "MP0_prop_security_office_gar", RefIndex = 9913 },
            // ---- mansion (hash-only, verified LIVE on 1.57: values from the rich account -
            //      owner 1, all ten upgrade satellites 2). The MPx_ stat names are unknown
            //      locally, so the dump resolves the hashes through the game index handler. ----
            new PropStatRef { Family = "mansion", Role = "owned", RefIndex = 10876, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10877, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10878, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10879, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10880, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10881, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10882, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10883, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10884, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10885, HashOnly = true },
            new PropStatRef { Family = "mansion", Role = "upgrade", RefIndex = 10886, HashOnly = true },
            // ---- estate (nameless aux stats the rich account carries; game-managed, dump
            //      only - no unlocker writes these. Values are from the same live probe:
            //      12300 = 132, 12986 = 133, 12991 = 134, 12443 = 1, 14854 = 86.) ----
            new PropStatRef { Family = "estate", Role = "aux", RefIndex = 12300, HashOnly = true },
            new PropStatRef { Family = "estate", Role = "aux", RefIndex = 12986, HashOnly = true },
            new PropStatRef { Family = "estate", Role = "aux", RefIndex = 12991, HashOnly = true },
            new PropStatRef { Family = "estate", Role = "aux", RefIndex = 12443, HashOnly = true },
            new PropStatRef { Family = "estate", Role = "aux", RefIndex = 14854, HashOnly = true },
        };

        /// <summary>How many apartment slots may be owned at the same time.</summary>
        private const int MaxApartments = 5;

        /// <summary>MP0 stat name -> live index on this build, resolved once per core process.</summary>
        private static readonly Dictionary<string, int> LiveIndexCache = new Dictionary<string, int>();

        private static PropFamily FamilyArg(Dictionary<string, object> a)
        {
            string key = Str(a, "family");
            PropFamily f = Families.FirstOrDefault(x => x.Key == key);
            if (f == null)
                throw new ArgumentException("Unknown property family '" + key + "'.");
            return f;
        }

        /// <summary>True when <paramref name="id"/> is a real catalog id for the family.</summary>
        private static bool IsValidId(PropFamily f, int id)
        {
            if (f.Ids != null)
                return Array.IndexOf(f.Ids, id) >= 0;
            return id >= f.IdFrom && id <= f.IdTo;
        }

        private static int FirstId(PropFamily f)
        {
            return f.Ids != null && f.Ids.Length > 0 ? f.Ids[0] : f.IdFrom;
        }

        private static string IdList(PropFamily f)
        {
            return f.Ids != null ? string.Join("/", f.Ids) : f.IdFrom + ".." + f.IdTo;
        }

        // ---- read ---------------------------------------------------------------------

        /// <summary>
        /// The multiplayer character the game is playing right now: freemode Global_1574928
        /// (func_89). Property stats are per character (MP0_ / MP1_), so writing the slot the
        /// player is NOT on succeeds on read-back yet never shows up in game. -1 = unknown.
        /// </summary>
        private int ActiveCharacterSlot()
        {
            try
            {
                ScriptGlobals globals = new ScriptGlobals(engine, Log);
                if (!globals.Locate())
                    return -1;
                int slot = ReadGlobalInt32(globals, 1574928);
                return slot >= 0 && slot <= 1 ? slot : -1;
            }
            catch (Exception ex)
            {
                Log("Property: active character read failed: " + ex.Message);
                return -1;
            }
        }

        /// <summary>
        /// Reads one character-stat index for one slot through the live-hash path: the hash is
        /// resolved through the game's index handler for that slot, so no stat name is needed.
        /// Used for the nameless property stats (mansion owner, mansion upgrades, estates).
        /// </summary>
        private bool TryReadHashStat(int statIndex, int slot, out int value)
        {
            value = 0;
            if (!engine.EnsureLiveHash(statIndex, slot, out uint hash))
                return false;
            return engine.TryGetIntByHash(hash, out value);
        }

        private Dictionary<string, object> PropOwners(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            int slot = (int)Num(a, "slot", -1);
            if (slot < 0)
                return Reply(false, "Choose Character 1 or Character 2 first.");

            // The ownership the player actually sees belongs to the character the game is on,
            // so read that one when it can be detected.
            int active = ActiveCharacterSlot();
            if (active >= 0 && active != slot)
            {
                Log("Property: the game is on character " + (active + 1) + "; reading character " + (active + 1) +
                    " instead of the selected " + (slot + 1) + ".");
                slot = active;
            }

            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            foreach (PropFamily f in Families)
            {
                bool ok;
                int id, value = 0, extra = 0;

                if (f.Owner == null)
                {
                    // Hash-only family (the mansion): the stat is an owned flag, not a catalog
                    // id, so the UI sees the fixed mirror id (129) when the flag is set.
                    ok = TryReadHashStat(f.OwnerIndex, slot, out int raw);
                    Log(f.Key + ": raw stat[" + f.OwnerIndex + "] = " + (ok ? raw.ToString() : "unreadable") + ".");
                    id = ok && raw == f.OwnedValue && f.OwnedValue != 0 ? f.IdFrom : 0;
                }
                else
                {
                    ok = engine.TryGetInt("MP" + slot + "_" + f.Owner, out id);
                    engine.TryGetInt("MP" + slot + "_" + f.Value, out value);
                    engine.TryGetInt("MP" + slot + "_" + f.OwnerExtra, out extra);
                }

                Dictionary<string, object> row = new Dictionary<string, object>
                {
                    { "family", f.Key },
                    { "label", f.Label },
                    { "id", id },
                    { "value", value },
                    { "id2", extra },
                    { "ok", ok },
                    { "idvalid", ok && (id == 0 || (f.Owner == null ? id == f.IdFrom : IsValidId(f, id))) },
                    { "range", f.IdFrom + ".." + f.IdTo }
                };
                if (f.Ids != null)
                    row["ids"] = f.Ids.ToList();
                if (f.Edits != null)
                {
                    List<int> ups = new List<int>();
                    List<string> names = new List<string>();
                    foreach (PropEdit e in f.Edits)
                    {
                        ups.Add(engine.TryGetInt("MP" + slot + "_" + e.Stat, out int u) ? u : 0);
                        names.Add(e.Stat);
                    }
                    row["upgrades"] = ups;
                    row["edit_names"] = names;
                }
                else if (f.Upgrades != null)
                {
                    List<int> ups = new List<int>();
                    List<string> names = new List<string>();
                    foreach (string up in f.Upgrades)
                    {
                        ups.Add(engine.TryGetInt("MP" + slot + "_" + up, out int u) ? u : 0);
                        names.Add(up);
                    }
                    row["upgrades"] = ups;
                    row["edit_names"] = names;
                }
                if (f.UpgradeIndexes != null)
                {
                    List<int> ups = new List<int>();
                    List<string> names = new List<string>();
                    foreach (int idx in f.UpgradeIndexes)
                    {
                        ups.Add(TryReadHashStat(idx, slot, out int u) ? u : 0);
                        names.Add("stat[" + idx + "]");
                    }
                    row["upgrades"] = ups;
                    row["edit_names"] = names;
                }
                rows.Add(row);
            }

            Dictionary<string, object> reply = Reply(true, Families.Length + " property families read.");
            reply["rows"] = rows;
            reply["slot"] = slot;
            reply["active"] = active;
            reply["session"] = SessionProperty(slot);
            return reply;
        }

        /// <summary>
        /// The session mirror of property ownership: Global_1845298[pid /*881*/].f_260[].
        /// The game loads the ownership stats into this array when a freemode session starts,
        /// and keeps the home property id (the interior the player joins) at f_260.f_39.
        /// Same script globals the vehicle editor already reads, so these are advisory only.
        /// </summary>
        private Dictionary<string, object> SessionProperty(int slot)
        {
            Dictionary<string, object> session = new Dictionary<string, object>();
            try
            {
                if (roster == null)
                    roster = new PlayerRoster(engine, Log);

                int pid = roster.ReadLocalIndex();
                session["pid"] = pid;
                if (pid < 0 || pid > 31)
                    return session;

                ScriptGlobals globals = new ScriptGlobals(engine, Log);
                if (!globals.Locate())
                {
                    session["note"] = "The script globals were not found in the game memory.";
                    return session;
                }

                // f_260 at dword offset 260 in the per-player struct (stride 881 qwords),
                // f_260.f_39 = the home / current property id.
                long baseGlobal = 1845298L + (long)pid * 881L;
                int current = ReadGlobalInt32(globals, (int)(baseGlobal + 260 + 39));
                session["current"] = current;

                // f_260[k] owned-business ids (catalog ids; -1 / 0 when none).
                byte[] raw = engine.ReadGameMemory(globals.Address((int)baseGlobal + 260), 32 * 8);
                if (raw != null && raw.Length >= 32 * 8)
                {
                    List<Dictionary<string, object>> owned = new List<Dictionary<string, object>>();
                    for (int k = 0; k < 32; k++)
                        owned.Add(new Dictionary<string, object> { { "slot", k }, { "id", BitConverter.ToInt32(raw, k * 8) } });
                    session["owned"] = owned;
                }
            }
            catch (Exception ex)
            {
                Log("Property session read: " + ex.Message);
            }
            return session;
        }

        /// <summary>One int32 (the low half of one 64-bit script global).</summary>
        private int ReadGlobalInt32(ScriptGlobals globals, int index)
        {
            ulong address = globals.Address(index);
            if (address == 0)
                return 0;
            byte[] raw = engine.ReadGameMemory(address, 4);
            return raw != null && raw.Length == 4 ? BitConverter.ToInt32(raw, 0) : 0;
        }

        // ---- write --------------------------------------------------------------------

        private Dictionary<string, object> PropUnlock(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            int slot = (int)Num(a, "slot", -1);
            if (slot < 0)
                return Reply(false, "Choose Character 1 or Character 2 first.");

            PropFamily f = FamilyArg(a);
            // The property id must not travel as "id": that key is the protocol request id and
            // the front end overwrites it, which made every individual unlock send the request
            // counter instead of the catalog id (rejected as invalid, so no edits were written).
            int id = (int)Num(a, "prop_id", (int)Num(a, "id"));
            bool clear = Bool(a, "clear");
            bool maxRequested = Bool(a, "max");

            // Property stats exist once per character (MP0_ / MP1_). The game only reads the
            // stats of the character it is playing, so a write to the other slot looks fine on
            // read-back and does nothing in game. Detect the active character and use it.
            int active = ActiveCharacterSlot();
            if (active >= 0 && active != slot)
            {
                Log("Property: the game is on character " + (active + 1) + "; writing character " + (active + 1) +
                    " instead of the selected " + (slot + 1) + ".");
                slot = active;
            }
            // RunOption re-reads the slot from the args: rewrite it so the writes inside the
            // operation really target the character the game is playing.
            a["slot"] = slot;

            // Log every request before validating: when the UI sends something unexpected this is
            // the only record of what actually arrived at the core.
            Log("Property write request: family='" + f.Key + "', id=" + id + ", clear=" + clear +
                ", max=" + maxRequested + ", slot=" + slot + ", range=" + IdList(f) + ".");

            // A clear only writes 0, so the id is irrelevant and a stale id must not block it.
            if (!clear && !IsValidId(f, id))
            {
                Log("Property write rejected: id " + id + " is not a valid id for family '" + f.Key + "' (" + IdList(f) + ").");
                return Reply(false, f.Label + ": id " + id + " is not valid for this family (valid: " + IdList(f) + "). Nothing was written.");
            }
            if (clear)
                id = FirstId(f);

            // Hash-only families store an owned flag in the stat, not the catalog id: the UI
            // selects id 129, the stat receives exactly OwnedValue (1 for the mansion).
            int target = clear ? 0 : (f.Owner == null && f.OwnedValue != 0 ? f.OwnedValue : id);
            bool maxed = !clear && maxRequested;

            // The hash-only family's writes are resolved up front: if the game's index handler
            // cannot produce the live hash, nothing must be attempted.
            uint ownerHash = 0;
            Dictionary<int, uint> upgradeHashes = new Dictionary<int, uint>();
            if (f.Owner == null)
            {
                if (!engine.EnsureLiveHash(f.OwnerIndex, slot, out ownerHash))
                {
                    Log("Property write rejected: the live hash of stat index " + f.OwnerIndex + " could not be resolved (index handler unavailable). Nothing was written.");
                    return Reply(false, f.Label + ": the live hash of stat index " + f.OwnerIndex +
                        " could not be resolved on this build. Nothing was written.");
                }
                if (maxed && f.UpgradeIndexes != null)
                    foreach (int idx in f.UpgradeIndexes)
                        upgradeHashes[idx] = engine.EnsureLiveHash(idx, slot, out uint uh) ? uh : 0;
            }

            // The apartment cap: at most MaxApartments owned apartment slots at the same time.
            if (f.Apartment && !clear)
            {
                int owned = 0;
                foreach (PropFamily x in Families)
                {
                    if (!x.Apartment)
                        continue;
                    if (engine.TryGetInt("MP" + slot + "_" + x.Owner, out int cur) && cur != 0)
                        owned++;
                }
                // Re-unlocking a slot the character already owns does not add another one.
                if (engine.TryGetInt("MP" + slot + "_" + f.Owner, out int self) && self != 0)
                    owned--;
                if (owned >= MaxApartments)
                    return Reply(false, "Maximum " + MaxApartments + " apartments on this build: this character already owns " + owned +
                        ". Clear one of the apartment slots first.");
            }

            string title = (clear ? "Clear " : maxed ? "Unlock (full) " : "Unlock ") + f.Label;

            Dictionary<string, object> reply = RunOption(title, a, new[] { HandlerKeys.StatSetInt },
                new[] { HandlerKeys.StatGetInt, HandlerKeys.StatSave },
                ctx =>
                {
                    OptionResult result = new OptionResult();
                    long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;

                    // Hash-only family (the mansion): the ownership stat is written by live
                    // hash; the ten upgrade satellites go to 2 (= the value the purchase
                    // menus leave, verified live on the rich account).
                    if (f.Owner == null)
                    {
                        ctx.WriteIntByHash(result, ownerHash, target, "stat[" + f.OwnerIndex + "] '" + f.Key + "' owner");
                        if (maxed && f.UpgradeIndexes != null)
                            foreach (int idx in f.UpgradeIndexes)
                                ctx.WriteIntByHash(result, upgradeHashes.TryGetValue(idx, out uint uh) ? uh : 0, 2,
                                    "stat[" + idx + "] '" + f.Key + "' upgrade");
                        ctx.SaveIfRequested(result);
                        return result;
                    }

                    // The purchase writes the ownership id, the deed satellite stats and one or
                    // two purchase dates. A cleared family only gets 0 in the ownership stat.
                    ctx.WriteInt(result, ctx.CharacterStat(f.Owner), target);
                    if (!string.IsNullOrEmpty(f.OwnerExtra))
                        ctx.WriteInt(result, ctx.CharacterStat(f.OwnerExtra), target);
                    if (!string.IsNullOrEmpty(f.Value) && !clear)
                        ctx.WriteInt(result, ctx.CharacterStat(f.Value), 0);
                    if (!string.IsNullOrEmpty(f.Time) && !clear)
                        ctx.WriteInt(result, ctx.CharacterStat(f.Time), (int)now);
                    if (!string.IsNullOrEmpty(f.TimeExtra) && !clear)
                        ctx.WriteInt(result, ctx.CharacterStat(f.TimeExtra), (int)now);

                    // "Full edits": write the same decor/name/personnel/upgrade values the
                    // rich reference account carries (or, for families without explicit
                    // values, the purchase menus' enabled value 1).
                    if (maxed)
                    {
                        if (f.Edits != null)
                            foreach (PropEdit e in f.Edits)
                                ctx.WriteInt(result, ctx.CharacterStat(e.Stat), e.Value);
                        else if (f.Upgrades != null)
                            foreach (string up in f.Upgrades)
                                ctx.WriteInt(result, ctx.CharacterStat(up), 1);
                    }

                    ctx.SaveIfRequested(result);
                    return result;
                }, true, true);

            reply["family"] = f.Key;
            reply["id"] = target;
            reply["slot"] = slot;
            reply["active"] = active;

            // Always read the ownership stat back, whatever the toolbar Verify toggle says.
            // The game resolves this stat through _GET_STAT_HASH_FOR_CHARACTER_STAT, which is
            // the same joaat(name) the engine writes, so a mismatch here means the write never
            // reached the console - not that the game rejected the value.
            try
            {
                int readback;
                string stat;
                bool read;
                if (f.Owner == null)
                {
                    // Hash-only family: read back through the live hash. Note the handler may
                    // resolve the hash for a slot the game is not playing - the value then
                    // exists but the game ignores it, exactly like a named-st write.
                    read = engine.TryGetIntByHash(ownerHash, out readback);
                    stat = "stat[" + f.OwnerIndex + "] (live hash)";
                }
                else
                {
                    read = engine.TryGetInt("MP" + slot + "_" + f.Owner, out readback);
                    stat = "MP" + slot + "_" + f.Owner;
                }

                if (read)
                {
                    reply["readback"] = readback;
                    reply["verified"] = readback == target;
                    if (maxed && f.UpgradeIndexes != null)
                    {
                        List<int> ups = new List<int>();
                        foreach (int idx in f.UpgradeIndexes)
                            ups.Add(TryReadHashStat(idx, slot, out int u) ? u : 0);
                        reply["upgrades_readback"] = ups;
                    }
                    if (maxed && f.Edits != null)
                    {
                        List<int> ups = new List<int>();
                        foreach (PropEdit e in f.Edits)
                            ups.Add(engine.TryGetInt("MP" + slot + "_" + e.Stat, out int u) ? u : 0);
                        reply["upgrades_readback"] = ups;
                    }
                    else if (maxed && f.Upgrades != null)
                    {
                        List<int> ups = new List<int>();
                        foreach (string up in f.Upgrades)
                            ups.Add(engine.TryGetInt("MP" + slot + "_" + up, out int u) ? u : 0);
                        reply["upgrades_readback"] = ups;
                    }

                    Log($"Property read-back: {stat} = {readback} (expected {target}).");
                    if (readback != target)
                    {
                        reply["ok"] = false;
                        reply["msg"] = title + ": the write did not land - " + stat + " still reads " + readback +
                            " (expected " + target + "). Check the console connection and the character slot.";
                    }
                    else
                    {
                        reply["msg"] = title + ": applied, " + stat + " reads " + readback + ".";
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Property read-back failed: " + ex.Message);
            }
            return reply;
        }

        /// <summary>
        /// Unlocks every property family in one run: each family's ownership stat gets its
        /// verified catalog id (the same id the rich reference account carries), or the owned
        /// flag for the hash-only mansion. No value/price stat is ever written, so the unlock
        /// spends no money. The apartment cap is deliberately bypassed here: the reference
        /// account owns ten apartment slots at once.
        /// </summary>
        private Dictionary<string, object> PropUnlockAll(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");
            int slot = (int)Num(a, "slot", -1);
            if (slot < 0)
                return Reply(false, "Choose Character 1 or Character 2 first.");

            bool maxed = Bool(a, "max");

            // Property stats are per character: unlock the one the game is playing.
            int active = ActiveCharacterSlot();
            if (active >= 0 && active != slot)
            {
                Log("Property: the game is on character " + (active + 1) + "; unlocking character " + (active + 1) +
                    " instead of the selected " + (slot + 1) + ".");
                slot = active;
            }
            a["slot"] = slot;

            Log("Property unlock-all request: max=" + maxed + ", slot=" + slot + ", families=" + Families.Length + ".");

            // Resolve every hash-only index up front. A hash that cannot be resolved skips that
            // stat (never writes 0), so a broken handler can never clear a property.
            Dictionary<int, uint> ownerHashes = new Dictionary<int, uint>();
            Dictionary<int, uint> upgradeHashes = new Dictionary<int, uint>();
            foreach (PropFamily f in Families)
            {
                if (f.Owner != null)
                    continue;
                ownerHashes[f.OwnerIndex] = engine.EnsureLiveHash(f.OwnerIndex, slot, out uint oh) ? oh : 0;
                if (maxed && f.UpgradeIndexes != null)
                    foreach (int idx in f.UpgradeIndexes)
                        upgradeHashes[idx] = engine.EnsureLiveHash(idx, slot, out uint uh) ? uh : 0;
            }

            Dictionary<string, object> reply = RunOption("Unlock all properties", a, new[] { HandlerKeys.StatSetInt },
                new[] { HandlerKeys.StatGetInt, HandlerKeys.StatSave },
                ctx =>
                {
                    OptionResult result = new OptionResult();
                    long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
                    int done = 0;
                    foreach (PropFamily f in Families)
                    {
                        ctx.Tick(done++, Families.Length);
                        int target = f.Owner == null && f.OwnedValue != 0 ? f.OwnedValue : f.UnlockId;

                        // Hash-only family (the mansion): ownership is an owned flag, not a
                        // catalog id; the upgrade satellites go to 2 (= the purchase value).
                        if (f.Owner == null)
                        {
                            ctx.WriteIntByHash(result, ownerHashes.TryGetValue(f.OwnerIndex, out uint oh) ? oh : 0, target,
                                "'" + f.Key + "' owner");
                            if (maxed && f.UpgradeIndexes != null)
                                foreach (int idx in f.UpgradeIndexes)
                                    ctx.WriteIntByHash(result, upgradeHashes.TryGetValue(idx, out uint uh) ? uh : 0, 2,
                                        "'" + f.Key + "' upgrade");
                            continue;
                        }

                        ctx.WriteInt(result, ctx.CharacterStat(f.Owner), target);
                        if (!string.IsNullOrEmpty(f.OwnerExtra))
                            ctx.WriteInt(result, ctx.CharacterStat(f.OwnerExtra), target);
                        // The deed value is the purchase-price satellite. Leave it neutral:
                        // the unlock spends no money.
                        if (!string.IsNullOrEmpty(f.Value))
                            ctx.WriteInt(result, ctx.CharacterStat(f.Value), 0);
                        if (!string.IsNullOrEmpty(f.Time))
                            ctx.WriteInt(result, ctx.CharacterStat(f.Time), (int)now);
                        if (!string.IsNullOrEmpty(f.TimeExtra))
                            ctx.WriteInt(result, ctx.CharacterStat(f.TimeExtra), (int)now);
                        if (maxed)
                        {
                            if (f.Edits != null)
                                foreach (PropEdit e in f.Edits)
                                    ctx.WriteInt(result, ctx.CharacterStat(e.Stat), e.Value);
                            else if (f.Upgrades != null)
                                foreach (string up in f.Upgrades)
                                    ctx.WriteInt(result, ctx.CharacterStat(up), 1);
                        }
                    }
                    ctx.SaveIfRequested(result);
                    return result;
                }, true, true);

            reply["slot"] = slot;
            reply["active"] = active;
            reply["max"] = maxed;

            // Read every ownership stat back and report the families that did not land.
            List<Dictionary<string, object>> families = new List<Dictionary<string, object>>();
            List<string> failed = new List<string>();
            foreach (PropFamily f in Families)
            {
                int target = f.Owner == null && f.OwnedValue != 0 ? f.OwnedValue : f.UnlockId;
                bool read;
                int readback = 0;
                if (f.Owner == null)
                {
                    uint hash = ownerHashes.TryGetValue(f.OwnerIndex, out uint oh) ? oh : 0;
                    read = hash != 0 && engine.TryGetIntByHash(hash, out readback);
                }
                else
                {
                    read = engine.TryGetInt("MP" + slot + "_" + f.Owner, out readback);
                }

                // When full edits were requested, verify every decor/name/upgrade stat too.
                List<int> editsRead = null;
                bool editsOk = true;
                if (maxed)
                {
                    if (f.Edits != null)
                    {
                        editsRead = new List<int>();
                        foreach (PropEdit e in f.Edits)
                        {
                            bool r = engine.TryGetInt("MP" + slot + "_" + e.Stat, out int v);
                            editsRead.Add(r ? v : -1);
                            if (!r || v != e.Value)
                                editsOk = false;
                        }
                    }
                    else if (f.Upgrades != null)
                    {
                        editsRead = new List<int>();
                        foreach (string up in f.Upgrades)
                        {
                            bool r = engine.TryGetInt("MP" + slot + "_" + up, out int v);
                            editsRead.Add(r ? v : -1);
                            if (!r || v != 1)
                                editsOk = false;
                        }
                    }
                }

                bool ok = read && readback == target && editsOk;
                if (!ok)
                    failed.Add(f.Key);

                Dictionary<string, object> row = new Dictionary<string, object>
                {
                    { "family", f.Key },
                    { "label", f.Label },
                    { "id", f.UnlockId },
                    { "target", target },
                    { "readback", read ? readback : -1 },
                    { "ok", ok }
                };
                if (editsRead != null)
                    row["edits_readback"] = editsRead;
                families.Add(row);
            }
            reply["families"] = families;
            reply["failed_families"] = failed;

            if (failed.Count > 0)
            {
                reply["ok"] = false;
                reply["msg"] = "Unlock all properties: " + (Families.Length - failed.Count) + "/" + Families.Length +
                    " families applied on character " + (slot + 1) + ". Not confirmed: " + string.Join(", ", failed) + ".";
            }
            else
            {
                reply["msg"] = "Unlock all properties: all " + Families.Length + " families applied on character " + (slot + 1) + ".";
            }
            return reply;
        }

        // ---- index dump ---------------------------------------------------------------

        /// <summary>
        /// The game's own character-stat table (Global_2826809 in the 1.73 scripts). Every
        /// entry is 3 qwords: [0] = MP0 hash, [1] = MP1 hash, [2] unused. The entry index is
        /// the value the scripts pass to _GET_STAT_HASH_FOR_CHARACTER_STAT (func_26276), so it
        /// is the "stat index" for this build. The table is located by its content, because
        /// the global index changes between builds.
        /// </summary>
        private sealed class StatTable
        {
            public bool Found;
            public string Where = "";
            public int Stride = 3;
            public int BaseGlobal;
            public int EntryCount;
            public readonly Dictionary<uint, int> Mp0 = new Dictionary<uint, int>();
            public readonly Dictionary<uint, int> Mp1 = new Dictionary<uint, int>();

            public bool HasMp0(string name) { return Mp0.ContainsKey(JenkinsHash.Joaat(name)); }
            public bool HasMp1(string name) { return Mp1.ContainsKey(JenkinsHash.Joaat(name)); }

            public bool TryGetEntry(string mp0Name, out int index)
            {
                index = -1;
                return Found && Mp0.TryGetValue(JenkinsHash.Joaat(mp0Name), out index);
            }
        }

        private StatTable LocateStatTable()
        {
            StatTable table = new StatTable();
            try
            {
                ScriptGlobals globals = new ScriptGlobals(engine, Log);
                if (!globals.Locate())
                {
                    table.Where = "script globals not located";
                    return table;
                }

                uint h0 = JenkinsHash.Joaat("MP0_prop_office");
                uint h1 = JenkinsHash.Joaat("MP1_prop_office");
                uint h2 = JenkinsHash.Joaat("MP0_prop_office_value");
                uint h3 = JenkinsHash.Joaat("MP1_prop_office_value");

                // The 1.73 table lives in block 10; the 1.57 global index is close to it.
                // Scan the likely blocks first, then the neighbours.
                int[] order = { 10, 9, 11, 8, 12, 7, 13, 6, 14, 5, 15, 4, 16, 3, 17, 2, 18, 1, 19, 0 };
                foreach (int block in order)
                {
                    if (!globals.HasBlock(block))
                        continue;

                    ulong blockAddress = globals.BlockAddress(block);
                    Log("Property dump: scanning script-global block " + block + " for the stat table...");
                    for (int offset = 0; offset < ScriptGlobals.BlockBytes; offset += 0x10000)
                    {
                        int length = Math.Min(0x10000, ScriptGlobals.BlockBytes - offset);
                        byte[] buffer = engine.ReadGameMemory(blockAddress + (ulong)offset, length);
                        if (buffer == null || buffer.Length < 40)
                            continue;

                        for (int i = 0; i + 40 <= buffer.Length; i += 8)
                        {
                            if ((uint)BitConverter.ToUInt64(buffer, i) != h0)
                                continue;
                            if ((uint)BitConverter.ToUInt64(buffer, i + 8) != h1)
                                continue;

                            int stride = 0;
                            if (i + 40 <= buffer.Length &&
                                (uint)BitConverter.ToUInt64(buffer, i + 24) == h2 &&
                                (uint)BitConverter.ToUInt64(buffer, i + 32) == h3)
                                stride = 3;
                            else if (i + 24 <= buffer.Length &&
                                     (uint)BitConverter.ToUInt64(buffer, i + 16) == h2 &&
                                     (uint)BitConverter.ToUInt64(buffer, i + 24) == h3)
                                stride = 2;
                            if (stride == 0)
                                continue;

                            int anchorGlobal = block * ScriptGlobals.BlockQwords + (offset + i) / 8;
                            table.Found = true;
                            table.Stride = stride;
                            table.BaseGlobal = anchorGlobal - 3230 * stride;
                            table.Where = $"entry 3230 at 0x{blockAddress + (ulong)offset + (ulong)i:X} (block {block})";
                            LoadStatTable(globals, table);
                            Log("Property dump: stat table found, " + table.Where + ", " + table.EntryCount + " entries.");
                            return table;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                table.Found = false;
                table.Where = "scan failed: " + ex.Message;
                Log("Property dump: stat table scan failed: " + ex.Message);
            }

            if (!table.Found && string.IsNullOrEmpty(table.Where))
                table.Where = "not found in the script-global blocks";
            return table;
        }

        private void LoadStatTable(ScriptGlobals globals, StatTable table)
        {
            const int MaxEntries = 13300;
            int qwords = MaxEntries * table.Stride;
            byte[] all = new byte[qwords * 8];
            int done = 0;

            while (done < qwords)
            {
                int index = table.BaseGlobal + done;
                if (index < 0)
                    break;

                int block = index >> ScriptGlobals.BlockShift;
                if (!globals.HasBlock(block))
                    break;

                int blockEnd = (block + 1) * ScriptGlobals.BlockQwords;
                int available = blockEnd - index;
                int take = Math.Min(qwords - done, Math.Min(available, 0x2000));   // 64 KiB
                ulong address = globals.Address(index);
                if (address == 0 || take <= 0)
                    break;

                byte[] buffer = engine.ReadGameMemory(address, take * 8);
                if (buffer == null || buffer.Length < take * 8)
                    break;

                Buffer.BlockCopy(buffer, 0, all, done * 8, take * 8);
                done += take;
            }

            int entries = done / table.Stride;
            table.EntryCount = entries;
            for (int i = 0; i < entries; i++)
            {
                int at = i * table.Stride * 8;
                uint a = (uint)BitConverter.ToUInt64(all, at);
                uint b = (uint)BitConverter.ToUInt64(all, at + 8);
                if (a != 0 && !table.Mp0.ContainsKey(a))
                    table.Mp0[a] = i;
                if (b != 0 && !table.Mp1.ContainsKey(b))
                    table.Mp1[b] = i;
            }
        }

        /// <summary>
        /// Whether a nonzero ownership stat value is a real catalog id for that family.
        /// Families without a known catalog mapping (bunker, ...) return true: the dump
        /// must not call a value invalid when the mapping is not established.
        /// </summary>
        private static bool OwnerIdLooksValid(string family, int id)
        {
            switch (family)
            {
                case "house":
                case "multi1": case "multi2": case "multi3": case "multi4": case "multi5":
                case "multi6": case "multi7": case "multi8": case "multi9":
                    return id >= 1 && id <= 85;
                case "office": return id >= 87 && id <= 90;
                case "clubhouse": return id >= 91 && id <= 102;
                case "offgar1": return id == 103 || id == 106 || id == 109 || id == 112;
                case "offgar2": return id == 104 || id == 107 || id == 110 || id == 113;
                case "offgar3": return id == 105 || id == 108 || id == 111 || id == 114;
                case "iewarehouse": return id == 115;
                case "hangar": return id == 116;
                case "facility": return id == 117;
                case "nightclub": return id == 118;
                case "nclubgar1": return id == 119;
                case "nclubgar2": return id == 120;
                case "nclubgar3": return id == 121;
                case "arenagar1": return id == 122;
                case "arenagar2": return id == 123;
                case "arenagar3": return id == 124;
                case "casino": return id == 125;
                case "arcade": return id == 126;
                case "autoshop": return id == 127;
                case "newer": return id == 128;
                // The mansion ownership stat is an owned flag (exactly 1); the UI reports the
                // fixed mirror id 129 for it.
                case "mansion": return id == 129;
                default: return true;
            }
        }

        /// <summary>Roles whose value is a property catalog id rather than a flag/count.</summary>
        private static bool IsIdRole(string role)
        {
            return role == "owner" || role == "garage" || role == "security_office_gar";
        }

        private static string FamilyLabel(string key)
        {
            PropFamily family = Families.FirstOrDefault(x => x.Key == key);
            if (family != null)
                return family.Label;
            switch (key)
            {
                case "hangar": return "Hangar";
                case "facility": return "Facility (Doomsday bunker)";
                case "bunker": return "Bunker / business hub";
                case "nightclub": return "Nightclub";
                case "nclubgar1": return "Nightclub garage 1";
                case "nclubgar2": return "Nightclub garage 2";
                case "nclubgar3": return "Nightclub garage 3";
                case "arenagar1": return "Arena garage 1";
                case "arenagar2": return "Arena garage 2";
                case "arenagar3": return "Arena garage 3";
                case "casino": return "Casino penthouse / garage";
                case "arcade": return "Arcade";
                case "autoshop": return "Auto shop";
                case "newer": return "Newer than 1.57 (expected absent)";
                case "estate": return "Estate (nameless aux stats, game-managed)";
                default: return key;
            }
        }

        /// <summary>
        /// Finds the live index of a stat by asking the game's handler for the hash at the
        /// 1.73 reference index and, when it does not match, scanning a small window around
        /// it (stats added after 1.57 shift by a few entries). -1 = absent on this build.
        /// </summary>
        private int ResolveLiveIndex(string mp0Name, int refIndex)
        {
            // The index -> entry mapping is identical for both characters; the handler just
            // returns the hash of the requested character slot. Always ask for slot 0 and
            // compare against the MP0 name, otherwise character 2 would never match.
            uint want = JenkinsHash.Joaat(mp0Name);
            if (LiveIndexCache.TryGetValue(mp0Name, out int cached))
                return cached;

            int found = -1;
            if (engine.TryGetStatHash(0, refIndex, 0, out uint hash) && hash == want)
                found = refIndex;
            else
            {
                const int window = 64;
                for (int d = 1; d <= window && found < 0; d++)
                {
                    if (engine.TryGetStatHash(0, refIndex + d, 0, out hash) && hash == want)
                        found = refIndex + d;
                    else if (refIndex - d >= 0 && engine.TryGetStatHash(0, refIndex - d, 0, out hash) && hash == want)
                        found = refIndex - d;
                }
            }

            // Cache per process: the index is fixed for this build, so a second dump is
            // instant instead of repeating ~400 RPC round trips.
            LiveIndexCache[mp0Name] = found;
            return found;
        }

        private Dictionary<string, object> PropDump(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");

            int slot = (int)Num(a, "slot", -1);
            int active = ActiveCharacterSlot();
            if (active >= 0)
                slot = active;
            if (slot < 0)
                slot = 0;

            Log("Property dump: reading " + DumpStats.Length + " property stats for character " + (slot + 1) + ".");

            // The live index is resolvable through the game's own handler even on builds where
            // the script native is not registered. Prefer it: it is authoritative and does not
            // depend on the 1.73 reference indices or on scanning the script globals.
            bool liveHandler = engine.IsAvailable(HandlerKeys.StatHashForChar);
            StatTable table = liveHandler ? new StatTable() : LocateStatTable();
            StringBuilder text = new StringBuilder();
            text.AppendLine("ARISE - RTM  PROPERTY STAT INDEX DUMP");
            text.AppendLine("Game: GTA V " + patch + "  " + titleId + "  PID " + gamePid);
            text.AppendLine("Character: " + (slot + 1) + " (MP" + slot + ")" +
                (active >= 0 ? " - detected as the character the game is playing" : " - active character not detected, using the selected slot"));
            text.AppendLine("Generated: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            text.AppendLine();

            if (liveHandler)
            {
                text.AppendLine("Live stat index source: FOUND (game handler _GET_STAT_HASH_FOR_CHARACTER_STAT");
                text.AppendLine("at 0xACF480). The LIVE column is the real index on this exact build; REF is");
                text.AppendLine("the 1.73 reference index. When they differ, use LIVE.");
            }
            else if (table.Found)
            {
                text.AppendLine("Live stat table: FOUND at " + table.Where + ".");
                text.AppendLine("  " + table.EntryCount + " entries, " + table.Stride + " qwords per entry.");
                text.AppendLine("  LIVE = the entry index on this exact build (the value the game passes to");
                text.AppendLine("  _GET_STAT_HASH_FOR_CHARACTER_STAT). REF = the same stat in the 1.73");
                text.AppendLine("  reference table; when they differ, use LIVE.");
            }
            else
            {
                text.AppendLine("Live stat table: NOT FOUND (" + table.Where + ").");
                text.AppendLine("  The LIVE column is unknown; REF is the 1.73 reference index and can be");
                text.AppendLine("  wrong for any stat added after 1.57. The HASH column is always exact.");
            }

            text.AppendLine();
            text.AppendLine("The tool writes stats by name -> joaat hash (STAT_SET_INT), so the HASH is");
            text.AppendLine("the value that actually matters. MP0/MP1 columns are the live stat values");
            text.AppendLine("(n/a = the game did not accept the stat name on this build).");
            text.AppendLine("Rows marked \"(name unknown, index N)\" have no stat name in the local table:");
            text.AppendLine("their hash is resolved live through the game's index handler, so the printed");
            text.AppendLine("hash is exact. The [estate] rows are game-managed aux stats the game itself");
            text.AppendLine("wrote - the tool only reads them, no unlocker touches them.");
            text.AppendLine("A nonzero ownership value marked <-- INVALID is not a real catalog id for");
            text.AppendLine("that family, so the game does not actually own that property.");
            text.AppendLine();

            string header = string.Format("{0,-11} {1,-15} {2,-34} {3,6} {4,7}  {5,-10} {6,8} {7,8}",
                "FAMILY", "ROLE", "STAT NAME", "REF", "LIVE", "HASH", "MP0", "MP1");
            text.AppendLine(header);
            text.AppendLine(new string('-', header.Length));

            int exist0 = 0, exist1 = 0, matched = 0, invalid = 0;
            string lastFamily = null;
            foreach (PropStatRef stat in DumpStats)
            {
                if (stat.Family != lastFamily)
                {
                    if (lastFamily != null)
                        text.AppendLine();
                    text.AppendLine("[" + stat.Family + "] " + FamilyLabel(stat.Family));
                    lastFamily = stat.Family;
                }

                string mp1Name = null;
                int live = -1;
                bool ok0, ok1;
                int value0 = 0, value1 = 0;

                if (stat.HashOnly)
                {
                    // Nameless stat: the index handler answers for the index directly, so the
                    // hash and the MP0/MP1 values come back live without any stat name.
                    live = liveHandler ? stat.RefIndex : -1;
                    uint hash0 = 0, hash1 = 0;
                    if (liveHandler)
                    {
                        ok0 = engine.EnsureLiveHash(stat.RefIndex, 0, out hash0) && engine.TryGetIntByHash(hash0, out value0);
                        ok1 = engine.EnsureLiveHash(stat.RefIndex, 1, out hash1) && engine.TryGetIntByHash(hash1, out value1);
                    }
                    else
                    {
                        ok0 = ok1 = false;
                    }

                    if (ok0) exist0++;
                    if (ok1) exist1++;
                    if (live >= 0) matched++;

                    text.AppendLine(string.Format("{0,-11} {1,-15} {2,-34} {3,6} {4,7}  {5,-10} {6,8} {7,8}",
                        stat.Family,
                        stat.Role,
                        "(name unknown, index " + stat.RefIndex + ")",
                        stat.RefIndex,
                        live >= 0 ? live.ToString() : "absent",
                        hash0 != 0 ? "0x" + hash0.ToString("X8") : "n/a",
                        ok0 ? value0.ToString() : "n/a",
                        ok1 ? value1.ToString() : "n/a"));
                    continue;
                }

                mp1Name = "MP1_" + stat.Mp0.Substring(4);

                if (liveHandler)
                {
                    live = ResolveLiveIndex(stat.Mp0, stat.RefIndex);
                    ok0 = engine.TryGetInt(stat.Mp0, out value0);
                    ok1 = engine.TryGetInt(mp1Name, out value1);
                }
                else if (table.Found)
                {
                    table.TryGetEntry(stat.Mp0, out live);
                    ok0 = table.HasMp0(stat.Mp0);
                    ok1 = table.HasMp1(mp1Name);
                    if (ok0)
                        engine.TryGetInt(stat.Mp0, out value0);
                    if (ok1)
                        engine.TryGetInt(mp1Name, out value1);
                }
                else
                {
                    ok0 = engine.TryGetInt(stat.Mp0, out value0);
                    ok1 = engine.TryGetInt(mp1Name, out value1);
                }

                if (ok0) exist0++;
                if (ok1) exist1++;
                if (live >= 0) matched++;

                string warn = "";
                if (IsIdRole(stat.Role))
                {
                    if (ok0 && value0 != 0 && !OwnerIdLooksValid(stat.Family, value0))
                    {
                        warn += "  <-- INVALID MP0 id";
                        invalid++;
                    }
                    if (ok1 && value1 != 0 && !OwnerIdLooksValid(stat.Family, value1))
                    {
                        warn += "  <-- INVALID MP1 id";
                        invalid++;
                    }
                }

                text.AppendLine(string.Format("{0,-11} {1,-15} {2,-34} {3,6} {4,7}  {5,-10} {6,8} {7,8}",
                    stat.Family,
                    stat.Role,
                    stat.Mp0,
                    stat.RefIndex >= 0 ? stat.RefIndex.ToString() : "-",
                    live >= 0 ? live.ToString() : (liveHandler || table.Found ? "absent" : "?"),
                    "0x" + JenkinsHash.Joaat(stat.Mp0).ToString("X8"),
                    ok0 ? value0.ToString() : "n/a",
                    ok1 ? value1.ToString() : "n/a") + warn);
            }

            text.AppendLine();
            text.AppendLine("SUMMARY");
            text.AppendLine("  " + DumpStats.Length + " property stats listed.");
            text.AppendLine("  MP0 readable: " + exist0 + ", MP1 readable: " + exist1 + ".");
            if (invalid > 0)
                text.AppendLine("  Invalid ownership ids: " + invalid + " (the game does not own those properties).");
            if (liveHandler || table.Found)
                text.AppendLine("  Matched to the live " + patch + " index: " + matched + ".");

            Dictionary<string, object> session = SessionProperty(slot);
            text.AppendLine();
            text.AppendLine("GAME SESSION MIRROR (Global_1845298[pid].f_260)");
            if (session.ContainsKey("pid"))
                text.AppendLine("  local player index: " + session["pid"]);
            if (session.ContainsKey("current"))
                text.AppendLine("  home property id: " + session["current"]);
            if (session.ContainsKey("note"))
                text.AppendLine("  " + session["note"]);
            if (session.ContainsKey("owned"))
            {
                foreach (Dictionary<string, object> owned in (List<Dictionary<string, object>>)session["owned"])
                {
                    int id = (int)owned["id"];
                    if (id > 0)
                        text.AppendLine("  f_260[" + owned["slot"] + "] = " + id);
                }
            }

            string dump = text.ToString();
            Dictionary<string, object> reply = Reply(true,
                "Property index dump: " + DumpStats.Length + " stats, " + exist0 + " readable on MP" + slot +
                (liveHandler ? ", live " + patch + " index resolved." : (table.Found ? ", live " + patch + " stat table found." : ", live stat table not found.")));
            reply["dump"] = dump;
            reply["slot"] = slot;
            reply["active"] = active;
            reply["table"] = liveHandler || table.Found;
            reply["count"] = DumpStats.Length;
            reply["where"] = liveHandler ? "game handler _GET_STAT_HASH_FOR_CHARACTER_STAT (0xACF480)" : table.Where;
            return reply;
        }
    }
}
