using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using libdebug;

namespace Arise_RTM
{
    /// <summary>
    /// Core commands that rewrite a piece of text inside the running game.
    ///
    /// Mod menus and the game itself keep plenty of printable strings in memory (module data, text
    /// pools, heap buffers). This looks for one of them and overwrites it with something shorter,
    /// ending the new text with a zero byte so a C string stops right there. The bytes that were
    /// there first are kept, so RESTORE puts the exact original text back.
    ///
    /// Two scopes:
    ///   modules - the named mappings (the game executable and the loaded .sprx/.prx modules).
    ///             A few seconds, and that is where drawn menu labels normally live.
    ///   deep    - every readable mapping, including the multi-hundred-megabyte heaps. Slow
    ///             (the console link moves ~3 MB/s), so it is a separate choice.
    ///
    /// Found strings are cached per scan, together with their original bytes (also written to
    /// strings/backup.txt next to the core), so REPLACE and RESTORE do not scan again.
    /// </summary>
    internal sealed partial class CoreServer
    {
        private sealed class TextHit
        {
            public ulong Address;
            public bool Wide;        // UTF-16LE (two bytes per character) instead of UTF-8/ASCII
            public int Length;       // bytes the original text occupies in memory
            public byte[] Original;
            public string Region;
        }

        private readonly List<TextHit> textHits = new List<TextHit>();
        private string textFind = string.Empty;

        // ---- commands -----------------------------------------------------------------------

        private Dictionary<string, object> TextScanCmd(Dictionary<string, object> a)
        {
            if (!gameReady || engine == null || gamePid <= 0)
                return Reply(false, "Connect to the PS5 and to GTAV first.");

            string find = Str(a, "find").Trim();
            if (find.Length < 2)
                return Reply(false, "Type at least two characters to look for.");

            bool deep = Bool(a, "deep");
            int max = (int)Math.Max(1, Math.Min(64, Num(a, "max", 24)));

            // A previous scan (also from an earlier session, via strings/backup.txt) is re-used when
            // those addresses still hold the same bytes. That skips the long read.
            textHits.Clear();
            textFind = string.Empty;
            LoadTextBackupIfEmpty();
            if (textHits.Count > 0 && string.Equals(textFind, find, StringComparison.Ordinal))
            {
                List<TextHit> still = textHits.Where(h => TextHitStillHolds(h)).ToList();
                if (still.Count > 0)
                {
                    textHits.Clear();
                    textHits.AddRange(still);
                    Log($"Text: {still.Count} remembered place(s) still hold '{find}', no scan needed.");
                    return TextScanReply(find, deep);
                }
            }

            textHits.Clear();
            textFind = find;

            ProcessMap maps;
            try { maps = connection.GetProcessMaps(gamePid); }
            catch (Exception ex) { return Reply(false, "Could not list the game's memory: " + ex.Message); }

            // Readable mappings only. Named ones are the executable + modules; the rest are heaps and
            // stacks, which the deep scan also walks.
            List<MemoryEntry> scope = maps.entries
                .Where(e => (e.prot & 1) != 0 && e.end > e.start)
                .Where(e => deep || IsNamedRegion(e))
                .OrderBy(e => e.start)
                .ToList();

            if (scope.Count == 0)
                return Reply(false, "No readable memory was listed for the game.");

            long scopeBytes = 0;
            foreach (MemoryEntry e in scope)
                scopeBytes += (long)(e.end - e.start);

            byte[] ascii = Encoding.UTF8.GetBytes(find);
            byte[] wide = Encoding.Unicode.GetBytes(find);

            Log($"Text: looking for '{find}' in {scope.Count} region(s), {scopeBytes / 1024 / 1024} MB" +
                (deep ? " (deep scan)..." : " (game + modules)..."));

            const int chunk = 0x40000;
            long scanned = 0;
            long nextReport = 128L * 1024 * 1024;

            int index = 0;
            while (index < scope.Count && textHits.Count < max)
            {
                // Merge neighbouring mappings so one read covers several pages.
                ulong runStart = scope[index].start;
                ulong runEnd = scope[index].end;
                string regionName = scope[index].name;
                while (index + 1 < scope.Count && scope[index + 1].start == runEnd)
                {
                    index++;
                    runEnd = scope[index].end;
                    if (string.IsNullOrEmpty(regionName))
                        regionName = scope[index].name;
                }
                index++;

                for (ulong at = runStart; at < runEnd && textHits.Count < max; at += chunk)
                {
                    int want = (int)Math.Min((ulong)chunk, runEnd - at);
                    byte[] block = TryRead(at, want);
                    if (block == null)
                        continue;

                    scanned += block.Length;
                    CollectTextHits(block, at, ascii, false, regionName, max);
                    if (textHits.Count < max)
                        CollectTextHits(block, at, wide, true, regionName, max);

                    if (scanned >= nextReport)
                    {
                        Log($"Text: scanned {scanned / 1024 / 1024} of {scopeBytes / 1024 / 1024} MB, " +
                            $"{textHits.Count} hit(s) so far...");
                        nextReport += 256L * 1024 * 1024;
                    }
                }
            }

            if (textHits.Count == 0)
            {
                Log($"Text: '{find}' was not found ({scanned / 1024 / 1024} MB read).");
                return Reply(false, deep
                    ? $"'{find}' is not in the game memory right now. Open the screen that shows it, then scan again."
                    : $"'{find}' is not in the game or its modules. Try the deep scan (it also reads the heaps).");
            }

            SaveTextBackup();
            Log($"Text: {textHits.Count} hit(s) for '{find}' after {scanned / 1024 / 1024} MB: " +
                string.Join(", ", textHits.Take(6).Select(h => "0x" + h.Address.ToString("X12"))));

            return TextScanReply(find, deep);
        }

