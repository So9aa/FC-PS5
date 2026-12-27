using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Arise_RTM
{
    public sealed class FolderOutfit
    {
        public string File;
        public int Slot;                 // 1-based, 1..20
        public OutfitImport.ImportedOutfit Outfit;
        public string Problem;           // null when valid
    }

    /// <summary>
    /// Loads every .txt outfit in a folder. Format (one value per line):
    ///   name = ...   slot = 1   Top = 260   Top variation = 0   Undershirt = 238 ...
    /// Files without a slot line take the next free slot in file-name order (outfit 1 .. 20).
    /// </summary>
    public static class OutfitFolder
    {
        public const int MaxSlots = 20;

        private static readonly Dictionary<string, string> Parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "top", "top" }, { "undershirt", "undershirt" }, { "legs", "legs" }, { "feet", "feet" }, { "shoes", "feet" },
            { "accessories", "accessories" }, { "misc", "accessories" }, { "bags", "bags" }, { "bag", "bags" },
            { "mask", "mask" }, { "gloves", "gloves" }, { "decals", "decals" }, { "armor", "armor" }, { "hair", "hair" },
            { "hats", "hats" }, { "hat", "hats" }, { "glasses", "glasses" }, { "ears", "ears" }, { "earrings", "ears" },
            { "watches", "watches" }, { "watch", "watches" }, { "bracelets", "bracelets" }, { "bracelet", "bracelets" }
        };

        private static readonly Regex Line = new Regex(@"^\s*([A-Za-z ]+?)\s*=\s*(.*?)\s*$", RegexOptions.Compiled);

        public static List<FolderOutfit> Load(string folder)
        {
            List<string> files = Directory.GetFiles(folder, "*.txt").ToList();
            files.Sort(NaturalCompare);

            List<FolderOutfit> list = new List<FolderOutfit>();
            foreach (string path in files)
            {
                FolderOutfit item = new FolderOutfit { File = Path.GetFileName(path) };
                try { Parse(File.ReadAllText(path, Encoding.UTF8), item); }
                catch (Exception ex) { item.Problem = ex.Message; }

                // outfit_{slot}.txt: the number in the file name is the slot (1-20) and wins over a slot line
                Match nameMatch = Regex.Match(Path.GetFileNameWithoutExtension(path), @"^outfit[_\- ]?(\d+)$", RegexOptions.IgnoreCase);
                if (nameMatch.Success && item.Problem == null)
                    item.Slot = int.Parse(nameMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                list.Add(item);
            }

            // slots: explicit ones are kept, the rest fill the free numbers in order
            HashSet<int> used = new HashSet<int>(list.Where(o => o.Problem == null && o.Slot > 0).Select(o => o.Slot));
            int next = 1;
            foreach (FolderOutfit o in list.Where(o => o.Problem == null && o.Slot <= 0))
            {
                while (used.Contains(next)) next++;
                o.Slot = next;
                used.Add(next);
            }

            foreach (FolderOutfit o in list.Where(o => o.Problem == null))
            {
                if (o.Slot < 1 || o.Slot > MaxSlots)
                    o.Problem = $"slot {o.Slot} is outside 1-{MaxSlots}";
            }

            // two files on one slot: the later file wins, the earlier one is flagged
            foreach (var group in list.Where(o => o.Problem == null).GroupBy(o => o.Slot).Where(g => g.Count() > 1))
                foreach (FolderOutfit o in group.Take(group.Count() - 1))
                    o.Problem = $"slot {o.Slot} is also used by {group.Last().File}";

            return list.OrderBy(o => o.Slot == 0 ? int.MaxValue : o.Slot).ToList();
        }

        private static void Parse(string text, FolderOutfit item)
        {
            OutfitImport.ImportedOutfit outfit = new OutfitImport.ImportedOutfit();
            Dictionary<string, int> draw = new Dictionary<string, int>();
            Dictionary<string, int> tex = new Dictionary<string, int>();

            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string l = raw;
                int c = l.IndexOf('#');
                if (c >= 0) l = l.Substring(0, c);
                Match m = Line.Match(l);
                if (!m.Success) continue;

                string key = Regex.Replace(m.Groups[1].Value.Trim(), @"\s+", " ").ToLowerInvariant();
                string value = m.Groups[2].Value.Trim();

                if (key == "name") { outfit.Name = value; continue; }
                if (key == "slot")
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out item.Slot))
                        throw new FormatException("slot must be a number");
                    continue;
                }

                bool isTex = key.EndsWith(" variation");
                string part = isTex ? key.Substring(0, key.Length - " variation".Length) : key;
                if (!Parts.TryGetValue(part, out string canonical)) continue;
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                    throw new FormatException($"'{m.Groups[1].Value.Trim()}' must be a number, found '{value}'");

                (isTex ? tex : draw)[canonical] = v;
            }

            foreach (string part in draw.Keys.Union(tex.Keys))
            {
                draw.TryGetValue(part, out int d);
                tex.TryGetValue(part, out int t);
                outfit.Parts[part] = new OutfitImport.DrawTex { Draw = d, Tex = t };
            }

            if (outfit.Parts.Count == 0)
                throw new FormatException("no components found");

            item.Outfit = outfit;
        }

        private static int NaturalCompare(string a, string b)
        {
            string x = Path.GetFileNameWithoutExtension(a), y = Path.GetFileNameWithoutExtension(b);
            MatchCollection mx = Regex.Matches(x, @"\d+"), my = Regex.Matches(y, @"\d+");
            if (mx.Count > 0 && my.Count > 0
                && long.TryParse(mx[0].Value, out long nx) && long.TryParse(my[0].Value, out long ny) && nx != ny)
                return nx.CompareTo(ny);
            return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
        }
    }
}
