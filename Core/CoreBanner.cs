using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using libdebug;

namespace Arise_RTM
{
    /// <summary>
    /// Core commands that replace the interaction menu header texture inside the running game.
    ///
    /// The menu header is the game's own <c>interaction_bgd</c> sprite from commonmenu: a 512x128 BC1
    /// texture. Inside the txd page the game keeps one small descriptor per texture
    /// (width/height/format/name pointer/pixel pointer), so the tool finds the sprite by its name,
    /// reads the descriptor and overwrites the pixel block in place. The original bytes are kept, so
    /// RESTORE puts the untouched sprite back.
    ///
    /// Layout of the descriptor, confirmed against the live 1.57 page:
    ///   +0x10  byte  format id (0x47 = BC1, 0x4D = BC3), second byte mip-ish count
    ///   +0x18  u16 width, u16 height
    ///   +0x28  pointer to the texture name ("interaction_bgd")
    ///   +0x48  pointer to the pixel data
    ///   +0x50  pixel byte count
    ///
    /// The txd page lives in heap memory, so a scan is the only way to find it from scratch. The
    /// address is pinned in offsets.ini (<c>banner_descriptor</c>) once it is known: every locate
    /// then reads that one descriptor and verifies it, instead of reading hundreds of megabytes.
    /// </summary>
    internal sealed partial class CoreServer
    {
        private const string BannerTextureName = "interaction_bgd";
        private const int BannerFormatBc1 = 0x47;
        private const int BannerDescriptorSize = 0x90;

        private ulong bannerDescriptor;
        private ulong bannerPinnedDescriptor;   // absolute address from offsets.ini (banner_descriptor)
        private List<ulong> bannerPointerRvas = new List<ulong>(); // image-relative qwords that lead to the descriptor
        private ulong[] bannerPointerOffsets;   // dereference chain for banner_pointer
        private bool bannerOffsetLoaded;
        private bool bannerScanFallback;        // banner_scan_fallback: allow the scan when the pin is stale
        private ulong bannerPixels;
        private int bannerWidth = 512;
        private int bannerHeight = 128;
        private int bannerByteCount;
        private bool bannerCaptured;
        private string bannerBackup = string.Empty;

        private sealed class BannerDescriptor
        {
            public ulong Address;
            public ulong Pixels;
            public ulong Size;
            public int Width;
            public int Height;
            public int Format;
            public string Name;
        }

        private Dictionary<string, object> BannerScanCmd(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the PS5 and to GTAV first.");

            // force=1 ignores the pinned offset and the session cache and really scans. That is the
            // one-off refresh after a game update or a heap that moved; normal applies never scan.
            // scan=1 (the LOCATE button) may scan when the pin is stale, but still uses a good pin.
            bool force = Bool(a, "force");
            bool allowScan = Bool(a, "scan");
            bool quick = Bool(a, "quick");

            string error;
            BannerDescriptor found = LocateBanner(out error, force, allowScan, quick);
            if (found == null)
                return Reply(false, error);

            Log($"Banner: {BannerTextureName} at {found.Address:X12}, {found.Width}x{found.Height}, " +
                $"format 0x{found.Format:X2}, {found.Size} bytes of pixels at {found.Pixels:X12}.");

            Dictionary<string, object> reply = Reply(true,
                $"{found.Width} x {found.Height} header texture found at 0x{found.Address:X12} " +
                $"({found.Size} bytes at 0x{found.Pixels:X12}).");
            reply["address"] = found.Address;
            reply["pixels"] = found.Pixels;
            reply["width"] = found.Width;
            reply["height"] = found.Height;
            reply["size"] = (int)found.Size;
            reply["format"] = found.Format;
            reply["name"] = found.Name;
            reply["captured"] = bannerCaptured;
            reply["pinned"] = bannerPinnedDescriptor != 0;
            return reply;
        }

