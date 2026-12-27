using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Arise_RTM
{
    /// <summary>
    /// Simple text pack used by Export / Inject. One block per vehicle:
    /// [vehicle], model=adder, plate=..., colours, mods, and so on.
    /// </summary>
    public static class VehiclePack
    {
        public const string Extension = "pack";
        private const string Header = "Arise RTM vehicle pack v1";

        public static void Write(string path, string garageName, IEnumerable<VehicleSettings> vehicles)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("# " + Header);
            text.AppendLine("garage=" + (garageName ?? string.Empty));
            text.AppendLine();

            foreach (VehicleSettings v in vehicles)
            {
                text.AppendLine("[vehicle]");
                Line(text, "model", v.Model);
                Line(text, "model_hash", v.ModelHash.ToString(CultureInfo.InvariantCulture));
                Line(text, "plate", v.Plate);
                Line(text, "plate_index", v.PlateIndex);
                Line(text, "primary", v.Primary);
                Line(text, "secondary", v.Secondary);
                Line(text, "pearlescent", v.Pearlescent);
                Line(text, "wheel_color", v.WheelColor);
                Line(text, "interior", v.Interior);
                Line(text, "dashboard", v.Dashboard);
                Line(text, "custom_primary", v.UseCustomPrimary ? 1 : 0);
                Line(text, "custom_primary_rgb", $"{v.CustomPrimaryR},{v.CustomPrimaryG},{v.CustomPrimaryB}");
                Line(text, "custom_secondary", v.UseCustomSecondary ? 1 : 0);
                Line(text, "custom_secondary_rgb", $"{v.CustomSecondaryR},{v.CustomSecondaryG},{v.CustomSecondaryB}");
                Line(text, "smoke_rgb", $"{v.SmokeR},{v.SmokeG},{v.SmokeB}");
                Line(text, "wheel_type", v.WheelType);
                Line(text, "front_wheels", v.FrontWheels);
                Line(text, "rear_wheels", v.RearWheels);
                Line(text, "window_tint", v.WindowTint);
                Line(text, "livery", v.Livery);
                Line(text, "mod_kit", v.ModKit);
                Line(text, "xenon_color", v.XenonColor);
                Line(text, "engine", v.Engine);
                Line(text, "brakes", v.Brakes);
                Line(text, "transmission", v.Transmission);
                Line(text, "suspension", v.Suspension);
                Line(text, "armor", v.Armor);
                Line(text, "turbo", v.Turbo ? 1 : 0);
                Line(text, "xenon", v.Xenon ? 1 : 0);
                Line(text, "tyre_smoke", v.TyreSmoke ? 1 : 0);
                Line(text, "custom_tyres", v.CustomTyres ? 1 : 0);
                Line(text, "bulletproof_tyres", v.BulletproofTyres);
                if (v.WriteNeon)
                {
                    Line(text, "neon", string.Join(",", v.NeonOn.Select(on => on ? "1" : "0")));
                    Line(text, "neon_rgb", $"{v.NeonR},{v.NeonG},{v.NeonB}");
                }

                // Every LSC mod slot (0-48) in one line: spoilers, bumpers, horn, trim, livery, ...
                Line(text, "mods", string.Join(",", v.EffectiveMods()));
                text.AppendLine();
            }

            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        }

        public static List<VehicleSettings> Read(string path, out string garageName)
        {
            garageName = string.Empty;
            List<VehicleSettings> vehicles = new List<VehicleSettings>();
            VehicleSettings current = null;
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            Action flush = () =>
            {
                if (current == null && values.Count == 0)
                    return;

                if (values.Count > 0)
                    vehicles.Add(FromValues(values));
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                current = null;
            };

            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#"))
                    continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    flush();
                    current = new VehicleSettings();
                    continue;
                }

                int separator = line.IndexOf('=');
                if (separator < 1)
                    continue;

                string key = line.Substring(0, separator).Trim();
                string value = line.Substring(separator + 1).Trim();

                if (string.Equals(key, "garage", StringComparison.OrdinalIgnoreCase) && values.Count == 0)
                    garageName = value;
                else
                    values[key] = value;
            }

            flush();
            return vehicles;
        }

        private static VehicleSettings FromValues(Dictionary<string, string> v)
        {
            VehicleSettings s = new VehicleSettings
            {
                Model = Text(v, "model"),
                ModelHash = Hash(v, "model_hash"),
                Plate = Text(v, "plate"),
                PlateIndex = Int(v, "plate_index"),
                Primary = Int(v, "primary"),
                Secondary = Int(v, "secondary"),
                Pearlescent = Int(v, "pearlescent"),
                WheelColor = Int(v, "wheel_color"),
                Interior = Int(v, "interior"),
                Dashboard = Int(v, "dashboard"),
                UseCustomPrimary = Int(v, "custom_primary") != 0,
                UseCustomSecondary = Int(v, "custom_secondary") != 0,
                WheelType = Int(v, "wheel_type"),
                FrontWheels = Int(v, "front_wheels", -1),
                RearWheels = Int(v, "rear_wheels", -1),
                WindowTint = Int(v, "window_tint"),
                Livery = Int(v, "livery", -1),
                ModKit = Int(v, "mod_kit"),
                XenonColor = Int(v, "xenon_color", -1),
                Engine = Int(v, "engine", -1),
                Brakes = Int(v, "brakes", -1),
                Transmission = Int(v, "transmission", -1),
                Suspension = Int(v, "suspension", -1),
                Armor = Int(v, "armor", -1),
                Turbo = Int(v, "turbo") != 0,
                Xenon = Int(v, "xenon") != 0,
                TyreSmoke = Int(v, "tyre_smoke") != 0,
                CustomTyres = Int(v, "custom_tyres") != 0,
                BulletproofTyres = Int(v, "bulletproof_tyres", -1)
            };

            // A full 49-slot mod table wins over the named performance keys above.
            if (v.ContainsKey("mods"))
                s.SetMods(Ints(v, "mods", VehicleSettings.ModSlots));

            if (v.ContainsKey("neon"))
            {
                int[] lights = Ints(v, "neon", VehicleSettings.NeonLightCount);
                for (int i = 0; i < lights.Length && i < VehicleSettings.NeonLightCount; i++)
                    s.NeonOn[i] = lights[i] != 0;
                s.WriteNeon = true;
            }

            if (v.ContainsKey("neon_rgb"))
            {
                int[] neon = Rgb(v, "neon_rgb");
                s.NeonR = neon[0];
                s.NeonG = neon[1];
                s.NeonB = neon[2];
                s.WriteNeon = true;
            }

            int[] rgb = Rgb(v, "custom_primary_rgb");
            s.CustomPrimaryR = rgb[0];
            s.CustomPrimaryG = rgb[1];
            s.CustomPrimaryB = rgb[2];

            rgb = Rgb(v, "custom_secondary_rgb");
            s.CustomSecondaryR = rgb[0];
            s.CustomSecondaryG = rgb[1];
            s.CustomSecondaryB = rgb[2];

            rgb = Rgb(v, "smoke_rgb");
            s.SmokeR = rgb[0];
            s.SmokeG = rgb[1];
            s.SmokeB = rgb[2];

            if (s.ModelHash == 0)
            {
                VehicleInfo info;
                if (VehicleCatalog.TryGetModel(s.Model, out info))
                    s.ModelHash = info.Hash;
            }

            return s;
        }

        private static void Line(StringBuilder text, string key, string value)
        {
            text.AppendLine(key + "=" + (value ?? string.Empty));
        }

        private static void Line(StringBuilder text, string key, int value)
        {
            text.AppendLine(key + "=" + value.ToString(CultureInfo.InvariantCulture));
        }

        private static string Text(Dictionary<string, string> v, string key)
        {
            string value;
            return v.TryGetValue(key, out value) ? value : string.Empty;
        }

        private static int Int(Dictionary<string, string> v, string key, int fallback = 0)
        {
            string text;
            int value;
            return v.TryGetValue(key, out text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value : fallback;
        }

        private static uint Hash(Dictionary<string, string> v, string key)
        {
            string text;
            uint value;
            if (!v.TryGetValue(key, out text))
                return 0;

            text = text.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return uint.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value) ? value : 0;

            return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private static int[] Rgb(Dictionary<string, string> v, string key)
        {
            string text;
            if (!v.TryGetValue(key, out text))
                return new int[3];

            string[] parts = text.Split(',');
            int[] values = new int[3];
            for (int i = 0; i < 3 && i < parts.Length; i++)
                int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]);

            return values;
        }

        /// <summary>A comma-separated int list padded/truncated to <paramref name="count"/> entries.</summary>
        private static int[] Ints(Dictionary<string, string> v, string key, int count)
        {
            int[] values = new int[count];
            string text;
            if (!v.TryGetValue(key, out text))
                return values;

            string[] parts = text.Split(',');
            for (int i = 0; i < count && i < parts.Length; i++)
                int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]);

            return values;
        }
    }
}