        private Dictionary<string, object> TextScanReply(string find, bool deep)
        {
            List<object> addresses = textHits
                .Select(h => (object)("0x" + h.Address.ToString("X12") + (h.Wide ? " (wide)" : string.Empty)))
                .ToList();

            Dictionary<string, object> reply = Reply(true,
                $"{textHits.Count} place(s) hold '{find}'. REPLACE TEXT writes the new text into all of them.");
            reply["count"] = textHits.Count;
            reply["addresses"] = addresses;
            reply["deep"] = deep;
            return reply;
        }

        private bool TextHitStillHolds(TextHit hit)
        {
            if (hit.Original == null || hit.Original.Length != hit.Length)
                return false;

            byte[] live = TryRead(hit.Address, hit.Length);
            return live != null && live.SequenceEqual(hit.Original);
        }

        private Dictionary<string, object> TextPatchCmd(Dictionary<string, object> a)
        {
            if (!gameReady || engine == null)
                return Reply(false, "Connect to the PS5 and to GTAV first.");

            string find = Str(a, "find").Trim();
            string replace = Str(a, "replace");
            if (textHits.Count == 0)
                return Reply(false, "Scan for the text first, then replace it.");
            if (!string.Equals(find, textFind, StringComparison.Ordinal))
                return Reply(false, "The text in the box changed since the scan. Scan again for '" + find + "'.");

            byte[] asciiNew = Encoding.UTF8.GetBytes(replace);
            byte[] wideNew = Encoding.Unicode.GetBytes(replace);

            int written = 0, skipped = 0, failed = 0;
            foreach (TextHit hit in textHits)
            {
                byte[] text = hit.Wide ? wideNew : asciiNew;
                if (text.Length > hit.Length)
                {
                    skipped++;
                    continue;
                }

                // New text, then zeros: a C string stops at the first zero, so nothing of the old
                // text shows after the new one.
                byte[] buffer = new byte[hit.Length];
                Array.Copy(text, buffer, text.Length);

                try { engine.WriteGameMemory(hit.Address, buffer); }
                catch { failed++; continue; }

                byte[] back = TryRead(hit.Address, hit.Length);
                if (back != null && back.SequenceEqual(buffer))
                    written++;
                else
                    failed++;
            }

            if (written == 0)
            {
                string why = skipped > 0
                    ? $"'{replace}' is longer than '{find}', so it does not fit. Use a shorter replacement."
                    : "Nothing could be written to those addresses. Scan again first.";
                return Reply(false, why);
            }

            Log($"Text: wrote '{replace}' over {written} of {textHits.Count} place(s) that held '{find}'" +
                (skipped > 0 ? $", {skipped} skipped (replacement too long)" : string.Empty) +
                (failed > 0 ? $", {failed} failed" : string.Empty) + ".");

            return Reply(true, $"'{replace}' written in {written} place(s). Open or refresh the menu to see it.");
        }

