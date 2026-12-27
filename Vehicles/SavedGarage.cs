using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Arise_RTM
{
    /// <summary>
    /// The script-global block table of GTA V 1.57 (PS4).
    ///
    /// Every script global is addressed as
    ///   blocks[(index &gt;&gt; 18) &amp; 0x3F] + (index &amp; 0x3FFFF) * 8
    /// where blocks[] is the 64-entry pointer table at <see cref="BlockTableVa"/>.
    ///
    /// The table was located in the executable: the getter at RVA 0x1E26950 does
    ///   lea rdx, [rip + 0x1FE663A]     ; 0x420CFB8
    ///   add rax, [rdx + rcx*8]
    /// Reading the table is read-only; nothing in the game is executed.
    /// </summary>
    public sealed class ScriptGlobals
    {
        /// <summary>Image address (the "va" column in the dump, image base 0x400000) of the 64 block pointers.</summary>
        public const ulong BlockTableVa = 0x420CFB8;

        public const int BlockShift = 18;
        public const int BlockMask = 0x3FFFF;               // 262143
        public const int BlockQwords = BlockMask + 1;       // 262144 qwords = 2 MiB
        public const int BlockBytes = BlockQwords * 8;
        public const int MaxBlocks = 64;

        private readonly StatEngine engine;
        private readonly Action<string> log;
        private readonly ulong[] blocks = new ulong[MaxBlocks];

        public bool Located { get; private set; }
        public int BlockCount { get; private set; }

        public ScriptGlobals(StatEngine engine, Action<string> log)
        {
            this.engine = engine;
            this.log = log;
        }

        public bool Locate()
        {
            Located = false;
            BlockCount = 0;
            Array.Clear(blocks, 0, blocks.Length);

            if (engine == null)
                return false;

            // Profile may pin the table (PS5 1.11: heap-allocated block table, moves per session).
            // The pinned value is a live absolute address when it is above the image range.
            ulong tableVa = engine.Profile != null ? engine.Profile.ScriptGlobalsTableVa : 0;
            ulong table = tableVa == 0
                ? engine.GlobalAddress(BlockTableVa)
                : (tableVa >= 0x4000000000UL ? tableVa : engine.GlobalAddress(tableVa));
            byte[] raw = engine.ReadGameMemory(table, MaxBlocks * 8);
            if (raw == null || raw.Length < MaxBlocks * 8)
            {
                log($"Script globals: could not read the block table at 0x{table:X}.");
                return false;
            }

            StringBuilder used = new StringBuilder();
            for (int i = 0; i < MaxBlocks; i++)
            {
                ulong pointer = BitConverter.ToUInt64(raw, i * 8);
                if (pointer < 0x10000UL || pointer > 0x7FFFFFFFFFFFUL || (pointer & 7) != 0)
                    continue;

                // A real block is readable; this filters a table that was found at the wrong
                // address (for example, when the table itself has not been set up yet).
                byte[] probe;
                try { probe = engine.ReadGameMemory(pointer, 8); }
                catch { probe = null; }
                if (probe == null || probe.Length < 8)
                    continue;

                blocks[i] = pointer;
                BlockCount++;
                if (used.Length < 160)
                    used.Append(i).Append(' ');
            }

            Located = BlockCount > 0;
            log($"Script globals: block table 0x{table:X}, {BlockCount} block(s) in use " +
                $"[{used.ToString().Trim()}].");
            return Located;
        }

        public bool HasBlock(int blockIndex)
        {
            return blockIndex >= 0 && blockIndex < MaxBlocks && blocks[blockIndex] != 0;
        }

        public ulong BlockAddress(int blockIndex)
        {
            return HasBlock(blockIndex) ? blocks[blockIndex] : 0;
        }

        /// <summary>Absolute address of one 64-bit script global.</summary>
        public ulong Address(int index)
        {
            if (index < 0)
                return 0;

            int block = index >> BlockShift;
            if (!HasBlock(block))
                return 0;

            return blocks[block] + (ulong)(index & BlockMask) * 8;
        }

        // ---- typed access --------------------------------------------------------------
        // GTA script globals are 64-bit slots; the script compiler stores ints and floats in
        // the low 32 bits of a slot and vectors in three consecutive slots. These helpers
        // mirror the Lua ScriptGlobal(index):set_int()/set_float()/set_vector3() semantics.

        public bool TryReadInt(int index, out int value)
        {
            value = 0;
            ulong address = Address(index);
            if (address == 0)
                return false;
            byte[] raw = engine.ReadGameMemory(address, 4);
            if (raw == null || raw.Length < 4)
                return false;
            value = BitConverter.ToInt32(raw, 0);
            return true;
        }

        public int ReadInt(int index)
        {
            return TryReadInt(index, out int value) ? value : 0;
        }

        public bool TryReadFloat(int index, out float value)
        {
            value = 0f;
            ulong address = Address(index);
            if (address == 0)
                return false;
            byte[] raw = engine.ReadGameMemory(address, 4);
            if (raw == null || raw.Length < 4)
                return false;
            value = BitConverter.ToSingle(raw, 0);
            return true;
        }

        public float ReadFloat(int index)
        {
            return TryReadFloat(index, out float value) ? value : 0f;
        }

        public bool TryReadVector3(int index, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            ulong address = Address(index);
            if (address == 0)
                return false;
            byte[] raw = engine.ReadGameMemory(address, 12);
            if (raw == null || raw.Length < 12)
                return false;
            x = BitConverter.ToSingle(raw, 0);
            y = BitConverter.ToSingle(raw, 4);
            z = BitConverter.ToSingle(raw, 8);
            return true;
        }

        public bool TryReadString(int index, int length, out string value)
        {
            value = string.Empty;
            ulong address = Address(index);
            if (address == 0 || length <= 0)
                return false;
            byte[] raw = engine.ReadGameMemory(address, length);
            if (raw == null || raw.Length == 0)
                return false;
            int end = Array.IndexOf(raw, (byte)0);
            if (end < 0)
                end = raw.Length;
            value = Encoding.ASCII.GetString(raw, 0, end);
            return true;
        }

        public bool WriteInt(int index, int value)
        {
            ulong address = Address(index);
            if (address == 0)
                return false;
            engine.WriteGameMemory(address, BitConverter.GetBytes(value));
            return true;
        }

        public bool WriteFloat(int index, float value)
        {
            ulong address = Address(index);
            if (address == 0)
                return false;
            engine.WriteGameMemory(address, BitConverter.GetBytes(value));
            return true;
        }

        public bool WriteVector3(int index, float x, float y, float z)
        {
            ulong address = Address(index);
            if (address == 0)
                return false;
            byte[] raw = new byte[12];
            Buffer.BlockCopy(BitConverter.GetBytes(x), 0, raw, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(y), 0, raw, 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(z), 0, raw, 8, 4);
            engine.WriteGameMemory(address, raw);
            return true;
        }

        public bool WriteString(int index, string value, int maxLength)
        {
            ulong address = Address(index);
            if (address == 0)
                return false;
            byte[] text = Encoding.ASCII.GetBytes(value ?? string.Empty);
            int length = Math.Min(text.Length, Math.Max(0, maxLength - 1));
            byte[] raw = new byte[length + 1];
            Buffer.BlockCopy(text, 0, raw, 0, length);
            engine.WriteGameMemory(address, raw);
            return true;
        }

        /// <summary>Reads the low int32 of <paramref name="index"/> + a qword offset.</summary>
        public int ReadIntAt(int index, int qwordOffset)
        {
            return ReadInt(index + qwordOffset);
        }

        public bool WriteIntAt(int index, int qwordOffset, int value)
        {
            return WriteInt(index + qwordOffset, value);
        }
    }

    /// <summary>One vehicle that is stored in the game's garage list (the personal-vehicle array).</summary>
    public sealed class SavedVehicle
    {
        public int Id;
        public uint ModelHash;
        public string Model = string.Empty;
        public string Display = string.Empty;
        public string Plate = string.Empty;
        public int PropertyIndex = -1;
        public string Garage = string.Empty;
        public int Slot;

        public string Title
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Display))
                    return Display;
                if (!string.IsNullOrWhiteSpace(Model))
                    return Model;
                return "0x" + ModelHash.ToString("X8");
            }
        }

        public override string ToString()
        {
            string plate = string.IsNullOrWhiteSpace(Plate) ? string.Empty : " [" + Plate + "]";
            return Title + plate;
        }
    }

    /// <summary>A garage / property whose slots live in the garage-slot script global array.</summary>
    public sealed class GarageProperty
    {
        public int Index;
        public string Name = string.Empty;
        public int Offset;
        public int Size;
        public bool Special;
        public int Used;
        public int Free;

        public string Label
        {
            get
            {
                return $"{Name} ({Used}/{Size})";
            }
        }

        public override string ToString()
        {
            return Label;
        }
    }

    /// <summary>
    /// The personal-vehicle (MPSV) array and the garage-slot array, located at runtime inside the
    /// script-global blocks. Both structures are plain script globals, so reading them is safe.
    /// Writing a new entry is what the in-game "Manage Vehicles" menu reads, which is why a saved
    /// car shows up in the garage without touching the cloud save.
    ///
    /// Layout (GTA V 1.57 reference; the entry stride is detected, because it changes between
    /// builds - 141 qwords in 1.50, 143 in current builds):
    ///   MPSV  = SCR_ARRAY&lt;MPSV_Entry, 607&gt;: size qword, then entries.
    ///   slots = int[608]: 0-based position =&gt; MPSV index + 1 (0 = empty). A property's slot 1
    ///           is its offset, so position = offset + slot - 1 and the vehicle id is the position.
    /// </summary>
    public sealed class SavedGarageStore
    {
        // Reference build: GTA V 1.57 / build 2372 "Los Santos Tuners" (PS4 CUSA00411).
        // Verified against the decompiled freemode script of that exact build:
        //   Global_1323703[i /*142*/]   personal-vehicle entry i (stride 142 qwords)
        //   Global_1678528[position]   position (0-based) -> personal-vehicle id + 1
        //   loop bound 317              the array holds 317 entries and 317 slots
        //
        // Newer builds use different indexes and a longer entry (the 2025 Enhanced build has
        // 607 entries x 143 qwords), so these are hints for detection, never hard limits.
        private const int ReferenceCount = 317;
        private const int ReferenceStride = 142;
        private const int MaxCount = 2048;

        // Garage-slot array: 608 qwords cover every property up to the newest mansion garage.
        // The usable extent is limited to the detected personal-vehicle count.
        private const int GarageQwords = 608;

        private const int KnownMpsvIndex = 1323703;   // 1.57 / build 2372
        private const int KnownGarageIndex = 1678528; // 1.57 / build 2372

        // Current PS4 1.57 (CUSA00411, the 607-entry / 143-qword MPSV build). These indexes were
        // read straight out of the live game on this build and are confirmed by every session:
        // the validator accepts them and the slot map resolves real garage names, so they are
        // tried before any scanning. If a future patch moves them the tests below fail and the
        // detector falls back to the reference index and then to a memory scan.
        private const int Build157MpsvIndex = 1583778;
        private const int Build157GarageIndex = 1945139;

        // ---- entry field indexes (qwords) ------------------------------------------
        private const int F_PlateIndex = 0;
        private const int F_PlateText = 1;
        private const int F_Colour1 = 5;
        private const int F_Colour2 = 6;
        private const int F_Extra1 = 7;
        private const int F_Extra2 = 8;
        private const int F_Mods = 9;
        private const int F_ModFirst = 10;
        private const int F_SmokeR = 62;
        private const int F_SmokeG = 63;
        private const int F_SmokeB = 64;
        private const int F_Tint = 65;
        private const int F_Model = 66;
        private const int F_Livery = 67;
        private const int F_WheelType = 69;
        private const int F_CustomR = 71;
        private const int F_CustomG = 72;
        private const int F_CustomB = 73;
        private const int F_NeonR = 74;
        private const int F_NeonG = 75;
        private const int F_NeonB = 76;
        private const int F_Flags1 = 77;
        private const int F_IsPersonal = 94;
        private const int F_Flags2 = 95;
        private const int F_PvSlot = 96;
        private const int F_ExtraColour5 = 97;
        private const int F_Livery2 = 98;
        private const int F_ExtraColour6 = 99;
        private const int F_PlayerIndex = 100;
        private const int F_ImportExport = 101;
        private const int F_TyreType = 102;

        // Tail of the entry. 1.57 puts the personal-vehicle flags at 103; the 2025 Enhanced
        // build inserted one field at 103, which moved the whole tail by one qword.
        private int fPvFlags = 103;
        private int fImpoundTime = 104;
        private int fPremiumPaid = 105;
        private int fPrimary = 138;
        private int fSecondary = 139;
        private int fPrice = 140;
        private int fObtained = 141;

        private static readonly int[] Strides = { 142, 143, 141, 144, 140, 145, 139, 146, 138, 147 };

        private static readonly int[] BlockOrder =
        {
            6, 5, 7, 8, 4, 9, 3, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20,
            21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39,
            40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58,
            59, 60, 61, 62, 63, 2, 1, 0
        };

        private static readonly int[] Offsets =
        {
            0, 13, 26, 39, 52, 0, 65, 75, 88, 108, 128, 148, 159, 179, 191, 192, 202, 212,
            227, 237, 247, 258, 268, 281, 294, 307, 317, 337, 350, 363, 415, 515, 537, 547,
            567, 587
        };

        private static readonly int[] Sizes =
        {
            13, 13, 13, 13, 13, 0, 10, 13, 20, 20, 20, 8, 20, 11, 1, 10, 10, 10,
            10, 10, 10, 10, 10, 13, 13, 10, 20, 13, 13, 50, 100, 2, 10, 20,
            20, 20
        };

        private static readonly string[] Names =
        {
            "Apartment garage 1", "Apartment garage 2", "Apartment garage 3", "Apartment garage 4",
            "Apartment garage 5", null, "Clubhouse garage", "Apartment garage 6",
            "Office garage 1", "Office garage 2", "Office garage 3", "Vehicle warehouse", "Hangar",
            "Facility", "Nightclub entrance", "Nightclub B2", "Nightclub B3", "Nightclub B4",
            "Arena workshop", "Arena B1", "Arena B2", "Casino garage", "Arcade garage",
            "Apartment garage 7", "Apartment garage 8", "Auto shop", "Agency garage",
            "Apartment garage 9", "Apartment garage 10", "Eclipse Blvd garage",
            "Vinewood Club garage", "Bail office", "Garment factory", "Tongva mansion garage",
            "Richman mansion garage", "Vinewood mansion garage"
        };

        private readonly StatEngine engine;
        private readonly Action<string> log;
        private readonly ScriptGlobals globals;

        private readonly List<GarageProperty> properties = new List<GarageProperty>();
        private int basePropertyCount;
        private readonly int[] slotProperty = new int[GarageQwords];
        private readonly int[] slotNumber = new int[GarageQwords];
        private readonly int[] validSlots;
        private readonly int[] seenStamp = new int[MaxCount + 1];
        private int seenGeneration;

        private bool mpsvFound;
        private bool garageFound;
        private bool garageVerified;

        private ulong mpsvAddress;      // address of the SCR_ARRAY size element
        private int mpsvIndex = -1;
        private int mpsvCount;
        private int mpsvStride;
        private byte[] mpsvData;
        private uint[] mpsvModels = new uint[0];
        private bool[] mpsvPersonal = new bool[0];

        private ulong garageAddress;    // address of slot position 0
        private int garageIndex = -1;
        private int garageExtent;       // number of qwords that may be used safely
        private int hardExtent;         // qwords the detected personal-vehicle array accounts for
        private ulong[] garageSlots;

        public bool MpsvReady { get { return mpsvFound && mpsvData != null; } }
        public bool Ready { get { return MpsvReady && garageFound; } }
        public bool GarageVerified { get { return garageVerified; } }
        public string LastError { get; private set; }
        public int MpsvGlobalIndex { get { return mpsvIndex; } }
        public int GarageGlobalIndex { get { return garageIndex; } }
        public int MpsvCount { get { return mpsvCount; } }
        public int MpsvStride { get { return mpsvStride; } }

        public SavedGarageStore(StatEngine engine, Action<string> log)
        {
            this.engine = engine;
            this.log = log;
            globals = new ScriptGlobals(engine, log);

            for (int i = 0; i < GarageQwords; i++)
            {
                slotProperty[i] = -1;
                slotNumber[i] = -1;
            }

            for (int i = 0; i < Offsets.Length; i++)
            {
                if (i == 5 || Sizes[i] <= 0)
                    continue;

                GarageProperty property = new GarageProperty
                {
                    Index = i,
                    Name = string.IsNullOrEmpty(Names[i]) ? "Garage " + (i + 1) : Names[i],
                    Offset = Offsets[i],
                    Size = Sizes[i],
                    Special = false
                };
                properties.Add(property);
                RegisterSlots(property);
            }

            AddSpecial(36, "Mobile Operations Center", 156, 1);
            AddSpecial(37, "Nightclub B1", 224, 3);
            AddSpecial(38, "Terrorbyte", 223, 1);
            AddSpecial(39, "Kosatka", 278, 1);

            List<int> slots = new List<int>();
            for (int i = 0; i < GarageQwords; i++)
            {
                if (slotProperty[i] >= 0)
                    slots.Add(i);
            }

            validSlots = slots.ToArray();
            basePropertyCount = properties.Count;
        }

        private void AddSpecial(int index, string name, int offset, int size)
        {
            GarageProperty property = new GarageProperty
            {
                Index = index, Name = name, Offset = offset, Size = size, Special = true
            };
            properties.Add(property);
            RegisterSlots(property);
        }

        private void RegisterSlots(GarageProperty property)
        {
            for (int slot = 1; slot <= property.Size; slot++)
            {
                // Garage positions are 0-based: property 0 slot 1 is position 0. The game's
                // auto-shop loop uses "base + 0 .. base + 9", matching this layout.
                int index = property.Offset + slot - 1;
                if (index < 0 || index >= GarageQwords)
                    continue;
                if (slotProperty[index] >= 0)
                    continue;

                slotProperty[index] = property.Index;
                slotNumber[index] = slot;
            }
        }

        // ---- location ------------------------------------------------------------------

        /// <summary>Finds the block table, the personal-vehicle array and the garage-slot array.</summary>
        public bool Locate()
        {
            mpsvFound = false;
            garageFound = false;
            garageVerified = false;
            LastError = null;
            mpsvAddress = 0;
            mpsvIndex = -1;
            mpsvCount = 0;
            mpsvStride = 0;
            mpsvData = null;
            mpsvModels = new uint[0];
            mpsvPersonal = new bool[0];
            garageAddress = 0;
            garageIndex = -1;
            garageExtent = 0;
            hardExtent = 0;
            garageSlots = null;
            ConfigureLayout(ReferenceStride);

            if (engine == null)
            {
                LastError = "The native engine is not available.";
                return false;
            }

            if (!globals.Locate())
            {
                LastError = "The script-global block table is empty (not in a session yet?).";
                log("Saved garages: " + LastError);
                return false;
            }

            int overrideMpsv = engine.Profile != null ? engine.Profile.SavedMpsvIndex : -1;
            if (overrideMpsv >= 0)
            {
                if (TryReadMpsvAt(overrideMpsv))
                {
                    log($"Saved garages: personal-vehicle array at the configured global " +
                        $"{mpsvIndex} (0x{mpsvAddress:X}), {mpsvCount} slots x {mpsvStride} " +
                        $"qwords, {mpsvModels.Count(m => m != 0)} vehicle(s).");
                }
                else
                {
                    log($"Saved garages: the configured personal-vehicle global {overrideMpsv} " +
                        "did not validate; falling back to detection.");
                }
            }

            if (!MpsvReady && overrideMpsv != Build157MpsvIndex &&
                TryReadMpsvAt(Build157MpsvIndex))
            {
                log($"Saved garages: personal-vehicle array at the known 1.57 global {mpsvIndex} " +
                    $"(block {mpsvIndex >> ScriptGlobals.BlockShift}, 0x{mpsvAddress:X}), " +
                    $"{mpsvCount} slots x {mpsvStride} qwords, " +
                    $"{mpsvModels.Count(m => m != 0)} vehicle(s).");
            }

            if (!MpsvReady && TryReadMpsvAt(KnownMpsvIndex))
            {
                log($"Saved garages: personal-vehicle array at the reference global {mpsvIndex} " +
                    $"(block {mpsvIndex >> ScriptGlobals.BlockShift}, 0x{mpsvAddress:X}), " +
                    $"{mpsvCount} slots x {mpsvStride} qwords, " +
                    $"{mpsvModels.Count(m => m != 0)} vehicle(s).");
            }
            else if (!MpsvReady && ScanForMpsv())
            {
                log($"Saved garages: personal-vehicle array located by scan at global {mpsvIndex} " +
                    $"(0x{mpsvAddress:X}), {mpsvCount} slots x {mpsvStride} qwords, " +
                    $"{mpsvModels.Count(m => m != 0)} vehicle(s).");
            }
            else if (!MpsvReady)
            {
                LastError = "The personal-vehicle array (MPSV) was not found in the script globals.";
                log("Saved garages: " + LastError);
                return false;
            }

            log($"Saved garages: layout stride {mpsvStride} qwords, personal-vehicle flags at " +
                $"{fPvFlags}, garage extent {hardExtent} slot(s).");

            int overrideGarage = engine.Profile != null ? engine.Profile.SavedGarageIndex : -1;
            if (overrideGarage >= 0)
            {
                if (TryReadGarageAt(overrideGarage, true, out int overrideScore))
                {
                    garageVerified = true;
                    log($"Saved garages: garage-slot array at the configured global {garageIndex} " +
                        $"(0x{garageAddress:X}, {UsedSlots()} stored, score {overrideScore}).");
                }
                else
                {
                    log($"Saved garages: the configured garage global {overrideGarage} did not " +
                        "validate; falling back to detection.");
                }
            }

            int garageGap = mpsvIndex == Build157MpsvIndex
                ? Build157GarageIndex - Build157MpsvIndex
                : KnownGarageIndex - KnownMpsvIndex;
            int expectedGarage = mpsvIndex + garageGap;
            if (expectedGarage != KnownGarageIndex)
                log($"Saved garages: the personal-vehicle array moved by " +
                    $"{mpsvIndex - KnownMpsvIndex} global(s); expected garage-slot array near " +
                    $"{expectedGarage}.");

            if (!garageFound && mpsvIndex == Build157MpsvIndex &&
                TryReadGarageAt(Build157GarageIndex, true, out int hintScore))
            {
                garageVerified = true;
                log($"Saved garages: garage-slot array at the known 1.57 global {garageIndex} " +
                    $"(0x{garageAddress:X}, {UsedSlots()} stored, score {hintScore}).");
            }

            if (!garageFound)
            {
                if (TryReadGarageAt(KnownGarageIndex, true, out int knownScore))
                {
                    garageVerified = true;
                    log($"Saved garages: garage-slot array at the reference global {garageIndex} " +
                        $"(0x{garageAddress:X}, {UsedSlots()} stored, score {knownScore}).");
                }
                else if (ScanForGarage())
                {
                    garageVerified = true;
                    log($"Saved garages: garage-slot array located by scan at global {garageIndex} " +
                        $"(0x{garageAddress:X}, {UsedSlots()} stored).");
                }
                else if (TryReadGarageAt(expectedGarage, false, out knownScore))
                {
                    // No stored vehicle could confirm the array, so fall back to the index
                    // predicted from the validated personal-vehicle array. It is only used when
                    // a write is explicitly requested.
                    garageVerified = false;
                    log($"Saved garages: WARNING - the garage-slot array could not be verified " +
                        $"(no stored vehicle found). Using the expected global {garageIndex} " +
                        $"0x{garageAddress:X}; writes there are unconfirmed.");
                }
                else
                {
                    LastError = "The garage-slot array was not found in the script globals.";
                    log("Saved garages: " + LastError);
                    return false;
                }
            }

            RefreshPropertyState();
            log("Saved garages: " + Summary());
            log("Saved garages: slot map " + DescribeSlots());
            log("Saved garages: occupied properties " + DescribeOccupied());
            log("Saved garages: " + DescribeUnmappedSlots());
            return Ready;
        }

        /// <summary>Every property that holds at least one car, with its usage (diagnostics).</summary>
        private string DescribeOccupied()
        {
            List<string> used = properties
                .Where(p => p.Used > 0)
                .OrderBy(p => p.Index)
                .Select(p => $"{p.Name} {p.Used}/{UsableSize(p)}")
                .ToList();

            int empty = properties.Count(p => p.Used <= 0);
            return (used.Count == 0 ? "(none)" : string.Join(", ", used)) + $" ({empty} empty)";
        }

        /// <summary>
        /// Stored cars that sit at garage positions the property table does not map. They are the
        /// symptom of a missing property range, so they are logged instead of being dropped silently.
        /// </summary>
        private string DescribeUnmappedSlots()
        {
            if (garageSlots == null)
                return "no garage slot array to check";

            List<string> unmapped = new List<string>();
            int count = 0;
            for (int x = 0; x < garageExtent; x++)
            {
                if (garageSlots[x] == 0 || garageSlots[x] > (ulong)mpsvCount)
                    continue;

                if (slotProperty[x] >= 0)
                    continue;

                count++;
                if (unmapped.Count < 12)
                    unmapped.Add($"{x}->{garageSlots[x]}");
            }

            return count == 0
                ? "every stored car is mapped to a property"
                : $"{count} stored car(s) at positions the property table does not name " +
                  $"({string.Join(", ", unmapped)}); they are listed as 'Unnamed garage' entries";
        }

        /// <summary>First stored slot values, for the log (diagnoses offset mismatches).</summary>
        private string DescribeSlots()
        {
            if (garageSlots == null)
                return "(none)";

            StringBuilder text = new StringBuilder();
            int shown = 0;
            for (int x = 0; x < garageExtent && shown < 12; x++)
            {
                if (garageSlots[x] == 0)
                    continue;

                if (shown > 0)
                    text.Append(", ");
                text.Append(x).Append("->").Append(garageSlots[x]);
                shown++;
            }

            return shown == 0 ? "(empty)" : text.ToString();
        }

        // ---- personal vehicles ---------------------------------------------------------

        /// <summary>Reads the array at a fixed global index (the reference index first) and validates it.</summary>
        private bool TryReadMpsvAt(int index)
        {
            ulong address = globals.Address(index);
            if (address == 0)
                return false;

            byte[] head = engine.ReadGameMemory(address, 8);
            if (head == null || head.Length < 8)
                return false;

            int size = unchecked((int)BitConverter.ToUInt32(head, 0));
            if (size < 32 || size > MaxCount)
                return false;

            int maxStride = Strides[0];
            for (int i = 1; i < Strides.Length; i++)
                if (Strides[i] > maxStride)
                    maxStride = Strides[i];

            long length = 8L + (long)size * maxStride * 8L;
            int local = index & ScriptGlobals.BlockMask;
            long blockBytes = (long)(ScriptGlobals.BlockQwords - local) * 8L;
            if (length > blockBytes)
                return false;

            byte[] data = ReadLarge(address, (int)length);
            if (data == null)
                return false;

            int bestStride = 0;
            int bestScore = -1;

            // A brand-new account has an empty personal-vehicle array. At a known index (the
            // reference build, the current 1.57 build, or a configured override) an array whose
            // size matches and whose entries are all zero is accepted without a car to validate
            // against; everywhere else a real car is required so unrelated memory cannot be
            // mistaken for the array.
            bool trusted = index == KnownMpsvIndex ||
                           index == Build157MpsvIndex ||
                           (engine.Profile != null && index == engine.Profile.SavedMpsvIndex);
            bool allowEmpty = trusted && size >= 256 && size <= 1024;

            foreach (int stride in Strides)
            {
                if (8L + (long)size * stride * 8L > data.Length)
                    continue;

                int score = ScoreMpsv(data, 0, stride, size, 1);
                if (score < 0 && allowEmpty && IsEmptyMpsv(data, stride, size))
                    score = 0;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestStride = stride;
                }
            }

            if (bestStride == 0 || bestScore < 0)
            {
                // A size that looks like a personal-vehicle array but failed validation is the
                // most useful thing to report: it means the layout changed, not the location.
                if (size >= 256 && size <= 1024)
                {
                    log($"Saved garages: an array at global {index} has {size} slots but did not " +
                        "validate as the personal-vehicle array.");
                }

                return false;
            }

            InstallMpsv(address, data, bestStride, size, index, 0);
            return true;
        }

        // How far around a reference global index the scanner looks, in script globals.
        private const int NearRadius = 0x40000;    // 262144 globals = one block
        private const int WideRadius = 0x100000;   // 1048576 globals = four blocks

        /// <summary>
        /// Scans the script globals near the reference index for the personal-vehicle array.
        /// A candidate is a plausible SCR_ARRAY size followed by entries spaced by the MPSV
        /// stride; the array itself never moves far between game builds, so a window around the
        /// reference index is enough and keeps the scan affordable over ps4debug.
        /// </summary>
        private bool ScanForMpsv()
        {
            if (ScanMpsvWindow(KnownMpsvIndex, NearRadius))
                return true;

            log("Saved garages: no personal-vehicle array near the reference index; scanning wider.");
            if (ScanMpsvWindow(KnownMpsvIndex, WideRadius))
                return true;

            // The script globals are sometimes moved to a block that is further away than the
            // wide window (the game re-allocates them when a session loads). Scan every block
            // that the game reports as in use rather than giving up and hiding all stored cars.
            log("Saved garages: scanning every script-global block for the personal-vehicle array.");
            return ScanMpsvWindow(KnownMpsvIndex, WideRadius, true);
        }

        private bool ScanMpsvWindow(int centre, int radius, bool everyBlock = false)
        {
            int start = Math.Max(0, centre - radius);
            int end = centre + radius;
            int firstBlock = everyBlock ? 0 : Math.Max(0, start >> ScriptGlobals.BlockShift);
            int lastBlock = everyBlock
                ? ScriptGlobals.MaxBlocks - 1
                : Math.Min(ScriptGlobals.MaxBlocks - 1, end >> ScriptGlobals.BlockShift);

            int bestQ = -1;
            int bestStride = 0;
            int bestSize = 0;
            int bestScore = int.MinValue;
            int bestGlobal = -1;
            ulong bestAddress = 0;
            byte[] bestData = null;

            int topScore = int.MinValue;
            int topGlobal = -1;
            int topStride = 0;
            int topSize = 0;

            for (int block = firstBlock; block <= lastBlock; block++)
            {
                if (!globals.HasBlock(block))
                    continue;

                int blockStart = block << ScriptGlobals.BlockShift;
                int localStart = everyBlock ? 0 : Math.Max(0, start - blockStart);
                int localEnd = everyBlock
                    ? ScriptGlobals.BlockQwords - 1
                    : Math.Min(ScriptGlobals.BlockQwords - 1, end - blockStart);
                int count = localEnd - localStart + 1;
                if (count <= 0)
                    continue;

                ulong address = globals.BlockAddress(block) + (ulong)localStart * 8;
                byte[] data = ReadLarge(address, count * 8);
                if (data == null)
                {
                    log($"Saved garages: block {block} could not be read while scanning for the MPSV array.");
                    continue;
                }

                for (int q = 0; q < count; q++)
                {
                    uint sizeValue = U32(data, q * 8);
                    if (sizeValue < 256 || sizeValue > 1024)
                        continue;

                    int size = (int)sizeValue;
                    if (!HasSeedModel(data, q, size))
                        continue;

                    foreach (int stride in Strides)
                    {
                        if (8L + (long)size * stride * 8L > data.Length - (long)q * 8L)
                            continue;

                        int score = ScoreMpsv(data, q, stride, size, 1);
                        if (score < 0)
                            continue;

                        int global = blockStart + localStart + q;
                        if (score > topScore)
                        {
                            topScore = score;
                            topGlobal = global;
                            topStride = stride;
                            topSize = size;
                        }

                        if (score < 20)
                            continue;

                        if (size >= ReferenceCount - 12 && size <= ReferenceCount + 12)
                            score += 30;

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestQ = q;
                            bestStride = stride;
                            bestSize = size;
                            bestGlobal = global;
                            bestAddress = address + (ulong)q * 8;
                            bestData = data;
                        }
                    }
                }
            }

            if (bestQ < 0)
            {
                if (topGlobal >= 0)
                {
                    log($"Saved garages: the closest MPSV candidate was at global {topGlobal} " +
                        $"(block {topGlobal >> ScriptGlobals.BlockShift}, {topSize} slots x " +
                        $"{topStride} qwords, score {topScore}); it did not validate.");
                }

                return false;
            }

            InstallMpsv(bestAddress, bestData, bestStride, bestSize, bestGlobal, bestQ);
            return true;
        }

        /// <summary>True when every slot in the candidate array has a zero model (a new account).</summary>
        private static bool IsEmptyMpsv(byte[] data, int stride, int size)
        {
            for (int i = 0; i < size; i++)
            {
                int at = (1 + i * stride + F_Model) * 8;
                if (at + 4 > data.Length)
                    return false;
                if (U32(data, at) != 0)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// True when any entry looks like a real personal vehicle: either the catalogue knows the
        /// model hash, or the entry has an owned flag and/or a readable plate. The second test
        /// matters for add-on/DLC cars that are not in vehicles.txt; requiring every model to be
        /// known made the whole personal-vehicle array invisible. All slots are checked because a
        /// garage can be parked in the higher slots only.
        /// </summary>
        private static bool HasSeedModel(byte[] data, int sizeQword, int size)
        {
            foreach (int stride in Strides)
            {
                int limit = size;
                for (int i = 0; i < limit; i++)
                {
                    int entry = sizeQword + 1 + i * stride;
                    int at = (entry + F_Model) * 8;
                    if (at + 4 > data.Length)
                        break;

                    uint model = U32(data, at);
                    if (model == 0)
                        continue;
                    if (VehicleCatalog.TryGetHash(model, out _))
                        return true;

                    int personalAt = (entry + F_IsPersonal) * 8;
                    if (personalAt + 4 <= data.Length &&
                        U32(data, personalAt) != 0 &&
                        PlateLooksValid(data, (entry + F_PlateText) * 8))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Validates an MPSV array: entries are spaced <paramref name="stride"/> qwords apart and
        /// every entry that has a model must either hold a known vehicle hash or look like a real
        /// owned car (readable plate and/or the personal-vehicle flag). Returns a score, or -1
        /// when the candidate is not an MPSV array.
        /// </summary>
        private int ScoreMpsv(byte[] data, int sizeQword, int stride, int size, int minimumValid)
        {
            int valid = 0;
            int unknownValid = 0;
            int garbage = 0;
            int printable = 0;
            int personal = 0;
            int checks = 0;

            // Every entry is checked. Sampling misses arrays that hold only a handful of cars,
            // and 607 entries are cheap to walk.
            for (int i = 0; i < size; i++)
            {
                int entry = sizeQword + 1 + i * stride;
                int modelAt = (entry + F_Model) * 8;
                if (modelAt + 4 > data.Length)
                    return -1;

                uint model = U32(data, modelAt);
                if (model == 0)
                    continue;

                int personalAt = (entry + F_IsPersonal) * 8;
                if (personalAt + 4 > data.Length)
                    return -1;

                checks++;
                bool known = VehicleCatalog.TryGetHash(model, out _);
                bool plate = PlateLooksValid(data, (entry + F_PlateText) * 8);
                bool isPersonal = U32(data, personalAt) != 0;

                if (known)
                {
                    valid++;
                    if (plate) printable++;
                    if (isPersonal) personal++;
                }
                else if (plate || isPersonal)
                {
                    // Add-on/DLC models can be missing from vehicles.txt. A real entry still
                    // carries a plate and/or the personal-vehicle flag, so it is accepted as an
                    // unnamed vehicle instead of rejecting the entire array.
                    unknownValid++;
                    if (plate) printable++;
                    if (isPersonal) personal++;
                }
                else
                {
                    garbage++;
                }
            }

            int recognised = valid + unknownValid;
            if (checks == 0)
                return minimumValid > 0 ? -1 : 0;
            if (recognised < minimumValid)
                return -1;
            if (recognised == 0)
                return minimumValid > 0 ? -1 : 0;
            if (printable == 0)
                return -1;

            // Unused slots in a long-lived save can keep a stale model hash with no plate and no
            // owned flag. A fixed limit of two rejected genuine arrays once a few modded cars
            // had been parked, so the tolerance scales with the number of real cars found.
            if (garbage > 8 + recognised / 4)
                return -1;

            // IsPersonalVehicle is set on real garage entries, so it separates a genuine
            // one-car array from unrelated memory that happens to contain a model hash.
            return recognised * 10 + unknownValid * 4 + printable * 2 + personal * 8 - garbage * 15;
        }

        private static bool PlateLooksValid(byte[] data, int offset)
        {
            int seen = 0;
            for (int i = 0; i < 16; i++)
            {
                int at = offset + i;
                if (at < 0 || at >= data.Length)
                    return false;

                byte value = data[at];
                if (value == 0)
                    break;
                if (value < 0x20 || value > 0x7E)
                    return false;
                seen++;
            }

            return seen > 0;
        }

        private void InstallMpsv(ulong sizeAddress, byte[] data, int stride, int size, int index,
            int sizeQword)
        {
            int offset = sizeQword * 8;
            int length = 8 + size * stride * 8;

            // Keep a private copy that starts at the SCR_ARRAY size element, so every read and
            // write in this class can use the same offsets regardless of how it was located.
            byte[] slice = new byte[length];
            if (offset + length <= data.Length)
                Buffer.BlockCopy(data, offset, slice, 0, length);

            mpsvAddress = sizeAddress;
            mpsvIndex = index;
            mpsvStride = stride;
            mpsvCount = size;
            ConfigureLayout(stride);
            mpsvData = slice;
            mpsvModels = new uint[size];
            mpsvPersonal = new bool[size];

            for (int i = 0; i < size; i++)
            {
                int entry = (1 + i * stride) * 8;
                mpsvModels[i] = U32(slice, entry + F_Model * 8);
                mpsvPersonal[i] = mpsvModels[i] != 0 && U32(slice, entry + F_IsPersonal * 8) != 0;
            }

            mpsvFound = true;
        }

        /// <summary>
        /// Adapts the entry layout and the writable garage extent to the detected array.
        ///
        /// 1.57 (and 1.60) use 142 qwords per entry: the personal-vehicle flags sit at 103.
        /// Newer builds (the 2025 Enhanced one) added Flags3 at 103, which moved every tail
        /// field by one qword, and use a 143-qword entry.
        ///
        /// The garage-slot array has one qword per personal vehicle (the value is the
        /// personal-vehicle id + 1), so it can never be longer than the array itself. Limiting
        /// the extent keeps the tool from inspecting - or writing - the globals that follow it.
        /// </summary>
        private void ConfigureLayout(int stride)
        {
            int shift = stride > ReferenceStride ? stride - ReferenceStride : 0;
            fPvFlags = 103 + shift;
            fImpoundTime = 104 + shift;
            fPremiumPaid = 105 + shift;
            fPrimary = 138 + shift;
            fSecondary = 139 + shift;
            fPrice = 140 + shift;
            fObtained = 141 + shift;

            hardExtent = Math.Min(GarageQwords, Math.Max(1, mpsvCount));
        }

        // ---- garage slots --------------------------------------------------------------

        /// <summary>Reads the slot array at a fixed global index. With <paramref name="requireEvidence"/>
        /// the array must contain at least one stored vehicle.</summary>
        private bool TryReadGarageAt(int index, bool requireEvidence, out int score)
        {
            score = int.MinValue;
            ulong address = globals.Address(index);
            if (address == 0)
                return false;

            byte[] data = ReadLarge(address, GarageReadLength(index));
            if (data == null)
                return false;

            int block = index >> ScriptGlobals.BlockShift;
            int local = index & ScriptGlobals.BlockMask;
            bool trusted = index == Build157GarageIndex ||
                           (engine.Profile != null && index == engine.Profile.SavedGarageIndex);
            if (!ValidateGarage(data, 0, requireEvidence ? 1 : 0, out score, trusted))
                return false;

            // The data was read starting at the array itself, so the array's in-block qword is
            // both the installed base and the data origin. Passing 0 here used to install the
            // array at the start of the 2 MiB block, which made writes land in unrelated globals.
            InstallGarage(block, local, data, local);
            return true;
        }

        /// <summary>Bytes that can be read from a global index without leaving its block.</summary>
        private static int GarageReadLength(int index)
        {
            int local = index & ScriptGlobals.BlockMask;
            int count = Math.Min(GarageQwords, ScriptGlobals.BlockQwords - local);
            return count * 8;
        }

        /// <summary>
        /// Finds the slot array. The personal-vehicle array and the garage array sit a fixed
        /// distance apart in the reference build, so if the globals moved both moved together:
        /// the expected index is tried first, then the reference index, then a wider window.
        /// </summary>
        private bool ScanForGarage()
        {
            int gap = KnownGarageIndex - KnownMpsvIndex;
            int expected = mpsvIndex >= 0 ? mpsvIndex + gap : KnownGarageIndex;

            if (ScanGarageWindow(expected, 0x8000, 1))
                return true;

            if (expected != KnownGarageIndex && ScanGarageWindow(KnownGarageIndex, 0x8000, 1))
                return true;

            log("Saved garages: no garage-slot array at the expected index; scanning wider.");
            if (ScanGarageWindow(KnownGarageIndex, WideRadius, 2))
                return true;

            return expected != KnownGarageIndex && ScanGarageWindow(expected, WideRadius, 2);
        }

        private bool ScanGarageWindow(int centre, int radius, int minimumUsed)
        {
            // The array needs GarageQwords qwords, so a base may start up to that far before
            // the window when the used slots are inside it.
            int start = Math.Max(0, centre - radius - GarageQwords);
            int end = centre + radius;
            int firstBlock = Math.Max(0, start >> ScriptGlobals.BlockShift);
            int lastBlock = Math.Min(ScriptGlobals.MaxBlocks - 1, end >> ScriptGlobals.BlockShift);

            int bestBlock = -1;
            int bestBase = -1;
            int bestDataBase = 0;
            int bestScore = int.MinValue;
            byte[] bestData = null;

            for (int block = firstBlock; block <= lastBlock; block++)
            {
                if (!globals.HasBlock(block))
                    continue;

                int blockStart = block << ScriptGlobals.BlockShift;
                int localStart = Math.Max(0, start - blockStart);
                int localEnd = Math.Min(ScriptGlobals.BlockQwords - 1, end - blockStart);
                int count = localEnd - localStart + 1;
                if (count <= 16)
                    continue;

                ulong address = globals.BlockAddress(block) + (ulong)localStart * 8;
                byte[] data = ReadLarge(address, count * 8);
                if (data == null)
                    continue;

                int[] nextNonZero = BuildNextNonZero(data, count);

                for (int q = 0; q + 16 < count; q++)
                {
                    // Positions are 0-based, so the first used slot of a garage may be the base
                    // qword itself. The next used slot must be a position that belongs to a
                    // property and its value must point at an existing personal vehicle; this
                    // rejects almost every position before the full structural check runs.
                    int first = nextNonZero[q];
                    if (first >= count || first - q >= GarageQwords)
                        continue;

                    int offset = first - q;
                    if (slotProperty[offset] < 0)
                        continue;

                    uint value = U32(data, first * 8);
                    if (value == 0 || value > (uint)mpsvCount || mpsvModels[(int)value - 1] == 0)
                        continue;

                    int score;
                    if (!ValidateGarage(data, q, minimumUsed, out score))
                        continue;

                    int globalBase = blockStart + localStart + q;
                    score -= Math.Min(80, Math.Abs(globalBase - centre) / 8192);

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestBlock = block;
                        bestBase = localStart + q;
                        bestDataBase = localStart;
                        bestData = data;
                    }
                }
            }

            if (bestBlock < 0)
                return false;

            InstallGarage(bestBlock, bestBase, bestData, bestDataBase);
            return true;
        }

        /// <summary>For each qword, the index of the next non-zero qword at or after it.</summary>
        private static int[] BuildNextNonZero(byte[] data, int count)
        {
            int[] next = new int[count + 1];
            next[count] = count;
            for (int i = count - 1; i >= 0; i--)
                next[i] = BitConverter.ToUInt64(data, i * 8) != 0 ? i : next[i + 1];
            return next;
        }

        /// <summary>
        /// Validates the slot array at <paramref name="baseQ"/>: every used slot is a unique MPSV
        /// index (1-based) of an entry that has a model, and the slot position belongs to a known
        /// property. Only qwords inside <see cref="hardExtent"/> are inspected.
        /// </summary>
        private bool ValidateGarage(byte[] data, int baseQ, int minimumUsed, out int score,
            bool trusted = false)
        {
            score = int.MinValue;
            int available = data.Length / 8;
            if (baseQ < 0 || baseQ + 16 >= available)
                return false;

            int generation = NextSeenGeneration();
            int used = 0;
            int personal = 0;
            int strict = hardExtent > 0 ? Math.Min(hardExtent, available - baseQ) : 16;

            // A genuine slot is 0 (empty) or personal-vehicle id + 1, so it can never exceed the
            // personal-vehicle count. Checking the whole extent (not only property positions)
            // rejects unrelated script globals that merely happen to contain a few small numbers;
            // that is exactly what made injection write into the middle of a script block.
            for (int x = 0; x < strict; x++)
            {
                uint raw = U32(data, (baseQ + x) * 8);
                if (raw > (uint)mpsvCount)
                    return false;
            }

            for (int i = 0; i < validSlots.Length; i++)
            {
                int x = validSlots[i];
                if (x >= strict)
                    break;

                uint value = U32(data, (baseQ + x) * 8);
                if (value == 0)
                    continue;

                int id = value <= (uint)mpsvCount ? (int)value - 1 : -1;
                bool valid = id >= 0 && mpsvModels[id] != 0 && seenStamp[value] != generation;
                if (!valid)
                    return false;

                seenStamp[value] = generation;
                used++;
                if (id >= 0 && mpsvPersonal[id])
                    personal++;
            }

            if (used < minimumUsed)
                return false;

            // With only one car the array is weak evidence, so require the personal-vehicle
            // flag that every genuine garage entry carries. A configured slot-array global
            // is already pinned to a known build index (PS5 1.11 stores that flag elsewhere),
            // so the positional checks below are the evidence there.
            if (minimumUsed > 0 && used == 1 && personal == 0 && !trusted)
                return false;

            // An old/stale configured global can still look like a valid slot array while holding
            // only one parked car from an earlier layout. The real array accounts for most of the
            // occupied personal-vehicle entries, so reject a candidate that holds only a small
            // fraction of them.
            int occupied = 0;
            for (int id = 0; id < mpsvCount; id++)
                if (mpsvModels[id] != 0)
                    occupied++;
            if (minimumUsed > 0 && occupied >= 4 && used < (occupied + 3) / 4)
                return false;

            // With 0-based positions these qwords fall in the unused gaps of the property table
            // (after the MOC, the facility, the arena, and around the Kosatka), so they are a
            // strong sign that the candidate really is the start of the array.
            score = used * 20 + personal * 10;
            if (IsZero(data, baseQ + 157)) score += 6;
            if (IsZero(data, baseQ + 158)) score += 6;
            if (IsZero(data, baseQ + 190)) score += 3;
            if (IsZero(data, baseQ + 222)) score += 3;
            if (IsZero(data, baseQ + 279)) score += 3;
            if (IsZero(data, baseQ + 280)) score += 3;

            return true;
        }

        private int NextSeenGeneration()
        {
            if (++seenGeneration == int.MaxValue)
            {
                Array.Clear(seenStamp, 0, seenStamp.Length);
                seenGeneration = 1;
            }

            return seenGeneration;
        }

        private void InstallGarage(int block, int baseQInBlock, byte[] data, int dataBaseQ)
        {
            garageAddress = globals.BlockAddress(block) + (ulong)baseQInBlock * 8;
            garageIndex = (block << ScriptGlobals.BlockShift) + baseQInBlock;

            int rel = baseQInBlock - dataBaseQ;
            int available = Math.Min(GarageQwords, data.Length / 8 - rel);
            garageSlots = new ulong[GarageQwords];
            for (int i = 0; i < available; i++)
                garageSlots[i] = BitConverter.ToUInt64(data, (rel + i) * 8);

            garageExtent = Math.Min(GarageQwords, Math.Max(1, hardExtent));
            garageFound = true;
        }

        // ---- read ----------------------------------------------------------------------

        private void RefreshPropertyState()
        {
            RefreshGarageSlots();
            RefreshExtraProperties();

            foreach (GarageProperty property in properties)
            {
                int size = UsableSize(property);
                int used = 0;
                for (int slot = 1; slot <= size; slot++)
                {
                    if (SlotValue(property.Offset + slot - 1) != 0)
                        used++;
                }

                property.Used = used;
                property.Free = size - used;
            }
        }

        /// <summary>
        /// Adds a garage entry for every run of garage positions the property table does not name
        /// but that holds at least one stored car. New game versions add properties between the
        /// known ranges; without this, a car parked in one of them had no garage in the list at all.
        /// The entries are rebuilt on every refresh and are only used for display and writes.
        /// </summary>
        private void RefreshExtraProperties()
        {
            if (properties.Count > basePropertyCount)
                properties.RemoveRange(basePropertyCount, properties.Count - basePropertyCount);

            if (garageSlots == null || garageExtent <= 0)
                return;

            int x = 0;
            while (x < garageExtent)
            {
                if (slotProperty[x] >= 0)
                {
                    x++;
                    continue;
                }

                int start = x;
                int used = 0;
                while (x < garageExtent && slotProperty[x] < 0)
                {
                    if (garageSlots[x] != 0 && garageSlots[x] <= (ulong)mpsvCount)
                        used++;
                    x++;
                }

                if (used == 0)
                    continue;

                properties.Add(new GarageProperty
                {
                    Index = 100 + start,
                    Name = $"Unnamed garage {start}-{x - 1}",
                    Offset = start,
                    Size = x - start,
                    Special = false,
                    Used = used
                });
            }
        }

        /// <summary>
        /// Slots of <paramref name="property"/> that exist in the detected garage array. The last
        /// property can be one qword longer than the array (the personal-vehicle ids stop at the
        /// array boundary), so this is clamped instead of rejecting the whole garage.
        /// </summary>
        private int UsableSize(GarageProperty property)
        {
            if (property == null || garageExtent <= 0)
                return 0;

            // Positions are 0-based, so the last usable position is garageExtent - 1.
            int available = garageExtent - property.Offset;
            if (available <= 0)
                return 0;

            return Math.Min(property.Size, available);
        }

        private ulong SlotValue(int index)
        {
            if (garageSlots != null && index >= 0 && index < garageSlots.Length)
                return garageSlots[index];

            return 0;
        }

        private void RefreshGarageSlots()
        {
            if (garageAddress == 0 || garageExtent <= 0)
                return;

            int local = garageIndex >= 0 ? garageIndex & ScriptGlobals.BlockMask : 0;
            int count = Math.Min(garageExtent, ScriptGlobals.BlockQwords - local);
            if (count <= 0)
                return;

            byte[] fresh = engine.ReadGameMemory(garageAddress, count * 8);
            if (fresh == null || fresh.Length < count * 8)
                return;

            garageSlots = new ulong[GarageQwords];
            for (int i = 0; i < count; i++)
                garageSlots[i] = BitConverter.ToUInt64(fresh, i * 8);
        }

        /// <summary>
        /// Selectable garage entries for the game's saved-garage list, occupied garages first.
        /// Each entry is named after the property and, when it holds cars, after the first few
        /// cars in it, so the player can recognise a garage without knowing its interior position.
        /// </summary>
        public List<GarageZone> GarageZones(bool includeEmpty)
        {
            List<GarageZone> list = new List<GarageZone>();
            if (!MpsvReady)
                return list;

            RefreshPropertyState();

            Dictionary<int, string> contents = new Dictionary<int, string>();
            foreach (IGrouping<int, SavedVehicle> group in ReadVehicles()
                         .Where(v => v.PropertyIndex >= 0)
                         .GroupBy(v => v.PropertyIndex))
            {
                List<string> names = group
                    .OrderBy(v => v.Slot)
                    .Select(v => v.Title)
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Take(3)
                    .ToList();
                if (names.Count > 0)
                    contents[group.Key] = string.Join(", ", names);
            }

            foreach (GarageProperty property in properties
                         .OrderByDescending(p => p.Used)
                         .ThenBy(p => p.Index))
            {
                if (UsableSize(property) <= 0)
                    continue;
                if (!includeEmpty && property.Used <= 0)
                    continue;

                GarageZone zone = GarageZone.ForProperty(property);
                if (zone == null)
                    continue;

                string cars;
                if (contents.TryGetValue(property.Index, out cars))
                    zone.Name = zone.Name + ": " + cars;

                list.Add(zone);
            }

            return list;
        }

        /// <summary>
        /// One garage property from the game's saved-garage list, with its usage refreshed. Used by
        /// the garage pickers, which identify a garage by name instead of by a world interior.
        /// </summary>
        public GarageProperty PropertyByIndex(int index)
        {
            if (!MpsvReady)
                return null;

            RefreshPropertyState();
            return properties.FirstOrDefault(p => p.Index == index);
        }

        /// <summary>Properties the tool may write to, with their current usage.</summary>
        public List<GarageProperty> SnapshotProperties()
        {
            RefreshPropertyState();

            List<GarageProperty> list = new List<GarageProperty>();
            foreach (GarageProperty property in properties)
            {
                int size = UsableSize(property);
                if (size <= 0)
                    continue;

                list.Add(new GarageProperty
                {
                    Index = property.Index,
                    Name = property.Name,
                    Offset = property.Offset,
                    Size = size,
                    Special = property.Special,
                    Used = property.Used,
                    Free = property.Free
                });
            }

            return list;
        }

        /// <summary>All personal vehicles that exist in the array, with their garage slot when known.</summary>
        public List<SavedVehicle> ReadVehicles()
        {
            List<SavedVehicle> list = new List<SavedVehicle>();
            if (!MpsvReady)
                return list;

            RefreshGarageSlots();

            Dictionary<int, SavedVehicle> byId = new Dictionary<int, SavedVehicle>();
            for (int id = 0; id < mpsvCount; id++)
            {
                uint model = mpsvModels[id];
                if (model == 0)
                    continue;

                VehicleInfo info;
                VehicleCatalog.TryGetHash(model, out info);
                SavedVehicle vehicle = new SavedVehicle
                {
                    Id = id,
                    ModelHash = model,
                    Model = info != null ? info.Model : string.Empty,
                    Display = info != null ? info.Display : string.Empty,
                    Plate = ReadPlate(id)
                };
                byId[id] = vehicle;
                list.Add(vehicle);
            }

            if (garageSlots != null)
            {
                for (int x = 0; x < garageExtent; x++)
                {
                    ulong value = garageSlots[x];
                    if (value == 0 || value > (ulong)mpsvCount)
                        continue;

                    SavedVehicle vehicle;
                    if (!byId.TryGetValue((int)value - 1, out vehicle))
                        continue;

                    int property = slotProperty[x];
                    int slotNumberForX = slotNumber[x];

                    // A car parked in a range the property table does not name still belongs to a
                    // garage: describe its run of garage positions so it is not dropped from the
                    // list (new game versions add properties between the known ranges).
                    if (property < 0)
                    {
                        int start = x;
                        int end = x;
                        while (start - 1 >= 0 && slotProperty[start - 1] < 0)
                            start--;
                        while (end + 1 < garageExtent && slotProperty[end + 1] < 0)
                            end++;

                        property = 100 + start;
                        slotNumberForX = x - start + 1;
                    }

                    vehicle.PropertyIndex = property;
                    vehicle.Slot = slotNumberForX;
                    GarageProperty info = properties.FirstOrDefault(p => p.Index == property);
                    vehicle.Garage = info != null ? info.Name : string.Empty;
                }
            }

            list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private string ReadPlate(int id)
        {
            int at = 8 + id * mpsvStride * 8 + F_PlateText * 8;
            if (mpsvData == null || at < 0 || at >= mpsvData.Length)
                return string.Empty;

            int length = 0;
            while (length < 16 && at + length < mpsvData.Length && mpsvData[at + length] != 0)
                length++;

            if (length == 0)
                return string.Empty;

            return Encoding.ASCII.GetString(mpsvData, at, length).TrimEnd();
        }

        /// <summary>
        /// Reads the full <see cref="VehicleSettings"/> stored for a personal vehicle. This is the
        /// data the game itself keeps when a car is parked, so it works even when the car has not
        /// spawned in the world (the usual case inside apartment garages).
        /// </summary>
        public VehicleSettings ReadSettings(SavedVehicle vehicle)
        {
            if (vehicle == null || !MpsvReady)
                return null;

            int id = vehicle.Id;
            VehicleInfo info;
            VehicleCatalog.TryGetHash(vehicle.ModelHash, out info);

            ulong flags1 = EntryRaw(id, F_Flags1);
            bool customSecondary = (flags1 & (1UL << 12)) != 0;
            bool customPrimary = (flags1 & (1UL << 13)) != 0;

            VehicleSettings settings = new VehicleSettings
            {
                Model = info != null ? info.Model : vehicle.Model,
                ModelHash = vehicle.ModelHash,
                Plate = string.IsNullOrEmpty(vehicle.Plate) ? ReadPlate(id) : vehicle.Plate,
                PlateIndex = EntryInt(id, F_PlateIndex),
                Primary = EntryInt(id, F_Colour1),
                Secondary = EntryInt(id, F_Colour2),
                Pearlescent = EntryInt(id, F_Extra1),
                WheelColor = EntryInt(id, F_Extra2),
                Interior = EntryInt(id, F_ExtraColour5),
                Dashboard = EntryInt(id, F_ExtraColour6),
                SmokeR = EntryInt(id, F_SmokeR),
                SmokeG = EntryInt(id, F_SmokeG),
                SmokeB = EntryInt(id, F_SmokeB),
                WindowTint = EntryInt(id, F_Tint),
                Livery = EntryInt(id, F_Livery),
                WheelType = EntryInt(id, F_WheelType),
                WriteModKit = false
            };

            int customR = EntryInt(id, F_CustomR);
            int customG = EntryInt(id, F_CustomG);
            int customB = EntryInt(id, F_CustomB);

            // Some builds only keep one custom-colour set, so both slots use it when only the
            // flag is present. A non-zero colour with no flag still means a custom colour.
            if (!customPrimary && !customSecondary && (customR | customG | customB) != 0)
                customPrimary = true;

            settings.UseCustomPrimary = customPrimary;
            settings.UseCustomSecondary = customSecondary;
            if (customPrimary)
            {
                settings.CustomPrimaryR = customR;
                settings.CustomPrimaryG = customG;
                settings.CustomPrimaryB = customB;
            }
            if (customSecondary)
            {
                settings.CustomSecondaryR = customR;
                settings.CustomSecondaryG = customG;
                settings.CustomSecondaryB = customB;
            }

            // The whole mod table lives in 49 consecutive qwords, so every LSC slot (spoilers,
            // bumpers, horn, interior trim, livery, ...) is read back, not just the performance ones.
            int[] mods = new int[VehicleSettings.ModSlots];
            for (int slot = 0; slot < VehicleSettings.ModSlots; slot++)
                mods[slot] = EntryInt(id, F_ModFirst + slot);
            settings.SetMods(mods);

            // Neon kit colour. The four on/off bits live in a flags field this build writes but
            // does not document, so the colour is shown and left alone unless the editor sets it.
            settings.NeonR = EntryInt(id, F_NeonR);
            settings.NeonG = EntryInt(id, F_NeonG);
            settings.NeonB = EntryInt(id, F_NeonB);

            return settings;
        }

        /// <summary>
        /// Saved garage properties that look like the given world zone. The game's property names
        /// ("Apartment garage 1") do not match the zone labels in garages.txt ("High-end apartment
        /// garage"), so the significant words are compared. Every property with the same best
        /// match is returned: a player can own several apartments, and showing all their parked
        /// cars is better than guessing one property and hiding the rest.
        /// </summary>
        public List<GarageProperty> PropertiesForZone(string zoneName, string zoneKey, int capacity)
        {
            List<GarageProperty> list = new List<GarageProperty>();
            if (!Ready)
                return list;

            RefreshPropertyState();

            List<GarageProperty> used = properties.Where(p => UsableSize(p) > 0 && p.Used > 0).ToList();
            if (used.Count == 0)
                return list;

            string[] zoneWords = Words(zoneName + " " + zoneKey);
            int bestScore = 0;
            foreach (GarageProperty property in used)
            {
                int score = SharedWords(zoneWords, Words(property.Name));
                if (score > bestScore)
                    bestScore = score;
            }

            if (bestScore > 0)
            {
                foreach (GarageProperty property in used)
                {
                    if (SharedWords(zoneWords, Words(property.Name)) == bestScore)
                        list.Add(property);
                }
                return list;
            }

            // No name match: the slot count is the next best hint (garage interiors in garages.txt
            // use the property's real capacity).
            if (capacity > 0)
            {
                foreach (GarageProperty property in used)
                {
                    if (property.Size == capacity)
                        list.Add(property);
                }
                if (list.Count > 0)
                    return list;
            }

            // An interior that is not in garages.txt (the synthetic "Current garage" zone) cannot
            // be mapped by name, and a zone whose label does not match any property would show an
            // empty garage. The player is standing inside an interior, so list every saved garage
            // car rather than nothing. Stored cars are clearly marked, so a wrong grouping is
            // visible instead of silently hiding cars.
            list.AddRange(used);
            log($"Saved garages: no property name matches '{zoneName}'; listing cars from " +
                string.Join(", ", used.Select(p => p.Name)) + ".");
            return list;
        }

        /// <summary>
        /// Maps a garage zone to exactly one saved property. Unlike
        /// <see cref="PropertiesForZone"/> this never returns a set: a write has to pick one
        /// garage, and silently writing into every "matching" property (or the wrong one) is
        /// what made packs land in unrelated garages. A name match wins; when several
        /// properties share the same words, the one that already holds cars and then the one
        /// with the matching slot count is chosen.
        /// </summary>
        public GarageProperty PropertyForZone(string zoneName, string zoneKey, int capacity,
            IList<VehicleEntity> zoneVehicles = null)
        {
            if (!Ready)
                return null;

            RefreshPropertyState();

            List<GarageProperty> usable = properties.Where(p => UsableSize(p) > 0).ToList();
            if (usable.Count == 0)
                return null;

            HashSet<uint> zoneHashes = new HashSet<uint>();
            if (zoneVehicles != null)
            {
                foreach (VehicleEntity vehicle in zoneVehicles)
                {
                    if (vehicle != null && vehicle.ModelHash != 0)
                        zoneHashes.Add(vehicle.ModelHash);
                }
            }

            string[] zoneWords = Words(zoneName + " " + zoneKey);
            int bestScore = 0;
            List<GarageProperty> best = new List<GarageProperty>();

            foreach (GarageProperty property in usable)
            {
                int score = SharedWords(zoneWords, Words(property.Name));
                if (score <= 0 || score < bestScore)
                    continue;

                if (score > bestScore)
                {
                    bestScore = score;
                    best.Clear();
                }

                best.Add(property);
            }

            if (best.Count > 0)
            {
                if (best.Count == 1)
                    return best[0];

                // A live car in the selected zone whose model is parked in exactly one candidate
                // identifies that property even when several apartments share a name.
                if (zoneHashes.Count > 0)
                {
                    List<GarageProperty> overlapping =
                        best.Where(p => Overlap(p, zoneHashes) > 0).ToList();
                    if (overlapping.Count == 1)
                        return overlapping[0];
                }

                // Several properties share the name words (the game has ten apartment garages,
                // three mansion garages, ...). The one that actually holds cars is the player's,
                // as long as exactly one of the candidates does.
                List<GarageProperty> withCars = best.Where(p => p.Used > 0).ToList();
                if (withCars.Count == 1)
                    return withCars[0];

                if (capacity > 0)
                {
                    List<GarageProperty> exactCapacity =
                        (withCars.Count > 0 ? withCars : best).Where(p => p.Size == capacity).ToList();
                    if (exactCapacity.Count == 1)
                        return exactCapacity[0];
                }

                // More than one owned property matches, so picking one would risk writing into
                // the wrong garage. The caller asks the user to choose from the saved list.
                log($"Saved garages: '{zoneName}' matches {best.Count} saved properties (" +
                    string.Join(", ", best.Select(p => p.Name)) +
                    "); no single target was chosen.");
                return null;
            }

            // No property name shares a word with the zone label. The slot count is still a
            // useful hint because garages.txt uses the property's real capacity.
            if (capacity > 0)
            {
                List<GarageProperty> matching = usable.Where(p => p.Size == capacity).ToList();
                if (matching.Count == 1)
                    return matching[0];

                List<GarageProperty> matchingWithCars = matching.Where(p => p.Used > 0).ToList();
                if (matchingWithCars.Count == 1)
                    return matchingWithCars[0];
            }

            return null;
        }

        /// <summary>
        /// Empties every garage slot and personal-vehicle entry of <paramref name="property"/>.
        /// Pack injection uses this so a pack replaces the garage instead of filling the next
        /// free slot. Slots are cleared before their entries, so the game never observes a slot
        /// that points at a blank personal vehicle.
        /// </summary>
        public int ClearProperty(GarageProperty property, out string note, IList<int> removedIds = null)
        {
            note = null;
            if (!Ready)
            {
                note = LastError ?? "the saved-garage structures were not located";
                return 0;
            }

            if (property == null)
            {
                note = "no saved garage was selected";
                return 0;
            }

            // Only write to a slot array that a stored vehicle confirmed. The predicted-index
            // fallback can point at a plausible-looking but wrong global, and writing there
            // corrupts unrelated script state (the game crashes).
            if (!garageVerified)
            {
                note = "the garage-slot array is not confirmed; refusing to clear it";
                return 0;
            }

            RefreshPropertyState();

            GarageProperty found = properties.FirstOrDefault(p => p.Index == property.Index);
            if (found == null)
            {
                note = "the selected saved garage is not mapped";
                return 0;
            }

            int size = UsableSize(found);
            if (size <= 0)
            {
                note = "the saved garage is outside the array this build uses";
                return 0;
            }

            int removed = 0;
            for (int slot = 1; slot <= size; slot++)
            {
                int index = found.Offset + slot - 1;
                if (index < 0 || index >= garageExtent)
                    continue;

                ulong value = SlotValue(index);
                int id = value > 0 && value <= (ulong)mpsvCount ? (int)value - 1 : -1;

                if (value != 0)
                {
                    engine.WriteGameMemory(garageAddress + (ulong)index * 8, new byte[8]);
                    if (garageSlots != null)
                        garageSlots[index] = 0;
                }

                // Only entries that the garage slot actually points at are removed. An entry
                // with no slot is a personal vehicle that is out of its garage; replacing the
                // garage must not delete the car the player is currently using.
                if (id >= 0 && id < mpsvCount && mpsvModels[id] != 0)
                {
                    ClearEntry(id);
                    removedIds?.Add(id);
                    removed++;
                }
            }

            RefreshPropertyState();
            note = $"cleared {removed} saved vehicle(s) from {found.Name}";
            return removed;
        }

        /// <summary>
        /// Removes a single saved car: the garage slot that points at it is cleared first, then its
        /// personal-vehicle entry. Slots go before entries so the game never sees a slot that points
        /// at a blank car. Only the entry the slot really references is touched, so a car that is out
        /// of its garage is not deleted by mistake.
        /// </summary>
        public bool RemoveVehicle(int id, out string note)
        {
            note = null;
            if (!Ready && !Locate())
            {
                note = LastError ?? "the saved-garage structures were not located";
                return false;
            }

            if (id < 0 || id >= mpsvCount || mpsvModels == null || mpsvModels[id] == 0)
            {
                note = "that car is no longer in the saved garage data";
                return false;
            }

            if (!garageVerified)
            {
                note = "the garage-slot array is not confirmed; refusing to clear it";
                return false;
            }

            RefreshPropertyState();

            int cleared = 0;
            for (int index = 0; index < garageExtent && garageSlots != null; index++)
            {
                if (garageSlots[index] != (ulong)(id + 1))
                    continue;

                engine.WriteGameMemory(garageAddress + (ulong)index * 8, new byte[8]);
                garageSlots[index] = 0;
                cleared++;
            }

            ClearEntry(id);
            RefreshPropertyState();

            note = cleared > 0
                ? $"removed the saved car (personal vehicle #{id}) from {cleared} garage slot(s)"
                : $"removed the saved car (personal vehicle #{id}); it was not parked in a garage slot";
            return true;
        }

        /// <summary>
        /// Writes the editor's settings into a car that is parked in the saved garage data. The car is
        /// not spawned, so no native is involved: its own personal-vehicle entry is rebuilt with the
        /// new colours, mods, plate and so on, and everything the editor does not cover (obtained
        /// time, gamer handle, unknown flags) stays as it was.
        /// </summary>
        public bool UpdateVehicle(int id, VehicleSettings settings, out string note)
        {
            note = null;
            if (!Ready && !Locate())
            {
                note = LastError ?? "the saved-garage structures were not located";
                return false;
            }

            if (settings == null)
            {
                note = "there are no settings to write";
                return false;
            }

            if (id < 0 || id >= mpsvCount || mpsvModels == null || mpsvModels[id] == 0)
            {
                note = "that car is no longer in the saved garage data";
                return false;
            }

            uint modelHash = mpsvModels[id];
            byte[] entry = BuildEntry(id, 0, settings, modelHash, id, false);
            if (entry == null)
            {
                note = "could not build the personal-vehicle entry";
                return false;
            }

            ulong address = mpsvAddress + 8 + (ulong)(id * mpsvStride * 8);
            engine.WriteGameMemory(address, entry);

            byte[] check = engine.ReadGameMemory(address, mpsvStride * 8);
            if (check == null || check.Length < mpsvStride * 8)
            {
                note = "could not read the saved car back";
                return false;
            }

            uint storedModel = U32(check, F_Model * 8);
            if (storedModel != modelHash)
            {
                note = $"the saved car did not keep the write (model 0x{storedModel:X8})";
                log("Saved garages: " + note);
                return false;
            }

            int at = 8 + id * mpsvStride * 8;
            if (mpsvData != null && at + mpsvStride * 8 <= mpsvData.Length)
                Buffer.BlockCopy(check, 0, mpsvData, at, mpsvStride * 8);

            note = $"personal vehicle #{id} updated (model 0x{modelHash:X8}, " +
                   $"colours {settings.Primary}/{settings.Secondary}, plate '{settings.Plate}')";
            log("Saved garages: " + note + ".");
            return true;
        }

        /// <summary>The saved garage a stored car belongs to, or null when the entry is gone.</summary>
        public GarageProperty PropertyOfVehicle(int id)
        {
            if (!MpsvReady || id < 0)
                return null;

            SavedVehicle vehicle = ReadVehicles().FirstOrDefault(v => v.Id == id);
            return vehicle != null && vehicle.PropertyIndex >= 0 ? PropertyByIndex(vehicle.PropertyIndex) : null;
        }

        private void ClearEntry(int id)
        {
            ulong address = mpsvAddress + 8 + (ulong)(id * mpsvStride * 8);
            engine.WriteGameMemory(address, new byte[mpsvStride * 8]);

            int at = 8 + id * mpsvStride * 8;
            if (mpsvData != null && at >= 0 && at + mpsvStride * 8 <= mpsvData.Length)
                Array.Clear(mpsvData, at, mpsvStride * 8);
            if (mpsvModels != null && id < mpsvModels.Length)
                mpsvModels[id] = 0;
            if (mpsvPersonal != null && id < mpsvPersonal.Length)
                mpsvPersonal[id] = false;
        }

        private static readonly HashSet<string> WordStop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "garage", "garages", "the", "and", "of", "level", "floor", "entrance",
            "workshop", "b1", "b2", "b3", "b4"
        };

        private static string[] Words(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new string[0];

            List<string> words = new List<string>();
            StringBuilder current = new StringBuilder();
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c))
                {
                    current.Append(char.ToLowerInvariant(c));
                    continue;
                }

                AddWord(words, current);
            }
            AddWord(words, current);

            return words.Distinct().ToArray();
        }

        private static void AddWord(List<string> words, StringBuilder current)
        {
            if (current.Length > 1 && !WordStop.Contains(current.ToString()))
                words.Add(current.ToString());
            current.Clear();
        }

        private static int SharedWords(string[] left, string[] right)
        {
            int score = 0;
            foreach (string word in left)
            {
                if (right.Contains(word, StringComparer.OrdinalIgnoreCase))
                    score++;
            }
            return score;
        }

        private ulong EntryRaw(int id, int qword)
        {
            if (mpsvData == null || id < 0 || id >= mpsvCount)
                return 0;

            int at = 8 + id * mpsvStride * 8 + qword * 8;
            if (at < 0 || at + 8 > mpsvData.Length)
                return 0;

            return BitConverter.ToUInt64(mpsvData, at);
        }

        private int EntryInt(int id, int qword)
        {
            return unchecked((int)(long)EntryRaw(id, qword));
        }

        /// <summary>
        /// Re-reads the personal-vehicle entries and the garage slots at the already located
        /// addresses. This is much faster and more reliable than locating the structures again on
        /// every Read garage, which occasionally fell back to an empty list when a scan missed.
        /// </summary>
        public bool Refresh()
        {
            if (!MpsvReady || mpsvAddress == 0 || mpsvCount <= 0 || mpsvStride <= 0)
                return false;

            int length = 8 + mpsvCount * mpsvStride * 8;
            byte[] data = ReadLarge(mpsvAddress, length);
            if (data == null || data.Length < length)
                return false;       // keep the last known-good copy

            mpsvData = data;
            for (int i = 0; i < mpsvCount; i++)
            {
                int entry = (1 + i * mpsvStride) * 8;
                mpsvModels[i] = U32(data, entry + F_Model * 8);
                mpsvPersonal[i] = mpsvModels[i] != 0 && U32(data, entry + F_IsPersonal * 8) != 0;
            }

            RefreshPropertyState();
            return true;
        }

        private int UsedSlots()
        {
            if (garageSlots == null)
                return 0;

            int used = 0;
            for (int x = 0; x < garageExtent; x++)
            {
                if (garageSlots[x] != 0)
                    used++;
            }

            return used;
        }

        public string Summary()
        {
            if (!Ready)
                return LastError ?? "saved garages not located";

            List<SavedVehicle> vehicles = ReadVehicles();
            if (vehicles.Count == 0)
                return "no saved garage vehicles";

            int parked = vehicles.Count(v => v.PropertyIndex >= 0);
            return $"{vehicles.Count} personal vehicle(s), {parked} in a garage: " +
                   string.Join(", ", vehicles.Where(v => v.PropertyIndex >= 0).Take(6)
                       .Select(v => v.Title + " (" + v.Garage + " " + v.Slot + ")"));
        }

        // ---- write ---------------------------------------------------------------------

        /// <summary>
        /// Adds a vehicle to the saved garage list the same way the game does it: garage position
        /// <c>property.Offset + slot - 1</c> belongs to personal-vehicle entry <c>id = position</c>
        /// (the stored value is that id + 1). The entry is filled first and the slot is pointed at
        /// it last, so the game never reads a half-written car.
        /// </summary>
        public bool AddVehicle(VehicleSettings settings, uint modelHash, GarageZone zone,
            IList<VehicleEntity> zoneVehicles, GarageProperty target, out string note)
        {
            note = null;
            if (!Ready && !Locate())
            {
                note = LastError ?? "the saved-garage structures were not located";
                return false;
            }

            if (modelHash == 0)
            {
                note = "the vehicle model hash is unknown";
                return false;
            }

            // A write must never guess a garage: that is what put packs into unrelated
            // properties. When no target was resolved the caller has to choose one explicitly.
            if (target == null)
            {
                note = zone != null && !string.IsNullOrWhiteSpace(zone.Name)
                    ? $"no saved garage was matched to '{zone.Name}' (choose it in the saved-garages list)"
                    : "no saved garage was selected";
                log("Saved garages: " + note + ".");
                return false;
            }

            if (!garageVerified)
            {
                note = "the garage-slot array is not confirmed; refusing to write a car into it";
                log("Saved garages: " + note + ".");
                return false;
            }

            GarageProperty property;
            int slot;
            string reason;
            if (!ChooseTarget(target, zone, zoneVehicles, out property, out slot, out reason))
            {
                note = reason;
                log("Saved garages: " + note + ".");
                return false;
            }

            int slotIndex = property.Offset + slot - 1;
            if (slotIndex < 0 || slotIndex >= garageExtent)
            {
                note = $"slot {slot} of {property.Name} maps outside the garage-slot array " +
                       $"(position {slotIndex}, extent {garageExtent})";
                log("Saved garages: " + note + ".");
                return false;
            }

            int id = AllocateEntryId(slotIndex);
            if (id < 0)
            {
                note = "every personal-vehicle entry is in use; no free saved car slot is left";
                log("Saved garages: " + note + ".");
                return false;
            }

            if (!WriteEntry(id, slot, settings, modelHash, out note))
                return false;

            ulong slotAddress = garageAddress + (ulong)slotIndex * 8;
            engine.WriteGameMemory(slotAddress, BitConverter.GetBytes((ulong)(id + 1)));

            if (garageSlots != null)
                garageSlots[slotIndex] = (ulong)(id + 1);
            RefreshPropertyState();

            byte[] check = engine.ReadGameMemory(slotAddress, 8);
            ulong stored = check != null && check.Length >= 8 ? BitConverter.ToUInt64(check, 0) : 0;
            if (stored != (ulong)(id + 1))
            {
                note = $"the garage slot did not keep the new entry (read back {stored}, expected {id + 1})";
                log("Saved garages: " + note);
                return false;
            }

            note = $"{reason}; saved as personal vehicle #{id} in {property.Name} slot {slot}";
            log("Saved garages: " + note + ".");
            return true;
        }

        private bool WriteEntry(int id, int slot, VehicleSettings settings, uint modelHash, out string note)
        {
            note = null;
            byte[] entry = BuildEntry(id, slot, settings, modelHash);
            if (entry == null)
            {
                note = "could not build the personal-vehicle entry";
                return false;
            }

            ulong address = mpsvAddress + 8 + (ulong)(id * mpsvStride * 8);

            // Publish the entry first with an empty model, then set the model last. The game
            // script never sees a half-written personal vehicle.
            SetRaw(entry, F_Model, 0);
            engine.WriteGameMemory(address, entry);
            engine.WriteGameMemory(address + (ulong)(F_Model * 8),
                BitConverter.GetBytes((ulong)modelHash));

            byte[] check = engine.ReadGameMemory(address, mpsvStride * 8);
            if (check == null || check.Length < mpsvStride * 8)
            {
                note = "could not read the new personal-vehicle entry back";
                return false;
            }

            uint storedModel = U32(check, F_Model * 8);
            if (storedModel != modelHash)
            {
                note = $"the personal-vehicle entry did not keep the write " +
                       $"(model 0x{storedModel:X8})";
                log("Saved garages: " + note);
                return false;
            }

            int at = 8 + id * mpsvStride * 8;
            if (mpsvData != null && at + mpsvStride * 8 <= mpsvData.Length)
                Buffer.BlockCopy(check, 0, mpsvData, at, mpsvStride * 8);
            if (mpsvModels != null && id >= 0 && id < mpsvModels.Length)
                mpsvModels[id] = storedModel;
            if (mpsvPersonal != null && id >= 0 && id < mpsvPersonal.Length)
                mpsvPersonal[id] = storedModel != 0 && U32(check, F_IsPersonal * 8) != 0;

            return true;
        }

        private byte[] BuildEntry(int id, int slot, VehicleSettings settings, uint modelHash,
            int templateId = -1, bool fresh = true)
        {
            byte[] entry = new byte[mpsvStride * 8];

            // Prefer a genuine entry as a template so the flags the tool does not know keep a
            // value the game accepts. If there is none, the defaults below are used. An update
            // reuses the car's own entry, so nothing but the edited fields changes.
            if (templateId >= 0 && mpsvData != null)
            {
                int own = 8 + templateId * mpsvStride * 8;
                if (own + entry.Length <= mpsvData.Length)
                    Buffer.BlockCopy(mpsvData, own, entry, 0, entry.Length);
            }
            else
            {
                for (int i = 0; i < mpsvCount; i++)
                {
                    if (i == id || mpsvModels[i] == 0 || mpsvData == null)
                        continue;

                    int at = 8 + i * mpsvStride * 8;
                    if (at + entry.Length <= mpsvData.Length)
                    {
                        Buffer.BlockCopy(mpsvData, at, entry, 0, entry.Length);
                        break;
                    }
                }
            }

            SetInt(entry, F_PlateIndex, Clamp(settings.PlateIndex, 0, 15));
            SetPlate(entry, settings.Plate, id);

            SetInt(entry, F_Colour1, Clamp(settings.Primary, 0, 160));
            SetInt(entry, F_Colour2, Clamp(settings.Secondary, 0, 160));
            SetInt(entry, F_Extra1, Clamp(settings.Pearlescent, 0, 160));
            SetInt(entry, F_Extra2, Clamp(settings.WheelColor, 0, 160));

            SetInt(entry, F_Mods, 49);

            // Every LSC slot, not just the performance upgrades: spoilers, bumpers, skirts, exhaust,
            // roll cage, grille, bonnet, wings, roof, horn, plates, interior trim, dials, seats,
            // steering wheel, hydraulics, engine block, aerials, tank, windows, livery, ...
            int[] mods = settings.EffectiveMods();
            for (int mod = 0; mod < VehicleSettings.ModSlots; mod++)
                SetInt(entry, F_ModFirst + mod, mods[mod] < 0 ? 0 : mods[mod]);

            SetInt(entry, F_SmokeR, Clamp(settings.SmokeR, 0, 255));
            SetInt(entry, F_SmokeG, Clamp(settings.SmokeG, 0, 255));
            SetInt(entry, F_SmokeB, Clamp(settings.SmokeB, 0, 255));
            SetInt(entry, F_Tint, Clamp(settings.WindowTint, 0, 6));

            SetInt(entry, F_Model, unchecked((int)modelHash));
            SetInt(entry, F_Livery, settings.Livery >= 0 ? settings.Livery : -1);
            SetInt(entry, F_WheelType, Clamp(settings.WheelType, 0, 11));
            // Interior and dashboard trim are ordinary colour slots in the saved entry (the live
            // game sets them with SET_VEHICLE_EXTRA_COLOURS 5 and 6), so store them the same way.
            SetInt(entry, F_ExtraColour5, Clamp(settings.Interior, 0, 160));
            SetInt(entry, F_ExtraColour6, Clamp(settings.Dashboard, 0, 160));

            // One RGB triplet serves both custom paints in this structure, so write whichever set
            // the editor enabled instead of always taking the primary (which zeroed a secondary-only
            // custom paint).
            int customR = settings.UseCustomPrimary ? settings.CustomPrimaryR
                : (settings.UseCustomSecondary ? settings.CustomSecondaryR : 0);
            int customG = settings.UseCustomPrimary ? settings.CustomPrimaryG
                : (settings.UseCustomSecondary ? settings.CustomSecondaryG : 0);
            int customB = settings.UseCustomPrimary ? settings.CustomPrimaryB
                : (settings.UseCustomSecondary ? settings.CustomSecondaryB : 0);
            SetInt(entry, F_CustomR, Clamp(customR, 0, 255));
            SetInt(entry, F_CustomG, Clamp(customG, 0, 255));
            SetInt(entry, F_CustomB, Clamp(customB, 0, 255));

            // Neon kit colour, only when the editor actually set one; otherwise the template's
            // value stays. The four on/off bits are not documented for this build.
            if (settings.WriteNeon)
            {
                SetInt(entry, F_NeonR, Clamp(settings.NeonR, 0, 255));
                SetInt(entry, F_NeonG, Clamp(settings.NeonG, 0, 255));
                SetInt(entry, F_NeonB, Clamp(settings.NeonB, 0, 255));
            }

            // Custom-colour bits 12 (secondary) and 13 (primary); extras and "stolen" stay clear.
            ulong flags1 = 0;
            if (settings.UseCustomSecondary) flags1 |= 1UL << 12;
            if (settings.UseCustomPrimary) flags1 |= 1UL << 13;
            SetRaw(entry, F_Flags1, flags1);

            if (mpsvStride > ReferenceStride)
            {
                // PS5 1.11 (Enhanced, 143 qwords): live occupied entries keep IsPersonal q94 = 0,
                // PersonalVehicleSlot q96 = 0xFFFFFFFF and a non-zero personal-vehicle flags word
                // at q104. Cloning the template preserves those build-specific fields instead of
                // overwriting them with PS4-era assumptions.
                if (fresh)
                {
                    for (int q = fPremiumPaid + 1; q < fPrimary; q++)
                        SetInt(entry, q, 0);
                    SetInt(entry, fPrice, 0);
                    SetInt(entry, fObtained, 1000 + id);
                }
            }
            else
            {
                SetInt(entry, F_IsPersonal, 1);
                // Flags2 bit 2: owned by the local player (the game sets it in func_1087).
                SetRaw(entry, F_Flags2, 1UL << 2);
                // PersonalVehicleSlot is the MPSV id, not the in-garage slot number: the game sets
                // the "PV_Slot" decorator to the personal-vehicle index (func_1120/func_1308).
                SetInt(entry, F_PvSlot, id);
                SetInt(entry, F_ImportExport, 0);
                SetInt(entry, F_TyreType, 2);

                // Personal-vehicle flags: HAS_INSURANCE only (destroyed / impounded / spawn toggle
                // stay clear), and the impound/premium timers zero for a freshly obtained car.
                SetRaw(entry, fPvFlags, 1UL << 2);
                SetInt(entry, fImpoundTime, 0);
                SetInt(entry, fPremiumPaid, 0);

                // The destroyer name and radio-station text of the template belong to the previous
                // owner. Clear both text blocks so the menu does not show a stranger's name. An
                // existing car keeps everything it already has.
                if (fresh)
                {
                    for (int q = fPremiumPaid + 1; q < fPrimary; q++)
                        SetInt(entry, q, 0);

                    // The game's own new-entry initialiser (func_1086 in am_mp_property_int) stores -1 in
                    // both "last respray" colour fields, 0 as the purchase price and the cloud time as
                    // the obtained time. The live colours live in f_5/f_6 above and are applied from there.
                    SetInt(entry, fPrimary, -1);
                    SetInt(entry, fSecondary, -1);
                    SetInt(entry, fPrice, 0);
                    SetInt(entry, fObtained, (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                }
            }

            // ObtainedTime, PlayerIndex, GamerHandle and the unknown flags are left at the
            // template's values: they are valid game data and the menu sorts/filters on them.

            return entry;
        }

        private static void SetPlate(byte[] entry, string plate, int id)
        {
            Array.Clear(entry, 8, 32);

            string text = string.IsNullOrWhiteSpace(plate)
                ? "PV" + id.ToString("D5")
                : plate.Trim().ToUpperInvariant();

            if (text.Length > 15)
                text = text.Substring(0, 15);

            byte[] bytes = Encoding.ASCII.GetBytes(text);
            Array.Copy(bytes, 0, entry, 8, Math.Min(bytes.Length, 15));
        }

        private static void SetInt(byte[] entry, int qword, int value)
        {
            SetRaw(entry, qword, unchecked((ulong)(long)value));
        }

        private static void SetRaw(byte[] entry, int qword, ulong value)
        {
            int at = qword * 8;
            if (at < 0 || at + 8 > entry.Length)
                return;

            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, entry, at, 8);
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            if (value < minimum) return minimum;
            if (value > maximum) return maximum;
            return value;
        }

        private bool ChooseTarget(GarageProperty target, GarageZone zone,
            IList<VehicleEntity> zoneVehicles, out GarageProperty property, out int slot,
            out string reason)
        {
            property = null;
            slot = 0;
            reason = string.Empty;

            RefreshPropertyState();

            if (target != null)
            {
                GarageProperty found = properties.FirstOrDefault(p => p.Index == target.Index);
                if (found == null)
                {
                    reason = "the selected saved garage is not mapped";
                    return false;
                }

                if (UsableSize(found) <= 0)
                {
                    reason = "the saved garage is outside the array this build uses";
                    return false;
                }

                slot = FirstFreeSlot(found);
                if (slot == 0)
                {
                    reason = found.Name + " is full";
                    return false;
                }

                property = found;
                reason = "using the selected saved garage";
                return true;
            }

            HashSet<uint> zoneHashes = new HashSet<uint>();
            if (zoneVehicles != null)
            {
                foreach (VehicleEntity vehicle in zoneVehicles)
                {
                    if (vehicle != null && vehicle.ModelHash != 0)
                        zoneHashes.Add(vehicle.ModelHash);
                }
            }

            int bestScore = int.MinValue;
            int bestOverlap = 0;
            int bestUsed = 0;

            foreach (GarageProperty candidate in properties)
            {
                int size = UsableSize(candidate);
                if (size <= 0)
                    continue;

                int free = FirstFreeSlot(candidate);
                if (free == 0)
                    continue;

                int used = 0;
                int overlap = 0;
                for (int s = 1; s <= size; s++)
                {
                    ulong value = SlotValue(candidate.Offset + s - 1);
                    if (value == 0 || value > (ulong)mpsvCount)
                        continue;

                    used++;
                    if (zoneHashes.Contains(mpsvModels[(int)value - 1]))
                        overlap++;
                }

                if (candidate.Special && used == 0)
                    continue;

                int capacity = CapacityMatch(zone, candidate);

                // Do not drop a car into an empty garage of a different size than the garage the
                // player selected; it would not be the property they are standing in.
                if (used == 0 && zone != null && zone.Capacity > 0 && capacity == 0)
                    continue;

                int score = overlap * 1000 + capacity * 200 + used * 5 -
                            (candidate.Special ? 60 : 0) - candidate.Index;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestOverlap = overlap;
                    bestUsed = used;
                    property = candidate;
                    slot = free;
                }
            }

            if (property == null)
            {
                reason = "every known garage slot is full";
                return false;
            }

            reason = bestOverlap > 0
                ? $"{bestOverlap} parked vehicle(s) match this garage"
                : bestUsed > 0
                    ? $"garage already holds {bestUsed} vehicle(s)"
                    : "empty garage with a free slot";

            return true;
        }

        /// <summary>First slot of <paramref name="property"/> whose garage slot qword is empty.</summary>
        private int FirstFreeSlot(GarageProperty property)
        {
            int size = UsableSize(property);
            for (int slot = 1; slot <= size; slot++)
            {
                int index = property.Offset + slot - 1;
                if (index < 0 || index >= mpsvCount || index >= garageExtent)
                    continue;
                if (SlotValue(index) == 0)
                    return slot;
            }

            return 0;
        }

        /// <summary>True when any garage slot points at <paramref name="id"/> (value = id + 1).</summary>
        private bool SlotReferences(int id)
        {
            if (garageSlots == null)
                return false;

            ulong wanted = (ulong)(id + 1);
            for (int x = 0; x < garageExtent && x < garageSlots.Length; x++)
                if (garageSlots[x] == wanted)
                    return true;

            return false;
        }

        /// <summary>
        /// Picks an unused personal-vehicle entry. Prefers the entry matching the garage position
        /// when it is free, otherwise the first free entry not referenced by any garage slot.
        /// </summary>
        private int AllocateEntryId(int preferred)
        {
            if (preferred >= 0 && preferred < mpsvCount &&
                mpsvModels[preferred] == 0 && !SlotReferences(preferred))
                return preferred;

            for (int id = 0; id < mpsvCount; id++)
                if (mpsvModels[id] == 0 && !SlotReferences(id))
                    return id;

            return -1;
        }

        private int Overlap(GarageProperty property, HashSet<uint> hashes)
        {
            int overlap = 0;
            int size = UsableSize(property);
            for (int slot = 1; slot <= size; slot++)
            {
                ulong value = SlotValue(property.Offset + slot - 1);
                if (value == 0 || value > (ulong)mpsvCount)
                    continue;

                if (hashes.Contains(mpsvModels[(int)value - 1]))
                    overlap++;
            }

            return overlap;
        }

        private static int CapacityMatch(GarageZone zone, GarageProperty property)
        {
            return CapacityScore(zone != null ? zone.Capacity : 0, property);
        }

        private static int CapacityScore(int capacity, GarageProperty property)
        {
            if (capacity <= 0)
                return 0;

            if (property.Size == capacity)
                return 2;

            // Apartments moved from 10 to 13 slots; treat a few extra slots as a match.
            if (property.Size > capacity && property.Size - capacity <= 3)
                return 1;

            return 0;
        }

        // ---- memory helpers ------------------------------------------------------------

        private byte[] ReadLarge(ulong address, int length)
        {
            const int chunk = 0x40000;
            if (length <= chunk)
                return engine.ReadGameMemory(address, length);

            byte[] buffer = new byte[length];
            int done = 0;
            int size = chunk;

            while (done < length)
            {
                int take = Math.Min(size, length - done);
                byte[] part = engine.ReadGameMemory(address + (ulong)done, take);
                if (part == null || part.Length < take)
                {
                    if (size > 0x4000)
                    {
                        size /= 2;
                        continue;
                    }

                    return null;
                }

                Buffer.BlockCopy(part, 0, buffer, done, take);
                done += take;
            }

            return buffer;
        }

        private static uint U32(byte[] data, int offset)
        {
            return offset >= 0 && offset + 4 <= data.Length
                ? BitConverter.ToUInt32(data, offset)
                : 0;
        }

        private static bool IsZero(byte[] data, int qword)
        {
            int at = qword * 8;
            if (at < 0 || at + 8 > data.Length)
                return false;

            return BitConverter.ToUInt64(data, at) == 0;
        }
    }
}
