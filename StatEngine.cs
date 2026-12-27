using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using libdebug;

namespace Arise_RTM
{
    public enum StatKind { Unknown, Int, Bool, Float }

    /// <summary>
    /// Calls the game's native handlers through the ps4debug RPC stub.
    /// A handler is void f(NativeArg_s*): one pointer to a context whose ArgValues (ctx+0x10)
    /// points to 8-byte argument slots. The return value is written to ReturnValue[0].
    /// Preflight is read-only; the RPC stub is installed on the first real call.
    /// </summary>
    public sealed class StatEngine
    {
        private const int SignatureLength = 16;
        private const int ScratchSize = 0x4000;
        private const int ProtExecute = 0x4;

        private const int ArgsOffset = 0x100;
        private const int OutputOffset = 0x200;
        private const int StringOffset = 0x300;
        private const int StringMax = 256;
        private const int ReturnOffset = 0x600;
        private const int MaxNativeArgs = 16;

        private static readonly byte[] EntryPrologue = { 0x55, 0x48, 0x89, 0xE5 };

        private sealed class HandlerState
        {
            public string Key;
            public ulong Relative;
            public ulong Absolute;
            public bool IsCore;
            public bool Available;
            public bool Verified;
            public bool Succeeded;
            public byte[] Pending;
        }

        private readonly PS4Connection connection;
        private readonly GameProfile profile;
        private readonly SignatureStore signatures;
        private readonly Action<string> log;
        private readonly Dictionary<string, HandlerState> handlers = new Dictionary<string, HandlerState>(StringComparer.Ordinal);

        private int pid = -1;
        private string titleId;
        private bool isPs5;
        private ulong liveImageBase;
        private ulong rpcStub;
        private bool rpcReady;
        private ulong scratchBuffer;
        private Ps5GameThread gameThread;
        private DateTime gameThreadNextAttemptUtc = DateTime.MinValue;
        private int gameThreadFailures;

        /// <summary>Live stat-index hashes resolved through the game handler, cached per process.</summary>
        private readonly Dictionary<long, uint> liveHashCache = new Dictionary<long, uint>();

        public bool IsReady { get; private set; }

        /// <summary>
        /// Active MP character slot (0 = MP0, 1 = MP1). Script-side stat names use the
        /// "MPX_" placeholder for per-character stats; the game only knows "MP0_"/"MP1_".
        /// </summary>
        public int CharacterSlot { get; set; }

        /// <summary>The loaded game profile, for optional manual offsets (saved-garage indices).</summary>
        public GameProfile Profile
        {
            get { return profile; }
        }

        public StatEngine(PS4Connection connection, GameProfile profile, SignatureStore signatures, Action<string> log)
        {
            this.connection = connection;
            this.profile = profile;
            this.signatures = signatures;
            this.log = log;
        }

        public void Reset()
        {
            IsReady = false;
            pid = -1;
            titleId = null;
            isPs5 = false;
            liveImageBase = 0;
            rpcStub = 0;
            rpcReady = false;
            scratchBuffer = 0;
            if (gameThread != null)
            {
                try { gameThread.Close(); } catch { }
                gameThread = null;
            }
            gameThreadNextAttemptUtc = DateTime.MinValue;
            gameThreadFailures = 0;
            batchCode = 0;
            batchTable = 0;
            handlers.Clear();
            liveHashCache.Clear();
        }

        public bool IsAvailable(string key)
        {
            return handlers.TryGetValue(key, out HandlerState handler) && handler.Available;
        }

        /// <summary>True on the PS5 build (PPSA title, ps5debug-NG call path).</summary>
        public bool IsPs5
        {
            get { return isPs5; }
        }

        /// <summary>
        /// Calls a native handler and returns up to <paramref name="length"/> bytes from its
        /// return buffer. Vector natives write each component into its own 8-byte slot.
        /// </summary>
        public byte[] CallReturnBytes(string key, int length, params ulong[] args)
        {
            if (length <= 0 || length > 64)
                throw new ArgumentOutOfRangeException(nameof(length));
            ExecuteHandler(key, args);
            return connection.ReadMemory(pid, scratchBuffer + ReturnOffset, length);
        }