        private Dictionary<string, object> TextRestoreCmd()
        {
            if (!gameReady || engine == null)
                return Reply(false, "Connect to the PS5 and to GTAV first.");

            LoadTextBackupIfEmpty();
            if (textHits.Count == 0)
                return Reply(false, "There is no saved text to put back yet.");

            int restored = 0, failed = 0;
            foreach (TextHit hit in textHits)
            {
                if (hit.Original == null || hit.Original.Length != hit.Length)
                    continue;
                try
                {
                    engine.WriteGameMemory(hit.Address, hit.Original);
                    byte[] back = TryRead(hit.Address, hit.Length);
                    if (back != null && back.SequenceEqual(hit.Original))
                        restored++;
                    else
                        failed++;
                }
                catch { failed++; }
            }

            if (restored == 0)
                return Reply(false, "The original text could not be written back. Scan again first.");

            Log($"Text: put back '{textFind}' in {restored} place(s)" + (failed > 0 ? $", {failed} failed" : "") + ".");
            return Reply(true, $"Original text restored in {restored} place(s).");
        }

        // ---- scanning -------------------------------------------------------------------------

        private static bool IsNamedRegion(MemoryEntry e)
        {
            string name = e.name;
            return !string.IsNullOrEmpty(name) && !name.StartsWith("anon", StringComparison.OrdinalIgnoreCase);
        }

        private void CollectTextHits(byte[] block, ulong blockAddress, byte[] needle, bool wide,
                                     string region, int max)
        {
            int from = 0;
            while (textHits.Count < max)
            {
                int hit = IndexOf(block, needle, from);
                if (hit < 0)
                    return;

                byte[] original = new byte[needle.Length];
                Array.Copy(block, hit, original, 0, needle.Length);
                textHits.Add(new TextHit
                {
                    Address = blockAddress + (ulong)hit,
                    Wide = wide,
                    Length = needle.Length,
                    Original = original,
                    Region = region
                });
                from = hit + 1;
            }
        }

        // ---- backup ---------------------------------------------------------------------------

        private string TextBackupPath()
        {
            return Path.Combine(baseDirectory, "strings", "backup.txt");
        }

        private static string ToHex(byte[] data)
        {
            StringBuilder sb = new StringBuilder(data.Length * 2);
            foreach (byte b in data)
                sb.Append(b.ToString("X2"));
            return sb.ToString();
        }

        private static byte[] FromHex(string text)
        {
            if (text.Length % 2 != 0)
                throw new FormatException("Odd hex length.");

            byte[] data = new byte[text.Length / 2];
            for (int i = 0; i < data.Length; i++)
                data[i] = Convert.ToByte(text.Substring(i * 2, 2), 16);
            return data;
        }

        private void SaveTextBackup()
        {
            try
            {
                string path = TextBackupPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("find=" + textFind);
                foreach (TextHit hit in textHits)
                {
                    sb.Append(hit.Address.ToString("X"));
                    sb.Append(hit.Wide ? "|w|" : "|a|");
                    sb.AppendLine(ToHex(hit.Original));
                }
                File.WriteAllText(path, sb.ToString());
            }
            catch { }
        }

        private void LoadTextBackupIfEmpty()
        {
            if (textHits.Count > 0)
                return;

            try
            {
                string path = TextBackupPath();
                if (!File.Exists(path))
                    return;

                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0)
                        continue;
                    if (line.StartsWith("find=", StringComparison.Ordinal))
                    {
                        textFind = line.Substring(5);
                        continue;
                    }

                    string[] parts = line.Split('|');
                    if (parts.Length != 3)
                        continue;

                    ulong address;
                    if (!ulong.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber,
                                        System.Globalization.CultureInfo.InvariantCulture, out address))
                        continue;

                    byte[] original;
                    try { original = FromHex(parts[2]); }
                    catch { continue; }

                    textHits.Add(new TextHit
                    {
                        Address = address,
                        Wide = parts[1] == "w",
                        Length = original.Length,
                        Original = original,
                        Region = string.Empty
                    });
                }

                if (textHits.Count > 0)
                    Log($"Text: loaded {textHits.Count} saved place(s) for '{textFind}' from strings/backup.txt.");
            }
            catch { }
        }
    }
}