        private Dictionary<string, object> BannerStateCmd()
        {
            LoadBannerOffset();

            Dictionary<string, object> reply = Reply(true, string.Empty);
            reply["ready"] = gameReady;
            reply["captured"] = bannerCaptured;
            reply["backup"] = bannerBackup;
            reply["width"] = bannerWidth;
            reply["height"] = bannerHeight;
            reply["size"] = bannerByteCount;
            reply["pinned"] = bannerPinnedDescriptor != 0;

            string error = string.Empty;
            BannerDescriptor live = gameReady ? ValidateBanner(bannerDescriptor, out error) : null;
            if (live == null)
                live = gameReady ? LocateBanner(out error) : null;

            reply["found"] = live != null;
            if (live != null)
            {
                reply["address"] = live.Address;
                reply["pixels"] = live.Pixels;
                reply["msg"] = $"{live.Width} x {live.Height} header texture at 0x{live.Address:X12}.";
            }
            else if (gameReady)
            {
                reply["msg"] = error;
            }
            return reply;
        }

        private Dictionary<string, object> BannerApplyCmd(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the PS5 and to GTAV first.");

            string path = Str(a, "path");
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return Reply(false, "The prepared banner file was not found: " + (path ?? "(none)"));

            byte[] payload;
            try { payload = File.ReadAllBytes(path); }
            catch (Exception ex) { return Reply(false, "Could not read the banner file: " + ex.Message); }

            string error;
            BannerDescriptor target = LocateBanner(out error);
            if (target == null)
                return Reply(false, error);

            if (target.Format != BannerFormatBc1)
                return Reply(false, $"The live header texture is format 0x{target.Format:X2}, not BC1. Nothing was written.");

            if ((ulong)payload.Length != target.Size)
                return Reply(false, $"The banner is {payload.Length} bytes but this texture needs {target.Size}. " +
                                    "Export it at " + target.Width + " x " + target.Height + ".");

            // Keep the untouched pixels first: this is what RESTORE writes back, whatever happens next.
            if (!bannerCaptured || bannerByteCount != payload.Length)
            {
                byte[] original = engine.ReadGameMemory(target.Pixels, payload.Length);
                if (original == null || original.Length != payload.Length)
                    return Reply(false, "The original header pixels could not be read, so nothing was written.");

                string dir = Path.Combine(baseDirectory, "banner");
                try { Directory.CreateDirectory(dir); } catch { }
                string file = Path.Combine(dir, "header_original.bin");
                try
                {
                    File.WriteAllBytes(file, original);
                    File.WriteAllText(Path.Combine(dir, "header_original.txt"),
                        $"interaction_bgd {target.Width}x{target.Height} BC1\r\n" +
                        $"descriptor 0x{target.Address:X12}\r\npixels 0x{target.Pixels:X12}\r\n" +
                        $"bytes {original.Length}\r\nwritten {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n");
                }
                catch (Exception ex)
                {
                    return Reply(false, "Could not save the original header pixels: " + ex.Message);
                }

                bannerCaptured = true;
                bannerBackup = file;
                Log($"Banner: saved the original header pixels to {file}.");
            }

            engine.WriteGameMemory(target.Pixels, payload);

            byte[] check = engine.ReadGameMemory(target.Pixels, Math.Min(64, payload.Length));
            bool verified = check != null && check.Length == Math.Min(64, payload.Length);
            if (verified)
            {
                for (int i = 0; i < check.Length; i++)
                {
                    if (check[i] != payload[i]) { verified = false; break; }
                }
            }

            bannerDescriptor = target.Address;
            bannerPixels = target.Pixels;
            bannerWidth = target.Width;
            bannerHeight = target.Height;
            bannerByteCount = payload.Length;

            if (!verified)
                return Reply(false, "GTA did not keep the bytes that were written; the header was not changed.");

            Log($"Banner: wrote {payload.Length} bytes to {target.Pixels:X12} ({target.Width}x{target.Height}).");
            Dictionary<string, object> reply = Reply(true,
                $"Header texture replaced ({target.Width} x {target.Height}). Open the interaction menu to see it.");
            reply["address"] = target.Address;
            reply["pixels"] = target.Pixels;
            reply["bytes"] = payload.Length;
            return reply;
        }

