using System;
using System.Collections.Generic;
using System.IO;

namespace Arise_RTM
{
    /// <summary>Memory layout of the outfit slots for the supported game version (offsets.ini).</summary>
    public static class OutfitOffsets
    {
        /// <summary>Script-global index of the OutfitName slot 0 (PS5 1.11, g_SavedMPGlobals).
        /// Array layout matches Enhanced (YimMenuV2 g_SavedMPGlobals): OutfitName before OutfitShirt;
        /// OutfitCompDraw/Tex rows are 13 slots ([0]=12 count, [1..12]=component 0..11);
        /// OutfitPropID/Tex rows are 10 slots ([0]=9 count, [1..9]=prop 0..8).</summary>
        public const int Ps5OutfitNameIndex = 2362445;

        public static ulong NamesBase { get; private set; }
        public static ulong ClothesDrawDelta { get; private set; }
        public static ulong ClothesTexDelta { get; private set; }
        public static int ClothesSlotStride { get; private set; }
        public static ulong PropsDrawDelta { get; private set; }
        public static ulong PropsTexDelta { get; private set; }
        public static int PropsSlotStride { get; private set; }
        public static int SlotSize { get; private set; }
        public static int SlotCount { get; private set; }

        /// <summary>True once a usable outfit-name base is known for the current session.</summary>
        public static bool Ready => NamesBase != 0;

        private static bool runtimeResolved;

        /// <summary>Drops a base that was resolved from live script globals (session teardown).</summary>
        public static void ClearResolvedBase()
        {
            if (!runtimeResolved)
                return;
            NamesBase = 0;
            runtimeResolved = false;
        }

        private static readonly string OffsetsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "offsets.ini");

        /// <summary>
        /// Resolves the outfit-slot base from the live script-global block table instead of a baked
        /// vanilla_base. Used on PS5 1.11 where the globals block table is heap-allocated and moves
        /// every session. Returns false when the globals are not available yet.
        /// </summary>
        public static bool ResolveFromGlobals(ScriptGlobals globals, Action<string> log)
        {
            if (globals == null || !globals.Located)
            {
                log?.Invoke("Outfits: script globals are not located yet.");
                return false;
            }

            ulong address = globals.Address(Ps5OutfitNameIndex);
            if (address == 0)
            {
                log?.Invoke($"Outfits: script global {Ps5OutfitNameIndex} (block {Ps5OutfitNameIndex >> ScriptGlobals.BlockShift}) is not mapped.");
                return false;
            }

            NamesBase = address;
            runtimeResolved = true;
            log?.Invoke($"Outfits: base resolved from script globals at 0x{address:X} " +
                $"(block {Ps5OutfitNameIndex >> ScriptGlobals.BlockShift}, offset 0x{(Ps5OutfitNameIndex & ScriptGlobals.BlockMask) * 8:X}).");
            return true;
        }

        public static void Load(string gameVersion)
        {
            Dictionary<string, string> offsets = ParseSection(OffsetsPath, gameVersion);
            if (offsets.Count == 0)
                throw new InvalidOperationException($"Section [{gameVersion}] not found in offsets.ini.");

            NamesBase = Number(offsets, "vanilla_base");
            ClothesDrawDelta = Number(offsets, "clothes_draw_delta");
            ClothesTexDelta = Number(offsets, "clothes_tex_delta");
            ClothesSlotStride = (int)Number(offsets, "clothes_slot_stride");
            PropsDrawDelta = Number(offsets, "props_draw_delta");
            PropsTexDelta = Number(offsets, "props_tex_delta");
            PropsSlotStride = (int)Number(offsets, "props_slot_stride");
            SlotSize = (int)Number(offsets, "slot_size");
            SlotCount = (int)Number(offsets, "slot_count");
            runtimeResolved = false;
        }

        private static Dictionary<string, string> ParseSection(string path, string sectionName)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path))
                return values;

            bool inSection = false;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#"))
                    continue;

                if (line.StartsWith("["))
                {
                    inSection = string.Equals(line.Trim('[', ']').Trim(), sectionName, StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                int separator = line.IndexOf('=');
                if (!inSection || separator < 1)
                    continue;

                string value = line.Substring(separator + 1).Trim();
                int comment = value.IndexOfAny(new[] { '#', ';' });
                if (comment > 0)
                    value = value.Substring(0, comment).Trim();

                values[line.Substring(0, separator).Trim()] = value;
            }

            return values;
        }

        private static ulong Number(Dictionary<string, string> values, string key)
        {
            if (!values.TryGetValue(key, out string raw))
                throw new InvalidOperationException($"Key '{key}' is missing in offsets.ini.");

            raw = raw.Trim();
            return raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToUInt64(raw.Substring(2), 16)
                : ulong.Parse(raw);
        }
    }
}
