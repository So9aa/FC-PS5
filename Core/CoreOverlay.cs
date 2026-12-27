using System;
using System.Collections.Generic;

namespace Arise_RTM
{
    /// <summary>
    /// Core commands for the game's UI colour. The GTA Online pause menu, player list, progress
    /// bars and header tabs draw with entries of the HUD colour palette, so the tool changes the
    /// palette entry itself instead of looking for a colour on screen:
    /// GET_HUD_COLOUR(index, &amp;r, &amp;g, &amp;b, &amp;a) reads an entry and
    /// REPLACE_HUD_COLOUR_WITH_RGBA(index, r, g, b, a) replaces it for the session.
    /// The first read is kept, so "restore" puts the exact values back that were there before.
    /// </summary>
    internal sealed partial class CoreServer
    {
        private const string HudReadKey = "tinker_get_hud_colour";
        private const string HudReplaceKey = "tinker_replace_hud_colour";
        private const string HudReplaceRgbaKey = "tinker_replace_hud_colour_with_rgba";

        // The lane routes calls through ReturnOffset 0x600..0x700 and Tinker strings start at
        // 0x700, so keep this out-pointer block at the top of the 0x1000 scratch area.
        private const int HudScratch = 0xF00;

        private sealed class HudPaletteEntry
        {
            public int Index;
            public string Name;
            public int R = -1;      // -1 until the live value has been read
            public int G;
            public int B;
            public int A = 255;
        }

        // HUD palette indexes. The FiveM enum defaults (9, 10, 11, 61, 63, 69, 116, 123,
        // 127, 134, 164) read back as zero on the PS5 1.11 build; these scan-verified
        // nonzero entries stand in for the same accent roles.
        private static readonly HudPaletteEntry[] HudPalette = BuildHudPalette();

        private static HudPaletteEntry[] BuildHudPalette()
        {
            int[] index = { 26, 198, 133, 62, 72, 64, 159, 98, 135, 138, 136 };
            string[] name =
            {
                "Blue", "Blue light", "Blue dark",
                "Menu blue", "Menu blue extra dark", "Menu yellow",
                "Freemode", "Freemode dark", "Item highlight",
                "North blue", "North blue official"
            };

            HudPaletteEntry[] list = new HudPaletteEntry[index.Length];
            for (int i = 0; i < index.Length; i++)
                list[i] = new HudPaletteEntry { Index = index[i], Name = name[i] };
            return list;
        }

        private sealed class HudSavedColour
        {
            public int R, G, B, A;
        }

        private readonly HudSavedColour[] hudOriginals = new HudSavedColour[HudPalette.Length];
        private bool hudCaptured;
        private bool hudApplied;

        private Dictionary<string, object> OverlayColoursCmd()
        {
            if (engine == null || !engine.IsReady)
                return Reply(false, "Connect to the game first.");

            if (!engine.IsAvailable(HudReadKey))
                return Reply(false, "The HUD colour handler is unavailable on this build.");

            int read = 0;
            foreach (HudPaletteEntry entry in HudPalette)
                if (ReadHudEntry(entry))
                    read++;

            if (read == 0)
                return Reply(false, "GET_HUD_COLOUR returned no values; the palette was not read.");

            if (!hudCaptured)
                CaptureHudOriginals();

            List<object> slots = new List<object>();
            foreach (HudPaletteEntry entry in HudPalette)
            {
                slots.Add(new Dictionary<string, object>
                {
                    { "index", entry.Index },
                    { "name", entry.Name },
                    { "r", entry.R < 0 ? 255 : entry.R },
                    { "g", entry.G },
                    { "b", entry.B },
                    { "a", entry.A },
                    { "read", entry.R >= 0 }
                });
            }

            Dictionary<string, object> reply = Reply(true, $"Read {read} HUD palette entries.");
            reply["slots"] = slots;
            reply["applied"] = hudApplied;
            return reply;
        }