        private Dictionary<string, object> BannerRestoreCmd()
        {
            if (!gameReady)
                return Reply(false, "Connect to the PS5 and to GTAV first.");

            string file = bannerBackup;
            if (string.IsNullOrEmpty(file) || !File.Exists(file))
                file = Path.Combine(baseDirectory, "banner", "header_original.bin");
            if (!File.Exists(file))
                return Reply(false, "No original header pixels were saved yet, so there is nothing to restore.");

            byte[] original;
            try { original = File.ReadAllBytes(file); }
            catch (Exception ex) { return Reply(false, "Could not read the saved header pixels: " + ex.Message); }

            string error;
            BannerDescriptor target = LocateBanner(out error);
            if (target == null)
                return Reply(false, error);

            if ((ulong)original.Length != target.Size)
                return Reply(false, $"The saved pixels are {original.Length} bytes but the live texture needs {target.Size}. " +
                                    "The texture size changed, so the backup does not belong to it.");

            engine.WriteGameMemory(target.Pixels, original);
            bannerDescriptor = target.Address;
            bannerPixels = target.Pixels;
            bannerByteCount = original.Length;

            Log($"Banner: restored {original.Length} bytes of original header pixels to {target.Pixels:X12}.");
            return Reply(true, "Original header texture restored.");
        }

        // ---- locating the sprite -------------------------------------------------------------

        /// <summary>Cheap check of a known descriptor address: read it back and confirm it is still ours.</summary>
        private BannerDescriptor ValidateBanner(ulong address, out string error)
        {
            error = null;
            if (address == 0 || engine == null || !engine.IsReady)
            {
                error = "No header texture has been located in this session yet.";
                return null;
            }

            byte[] d = TryRead(address, BannerDescriptorSize);
            if (d == null)
            {
                error = "The known header texture address no longer reads.";
                return null;
            }

            BannerDescriptor info = ReadDescriptor(address, d);
            if (info == null)
            {
                error = "The known header texture address no longer holds the header descriptor.";
                return null;
            }

            return info;
        }

        /// <summary>
        /// Resolves the descriptor cheapest first: the address this session already used, then the
        /// offset pinned in offsets.ini, and only afterwards (when allowed) the full page scan.
        /// A pinned offset is what keeps an automatic APPLY on a fresh connection from reading
        /// hundreds of megabytes.
        /// </summary>
        private BannerDescriptor LocateBanner(out string error, bool forceScan = false, bool allowScan = false,
            bool quickScan = false)
        {
            error = null;
            if (engine == null || !engine.IsReady || gamePid <= 0)
            {
                error = "The game memory is not reachable.";
                return null;
            }

            LoadBannerOffset();

            if (bannerDescriptor == 0)
                LoadBannerAddress();

            if (!forceScan)
            {
                BannerDescriptor known = ValidateBanner(bannerDescriptor, out string knownError);
                if (known != null)
                    return Accept(known);

                // The chain is the restart-proof one: a static qword plus offsets, so it follows the
                // txd page to whatever address this session put it at.
                BannerDescriptor chained = ResolvePinnedPointer(out _);
                if (chained != null)
                {
                    Log($"Banner: pointer chain resolved the descriptor at 0x{chained.Address:X12} (no scan).");
                    return Accept(chained);
                }

                if (bannerPinnedDescriptor != 0 && bannerPinnedDescriptor != bannerDescriptor)
                {
                    known = ValidateBanner(bannerPinnedDescriptor, out knownError);
                    if (known != null)
                        return Accept(known);
                }

                // With a pinned address the tool never scans. A stale pin must not turn an apply
                // into minutes of reads (and a failed write) when the sprite is simply not loaded
                // yet; a forced scan is the explicit way to refresh it.
                if ((bannerPointerRvas.Count > 0 || bannerPinnedDescriptor != 0) && !bannerScanFallback && !allowScan)
                {
                    string what = bannerPointerRvas.Count > 0
                        ? $"pointer chain (rva 0x{bannerPointerRvas[0]:X})"
                        : $"offset 0x{bannerPinnedDescriptor:X12}";
                    error = $"The pinned banner {what} does not resolve to '{BannerTextureName}' right now. " +
                            "Open the interaction menu once, then try again " +
                            "(or refresh the offset with banner_scan force=1).";
                    Log("Banner: " + error);
                    return null;
                }
            }

            // ps4debug can scan the game's memory on the console itself, which turns a locate into a
            // few seconds instead of hundreds of megabytes over the link. Every hit is validated
            // like any other, so a wrong answer can only cost time, never a write. The on-console
            // scan does not cover every mapping, so an empty answer is never treated as final: the
            // page scan below still runs.
            BannerDescriptor daemon = ScanWithDaemon();
            if (daemon != null)
                return Accept(daemon);

            // The background retry (quickScan) asks every few seconds, so it never walks the pages.
            if (quickScan)
            {
                error = "The interaction menu header texture is not loaded in the game memory. " +
                        "Open the interaction menu and leave it on screen.";
                return null;
            }

            byte[] name = Encoding.ASCII.GetBytes(BannerTextureName);
            ProcessMap maps;
            try { maps = connection.GetProcessMaps(gamePid); }
            catch (Exception ex)
            {
                error = "Could not list the game's memory: " + ex.Message;
                return null;
            }

            // Txds live in 64 KB pages, and the page that holds the sprite carries both the name pool and
            // the descriptors. Falling back to 256 KB mappings costs little when the pages moved.
            // Pages near the last known descriptor are tried first: after a restart the heap layout is
            // similar, so a stale pin usually costs a few MB of reads instead of hundreds.
            ulong hint = bannerPinnedDescriptor != 0 ? bannerPinnedDescriptor : bannerDescriptor;
            List<int> pageSizes = new List<int> { 0x10000 };
            // The 256 KB mappings are a second chance for a page that moved into a bigger mapping.
            // A locate that was asked for by hand looks there too; the background retry does not,
            // so it stays cheap.
            if (forceScan || allowScan)
                pageSizes.Add(0x40000);

            foreach (int pageSize in pageSizes)
            {
                List<MemoryEntry> candidates = maps.entries
                    .Where(e => (e.prot & 1) != 0 && e.end > e.start && (e.end - e.start) == (ulong)pageSize)
                    .OrderBy(e => hint == 0 ? e.start : (e.start > hint ? e.start - hint : hint - e.start))
                    .ToList();
                if (candidates.Count == 0)
                    continue;

                BannerDescriptor found = ScanPages(candidates, name);
                if (found != null)
                    return Accept(found);
            }

            error = "The interaction menu header texture is not loaded in the game memory. " +
                    "Open the interaction menu once, then try again.";
            Log("Banner: " + error);
            return null;
        }