        /// <summary>
        /// Calls a native that returns three floats at return-buffer offsets 0, 8 and 16
        /// (the enhanced native ABI for Vector3 returns).
        /// </summary>
        public bool TryCallVec3(string key, out float x, out float y, out float z, params ulong[] args)
        {
            x = y = z = 0f;
            if (!IsAvailable(key))
                return false;
            byte[] raw = CallReturnBytes(key, 24, args);
            if (raw == null || raw.Length < 24)
                return false;
            x = BitConverter.ToSingle(raw, 0);
            y = BitConverter.ToSingle(raw, 8);
            z = BitConverter.ToSingle(raw, 16);
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) ||
                float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z))
                return false;
            return true;
        }

        public bool IsVerified(string key)
        {
            return handlers.TryGetValue(key, out HandlerState handler) && handler.Available && handler.Verified;
        }

        public void ConfirmHandler(string key)
        {
            if (handlers.TryGetValue(key, out HandlerState handler))
                handler.Succeeded = true;
        }

        public bool Preflight(int gamePid, string gameTitleId, out string failure)
        {
            Reset();
            failure = null;
            pid = gamePid;
            titleId = gameTitleId;

            ProcessMap map = connection.GetProcessMaps(pid);
            if (map == null || map.entries == null || map.entries.Length == 0)
            {
                failure = "Could not read the process memory map.";
                return false;
            }

            MemoryEntry image = FindMainImage(map);
            liveImageBase = image != null ? image.start : profile.AddressBase;
            isPs5 = !string.IsNullOrEmpty(titleId) &&
                    titleId.StartsWith("PPSA", StringComparison.OrdinalIgnoreCase);
            if (image != null)
                log($"Main image '{image.name}' starts at 0x{image.start:X} (profile address_base 0x{profile.AddressBase:X}); runtime base 0x{liveImageBase:X}.");
            else
                log($"WARNING: main image not found in the memory map; using profile address_base 0x{profile.AddressBase:X} as runtime base.");

            foreach (KeyValuePair<string, ulong> pair in profile.Handlers)
            {
                HandlerState handler = new HandlerState
                {
                    Key = pair.Key,
                    Relative = pair.Value,
                    Absolute = liveImageBase + pair.Value,
                    IsCore = HandlerKeys.Core.Contains(pair.Key)
                };
                handlers[pair.Key] = handler;

                if (CheckHandler(map, handler, out string problem))
                    continue;

                if (handler.IsCore)
                {
                    failure = problem;
                    return false;
                }

                handler.Available = false;
                log("WARNING (optional handler disabled): " + problem);
            }

            IsReady = true;
            return true;
        }

        // ---- stat writes ----------------------------------------------------------------

        public bool SetInt(string statName, int value)
        {
            ulong result = CallNative(HandlerKeys.StatSetInt, Hash(statName), unchecked((uint)value), 1);
            return Succeeded(HandlerKeys.StatSetInt, result);
        }

        /// <summary>
        /// Sets an int stat by its live hash, for nameless stats that only the game's index
        /// handler can resolve (the mansion family on 1.57). The hash must come from
        /// EnsureLiveHash; 0 means "not resolved" and the call is refused.
        /// </summary>
        public bool SetIntByHash(uint hash, int value)
        {
            if (hash == 0)
                return false;
            ulong result = CallNative(HandlerKeys.StatSetInt, hash, unchecked((uint)value), 1);
            return Succeeded(HandlerKeys.StatSetInt, result);
        }

        public bool SetBool(string statName, bool value)
        {
            ulong result = CallNative(HandlerKeys.StatSetBool, Hash(statName), value ? 1UL : 0UL, 1);
            return Succeeded(HandlerKeys.StatSetBool, result);
        }

        public bool SetFloat(string statName, float value)
        {
            ulong result = CallNative(HandlerKeys.StatSetFloat, Hash(statName), FloatBits(value), 1);
            return Succeeded(HandlerKeys.StatSetFloat, result);
        }

        /// <summary>Writes a string stat. The value is copied into the scratch buffer first.</summary>
        public bool SetString(string statName, string value)
        {
            if (!IsAvailable(HandlerKeys.StatSetString))
                return false;

            ulong text = WriteScratchString(value ?? string.Empty, StringOffset);
            ulong result = CallNative(HandlerKeys.StatSetString, Hash(statName), text, 1);
            if (Succeeded(HandlerKeys.StatSetString, result))
                return true;

            // Some builds' setters do not publish a return value. Confirm the write instead.
            return TryGetString(statName, out string current) &&
                   string.Equals(current, value ?? string.Empty, StringComparison.Ordinal);
        }

        /// <summary>
        /// Writes <paramref name="value"/> into a bit field of a stat: <paramref name="bits"/> bits
        /// starting at <paramref name="shift"/>. Matches STAT_SET_MASKED_INT(hash, data, shift, bits, save).
        /// </summary>
        public bool SetMaskedInt(string statName, int value, int shift, int bits)
        {
            if (!IsAvailable(HandlerKeys.StatSetMaskedInt))
                return false;

            ulong result = CallNative(HandlerKeys.StatSetMaskedInt,
                Hash(statName), unchecked((uint)value), unchecked((uint)shift), unchecked((uint)bits), 1);
            if (Succeeded(HandlerKeys.StatSetMaskedInt, result))
                return true;

            // Some builds' setters do not publish a return value. Confirm the write instead.
            if (!TryGetMaskedInt(statName, shift, bits, out int current))
                return false;

            int mask = bits >= 32 ? -1 : ((1 << bits) - 1);
            return (current & mask) == (value & mask);
        }

        /// <summary>Sets or clears one bit of a stat (the script's set_masked_bool).</summary>
        public bool SetMaskedBool(string statName, int bit, bool value)
        {
            return SetMaskedInt(statName, value ? 1 : 0, bit, 1);
        }

        public void SetPackedBool(int index, bool value, int slot)
        {
            CallNative(HandlerKeys.PackedSetBool, unchecked((uint)index), value ? 1UL : 0UL, unchecked((uint)slot));
        }

        public void SetPackedInt(int index, int value, int slot)
        {
            CallNative(HandlerKeys.PackedSetInt, unchecked((uint)index), unchecked((uint)value), unchecked((uint)slot));
        }

        public bool TryGetPackedInt(int index, int slot, out int value)
        {
            value = 0;
            if (!IsAvailable(HandlerKeys.PackedGetInt))
                return false;

            ulong result = CallNative(HandlerKeys.PackedGetInt, unchecked((uint)index), unchecked((uint)slot));
            handlers[HandlerKeys.PackedGetInt].Succeeded = true;
            value = unchecked((int)(uint)result);
            return true;
        }

        /// <summary>Which type the game reports for a stat name, by trying the typed readers (read-only). Unknown: no reader accepted the name.</summary>
        public StatKind ProbeKind(string statName)
        {
            try
            {
                if (IsAvailable(HandlerKeys.StatGetFloat) && TryGetFloat(statName, out _))
                    return StatKind.Float;
                if (IsAvailable(HandlerKeys.StatGetBool) && TryGetBool(statName, out _))
                    return StatKind.Bool;
                if (IsAvailable(HandlerKeys.StatGetInt) && TryGetInt(statName, out _))
                    return StatKind.Int;
            }
            catch (InvalidOperationException)
            {
            }

            return StatKind.Unknown;
        }

        public bool SaveStats()
        {
            ulong result = CallNative(HandlerKeys.StatSave, 0, 0, 3, 0);
            return Succeeded(HandlerKeys.StatSave, result);
        }

        /// <summary>
        /// Resolves a character-stat index to its stat hash on this exact build through the
        /// game's _GET_STAT_HASH_FOR_CHARACTER_STAT handler (dataType 0 = int stat). The
        /// script native is not registered on 1.57, but the handler is present and callable.
        /// </summary>
        public bool TryGetStatHash(int dataType, int statIndex, int charSlot, out uint hash)
        {
            hash = 0;
            if (!IsAvailable(HandlerKeys.StatHashForChar))
                return false;

            ulong result = CallNative(HandlerKeys.StatHashForChar,
                unchecked((uint)dataType), unchecked((uint)statIndex), unchecked((uint)charSlot));
            handlers[HandlerKeys.StatHashForChar].Succeeded = true;
            hash = unchecked((uint)result);
            return true;
        }

        /// <summary>
        /// Resolves and caches the live hash of one character-stat index for one character slot
        /// (0 = MP0, 1 = MP1). Used for the nameless property stats (the mansion family): the
        /// index handler returns the exact joaat hash on this build, so no stat name is needed.
        /// </summary>
        public bool EnsureLiveHash(int statIndex, int charSlot, out uint hash)
        {
            long key = ((long)statIndex << 1) | (long)(charSlot & 1);
            if (liveHashCache.TryGetValue(key, out hash))
                return hash != 0;

            hash = 0;
            if (TryGetStatHash(0, statIndex, charSlot, out uint resolved) && resolved != 0)
            {
                hash = resolved;
                liveHashCache[key] = hash;
            }
            else
            {
                // Cache the miss too, so a failed resolution is not retried on every row.
                liveHashCache[key] = 0;
            }
            return hash != 0;
        }

        // ---- stat reads -----------------------------------------------------------------

        public bool TryGetInt(string statName, out int value)
        {
            bool ok = TryGetRawHash(HandlerKeys.StatGetInt, Hash(statName), out uint raw);
            value = unchecked((int)raw);
            return ok;
        }

        /// <summary>Reads an int stat by its live hash (nameless stats). Nonzero hash required.</summary>
        public bool TryGetIntByHash(uint hash, out int value)
        {
            uint raw = 0;
            bool ok = hash != 0 && TryGetRawHash(HandlerKeys.StatGetInt, hash, out raw);
            value = ok ? unchecked((int)raw) : 0;
            return ok;
        }

        public bool TryGetBool(string statName, out bool value)
        {
            bool ok = TryGetRaw(HandlerKeys.StatGetBool, statName, out uint raw);
            value = raw != 0;
            return ok;
        }

        public bool TryGetFloat(string statName, out float value)
        {
            bool ok = TryGetRaw(HandlerKeys.StatGetFloat, statName, out uint raw);
            value = BitConverter.ToSingle(BitConverter.GetBytes(raw), 0);
            return ok;
        }

        /// <summary>
        /// Reads a string stat. STAT_GET_STRING returns a pointer to the game's own string; the
        /// pointer is dereferenced read-only and clamped to <see cref="StringMax"/> bytes.
        /// </summary>
        public bool TryGetString(string statName, out string value)
        {
            value = string.Empty;
            if (!IsAvailable(HandlerKeys.StatGetString))
                return false;

            ulong pointer = CallNative(HandlerKeys.StatGetString, Hash(statName), 0xFFFFFFFFUL);
            handlers[HandlerKeys.StatGetString].Succeeded = true;
            if (pointer == 0)
                return false;

            byte[] data = connection.ReadMemory(pid, pointer, StringMax);
            if (data == null || data.Length == 0)
                return false;

            int length = Array.IndexOf(data, (byte)0);
            if (length < 0)
                length = data.Length;

            value = Encoding.UTF8.GetString(data, 0, length);
            return true;
        }

        /// <summary>Reads a bit field from a stat (STAT_GET_MASKED_INT).</summary>
        public bool TryGetMaskedInt(string statName, int shift, int bits, out int value)
        {
            value = 0;
            if (!IsAvailable(HandlerKeys.StatGetMaskedInt))
                return false;

            EnsureRpc();
            ulong outputAddress = scratchBuffer + OutputOffset;
            connection.WriteMemory(pid, outputAddress, new byte[8]);

            ulong result = CallNative(HandlerKeys.StatGetMaskedInt,
                Hash(statName), outputAddress, unchecked((uint)shift), unchecked((uint)bits), 0);

            // STAT_GET_MASKED_INT writes the value through the output pointer. The return flag
            // is not published on every build, so read the buffer even when it is zero.
            Succeeded(HandlerKeys.StatGetMaskedInt, result);

            byte[] data = connection.ReadMemory(pid, outputAddress, 4);
            if (data == null || data.Length < 4)
                return false;

            value = BitConverter.ToInt32(data, 0);
            return true;
        }

        public bool TryGetMaskedBool(string statName, int bit, out bool value)
        {
            bool ok = TryGetMaskedInt(statName, bit, 1, out int raw);
            value = raw != 0;
            return ok;
        }

        public bool TryGetPackedBool(int index, int slot, out bool value)
        {
            ulong result = CallNative(HandlerKeys.PackedGetBool, unchecked((uint)index), unchecked((uint)slot));
            handlers[HandlerKeys.PackedGetBool].Succeeded = true;
            value = (result & 0xFF) != 0;
            return true;
        }

        /// <summary>Read-only: copies game memory at an absolute address. Executes nothing.</summary>
        public byte[] ReadGameMemory(ulong address, int length)
        {
            return IsReady ? connection.ReadMemory(pid, address, length) : null;
        }

        /// <summary>Writes game memory at an absolute address (no game code runs). Only for structures whose layout was confirmed.</summary>
        public void WriteGameMemory(ulong address, byte[] data)
        {
            if (!IsReady)
                throw new InvalidOperationException("Preflight has not passed.");

            connection.WriteMemory(pid, address, data);
        }

        /// <summary>Turns an image-relative address from the dump (the "va" column, base 0x400000) into an absolute address.</summary>
        public ulong GlobalAddress(ulong imageRelative)
        {
            ulong baseAddress = liveImageBase != 0 ? liveImageBase : profile.AddressBase;
            return baseAddress + (imageRelative - 0x400000UL);
        }

        /// <summary>Calls a native by its profile key and returns the raw return value (0 for void natives).</summary>
        public ulong Call(string key, params ulong[] args)
        {
            return CallNative(key, args);
        }

        /// <summary>
        /// PS5 string-returning native: the handler returns a char* from a temporary game buffer
        /// that other scripts overwrite by the time a separate read runs. The lane copies the
        /// bytes on the game thread right after the handler returns. Returns false when the lane
        /// is not available or the call failed; value is the NUL-terminated prefix.
        /// </summary>
        public bool TryCallString(string key, int maxLength, out string value, params ulong[] args)
        {
            value = null;
            if (!isPs5)
                return false;
            if (maxLength <= 0 || maxLength > 16)
                throw new ArgumentOutOfRangeException(nameof(maxLength));
            if (!handlers.TryGetValue(key, out HandlerState handler) || !handler.Available)
                throw new InvalidOperationException($"Handler '{key}' is not available on this build.");

            Ps5GameThread lane = EnsureGameThread();
            if (lane == null || !lane.IsInstalled)
                return false;

            if (args == null)
                args = new ulong[0];
            if (args.Length > MaxNativeArgs)
                throw new ArgumentException("Too many native arguments.");

            byte[] captured;
            try
            {
                captured = lane.ExecuteCaptureString(handler.Absolute, args, maxLength);
            }
            catch (Exception ex)
            {
                log($"PS5 string capture failed for {key}: {ex.Message}; using the pointer read.");
                return false;
            }

            int length = 0;
            while (length < captured.Length && captured[length] != 0)
                length++;
            value = Encoding.ASCII.GetString(captured, 0, length);
            return true;
        }

        /// <summary>One handler call inside a PS5 game-thread lane batch.</summary>
        public struct NativeBatchRead
        {
            public string Handler;
            public int ArgCount;
            public ulong A0, A1, A2, A3;

            public NativeBatchRead(string handler, int argCount, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0)
            {
                Handler = handler;
                ArgCount = argCount;
                A0 = a0; A1 = a1; A2 = a2; A3 = a3;
            }
        }

        public const int NativeBatchMax = 256;

        /// <summary>
        /// PS5 read path: runs up to <see cref="NativeBatchMax"/> native handler calls back-to-back
        /// in a single game-thread lane job and returns each call's 32-byte return buffer. Returns
        /// false when the lane or a handler is unavailable so callers can use the single-call path.
        /// </summary>
        public bool TryReadNativeBatch(IList<NativeBatchRead> calls, out byte[][] results)
        {
            results = null;
            if (calls == null)
                throw new ArgumentNullException(nameof(calls));
            if (calls.Count == 0)
            {
                results = new byte[0][];
                return true;
            }
            if (!isPs5 || !IsReady || calls.Count > NativeBatchMax)
                return false;

            Ps5GameThread lane = EnsureGameThread();
            if (lane == null || !lane.IsInstalled)
                return false;

            List<Ps5GameThread.NativeJob> jobs = new List<Ps5GameThread.NativeJob>(calls.Count);
            for (int i = 0; i < calls.Count; i++)
            {
                NativeBatchRead call = calls[i];
                if (call.ArgCount < 0 || call.ArgCount > 4)
                    throw new ArgumentOutOfRangeException(nameof(calls), "A batch call takes between 0 and 4 arguments.");
                if (!handlers.TryGetValue(call.Handler, out HandlerState handler) || !handler.Available)
                    return false;

                ulong[] args = call.ArgCount == 0 ? new ulong[0] : new ulong[call.ArgCount];
                if (call.ArgCount > 0) args[0] = call.A0;
                if (call.ArgCount > 1) args[1] = call.A1;
                if (call.ArgCount > 2) args[2] = call.A2;
                if (call.ArgCount > 3) args[3] = call.A3;
                jobs.Add(new Ps5GameThread.NativeJob { Function = handler.Absolute, Args = args });
            }

            try
            {
                results = lane.ExecuteBatch(jobs);
                return true;
            }
            catch (Exception ex)
            {
                log($"PS5 native batch failed ({calls.Count} calls): {ex.Message}; falling back to single calls.");
                return false;
            }
        }

        /// <summary>
        /// Allocates a writable/executable block inside the game process (the RPC stub is installed
        /// first when needed). Used by callers that need their own staging buffer or shellcode.
        /// </summary>
        public ulong AllocateBuffer(int length)
        {
            EnsureRpc();
            if (length <= 0)
                throw new ArgumentOutOfRangeException(nameof(length));

            ulong memory = connection.AllocateMemory(pid, length);
            if (memory == 0)
                throw new InvalidOperationException("Could not allocate a buffer in the game process.");

            return memory;
        }

        /// <summary>
        /// Calls a raw address in the game process with up to six integer arguments, through
        /// ps4debug's <c>proc_call</c> register ABI (rdi, rsi, rdx, rcx, r8, r9). This is the same
        /// path native handlers use, but it also reaches functions whose signature is not the
        /// <c>NativeArg_s*</c> convention (for example the game's damage-event builder).
        /// </summary>
        public ulong CallRaw(ulong address, params ulong[] args)
        {
            EnsureRpc();
            if (args == null)
                args = new ulong[0];
            if (args.Length > 6)
                throw new ArgumentException("proc_call supports at most six arguments.", nameof(args));
            if (address == 0)
                throw new ArgumentException("The call address is null.", nameof(address));

            object[] boxed = new object[args.Length];
            for (int i = 0; i < args.Length; i++)
                boxed[i] = args[i];

            return connection.CallFunction(pid, rpcStub, address, boxed);
        }

        /// <summary>
        /// Address of a writable scratch area inside the game process, for native output pointers and strings.
        /// </summary>
        public ulong NativeScratch(int offset)
        {
            EnsureRpc();
            if (offset < 0 || offset >= ScratchSize)
                throw new ArgumentOutOfRangeException(nameof(offset));

            return scratchBuffer + (ulong)offset;
        }

        public void WriteScratch(int offset, byte[] data)
        {
            EnsureRpc();
            if (offset < 0 || offset + data.Length > ScratchSize)
                throw new ArgumentOutOfRangeException(nameof(offset));

            connection.WriteMemory(pid, scratchBuffer + (ulong)offset, data);
        }

        /// <summary>
        /// Writes a UTF-8, null-terminated string into the scratch area and returns its address.
        /// The game stores and renders stat strings as UTF-8, so names with punctuation and
        /// symbols (‹ › « » ★ ♥ ...) survive the write instead of turning into '?'.
        /// </summary>
        public ulong WriteScratchString(string text, int offset)
        {
            byte[] bytes = Encoding.UTF8.GetBytes((text ?? string.Empty) + "\0");
            WriteScratch(offset, bytes);
            return NativeScratch(offset);
        }

        public int CommitSignatures()
        {
            int stored = 0;
            foreach (HandlerState handler in handlers.Values)
            {
                if (!handler.Available || !handler.Succeeded || handler.Pending == null)
                    continue;

                signatures.Save(titleId, handler.Key, handler.Pending);
                handler.Pending = null;
                handler.Verified = true;
                stored++;
            }

            if (stored > 0)
                log($"Signatures stored for {titleId}: {stored} handler(s).");

            return stored;
        }


        // ---- turbo batch ----------------------------------------------------------------
        // One RPC runs a tiny loop inside the game that calls many handlers back to back, instead of
        // three network round trips per write. Results are read back once per chunk.

        public const int BatchMax = 256;
        private const int BatchCodeSize = 0x1000;
        private const int BatchTableSize = 0x1010;          // 8 (count) + 16 * BatchMax, rounded up
        private const int BatchStride = 0x60;               // NativeArg_s header (0x20) + 8 argument slots (0x40)
        private const int BatchArgsAt = 0x20;

        // push rbp; mov rbp,rsp; push rbx; push r12; push r13; sub rsp,8; mov rbx,rdi; mov r12,[rbx]; add rbx,8;
        // loop: test r12,r12; jz done; mov rax,[rbx]; mov rdi,[rbx+8]; call rax; add rbx,16; dec r12; jmp loop;
        // done: add rsp,8; pop r13; pop r12; pop rbx; pop rbp; ret     (rdi = table: count, then {function, context} pairs)
        private static readonly byte[] BatchCode =
        {
            0x55, 0x48, 0x89, 0xE5, 0x53, 0x41, 0x54, 0x41, 0x55, 0x48, 0x83, 0xEC, 0x08, 0x48, 0x89, 0xFB,
            0x4C, 0x8B, 0x23, 0x48, 0x83, 0xC3, 0x08, 0x4D, 0x85, 0xE4, 0x74, 0x12, 0x48, 0x8B, 0x03, 0x48,
            0x8B, 0x7B, 0x08, 0xFF, 0xD0, 0x48, 0x83, 0xC3, 0x10, 0x49, 0xFF, 0xCC, 0xEB, 0xE9, 0x48, 0x83,
            0xC4, 0x08, 0x41, 0x5D, 0x41, 0x5C, 0x5B, 0x5D, 0xC3
        };

        private ulong batchCode, batchTable;

        public struct BatchCall
        {
            public string Handler;
            public ulong A0, A1, A2;
            public int ArgCount;
        }

        public static BatchCall MakeCall(string handler, ulong a0, ulong a1, ulong a2)
        {
            return new BatchCall { Handler = handler, A0 = a0, A1 = a1, A2 = a2, ArgCount = 3 };
        }

        public BatchCall SetIntCall(string name, int value) { return MakeCall(HandlerKeys.StatSetInt, Hash(name), unchecked((uint)value), 1); }
        public BatchCall SetBoolCall(string name, bool value) { return MakeCall(HandlerKeys.StatSetBool, Hash(name), value ? 1UL : 0UL, 1); }
        public BatchCall SetFloatCall(string name, float value) { return MakeCall(HandlerKeys.StatSetFloat, Hash(name), FloatBits(value), 1); }
        public BatchCall PackedBoolCall(int index, bool value, int slot) { return MakeCall(HandlerKeys.PackedSetBool, unchecked((uint)index), value ? 1UL : 0UL, unchecked((uint)slot)); }
        public BatchCall PackedIntCall(int index, int value, int slot) { return MakeCall(HandlerKeys.PackedSetInt, unchecked((uint)index), unchecked((uint)value), unchecked((uint)slot)); }

        private void EnsureBatch()
        {
            EnsureRpc();
            if (batchCode != 0)
                return;

            ulong memory = connection.AllocateMemory(pid, BatchCodeSize + BatchTableSize + BatchMax * BatchStride);
            if (memory == 0)
                throw new InvalidOperationException("Could not allocate the batch buffer in the game process.");

            connection.WriteMemory(pid, memory, BatchCode);
            byte[] check = connection.ReadMemory(pid, memory, BatchCode.Length);
            if (check == null || !check.SequenceEqual(BatchCode))
                throw new InvalidOperationException("The batch routine could not be written to the game (memory is not writable).");

            batchCode = memory;
            batchTable = memory + BatchCodeSize;
            log($"Turbo batch routine at 0x{batchCode:X}, {BatchCode.Length} bytes.");
        }

        /// <summary>Runs up to BatchMax handler calls with a single RPC. Result[i] is true when the game accepted call i.</summary>
        public bool[] CallBatch(IReadOnlyList<BatchCall> calls)
        {
            if (calls.Count == 0)
                return new bool[0];
            if (calls.Count > BatchMax)
                throw new ArgumentException("Too many calls for one batch.");

            EnsureBatch();

            ulong contexts = batchTable + BatchTableSize;
            byte[] block = new byte[BatchTableSize + calls.Count * BatchStride];
            Buffer.BlockCopy(BitConverter.GetBytes((ulong)calls.Count), 0, block, 0, 8);

            for (int i = 0; i < calls.Count; i++)
            {
                BatchCall call = calls[i];
                if (!handlers.TryGetValue(call.Handler, out HandlerState handler) || !handler.Available)
                    throw new InvalidOperationException($"Handler '{call.Handler}' is not available on this build.");

                ulong context = contexts + (ulong)(i * BatchStride);
                ulong args = context + BatchArgsAt;
                int at = BatchTableSize + i * BatchStride;

                Buffer.BlockCopy(BitConverter.GetBytes(handler.Absolute), 0, block, 8 + i * 16, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(context), 0, block, 8 + i * 16 + 8, 8);

                // NativeArg_s: ReturnValue @0x00, ArgCount @0x08, ArgValues @0x10, ReadCount @0x18
                Buffer.BlockCopy(BitConverter.GetBytes(args), 0, block, at + 0x00, 8);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)call.ArgCount), 0, block, at + 0x08, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(args), 0, block, at + 0x10, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(call.A0), 0, block, at + BatchArgsAt, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(call.A1), 0, block, at + BatchArgsAt + 8, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(call.A2), 0, block, at + BatchArgsAt + 16, 8);
            }

            connection.WriteMemory(pid, batchTable, block);
            connection.CallFunction(pid, rpcStub, batchCode, batchTable);

            byte[] returned = connection.ReadMemory(pid, contexts, calls.Count * BatchStride);
            if (returned == null || returned.Length < calls.Count * BatchStride)
                throw new InvalidOperationException("Could not read the batch results back.");

            bool[] ok = new bool[calls.Count];
            for (int i = 0; i < calls.Count; i++)
            {
                ok[i] = (returned[i * BatchStride + BatchArgsAt] & 0xFF) != 0;
                if (ok[i])
                    handlers[calls[i].Handler].Succeeded = true;
            }

            return ok;
        }

        // ---- internals ------------------------------------------------------------------

        private uint Hash(string statName)
        {
            // The scripts use "MPX_" as a placeholder for the active character's stat prefix.
            // Hashing the literal MPX_ name returns a hash the game does not know, so every
            // write silently fails. Resolve it to MP0_/MP1_ before hashing.
            if (!string.IsNullOrEmpty(statName) &&
                statName.StartsWith("MPX_", StringComparison.OrdinalIgnoreCase))
            {
                statName = (CharacterSlot == 1 ? "MP1_" : "MP0_") + statName.Substring(4);
            }

            return JenkinsHash.Joaat(statName);
        }

        private static ulong FloatBits(float value)
        {
            return BitConverter.ToUInt32(BitConverter.GetBytes(value), 0);
        }

        private bool Succeeded(string key, ulong result)
        {
            bool ok = (result & 0xFF) != 0;
            if (ok)
                handlers[key].Succeeded = true;

            return ok;
        }

        private bool TryGetRaw(string key, string statName, out uint raw)
        {
            return TryGetRawHash(key, Hash(statName), out raw);
        }

        private bool TryGetRawHash(string key, uint statHash, out uint raw)
        {
            raw = 0;
            EnsureRpc();

            ulong outputAddress = scratchBuffer + OutputOffset;
            connection.WriteMemory(pid, outputAddress, new byte[8]);

            ulong result = CallNative(key, statHash, outputAddress, 0xFFFFFFFFUL);
            if (!Succeeded(key, result))
                return false;

            byte[] data = connection.ReadMemory(pid, outputAddress, 4);
            if (data == null || data.Length < 4)
                return false;

            raw = BitConverter.ToUInt32(data, 0);
            return true;
        }

        private static MemoryEntry FindMainImage(ProcessMap map)
        {
            // The executable mapping is the game image; other heap entries can carry an
            // "eboot.bin" label on PS5, so prefer executable maps before matching the name.
            MemoryEntry executable = map.entries
                .Where(e => e != null && (e.prot & ProtExecute) != 0 && e.end > e.start)
                .OrderByDescending(e => e.end - e.start)
                .FirstOrDefault();
            if (executable != null)
                return executable;

            return map.entries
                .Where(e => e != null && e.name != null &&
                            (e.name.IndexOf("executable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             e.name.IndexOf("eboot", StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderBy(e => e.start)
                .FirstOrDefault();
        }

        private bool CheckHandler(ProcessMap map, HandlerState handler, out string problem)
        {
            problem = null;

            MemoryEntry region = FindRegion(map, handler.Absolute);
            if (region == null)
            {
                problem = $"{handler.Key}: address 0x{handler.Absolute:X} is not mapped. Check address_base in profile.ini.";
                return false;
            }

            if ((region.prot & ProtExecute) == 0)
            {
                problem = $"{handler.Key}: address 0x{handler.Absolute:X} is not in an executable region ({region.name}).";
                return false;
            }

            // Vehicle and player natives come straight from the 1.57 function dump. Many do not
            // start with the stat-handler prologue, so they are only checked for a mapped
            // executable address here.
            if (handler.Key.StartsWith("vehicle_", StringComparison.Ordinal) ||
                handler.Key.StartsWith("player_", StringComparison.Ordinal) ||
                handler.Key.StartsWith("tinker_", StringComparison.Ordinal))
            {
                handler.Available = true;
                if (isPs5)
                    handler.Verified = true;
                log($"{handler.Key} @ 0x{handler.Absolute:X} [{region.name}] native entry (address checked)");
                return true;
            }

            // ps5debug's process read returns zeroed bytes for the executable image on PS5,
            // so the entry prologue cannot be inspected there. The address comes from the
            // live native registration table and has already passed the executable-map check.
            if (isPs5)
            {
                handler.Available = true;
                handler.Verified = true;
                log($"{handler.Key} @ 0x{handler.Absolute:X} [{region.name}] executable (PS5, address checked)");
                return true;
            }

            byte[] code = connection.ReadMemory(pid, handler.Absolute, SignatureLength);
            if (code == null || code.Length < SignatureLength)
            {
                problem = $"{handler.Key}: could not read {SignatureLength} bytes at 0x{handler.Absolute:X}.";
                return false;
            }

            if (!code.Take(EntryPrologue.Length).SequenceEqual(EntryPrologue))
            {
                problem = $"{handler.Key}: 0x{handler.Absolute:X} is not a function entry (expected {ToHex(EntryPrologue)}, found {ToHex(code)}).\n" +
                          "Nothing was called. Check address_base in profile.ini.";
                return false;
            }

            string state;
            if (signatures.TryGet(titleId, handler.Key, out byte[] expected))
            {
                if (!expected.SequenceEqual(code))
                {
                    problem = $"{handler.Key}: bytes at 0x{handler.Absolute:X} differ from the stored signature.\n" +
                              $"Found:    {ToHex(code)}\nExpected: {ToHex(expected)}";
                    return false;
                }

                handler.Verified = true;
                state = "entry OK, signature matches";
            }
            else
            {
                handler.Pending = code;
                state = "entry OK, UNVERIFIED (no stored signature)";
            }

            handler.Available = true;
            log($"{handler.Key} @ 0x{handler.Absolute:X} [{region.name}] {ToHex(code)} - {state}");
            return true;
        }

        private static MemoryEntry FindRegion(ProcessMap map, ulong address)
        {
            return map.entries.FirstOrDefault(e => e != null && address >= e.start && address < e.end);
        }

        private void EnsureRpc()
        {
            if (!IsReady)
                throw new InvalidOperationException("Preflight has not passed.");

            if (rpcReady)
                return;

            rpcStub = connection.InstallRpc(pid);
            if (rpcStub == 0 && !isPs5)
                throw new InvalidOperationException("RPC install returned a null stub.");

            scratchBuffer = connection.AllocateMemory(pid, ScratchSize);
            if (scratchBuffer == 0)
                throw new InvalidOperationException("Could not allocate the scratch buffer in the game process.");

            rpcReady = true;
            if (rpcStub == 0)
                log($"PS5 call mode (ps5debug-NG proc_call), scratch buffer at 0x{scratchBuffer:X}.");
            else
                log($"RPC stub at 0x{rpcStub:X}, scratch buffer at 0x{scratchBuffer:X}.");
        }

        private ulong CallNative(string key, params ulong[] args)
        {
            ExecuteHandler(key, args);

            byte[] returned = connection.ReadMemory(pid, scratchBuffer + ReturnOffset, 8);
            return returned != null && returned.Length == 8 ? BitConverter.ToUInt64(returned, 0) : 0;
        }

        private static bool RequiresGameThread(string key)
        {
            return key.StartsWith("vehicle_", StringComparison.Ordinal) ||
                   key.StartsWith("tinker_", StringComparison.Ordinal);
        }

        private Ps5GameThread EnsureGameThread()
        {
            if (!isPs5)
                return null;
            if (gameThread != null && gameThread.IsInstalled)
                return gameThread;
            if (DateTime.UtcNow < gameThreadNextAttemptUtc)
                return null;
            if (profile.ScriptProgramTableVa == 0)
            {
                log("PS5 game-thread lane skipped: script_program_table is missing in profile.ini.");
                gameThreadNextAttemptUtc = DateTime.MaxValue;
                return null;
            }
            if (!handlers.TryGetValue(HandlerKeys.PlayerPedId, out HandlerState pedHandler) || !pedHandler.Available)
            {
                // The handler table is filled during preflight; if it is missing now a later
                // reconnect rebuilds the engine, so the lane stays off for this session.
                log("PS5 game-thread lane skipped: the PLAYER_PED_ID handler is unavailable.");
                gameThreadNextAttemptUtc = DateTime.MaxValue;
                return null;
            }

            try
            {
                if (gameThread == null)
                {
                    gameThread = new Ps5GameThread(connection, pid, liveImageBase,
                        profile.ScriptProgramTableVa, pedHandler.Absolute, log);
                }
                gameThread.Install("freemode");
                gameThreadFailures = 0;
                gameThreadNextAttemptUtc = DateTime.MinValue;
                return gameThread;
            }
            catch (Exception ex)
            {
                gameThreadFailures++;
                int delayMs = Math.Min(10000, 500 << Math.Min(gameThreadFailures - 1, 5));
                gameThreadNextAttemptUtc = DateTime.UtcNow.AddMilliseconds(delayMs);
                string frames = string.Join(" <- ", (ex.StackTrace ?? string.Empty)
                    .Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).Take(3));
                log($"PS5 game-thread lane unavailable: {ex.Message}{(frames.Length > 0 ? " [" + frames + "]" : "")} " +
                    $"(retry in {delayMs} ms; using ps4debug proc_call meanwhile).");
                return null;
            }
        }

        private void CopyRetbufToScratch(byte[] retbuf)
        {
            string last = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    connection.WriteMemory(pid, scratchBuffer + ReturnOffset, retbuf);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex.Message;
                    System.Threading.Thread.Sleep(3);
                }
            }
            throw new InvalidOperationException($"Could not copy the game-thread return buffer: {last}");
        }

        private void ExecuteHandler(string key, ulong[] args)
        {
            EnsureRpc();
            if (args.Length > MaxNativeArgs)
                throw new ArgumentException("Too many native arguments.");

            if (!handlers.TryGetValue(key, out HandlerState handler) || !handler.Available)
                throw new InvalidOperationException($"Handler '{key}' is not available on this build.");

            // PS5: vehicle/tinker natives must run on the game's script thread. Route them through
            // the data-only scrProgram lane; if the lane cannot run, fall back to ps4debug proc_call.
            if (isPs5 && RequiresGameThread(key))
            {
                Ps5GameThread lane = EnsureGameThread();
                if (lane != null && lane.IsInstalled)
                {
                    try
                    {
                        byte[] retbuf = lane.Execute(handler.Absolute, args);
                        CopyRetbufToScratch(retbuf);
                        return;
                    }
                    catch (Exception ex)
                    {
                        string frames = string.Join(" <- ", (ex.StackTrace ?? string.Empty)
                            .Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).Take(3));
                        log($"PS5 game-thread lane failed for {key}: {ex.Message}{(frames.Length > 0 ? " [" + frames + "]" : "")}; using ps4debug proc_call.");
                    }
                }
            }

            ulong argsAddress = scratchBuffer + ArgsOffset;
            ulong returnAddress = scratchBuffer + ReturnOffset;
            byte[] block = new byte[ArgsOffset + MaxNativeArgs * 8];

            // NativeArg_s: ReturnValue @0x00, ArgCount @0x08, ArgValues @0x10, ReadCount @0x18.
            // The return buffer is kept separate from the arguments: some handlers write their
            // result before they have finished reading the arguments.
            Buffer.BlockCopy(BitConverter.GetBytes(returnAddress), 0, block, 0x00, 8);
            Buffer.BlockCopy(BitConverter.GetBytes((uint)args.Length), 0, block, 0x08, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(argsAddress), 0, block, 0x10, 8);

            for (int i = 0; i < args.Length; i++)
                Buffer.BlockCopy(BitConverter.GetBytes(args[i]), 0, block, ArgsOffset + i * 8, 8);

            connection.WriteMemory(pid, scratchBuffer, block);
            connection.WriteMemory(pid, returnAddress, new byte[8]);
            connection.CallFunction(pid, rpcStub, handler.Absolute, scratchBuffer);
        }

        private static string ToHex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", " ");
        }
    }
}
