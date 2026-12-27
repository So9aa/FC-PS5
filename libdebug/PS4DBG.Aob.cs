using System;
using System.IO;
using System.Threading;

namespace libdebug
{
    public partial class PS4DBG
    {
        // ps5debug-NG server-side array-of-bytes scan (PROTOCOL.md: CMD_PROC_SCAN_AOB).
        // The payload scans the target process on the console and returns the address of the
        // nth match (or 0). Only usable for readable mappings; executable text reads as zero.
        private const uint CMD_PROC_SCAN_AOB = 0xBDAA0501;

        public ulong ScanAobFirst(int pid, ulong address, uint length, byte[] pattern, byte[] mask = null,
                                  int nth = 1, bool stopUnique = false, int timeoutMs = 300000)
        {
            if (pattern == null || pattern.Length == 0 || pattern.Length > 0xFF)
                throw new ArgumentException("AOB pattern length must be 1..255.", nameof(pattern));
            if (mask == null)
            {
                mask = new byte[pattern.Length];
                for (int i = 0; i < mask.Length; i++)
                    mask[i] = 1;
            }
            if (mask.Length != pattern.Length)
                throw new ArgumentException("AOB mask length must equal the pattern length.", nameof(mask));

            if (!IsConnected || sock == null)
                throw new InvalidOperationException("libdbg: not connected");

            byte[] packet;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write(pid);
                bw.Write(address);
                bw.Write(length);
                bw.Write((byte)(nth & 0xFF));
                bw.Write((byte)(stopUnique ? 1 : 0));
                bw.Write((uint)pattern.Length);
                packet = ms.ToArray();
            }

            int oldTimeout = sock.ReceiveTimeout;
            sock.ReceiveTimeout = timeoutMs;
            try
            {
                byte[] header = new byte[12];
                Buffer.BlockCopy(BitConverter.GetBytes(CMD_PACKET_MAGIC), 0, header, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(CMD_PROC_SCAN_AOB), 0, header, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)packet.Length), 0, header, 8, 4);
                SendData(header, header.Length);
                SendData(packet, packet.Length);
                CheckStatus("AOB scan rejected");

                byte[] payload = new byte[pattern.Length + mask.Length];
                Buffer.BlockCopy(pattern, 0, payload, 0, pattern.Length);
                Buffer.BlockCopy(mask, 0, payload, pattern.Length, mask.Length);
                SendData(payload, payload.Length);
                CheckStatus("AOB scan start failed");

                byte[] raw = ReceiveData(8);
                CheckStatus("AOB scan finish failed");
                return BitConverter.ToUInt64(raw, 0);
            }
            finally
            {
                if (sock != null)
                    sock.ReceiveTimeout = oldTimeout;
            }
        }
    }
}