        private Dictionary<string, object> OverlayApplyCmd(Dictionary<string, object> a)
        {
            if (engine == null || !engine.IsReady)
                return Reply(false, "Connect to the game first.");

            if (!engine.IsAvailable(HudReplaceRgbaKey))
                return Reply(false, "The HUD colour handler is unavailable on this build.");

            int r = ClampByte(Num(a, "r", 255));
            int g = ClampByte(Num(a, "g", 255));
            int b = ClampByte(Num(a, "b", 255));
            int alpha = ClampByte(Num(a, "a", 255));

            // Keep what the palette looked like before the first replacement, so restore is exact.
            // The values are read even when APPLY is pressed before READ PALETTE, otherwise restore
            // would have nothing to put back.
            if (!hudCaptured)
            {
                if (engine.IsAvailable(HudReadKey))
                    foreach (HudPaletteEntry entry in HudPalette)
                        if (entry.R < 0)
                            ReadHudEntry(entry);
                CaptureHudOriginals();
            }

            int written = 0;
            foreach (HudPaletteEntry entry in HudPalette)
            {
                engine.Call(HudReplaceRgbaKey, U(entry.Index), U(r), U(g), U(b), U(alpha));
                entry.R = r;
                entry.G = g;
                entry.B = b;
                entry.A = alpha;
                written++;
            }

            hudApplied = true;
            string hex = Hex(r, g, b, alpha);
            Log($"Game UI colour: {written} HUD palette entries replaced with {hex}.");
            return Reply(true, $"Game UI colour set to {hex}.");
        }

        private Dictionary<string, object> OverlayRestoreCmd()
        {
            if (engine == null || !engine.IsReady)
                return Reply(false, "Connect to the game first.");

            if (!engine.IsAvailable(HudReplaceRgbaKey))
                return Reply(false, "The HUD colour handler is unavailable on this build.");

            if (!hudCaptured)
                return Reply(false, "No colour has been read from the palette yet. Press Read palette first.");

            int restored = 0;
            for (int i = 0; i < HudPalette.Length; i++)
            {
                HudSavedColour saved = hudOriginals[i];
                if (saved == null)
                    continue;

                HudPaletteEntry entry = HudPalette[i];
                engine.Call(HudReplaceRgbaKey, U(entry.Index), U(saved.R), U(saved.G), U(saved.B), U(saved.A));
                entry.R = saved.R;
                entry.G = saved.G;
                entry.B = saved.B;
                entry.A = saved.A;
                restored++;
            }

            hudApplied = false;
            Log($"Game UI colour: restored {restored} HUD palette entries.");
            return Reply(true, restored > 0
                ? $"Restored {restored} HUD palette entries."
                : "Nothing was stored to restore; the palette was never read.");
        }

        private bool ReadHudEntry(HudPaletteEntry entry)
        {
            if (engine == null || !engine.IsAvailable(HudReadKey))
                return false;

            engine.WriteScratch(HudScratch, new byte[16]);
            ulong at = engine.NativeScratch(HudScratch);
            engine.Call(HudReadKey, U(entry.Index), at, at + 4, at + 8, at + 12);

            byte[] data = engine.ReadGameMemory(at, 16);
            if (data == null || data.Length < 16)
                return false;

            entry.R = ClampByte(BitConverter.ToInt32(data, 0));
            entry.G = ClampByte(BitConverter.ToInt32(data, 4));
            entry.B = ClampByte(BitConverter.ToInt32(data, 8));
            entry.A = ClampByte(BitConverter.ToInt32(data, 12));
            return true;
        }

        private void CaptureHudOriginals()
        {
            bool any = false;
            for (int i = 0; i < HudPalette.Length; i++)
            {
                HudPaletteEntry entry = HudPalette[i];
                if (entry.R < 0)
                    continue;

                // Never overwrite an original with a value that was already replaced.
                if (hudOriginals[i] == null)
                    hudOriginals[i] = new HudSavedColour { R = entry.R, G = entry.G, B = entry.B, A = entry.A };
                any = true;
            }

            if (any)
                hudCaptured = true;
        }

        private static int ClampByte(double value)
        {
            int v = (int)Math.Round(value);
            return v < 0 ? 0 : v > 255 ? 255 : v;
        }

        private static ulong U(int value)
        {
            return unchecked((uint)value);
        }

        private static string Hex(int r, int g, int b, int a)
        {
            return a >= 255
                ? $"#{r:X2}{g:X2}{b:X2}"
                : $"#{r:X2}{g:X2}{b:X2}{a:X2}";
        }
    }
}
