using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Arise_RTM
{
    public sealed class LuaImportResult
    {
        public readonly List<StatEntry> Entries = new List<StatEntry>();
        public int SkippedGlobals;      // W(addr, value): script-global writes, not supported by this tool
        public int SkippedMasked;       // PM(...): masked packed bools, not supported
        public int SkippedBlocked;      // lines deliberately not run
        public readonly List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Reads the stat calls of a Lua script (S, SB, G, GB, P, simple for-loops, the weapons / packedRange tables)
    /// and turns them into the same writes the Debug tab's list runner uses. It is not a Lua interpreter:
    /// only these call shapes are understood and everything else is ignored.
    /// </summary>
    public static class LuaImport
    {
        private const string Val = @"(-?0[xX][0-9A-Fa-f]+|-?\d+|true|false)";
        private static readonly Regex Direct = new Regex(@"^(S|SB|G|GB)\(\s*""([^""]+)""\s*,\s*" + Val + @"\s*\)", RegexOptions.Compiled);
        private static readonly Regex Looped = new Regex(@"^(S|SB|G|GB)\(\s*""([^""]+)""\s*\.\.\s*i\s*,\s*" + Val + @"\s*\)", RegexOptions.Compiled);
        private static readonly Regex Weapon = new Regex(@"^S\(\s*p\s*\.\.\s*""([^""]+)""\s*,\s*" + Val + @"\s*\)", RegexOptions.Compiled);
        private static readonly Regex Packed = new Regex(@"^P\(\s*(\d+)\s*,\s*" + Val + @"\s*\)", RegexOptions.Compiled);
        private static readonly Regex ForNum = new Regex(@"^for\s+i\s*=\s*(\d+)\s*,\s*(\d+)\s+do\b(.*)$", RegexOptions.Compiled);
        private static readonly Regex Pair = new Regex(@"\{\s*(\d+)\s*,\s*(\d+)\s*\}", RegexOptions.Compiled);
        private static readonly Regex Quoted = new Regex(@"""([A-Za-z0-9_]+)""", RegexOptions.Compiled);

        // Anything matching this is never written (it would reset the game's cheat-detection counter).
        private static readonly Regex Blocked = new Regex(@"OVERALL_CHEAT", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static LuaImportResult Parse(string lua)
        {
            LuaImportResult r = new LuaImportResult();
            List<string> lines = new List<string>();
            foreach (string raw in (lua ?? "").Replace("\r\n", "\n").Split('\n'))
                lines.Add(StripComment(raw).Trim());

            List<string> weapons = new List<string>();
            List<int[]> ranges = new List<int[]>();

            for (int n = 0; n < lines.Count; n++)
            {
                string line = lines[n];
                if (line.Length == 0)
                    continue;

                // tables
                if (line.StartsWith("local weapons") || line.StartsWith("local packedRange"))
                {
                    bool isWeapons = line.StartsWith("local weapons");
                    string block = line;
                    while (!block.TrimEnd().EndsWith("}") || CountOf(block, '{') > CountOf(block, '}'))
                    {
                        if (++n >= lines.Count) break;
                        block += " " + lines[n];
                    }
                    if (isWeapons)
                        foreach (Match m in Quoted.Matches(block)) weapons.Add(m.Groups[1].Value);
                    else
                        foreach (Match m in Pair.Matches(block)) ranges.Add(new[] { int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value) });
                    continue;
                }

                if (line.StartsWith("local packedBools"))
                {
                    while (n + 1 < lines.Count && !lines[n].TrimEnd().EndsWith("}")) n++;
                    continue;
                }

                if (line.StartsWith("for _, p in ipairs(weapons)"))
                {
                    List<string> body = Body(lines, ref n);
                    foreach (string p in weapons)
                        foreach (string b in body)
                        {
                            Match m = Weapon.Match(b);
                            if (m.Success) AddInt(r, "MP_" + p + m.Groups[1].Value, m.Groups[2].Value);
                        }
                    continue;
                }

                if (line.StartsWith("for _, r in ipairs(packedRange)"))
                {
                    Body(lines, ref n);
                    foreach (int[] range in ranges)
                        for (int i = range[0]; i <= range[1]; i++)
                            r.Entries.Add(new StatEntry { Kind = StatEntryKind.PackedBool, Index = i, BoolValue = true });
                    continue;
                }

                Match f = ForNum.Match(line);
                if (f.Success)
                {
                    int a = int.Parse(f.Groups[1].Value), b2 = int.Parse(f.Groups[2].Value);
                    List<string> body;
                    string rest = f.Groups[3].Value.Trim();
                    if (rest.Length > 0)
                    {
                        if (rest.EndsWith("end")) rest = rest.Substring(0, rest.Length - 3).Trim();
                        body = new List<string> { rest };
                    }
                    else
                        body = Body(lines, ref n);

                    for (int i = a; i <= b2; i++)
                        foreach (string b in body)
                            Apply(r, b, i);
                    continue;
                }

                Apply(r, line, null);
            }

            if (r.SkippedGlobals > 0)
                r.Notes.Add($"{r.SkippedGlobals:N0} script-global writes (W) were skipped: this tool has no way to write script globals.");
            if (r.SkippedMasked > 0)
                r.Notes.Add($"{r.SkippedMasked:N0} masked packed writes (PM) were skipped: not supported.");
            if (r.SkippedBlocked > 0)
                r.Notes.Add($"{r.SkippedBlocked:N0} line(s) were deliberately not run (cheat-flag reset).");
            return r;
        }

        private static void Apply(LuaImportResult r, string line, int? loopIndex)
        {
            if (line.StartsWith("W(") || line.StartsWith("W ("))
            {
                r.SkippedGlobals++;
                return;
            }
            if (line.StartsWith("PM("))
            {
                r.SkippedMasked++;
                return;
            }

            Match m = loopIndex.HasValue ? Looped.Match(line) : Direct.Match(line);
            if (m.Success)
            {
                string name = m.Groups[2].Value + (loopIndex.HasValue ? loopIndex.Value.ToString(CultureInfo.InvariantCulture) : "");
                bool account = m.Groups[1].Value == "G" || m.Groups[1].Value == "GB";
                string full = account ? name : "MP_" + name;
                if (Blocked.IsMatch(full)) { r.SkippedBlocked++; return; }

                if (m.Groups[1].Value.EndsWith("B"))
                    r.Entries.Add(new StatEntry { Kind = StatEntryKind.Bool, Name = full, BoolValue = m.Groups[3].Value == "true" || m.Groups[3].Value == "1" });
                else
                    AddInt(r, full, m.Groups[3].Value);
                return;
            }

            m = Packed.Match(line);
            if (m.Success)
            {
                int index = int.Parse(m.Groups[1].Value);
                string v = m.Groups[2].Value;
                if (v == "true" || v == "false")
                    r.Entries.Add(new StatEntry { Kind = StatEntryKind.PackedBool, Index = index, BoolValue = v == "true" });
                else if (TryNumber(v, out int num))
                    r.Entries.Add(new StatEntry { Kind = StatEntryKind.PackedInt, Index = index, IntValue = num });
            }
        }

        private static void AddInt(LuaImportResult r, string name, string value)
        {
            if (Blocked.IsMatch(name)) { r.SkippedBlocked++; return; }
            if (value == "true" || value == "false") return;
            if (TryNumber(value, out int v))
                r.Entries.Add(new StatEntry { Kind = StatEntryKind.Int, Name = name, IntValue = v });
        }

        private static bool TryNumber(string text, out int value)
        {
            long n;
            bool neg = text.StartsWith("-");
            string t = neg ? text.Substring(1) : text;
            bool ok = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? long.TryParse(t.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n)
                : long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out n);
            if (neg) n = -n;
            value = unchecked((int)n);
            return ok && n >= int.MinValue && n <= uint.MaxValue;
        }

        private static List<string> Body(List<string> lines, ref int n)
        {
            List<string> body = new List<string>();
            while (++n < lines.Count)
            {
                if (lines[n] == "end") break;
                if (lines[n].Length > 0) body.Add(lines[n]);
            }
            return body;
        }

        private static int CountOf(string s, char c)
        {
            int k = 0;
            foreach (char ch in s) if (ch == c) k++;
            return k;
        }

        private static string StripComment(string line)
        {
            bool inString = false;
            for (int i = 0; i < line.Length - 1; i++)
            {
                if (line[i] == '"') inString = !inString;
                else if (!inString && line[i] == '-' && line[i + 1] == '-') return line.Substring(0, i);
            }
            return line;
        }
    }
}
