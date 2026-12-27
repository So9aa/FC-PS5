using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Arise_RTM
{
    /// <summary>One vehicle model from the shipped catalog (hash, code name, display name, class, type).</summary>
    public sealed class VehicleInfo
    {
        public uint Hash;
        public string Model = string.Empty;
        public string Display = string.Empty;
        public string ClassName = string.Empty;
        public int ClassId;
        public string Type = string.Empty;
        public string Manufacturer = string.Empty;

        public string Label
        {
            get
            {
                string name = string.IsNullOrWhiteSpace(Display) ? Model : Display;
                if (string.IsNullOrWhiteSpace(Manufacturer))
                    return name;

                return $"{name} ({TitleCase(Manufacturer)})";
            }
        }

        public override string ToString()
        {
            return Label;
        }

        /// <summary>Turns "TRUFFADE" / "ubermacht" into "Truffade" / "Ubermacht" for display.</summary>
        public static string TitleCase(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            string lower = text.Trim().ToLowerInvariant();
            return char.ToUpperInvariant(lower[0]) + lower.Substring(1);
        }
    }

    /// <summary>
    /// The vehicle catalog in vehicles.txt: hash|model|display|class|class_id|type|manufacturer.
    /// Loading is offline; the file sits next to the executable and can be edited.
    /// </summary>
    public static class VehicleCatalog
    {
        private static readonly List<VehicleInfo> all = new List<VehicleInfo>();
        private static readonly Dictionary<uint, VehicleInfo> byHash = new Dictionary<uint, VehicleInfo>();
        private static readonly Dictionary<string, VehicleInfo> byModel = new Dictionary<string, VehicleInfo>(StringComparer.OrdinalIgnoreCase);

        public static bool Loaded { get; private set; }
        public static string LoadError { get; private set; }
        public static IReadOnlyList<VehicleInfo> All => all;

        public static void Load(string path)
        {
            all.Clear();
            byHash.Clear();
            byModel.Clear();
            Loaded = false;
            LoadError = null;

            if (!File.Exists(path))
            {
                LoadError = "vehicles.txt was not found next to the tool.";
                return;
            }

            try
            {
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#"))
                        continue;

                    string[] parts = line.Split('|');
                    if (parts.Length < 3)
                        continue;

                    VehicleInfo info = new VehicleInfo
                    {
                        Hash = ParseHash(parts[0]),
                        Model = parts.Length > 1 ? parts[1].Trim() : string.Empty,
                        Display = parts.Length > 2 ? parts[2].Trim() : string.Empty,
                        ClassName = parts.Length > 3 ? parts[3].Trim() : string.Empty,
                        ClassId = parts.Length > 4 ? ParseInt(parts[4]) : 0,
                        Type = parts.Length > 5 ? parts[5].Trim() : string.Empty,
                        Manufacturer = parts.Length > 6 ? parts[6].Trim() : string.Empty
                    };

                    if (info.Hash == 0)
                        continue;

                    all.Add(info);
                    byHash[info.Hash] = info;
                    if (info.Model.Length > 0)
                        byModel[info.Model] = info;
                }

                all.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
                Loaded = all.Count > 0;
                if (!Loaded)
                    LoadError = "vehicles.txt contained no usable vehicles.";
            }
            catch (Exception ex)
            {
                LoadError = "Cannot read vehicles.txt: " + ex.Message;
            }
        }

        public static bool TryGetHash(uint hash, out VehicleInfo info)
        {
            return byHash.TryGetValue(hash, out info);
        }

        public static bool TryGetModel(string model, out VehicleInfo info)
        {
            info = null;
            return !string.IsNullOrWhiteSpace(model) && byModel.TryGetValue(model.Trim(), out info);
        }

        public static string NameOf(uint hash)
        {
            return byHash.TryGetValue(hash, out VehicleInfo info) ? info.Label : string.Empty;
        }

        private static uint ParseHash(string text)
        {
            text = text.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                uint hex;
                return uint.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hex) ? hex : 0;
            }

            uint value;
            return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private static int ParseInt(string text)
        {
            int value;
            return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }
    }
}
