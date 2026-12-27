using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Arise_RTM
{
    /// <summary>
    /// Writes tunables through the game's own tunable memory. The script-side tunable natives only
    /// expose a hash, so the hash → address map has to come from a <c>tunables.ini</c> placed next to
    /// the core exe (one <c>hash = 0xVA</c> pair per line, VA image-relative like the dump).
    /// Without that file every write is refused with a clear message instead of writing a guess.
    /// </summary>
    public sealed class TinkerTunables
    {
        private readonly StatEngine engine;
        private readonly Action<string> log;
        private readonly Dictionary<uint, ulong> addresses = new Dictionary<uint, ulong>();

        public bool Loaded { get; private set; }
        public int Count { get { return addresses.Count; } }
        public string Source { get; private set; } = string.Empty;

        public TinkerTunables(StatEngine engine, Action<string> log)
        {
            this.engine = engine;
            this.log = log;
        }

        public bool Load(string path)
        {
            addresses.Clear();
            Loaded = false;
            Source = path ?? string.Empty;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                log("Tinker tunables: no tunables.ini next to the core; tunable writes are disabled.");
                return false;
            }

            try
            {
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[')
                        continue;

                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    string left = line.Substring(0, eq).Trim();
                    string right = line.Substring(eq + 1).Trim();
                    if (right.Length == 0)
                        continue;

                    uint hash;
                    if (!TryHash(left, out hash))
                        continue;

                    ulong address;
                    if (!TryParseNumber(right, out address) || address == 0)
                        continue;

                    addresses[hash] = address;
                }
            }
            catch (Exception ex)
            {
                log("Tinker tunables: " + ex.Message);
                return false;
            }

            Loaded = addresses.Count > 0;
            log($"Tinker tunables: {addresses.Count} hash(es) loaded from {Path.GetFileName(path)}.");
            return Loaded;
        }

        public bool Has(uint hash) { return addresses.ContainsKey(hash); }

        public bool TrySetInt(uint hash, int value, out string message)
        {
            ulong address;
            if (!TryAddress(hash, out address, out message))
                return false;

            engine.WriteGameMemory(address, BitConverter.GetBytes(value));
            message = null;
            return true;
        }

        public bool TrySetFloat(uint hash, float value, out string message)
        {
            ulong address;
            if (!TryAddress(hash, out address, out message))
                return false;

            engine.WriteGameMemory(address, BitConverter.GetBytes(value));
            message = null;
            return true;
        }

        public bool TrySetBool(uint hash, bool value, out string message)
        {
            return TrySetInt(hash, value ? 1 : 0, out message);
        }

        public bool TryGetInt(uint hash, out int value)
        {
            value = 0;
            ulong address;
            string ignored;
            if (!TryAddress(hash, out address, out ignored))
                return false;

            byte[] raw = engine.ReadGameMemory(address, 4);
            if (raw == null || raw.Length < 4)
                return false;

            value = BitConverter.ToInt32(raw, 0);
            return true;
        }

        private bool TryAddress(uint hash, out ulong address, out string message)
        {
            address = 0;
            message = null;
            if (!addresses.TryGetValue(hash, out ulong va))
            {
                message = $"Tunable {unchecked((int)hash)} (0x{hash:X8}) is not in tunables.ini; nothing was written. " +
                          "Drop a tunables.ini next to the core to enable tunable writes.";
                return false;
            }

            if (engine == null || !engine.IsReady)
            {
                message = "The game is not connected.";
                return false;
            }

            address = va >= 0x400000UL ? engine.GlobalAddress(va) : engine.Profile.AddressBase + va;
            return true;
        }

        private static bool TryHash(string text, out uint hash)
        {
            hash = 0;
            text = text.Trim();
            if (text.Length == 0)
                return false;

            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (ulong.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hex))
                {
                    hash = unchecked((uint)hex);
                    return true;
                }
                return false;
            }

            int signed;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out signed))
            {
                hash = unchecked((uint)signed);
                return true;
            }

            hash = JenkinsHash.Joaat(text);
            return true;
        }

        private static bool TryParseNumber(string text, out ulong value)
        {
            value = 0;
            text = text.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ulong.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
            return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }
}
