using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Arise_RTM
{
    /// <summary>A garage zone: a name, a centre and a radius in the game world.</summary>
    public sealed class GarageZone
    {
        public const string WorldKey = "world";
        public const string SavedKey = "saved_garage";
        public const string AllLiveKey = "all_live";
        public const string CurrentAllKey = "current_all";

        /// <summary>Prefix of a zone that stands for one of the game's saved garages, e.g. "property:23".</summary>
        private const string PropertyPrefix = "property:";

        public static bool IsSavedKey(string key)
        {
            return string.Equals(key, SavedKey, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True for a zone built from the game's saved-garage list rather than a world interior.</summary>
        public static bool IsPropertyKey(string key)
        {
            return !string.IsNullOrEmpty(key) &&
                   key.StartsWith(PropertyPrefix, StringComparison.OrdinalIgnoreCase);
        }

        public static string PropertyKey(int index)
        {
            return PropertyPrefix + index.ToString(CultureInfo.InvariantCulture);
        }

        public static int PropertyIndexFromKey(string key)
        {
            if (!IsPropertyKey(key))
                return -1;

            int index;
            return int.TryParse(key.Substring(PropertyPrefix.Length), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out index) ? index : -1;
        }

        /// <summary>
        /// A selectable garage entry for one property in the game's saved-garage list. It carries no
        /// world position: the game owns the interior, so the tool identifies it by index instead.
        /// </summary>
        public static GarageZone ForProperty(GarageProperty property)
        {
            if (property == null)
                return null;

            return new GarageZone
            {
                Key = PropertyKey(property.Index),
                Name = property.Label,
                Kind = "saved",
                Radius = 0f,
                Capacity = property.Size,
                PropertyIndex = property.Index
            };
        }

        public static bool IsAllLiveKey(string key)
        {
            return string.Equals(key, AllLiveKey, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsCurrentAllKey(string key)
        {
            return string.Equals(key, CurrentAllKey, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A view built by the editor rather than a real garage in garages.txt.</summary>
        public static bool IsVirtualKey(string key)
        {
            return IsSavedKey(key) || IsAllLiveKey(key) || IsCurrentAllKey(key);
        }

        public string Key = string.Empty;
        public string Name = string.Empty;
        public string Kind = string.Empty;          // sp, online, saved
        public float X, Y, Z;
        public float Radius = 40f;
        public int Capacity;

        /// <summary>Index into the game's saved-garage list when this entry is a saved property, else -1.</summary>
        public int PropertyIndex = -1;

        public bool IsWorld => string.Equals(Key, WorldKey, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// This entry stands for a property in the game's saved-garage list. Its position is unknown
        /// (the game owns the interior), so cars for it are created next to the player.
        /// </summary>
        public bool IsProperty => PropertyIndex >= 0;

        public float DistanceTo(float x, float y, float z)
        {
            float dx = x - X, dy = y - Y, dz = z - Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public string Label
        {
            get
            {
                if (IsWorld || IsProperty)
                    return Name;

                return Capacity > 0 ? $"{Name}  ({Capacity} slots)" : Name;
            }
        }

        public override string ToString()
        {
            return Label;
        }

        public static GarageZone World()
        {
            return new GarageZone
            {
                Key = WorldKey,
                Name = "World / not in a garage",
                Kind = "world",
                Capacity = 200,
                Radius = 0f
            };
        }
    }

    /// <summary>
    /// The garage zones in garages.txt: key|name|kind|x|y|z|radius|capacity.
    /// Single-player garages come from the game data; online garages are the interior placements the
    /// game loads when a garage is active. The file is editable, so zones and names can be adjusted.
    ///
    /// World detection only knows the interiors listed here (and only while they are loaded), so it
    /// is used for live-car grouping. The garage pickers additionally list every property from the
    /// game's own saved-garage array by name, which is the only complete list of the player's
    /// garages. Keys of interiors seen with cars are remembered in owned_garages.txt.
    /// </summary>
    public static class GarageCatalog
    {
        private const string DetectedHeader =
            "# Garages detected with vehicles in them by the Vehicle Editor.\r\n" +
            "# One key per line, matching garages.txt. Delete a line (or this file) to forget it.\r\n" +
            "# Saved garages are also listed by name from the game's own garage array, so a key is\r\n" +
            "# only needed for the location-based interior detection.\r\n";

        private static readonly object sync = new object();
        private static string detectedPath;

        public static bool Loaded { get; private set; }
        public static string LoadError { get; private set; }
        public static List<GarageZone> Zones { get; } = new List<GarageZone>();

        /// <summary>Keys of garages that were seen with vehicles in them (or while the player was inside).</summary>
        public static HashSet<string> Detected { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void Load(string path)
        {
            Zones.Clear();
            Loaded = false;
            LoadError = null;

            string directory = string.IsNullOrEmpty(path) ? AppDomain.CurrentDomain.BaseDirectory : Path.GetDirectoryName(path);
            LoadDetected(Path.Combine(directory ?? AppDomain.CurrentDomain.BaseDirectory, "owned_garages.txt"));

            if (!File.Exists(path))
            {
                LoadError = "garages.txt was not found next to the tool.";
                AddFallback();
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
                    if (parts.Length < 6)
                        continue;

                    GarageZone zone = new GarageZone
                    {
                        Key = parts[0].Trim(),
                        Name = parts[1].Trim(),
                        Kind = parts.Length > 2 ? parts[2].Trim() : string.Empty,
                        X = ParseFloat(parts[3]),
                        Y = ParseFloat(parts[4]),
                        Z = ParseFloat(parts[5]),
                        Radius = parts.Length > 6 ? ParseFloat(parts[6], 40f) : 40f,
                        Capacity = parts.Length > 7 ? ParseInt(parts[7]) : 0
                    };

                    if (zone.Key.Length == 0 || zone.Name.Length == 0 || zone.IsWorld)
                        continue;

                    Zones.Add(zone);
                }

                Loaded = Zones.Count > 0;
                if (!Loaded)
                {
                    LoadError = "garages.txt contained no usable zones.";
                    AddFallback();
                }
            }
            catch (Exception ex)
            {
                LoadError = "Cannot read garages.txt: " + ex.Message;
                AddFallback();
            }
        }

        private static void LoadDetected(string path)
        {
            lock (sync)
            {
                detectedPath = path;
                Detected.Clear();

                try
                {
                    if (!File.Exists(path))
                        return;

                    foreach (string raw in File.ReadAllLines(path))
                    {
                        string key = raw.Trim();
                        if (key.Length == 0 || key.StartsWith("#"))
                            continue;
                        Detected.Add(key);
                    }
                }
                catch
                {
                    // A broken detection file only means the list starts empty again.
                }
            }
        }

        public static bool IsDetected(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return false;

            lock (sync)
                return Detected.Contains(key);
        }

        /// <summary>Remembers that this garage was seen with vehicles in it; writes the key to owned_garages.txt.</summary>
        public static void MarkDetected(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;

            lock (sync)
            {
                if (!Detected.Add(key))
                    return;

                try
                {
                    if (detectedPath == null)
                        detectedPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "owned_garages.txt");

                    if (!File.Exists(detectedPath))
                        File.AppendAllText(detectedPath, DetectedHeader);

                    File.AppendAllText(detectedPath, key + "\r\n");
                }
                catch
                {
                    // Detection still lives in memory for this session if the file cannot be written.
                }
            }
        }

        /// <summary>The zone the player is currently inside, if any.</summary>
        public static GarageZone ZoneAt(float x, float y, float z)
        {
            GarageZone best = null;
            float bestDistance = float.MaxValue;

            foreach (GarageZone zone in Zones)
            {
                if (zone == null || zone.IsWorld)
                    continue;

                float distance = zone.DistanceTo(x, y, z);
                if (distance <= zone.Radius && distance < bestDistance)
                {
                    best = zone;
                    bestDistance = distance;
                }
            }

            return best;
        }

        private static void AddFallback()
        {
            Zones.AddRange(new[]
            {
                new GarageZone { Key = "apartment_high", Name = "High-end apartment garage", Kind = "online", X = 229f, Y = -992f, Z = -100f, Radius = 55f, Capacity = 10 },
                new GarageZone { Key = "apartment_mid", Name = "Mid-range apartment garage", Kind = "online", X = 200f, Y = -1000f, Z = -100f, Radius = 45f, Capacity = 6 },
                new GarageZone { Key = "apartment_low", Name = "Low-end apartment garage", Kind = "online", X = 173f, Y = -1003f, Z = -100f, Radius = 45f, Capacity = 2 },
                new GarageZone { Key = "casino", Name = "Casino penthouse garage", Kind = "online", X = 1295f, Y = 230f, Z = -50f, Radius = 65f, Capacity = 10 },
                new GarageZone { Key = "agency", Name = "Agency garage", Kind = "online", X = -1070f, Y = -70f, Z = -100f, Radius = 65f, Capacity = 20 }
            });
        }

        private static float ParseFloat(string text, float fallback = 0f)
        {
            float value;
            return float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static int ParseInt(string text)
        {
            int value;
            return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }
    }
}