        /// <summary>
        /// Finds the sprite through ps4debug's on-console scan. The texture name sits in the txd page
        /// and the descriptor starts 0x28 bytes before the pointer to it (the same slot the page scan
        /// looks for), so every name hit is turned into a candidate descriptor and validated before
        /// it is accepted. ps4debug's scan is not a plain full scan on every call (it can continue
        /// from its previous hit set), so an empty answer here is only a hint, never a conclusion.
        /// </summary>
        private BannerDescriptor ScanWithDaemon()
        {
            if (connection == null || gamePid <= 0)
                return null;

            List<ulong> hits;
            try
            {
                Log($"Banner: asking ps4debug to scan for '{BannerTextureName}'...");
                hits = connection.ScanMemory(gamePid, BannerTextureName);
            }
            catch (Exception ex)
            {
                Log("Banner: the on-console scan failed (" + ex.Message + "); reading pages instead.");
                return null;
            }

            Log($"Banner: ps4debug reported {hits.Count} name hit(s).");
            foreach (ulong hit in hits)
            {
                if (hit < 0x28)
                    continue;

                ulong descriptorAddress = hit - 0x28;
                byte[] d = TryRead(descriptorAddress, BannerDescriptorSize);
                if (d == null)
                    continue;

                BannerDescriptor info = ReadDescriptor(descriptorAddress, d);
                if (info == null)
                    continue;

                Log($"Banner: '{BannerTextureName}' found by the on-console scan " +
                    $"({info.Width}x{info.Height}, {info.Size} bytes at {info.Pixels:X12}).");
                SaveBannerAddress(info.Address);
                SaveBannerOffset(info.Address);
                return info;
            }

            return null;
        }

