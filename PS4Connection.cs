using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using libdebug;

namespace Arise_RTM
{
    public class PS4Connection
    {
        private PS4DBG ps4;
        // ps4debug speaks request/response over one socket, so every operation on a connection must
        // be serialised.
        private readonly object ioGate = new object();
        private readonly object reconnectGate = new object();
        private string host;
        private DateTime lastReconnectTry = DateTime.MinValue;
        // A dead socket makes every command wait for the receive timeout, so keep it short enough
        // to notice and reconnect quickly.
        private int receiveTimeoutMs = 10000;
        public bool IsConnected { get; private set; } = false;

        public bool IsDebugActive(string ip)
        {
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    var result = client.BeginConnect(ip, 744, null, null);
                    bool success = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(500));
                    if (success)
                    {
                        client.EndConnect(result);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public bool InjectPayload(string ip, string payloadPath)
        {
            return InjectPayload(ip, payloadPath, 744);
        }

        public bool InjectPayload(string ip, string payloadPath, int payloadPort)
        {
            try
            {
                if (!File.Exists(payloadPath)) return false;
                byte[] data = File.ReadAllBytes(payloadPath);

                using (Socket sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    sock.ReceiveTimeout = 3000;
                    sock.SendTimeout = 3000;
                    sock.Connect(ip, payloadPort);
                    sock.Send(data);
                    sock.Close();
                }
                return true;
            }
            catch { return false; }
        }

        public void Connect(string ip)
        {
            host = ip;
            ps4 = new PS4DBG(ip);
            ps4.Connect();
            ps4.SetReceiveTimeout(receiveTimeoutMs);
            IsConnected = true;
        }

        /// <summary>Sets the socket receive timeout for this connection and every reconnect.</summary>
        public void SetReceiveTimeout(int milliseconds)
        {
            receiveTimeoutMs = milliseconds;
            if (ps4 != null) ps4.SetReceiveTimeout(milliseconds);
        }

        /// <summary>Connects and reports whether ps4debug accepted the connection.</summary>
        public bool TryConnect(string ip)
        {
            host = ip;
            try
            {
                ps4 = new PS4DBG(ip);
                if (!ps4.Connect())
                {
                    ps4 = null;
                    IsConnected = false;
                    return false;
                }
                ps4.SetReceiveTimeout(receiveTimeoutMs);
                IsConnected = true;
                return true;
            }
            catch
            {
                ps4 = null;
                IsConnected = false;
                return false;
            }
        }

        public void Disconnect()
        {
            if (ps4 != null) ps4.Disconnect();
            IsConnected = false;
        }

        /// <summary>
        /// Verifies the socket with a cheap command and re-opens it when ps4debug dropped it.
        /// ps4debug accepts six clients and closes a socket when the limit is exceeded (the payload
        /// also reports F0000001 afterwards), so a long capture must recover instead of reading
        /// nothing from then on. Returns true when the connection is usable.
        /// </summary>
        public bool EnsureConnected()
        {
            lock (reconnectGate)
            {
                if (string.IsNullOrEmpty(host)) return IsConnected;

                if (IsConnected && ps4 != null)
                {
                    lock (ioGate)
                    {
                        try { ps4.GetProcessList(); return true; }
                        catch { }
                    }
                }

                // Every logger shares this connection, so never hammer: one attempt per second.
                if (DateTime.UtcNow - lastReconnectTry < TimeSpan.FromSeconds(1)) return false;
                lastReconnectTry = DateTime.UtcNow;

                try { if (ps4 != null) ps4.Disconnect(); } catch { }
                ps4 = null;
                IsConnected = false;
                return TryConnect(host);
            }
        }

        public void Notify(string message)
        {
            // On-console notifications are disabled.
        }

        public int FindProcessID(string name)
        {
            if (!IsConnected) return -1;

            lock (ioGate)
            {
                var list = ps4.GetProcessList();
                var proc = list.FindProcess(name);
                return (proc != null) ? proc.pid : -1;
            }
        }

        /// <summary>Every process currently running on the console, as reported by ps4debug.</summary>
        public List<Process> GetProcesses()
        {
            var result = new List<Process>();
            if (!IsConnected || ps4 == null) return result;

            lock (ioGate)
            {
                var list = ps4.GetProcessList();
                if (list == null || list.Processes == null) return result;

                foreach (var p in list.Processes)
                    if (p != null) result.Add(p);
            }

            return result;
        }

        public int GetConsoleFirmwareRaw()
        {
            if (!IsConnected || ps4 == null) return 0;
            return ps4.GetExtFWVersion();
        }

        public string GetConsoleFirmwareText()
        {
            int raw = GetConsoleFirmwareRaw();
            if (raw <= 0) return "N/D";

            int major = raw / 100;
            int minor = raw % 100;
            return $"{major}.{minor:00}";
        }

        public bool TryGetProcessInfo(int pid, out ProcessInfo processInfo)
        {
            processInfo = new ProcessInfo();
            if (!IsConnected || ps4 == null || pid <= 0) return false;

            try
            {
                processInfo = ps4.GetProcessInfo(pid);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool TryGetGamePatchVersion(int pid, out string appVersion, out string packageVersion)
        {
            appVersion = string.Empty;
            packageVersion = string.Empty;

            if (!IsConnected || ps4 == null || pid <= 0)
                return false;

            try
            {
                ProcessMap processMap = ps4.GetProcessMaps(pid);
                if (processMap?.entries == null || processMap.entries.Length == 0)
                    return false;

                foreach (MemoryEntry entry in processMap.entries)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.name))
                        continue;

                    if (entry.name.IndexOf("param.sfo", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    if (TryParseSfoFromMemoryEntry(pid, entry, out appVersion, out packageVersion))
                        return true;
                }

                foreach (MemoryEntry entry in processMap.entries)
                {
                    if (entry == null)
                        continue;

                    string mapName = entry.name ?? string.Empty;
                    bool isCandidate =
                        string.IsNullOrWhiteSpace(mapName) ||
                        mapName.IndexOf("app0", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        mapName.IndexOf("sce_sys", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        mapName.IndexOf("sandbox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        mapName.IndexOf("eboot", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (!isCandidate)
                        continue;

                    if (TryParseSfoFromMemoryEntry(pid, entry, out appVersion, out packageVersion))
                        return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        public bool TryGetGamePatchVersionFromFtp(string consoleIp, string titleId, out string appVersion, out string packageVersion)
        {
            return TryGetGamePatchVersionFromFtp(consoleIp, titleId, out appVersion, out packageVersion, 2121);
        }

        public bool TryGetGamePatchVersionFromFtp(
            string consoleIp,
            string titleId,
            out string appVersion,
            out string packageVersion,
            int preferredPort)
        {
            return TryGetGamePatchVersionFromFtp(
                consoleIp,
                titleId,
                out appVersion,
                out packageVersion,
                out _,
                out _,
                preferredPort);
        }

        public bool TryGetGamePatchVersionFromFtp(
            string consoleIp,
            string titleId,
            out string appVersion,
            out string packageVersion,
            out string sourcePath,
            out string errorInfo)
        {
            return TryGetGamePatchVersionFromFtp(
                consoleIp,
                titleId,
                out appVersion,
                out packageVersion,
                out sourcePath,
                out errorInfo,
                2121);
        }

        public bool TryGetGamePatchVersionFromFtp(
            string consoleIp,
            string titleId,
            out string appVersion,
            out string packageVersion,
            out string sourcePath,
            out string errorInfo,
            int preferredPort)
        {
            appVersion = string.Empty;
            packageVersion = string.Empty;
            sourcePath = string.Empty;
            errorInfo = string.Empty;

            if (string.IsNullOrWhiteSpace(consoleIp) || string.IsNullOrWhiteSpace(titleId))
            {
                errorInfo = "Invalid console IP or title ID.";
                return false;
            }

            string cleanTitleId = titleId.Trim().ToUpperInvariant();
            // PS5 has param.json (contentVersion) instead of param.sfo, so try it first.
            string[] candidatePaths =
            {
                $"/user/appmeta/{cleanTitleId}/param.json",
                $"/system_data/priv/appmeta/{cleanTitleId}/param.json",
                $"/system_data/priv/appmeta/{cleanTitleId}/param.sfo",
                $"/user/appmeta/{cleanTitleId}/param.sfo",
                $"/mnt/sandbox/{cleanTitleId}_000/app0/sce_sys/param.sfo"
            };
            StringBuilder attempts = new StringBuilder();
            int[] ftpPorts = BuildFtpPorts(preferredPort);

            foreach (string remotePath in candidatePaths)
            {
                if (!TryDownloadFileFromFtp(consoleIp, remotePath, ftpPorts, out byte[] sfoBytes, out string ftpError))
                {
                    if (attempts.Length > 0) attempts.Append(" | ");
                    attempts.Append($"{remotePath} -> {ftpError}");
                    continue;
                }

                if (sfoBytes != null && sfoBytes.Length > 0 &&
                    TryParseVersionFile(sfoBytes, out appVersion, out packageVersion))
                {
                    sourcePath = remotePath;
                    return true;
                }

                if (attempts.Length > 0) attempts.Append(" | ");
                attempts.Append($"{remotePath} -> downloaded, but the version file could not be parsed.");
            }

            errorInfo = attempts.Length > 0 ? attempts.ToString() : "No FTP attempt was made.";
            return false;
        }

        private static int[] BuildFtpPorts(int preferredPort)
        {
            if (preferredPort > 0 && preferredPort <= 65535)
            {
                if (preferredPort == 2121) return new[] { 2121, 21 };
                if (preferredPort == 21) return new[] { 21, 2121 };
                return new[] { preferredPort, 2121, 21 };
            }

            return new[] { 2121, 21 };
        }

        private bool TryParseSfoFromMemoryEntry(int pid, MemoryEntry entry, out string appVersion, out string packageVersion)
        {
            appVersion = string.Empty;
            packageVersion = string.Empty;

            ulong start = entry.start;
            ulong end = entry.end;
            if (end <= start)
                return false;

            ulong range = end - start;
            if (range == 0)
                return false;

            int readSize = (int)Math.Min(range, 0x20000UL);
            if (readSize <= 0)
                return false;

            byte[] data = ps4.ReadMemory(pid, start, readSize);
            if (data == null || data.Length < 0x20)
                return false;

            return TryParseSfoVersions(data, out appVersion, out packageVersion);
        }

        /// <summary>
        /// Parses either a PS4 param.sfo or the PS5 param.json metadata (contentVersion is
        /// e.g. "01.011.001"; the caller normalizes it to "1.11").
        /// </summary>
        private static bool TryParseVersionFile(byte[] data, out string appVersion, out string packageVersion)
        {
            if (TryParseSfoVersions(data, out appVersion, out packageVersion))
                return true;

            appVersion = string.Empty;
            packageVersion = string.Empty;
            if (data == null || data.Length == 0 || data.Length > 0x100000)
                return false;

            string text = Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
            if (!text.StartsWith("{", StringComparison.Ordinal))
                return false;

            System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(
                text, "\"contentVersion\"\\s*:\\s*\"([^\"]+)\"");
            if (!match.Success)
                return false;

            appVersion = match.Groups[1].Value.Trim();
            return appVersion.Length > 0;
        }

        private static bool TryParseSfoVersions(byte[] data, out string appVersion, out string packageVersion)
        {
            appVersion = string.Empty;
            packageVersion = string.Empty;

            int sfoOffset = FindSfoHeaderOffset(data);
            if (sfoOffset < 0)
                return false;

            if (!TryReadUInt32(data, sfoOffset + 0x08, out uint keyTableOffset)) return false;
            if (!TryReadUInt32(data, sfoOffset + 0x0C, out uint dataTableOffset)) return false;
            if (!TryReadUInt32(data, sfoOffset + 0x10, out uint entryCount)) return false;

            if (entryCount == 0 || entryCount > 1024)
                return false;

            int indexTableStart = sfoOffset + 0x14;
            int keyTableStart = sfoOffset + (int)keyTableOffset;
            int valueTableStart = sfoOffset + (int)dataTableOffset;

            for (int i = 0; i < entryCount; i++)
            {
                int entryOffset = indexTableStart + (i * 0x10);
                if (entryOffset + 0x10 > data.Length)
                    break;

                ushort keyOffset = BitConverter.ToUInt16(data, entryOffset + 0x00);
                ushort format = BitConverter.ToUInt16(data, entryOffset + 0x02);
                uint paramLen = BitConverter.ToUInt32(data, entryOffset + 0x04);
                uint valueOffset = BitConverter.ToUInt32(data, entryOffset + 0x0C);

                int keyStart = keyTableStart + keyOffset;
                string key = ReadNullTerminatedAscii(data, keyStart);
                if (string.IsNullOrWhiteSpace(key))
                    continue;

                int valueStart = valueTableStart + (int)valueOffset;
                string value = ReadSfoStringValue(data, valueStart, paramLen, format);
                if (string.IsNullOrWhiteSpace(value))
                    continue;

                if (key.Equals("APP_VER", StringComparison.OrdinalIgnoreCase))
                    appVersion = value;
                else if (key.Equals("VERSION", StringComparison.OrdinalIgnoreCase))
                    packageVersion = value;
            }

            return !string.IsNullOrWhiteSpace(appVersion) || !string.IsNullOrWhiteSpace(packageVersion);
        }

        private static int FindSfoHeaderOffset(byte[] data)
        {
            for (int i = 0; i <= data.Length - 4; i++)
            {
                if (data[i] == 0x00 && data[i + 1] == 0x50 && data[i + 2] == 0x53 && data[i + 3] == 0x46)
                    return i;
            }
            return -1;
        }

        private static bool TryReadUInt32(byte[] data, int offset, out uint value)
        {
            value = 0;
            if (offset < 0 || offset + 4 > data.Length)
                return false;
            value = BitConverter.ToUInt32(data, offset);
            return true;
        }

        private static string ReadNullTerminatedAscii(byte[] data, int start)
        {
            if (start < 0 || start >= data.Length)
                return string.Empty;

            int end = start;
            while (end < data.Length && data[end] != 0x00)
                end++;

            int length = end - start;
            if (length <= 0)
                return string.Empty;

            return Encoding.ASCII.GetString(data, start, length).Trim();
        }

        private static string ReadSfoStringValue(byte[] data, int start, uint length, ushort format)
        {
            if (start < 0 || start >= data.Length || length == 0)
                return string.Empty;

            int maxLength = (int)Math.Min(length, (uint)(data.Length - start));
            if (maxLength <= 0)
                return string.Empty;

            if (format == 0x0204 || format == 0x0004)
            {
                string raw = Encoding.UTF8.GetString(data, start, maxLength);
                int nullIndex = raw.IndexOf('\0');
                if (nullIndex >= 0) raw = raw.Substring(0, nullIndex);
                return raw.Trim();
            }

            return string.Empty;
        }

        private static bool TryDownloadFileFromFtp(
            string consoleIp,
            string remotePath,
            int[] ftpPorts,
            out byte[] data,
            out string errorInfo)
        {
            data = null;
            errorInfo = string.Empty;

            NetworkCredential[] credentials =
            {
                new NetworkCredential("anonymous", string.Empty),
                new NetworkCredential("anonymous", "anonymous"),
                new NetworkCredential(string.Empty, string.Empty)
            };

            bool[] passiveModes = { true, false };
            foreach (NetworkCredential credential in credentials)
            {
                foreach (bool usePassive in passiveModes)
                {
                    foreach (int ftpPort in ftpPorts)
                    {
                        try
                        {
                            string url = $"ftp://{consoleIp}:{ftpPort}{remotePath}";
                            FtpWebRequest request = (FtpWebRequest)WebRequest.Create(url);
                            request.Method = WebRequestMethods.Ftp.DownloadFile;
                            request.Credentials = credential;
                            request.UseBinary = true;
                            request.UsePassive = usePassive;
                            request.KeepAlive = false;
                            request.EnableSsl = false;
                            request.Proxy = null;
                            request.Timeout = 8000;
                            request.ReadWriteTimeout = 8000;

                            using (FtpWebResponse response = (FtpWebResponse)request.GetResponse())
                            using (Stream responseStream = response.GetResponseStream())
                            using (MemoryStream memory = new MemoryStream())
                            {
                                if (responseStream == null)
                                {
                                    errorInfo = $"port {ftpPort}, passive={usePassive}: empty response stream";
                                    continue;
                                }

                                responseStream.CopyTo(memory);
                                data = memory.ToArray();
                                if (data.Length > 0)
                                    return true;

                                errorInfo = $"port {ftpPort}, passive={usePassive}: empty file";
                            }
                        }
                        catch (Exception ex)
                        {
                            errorInfo = $"port {ftpPort}, passive={usePassive}: {ex.Message}";
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(errorInfo))
                errorInfo = "FTP download failed for an unknown reason";

            return false;
        }

        public byte[] ReadMemory(int pid, ulong address, int size)
        {
            if (!IsConnected) return null;
            lock (ioGate) return ps4.ReadMemory(pid, address, size);
        }

        public void WriteMemory(int pid, ulong address, byte[] data)
        {
            if (!IsConnected) return;
            lock (ioGate) ps4.WriteMemory(pid, address, data);
        }

        /// <summary>
        /// Runs ps4debug's own scan (CMD_PROC_SCAN) in the game process and returns every address
        /// where <paramref name="text"/> appears. The payload reads the game memory on the console,
        /// so this takes seconds instead of the minutes a scan over the network link needs.
        /// The needle is sent as raw bytes (valTypeArrBytes): the payload's string mode answers an
        /// empty list even for text that is definitely there, the byte mode returns the real hits.
        /// </summary>
        public List<ulong> ScanMemory(int pid, string text)
        {
            RequireConnection();
            byte[] needle = Encoding.ASCII.GetBytes(text);
            lock (ioGate) return ps4.ScanProcess<byte[]>(pid, PS4DBG.ScanCompareType.ExactValue, needle);
        }

        private void RequireConnection()
        {
            if (!IsConnected || ps4 == null)
                throw new InvalidOperationException("Not connected to the PS4.");
        }

        public ProcessMap GetProcessMaps(int pid)
        {
            RequireConnection();
            lock (ioGate) return ps4.GetProcessMaps(pid);
        }

        public ulong InstallRpc(int pid)
        {
            RequireConnection();
            lock (ioGate) return ps4.InstallRPC(pid);
        }

        public ulong CallFunction(int pid, ulong rpcStub, ulong address, params object[] args)
        {
            RequireConnection();
            lock (ioGate) return ps4.Call(pid, rpcStub, address, args);
        }

        public ulong AllocateMemory(int pid, int length)
        {
            RequireConnection();
            lock (ioGate) return ps4.AllocateMemory(pid, length);
        }

        public void ChangeProtection(int pid, ulong address, uint length, PS4DBG.VM_PROTECTIONS protection)
        {
            RequireConnection();
            lock (ioGate) ps4.ChangeProtection(pid, address, length, protection);
        }

        public void FreeMemory(int pid, ulong address, int length)
        {
            RequireConnection();
            lock (ioGate) ps4.FreeMemory(pid, address, length);
        }
    }
}