        /// <summary>Reads runs of contiguous pages in big chunks and looks for the sprite name in them.</summary>
        private BannerDescriptor ScanPages(List<MemoryEntry> pages, byte[] name)
        {
            ulong total = 0;
            foreach (MemoryEntry e in pages)
                total += e.end - e.start;

            Log($"Banner: looking for '{BannerTextureName}' in {pages.Count} pages " +
                $"({total / 1024 / 1024} MB)...");

            const ulong chunk = 0x40000;
            ulong scanned = 0;
            ulong nextReport = 64UL * 1024 * 1024;

            int index = 0;
            while (index < pages.Count)
            {
                ulong runStart = pages[index].start;
                ulong runEnd = pages[index].end;
                while (index + 1 < pages.Count && pages[index + 1].start == runEnd)
                {
                    index++;
                    runEnd = pages[index].end;
                }
                index++;

                for (ulong at = runStart; at < runEnd; at += chunk)
                {
                    int want = (int)Math.Min(chunk, runEnd - at);
                    byte[] block = TryRead(at, want);
                    if (block == null)
                        continue;

                    scanned += (ulong)want;
                    int from = 0;
                    while (true)
                    {
                        int hit = IndexOf(block, name, from);
                        if (hit < 0)
                            break;

                        ulong stringAddress = at + (ulong)hit;
                        for (int i = 0; i + 8 <= block.Length; i += 8)
                        {
                            if (BitConverter.ToUInt64(block, i) != stringAddress || i < 0x28)
                                continue;

                            ulong descriptorAddress = at + (ulong)(i - 0x28);
                            byte[] d = TryRead(descriptorAddress, BannerDescriptorSize);
                            if (d == null)
                                continue;

                            BannerDescriptor info = ReadDescriptor(descriptorAddress, d);
                            if (info != null)
                            {
                                Log($"Banner: '{BannerTextureName}' found after {scanned / 1024 / 1024} MB " +
                                    $"({info.Width}x{info.Height}, {info.Size} bytes at {info.Pixels:X12}).");
                                SaveBannerAddress(info.Address);
                                SaveBannerOffset(info.Address);
                                return info;
                            }
                        }

                        from = hit + 1;
                    }

                    if (scanned >= nextReport)
                    {
                        Log($"Banner: scanned {scanned / 1024 / 1024} MB...");
                        nextReport += 64UL * 1024 * 1024;
                    }
                }
            }

            Log($"Banner: no page carried '{BannerTextureName}' ({scanned / 1024 / 1024} MB read).");
            return null;
        }

        private void SaveBannerAddress(ulong address)
        {
            try
            {
                string dir = Path.Combine(baseDirectory, "banner");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "header_address.txt"), address.ToString("X"));
            }
            catch { }
        }

        private void LoadBannerAddress()
        {
            try
            {
                string file = Path.Combine(baseDirectory, "banner", "header_address.txt");
                if (!File.Exists(file))
                    return;

                ulong value;
                string text = File.ReadAllText(file).Trim();
                if (ulong.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                                   System.Globalization.CultureInfo.InvariantCulture, out value))
                    bannerDescriptor = value;
            }
            catch { }
        }

        /// <summary>
        /// Reads the pinned descriptor offset from offsets.ini once per session. Like vanilla_base,
        /// the value is absolute: the txd page is heap memory, not part of the game image, so it is
        /// not relative to address_base. banner_scan_fallback = 1 restores the old scan behaviour
        /// when the pinned page has moved.
        /// </summary>
        private void LoadBannerOffset()
        {
            if (bannerOffsetLoaded)
                return;
            bannerOffsetLoaded = true;

            if (profile == null)
                return;

            try
            {
                string file = Path.Combine(baseDirectory, "offsets.ini");
                if (!File.Exists(file))
                    return;

                foreach (KeyValuePair<string, string> entry in ReadOffsetSection(file, profile.GameVersion))
                {
                    if (entry.Key.Equals("banner_descriptor", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryAddress(entry.Value, out ulong address) && address != 0)
                        {
                            bannerPinnedDescriptor = address;
                            Log($"Banner: pinned descriptor 0x{address:X} from offsets.ini, no scan needed.");
                        }
                    }
                    else if (entry.Key.Equals("banner_pointer", StringComparison.OrdinalIgnoreCase))
                    {
                        bannerPointerRvas = ParseAddresses(entry.Value);
                        foreach (ulong rva in bannerPointerRvas)
                            Log($"Banner: static pointer rva 0x{rva:X} from offsets.ini.");
                    }
                    else if (entry.Key.Equals("banner_pointer_offsets", StringComparison.OrdinalIgnoreCase))
                    {
                        bannerPointerOffsets = ParseOffsets(entry.Value);
                    }
                    else if (entry.Key.Equals("banner_scan_fallback", StringComparison.OrdinalIgnoreCase))
                    {
                        bannerScanFallback = entry.Value == "1" ||
                                             entry.Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Banner: could not read offsets.ini: " + ex.Message);
            }
        }

        /// <summary>
        /// Writes a freshly scanned descriptor into offsets.ini, so the next session (and the next
        /// automatic apply) locates the header directly. Only the game's own section is touched.
        /// </summary>
        private void SaveBannerOffset(ulong address)
        {
            bannerPinnedDescriptor = address;

            if (profile == null)
                return;

            try
            {
                string file = Path.Combine(baseDirectory, "offsets.ini");
                if (!File.Exists(file))
                    return;

                List<string> lines = new List<string>(File.ReadAllLines(file));
                int sectionAt = -1;
                for (int i = 0; i < lines.Count; i++)
                {
                    string line = lines[i].Trim();
                    if (line.StartsWith("[") &&
                        string.Equals(line.Trim('[', ']').Trim(), profile.GameVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        sectionAt = i;
                        break;
                    }
                }
                if (sectionAt < 0)
                    return;

                int end = sectionAt + 1;
                while (end < lines.Count && !lines[end].TrimStart().StartsWith("["))
                    end++;

                int keyAt = -1;
                for (int i = sectionAt + 1; i < end; i++)
                {
                    int separator = lines[i].IndexOf('=');
                    if (separator > 0 &&
                        lines[i].Substring(0, separator).Trim().Equals("banner_descriptor", StringComparison.OrdinalIgnoreCase))
                    {
                        keyAt = i;
                        break;
                    }
                }

                string entry = "banner_descriptor    = 0x" + address.ToString("X");
                if (keyAt >= 0)
                    lines[keyAt] = entry;
                else
                    lines.Insert(sectionAt + 1, entry);

                File.WriteAllLines(file, lines);
                Log($"Banner: offsets.ini banner_descriptor set to 0x{address:X}.");
            }
            catch (Exception ex)
            {
                Log("Banner: could not update offsets.ini: " + ex.Message);
            }
        }

        private static Dictionary<string, string> ReadOffsetSection(string file, string section)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool inSection = false;
            foreach (string raw in File.ReadAllLines(file))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";"))
                    continue;

                if (line.StartsWith("["))
                {
                    inSection = string.Equals(line.Trim('[', ']').Trim(), section, StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                int separator = line.IndexOf('=');
                if (!inSection || separator < 1)
                    continue;

                string value = line.Substring(separator + 1).Trim();
                int comment = value.IndexOf('#');
                if (comment >= 0)
                    value = value.Substring(0, comment).Trim();
                values[line.Substring(0, separator).Trim()] = value;
            }
            return values;
        }

        private static bool TryAddress(string text, out ulong value)
        {
            value = 0;
            if (string.IsNullOrEmpty(text))
                return false;

            return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? ulong.TryParse(text.Substring(2), System.Globalization.NumberStyles.HexNumber,
                                 System.Globalization.CultureInfo.InvariantCulture, out value)
                : ulong.TryParse(text, System.Globalization.NumberStyles.Integer,
                                 System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        /// <summary>Reads a comma (or space) separated list of addresses, e.g. "0x352CA28, 0x3536670".</summary>
        private static List<ulong> ParseAddresses(string text)
        {
            List<ulong> list = new List<ulong>();
            if (string.IsNullOrEmpty(text))
                return list;

            foreach (string part in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryAddress(part.Trim(), out ulong value) && value != 0)
                    list.Add(value);
            }
            return list;
        }

        private static ulong[] ParseOffsets(string text)
        {
            if (string.IsNullOrEmpty(text))
                return null;

            List<ulong> offsets = new List<ulong>();
            foreach (string part in text.Split(','))
            {
                if (TryAddress(part.Trim(), out ulong value))
                    offsets.Add(value);
            }
            return offsets.Count > 0 ? offsets.ToArray() : null;
        }

        /// <summary>
        /// Follows the pointer chain from offsets.ini to the live descriptor. The txd page moves every
        /// session, but the static pointer that leads to it does not, so this is what makes the banner
        /// address an RVA instead of a per-session absolute value:
        ///   banner_pointer         = image-relative address of the first qword (address_base + value);
        ///                            several may be listed, each one is tried in turn
        ///   banner_pointer_offsets = optional offsets applied along the chain, the last one being the
        ///                            descriptor offset. With no offsets the qword is the descriptor.
        /// Every candidate is validated (name, size, BC1), so a stale one can never route a write.
        /// </summary>
        private BannerDescriptor ResolvePinnedPointer(out string error)
        {
            error = null;
            if (bannerPointerRvas.Count == 0 || profile == null)
                return null;

            foreach (ulong rva in bannerPointerRvas)
            {
                BannerDescriptor found = ResolvePointerAt(rva, out string reason);
                if (found != null)
                    return found;

                if (!string.IsNullOrEmpty(reason))
                    error = reason;
            }

            return null;
        }

        /// <summary>Dereferences one image-relative candidate and validates what it points at.</summary>
        private BannerDescriptor ResolvePointerAt(ulong rva, out string error)
        {
            error = null;
            // banner_pointer is written the way the dump prints it (base 0x400000), so the same
            // bias the rest of the profile uses applies: address_base + value - 0x400000.
            ulong address = profile.AddressBase + rva - 0x400000UL;
            byte[] raw = TryRead(address, 8);
            if (raw == null)
            {
                error = $"The banner pointer at 0x{address:X} could not be read.";
                return null;
            }

            ulong value = BitConverter.ToUInt64(raw, 0);
            if (bannerPointerOffsets != null)
            {
                for (int i = 0; i < bannerPointerOffsets.Length - 1; i++)
                {
                    if (value == 0)
                        return null;

                    raw = TryRead(value + bannerPointerOffsets[i], 8);
                    if (raw == null)
                        return null;
                    value = BitConverter.ToUInt64(raw, 0);
                }

                if (value != 0 && bannerPointerOffsets.Length > 0)
                    value += bannerPointerOffsets[bannerPointerOffsets.Length - 1];
            }

            if (value == 0)
                return null;

            return ValidateBanner(value, out error);
        }

        private BannerDescriptor Accept(BannerDescriptor info)
        {
            bannerDescriptor = info.Address;
            bannerPixels = info.Pixels;
            bannerWidth = info.Width;
            bannerHeight = info.Height;
            bannerByteCount = (int)info.Size;
            return info;
        }

        private BannerDescriptor ReadDescriptor(ulong address, byte[] d)
        {
            if (d == null || d.Length < BannerDescriptorSize)
                return null;

            int format = d[0x10];
            int width = BitConverter.ToUInt16(d, 0x18);
            int height = BitConverter.ToUInt16(d, 0x1A);
            ulong namePointer = BitConverter.ToUInt64(d, 0x28);
            ulong pixels = BitConverter.ToUInt64(d, 0x48);
            ulong size = BitConverter.ToUInt64(d, 0x50);

            if (width < 4 || width > 4096 || height < 4 || height > 4096)
                return null;
            if (pixels == 0 || size == 0 || size > 0x400000)
                return null;

            byte[] raw = TryRead(namePointer, 64);
            if (raw == null)
                return null;

            string text = AsciiZ(raw);
            if (text != BannerTextureName)
                return null;

            // BC1 is four bits a pixel; anything else would need a different encoder.
            ulong expected = (ulong)width * (ulong)height / 2;
            if (size != expected)
                return null;

            return new BannerDescriptor
            {
                Address = address,
                Pixels = pixels,
                Size = size,
                Width = width,
                Height = height,
                Format = format,
                Name = text
            };
        }

        private byte[] TryRead(ulong address, int length)
        {
            if (address == 0 || length <= 0)
                return null;
            try
            {
                byte[] data = engine.ReadGameMemory(address, length);
                return data != null && data.Length == length ? data : null;
            }
            catch { return null; }
        }

        private static int IndexOf(byte[] haystack, byte[] needle, int start = 0)
        {
            int last = haystack.Length - needle.Length;
            for (int i = Math.Max(0, start); i <= last; i++)
            {
                if (haystack[i] != needle[0])
                    continue;

                int j = 1;
                while (j < needle.Length && haystack[i + j] == needle[j])
                    j++;
                if (j == needle.Length)
                    return i;
            }
            return -1;
        }

        private static string AsciiZ(byte[] data)
        {
            int end = 0;
            while (end < data.Length && data[end] != 0)
                end++;
            if (end == 0 || end > 48)
                return string.Empty;

            for (int i = 0; i < end; i++)
            {
                if (data[i] < 32 || data[i] > 126)
                    return string.Empty;
            }
            return Encoding.ASCII.GetString(data, 0, end);
        }
    }
}
