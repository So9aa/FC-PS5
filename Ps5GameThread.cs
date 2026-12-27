using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using libdebug;

namespace Arise_RTM
{
    /// <summary>
    /// PS5 1.11 data-only game-thread lane. Walks the live scrProgram registry, swaps the
    /// freemode program's PLAYER_PED_ID slot inside m_native_entrypoints for a thunk in a
    /// private RWX allocation, and runs native jobs on the real script thread through a
    /// single-slot mailbox. Nothing in the executable image is written.
    /// </summary>
    public sealed class Ps5GameThread
    {
        private const ulong ProfileAddressBase = 0x400000;
        private const int AllocSize = 0x10000;

        // Game-thread batch area inside the same scratch allocation: one job runs a table of
        // native handler calls back-to-back on the script thread and writes each result to its
        // own slot, so a scan of hundreds of natives costs one mailbox round-trip.
        private const int BatchCodeOffset = 0x1000;
        private const int BatchTableOffset = 0x1100;
        private const int BatchDataOffset = 0x2200;
        private const int BatchMax = 256;
        private const int BatchArgMax = 4;
        private const int BatchEntrySize = 0x60;      // NativeArg 0x20 + 4 args 0x20 + result 0x20
        private const int BatchArgsAt = 0x20;
        private const int BatchResultAt = 0x40;
        private const int BatchResultSize = 0x20;

        // Scratch layout (matches the verified Python lane).
        private const int StubOffset = 0x0000;
        private const int OrigCellOffset = 0x0100;
        private const int CallCountOffset = 0x0200;
        private const int DrainCountOffset = 0x0210;
        private const int JobStateOffset = 0x0220;
        private const int JobFnOffset = 0x0228;
        private const int JobArgOffset = 0x0230;
        private const int JobRaxOffset = 0x0238;
        private const int ArgStructOffset = 0x0300;
        private const int ArgValuesOffset = 0x0400;
        private const int ReturnBufOffset = 0x0500;
        private const int ReturnBufSize = 0x100;
        private const int JobMaxArgs = 32;
        // String-capture wrapper: calls the target native recorded at JobRaxOffset, then copies
        // 16 bytes from the returned char* (stored in ReturnValue[0]) into the return-buffer
        // tail before the game thread can reuse the shared string buffer.
        private const int CaptureStubOffset = 0x0800;
        private const int CaptureDestOffset = ReturnBufOffset + 0x80;
        private const int CaptureBytes = 16;

        private const ulong JobStateIdle = 0;
        private const ulong JobStatePending = 1;
        private const ulong JobStateRunning = 2;
        private const ulong JobStateDone = 3;
        private const ulong JobStateFail = 4;
        private const int JobTimeoutMs = 4000;
        private const int MaxPrograms = 0x10000;

        // x86-64 thunk emitted by Keystone for the Python lane. Only the 64-bit scratch
        // addresses and the final RIP-relative displacement are patched per install.
        private static readonly byte[] StubTemplate =
        {
            0x9c, 0x50, 0x51, 0x52, 0x56, 0x57, 0x41, 0x50, 0x41, 0x51, 0x41, 0x52, 0x41, 0x53, 0x48, 0x83,
            0xec, 0x08, 0x48, 0xb8, 0x00, 0x02, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0x48, 0xff, 0x00, 0x49,
            0xb8, 0x20, 0x02, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0xb8, 0x01, 0x00, 0x00, 0x00, 0xba, 0x02,
            0x00, 0x00, 0x00, 0xf0, 0x49, 0x0f, 0xb1, 0x10, 0x75, 0x5f, 0x48, 0xb8, 0x30, 0x02, 0x00, 0x00,
            0x03, 0x00, 0x00, 0x00, 0x48, 0x8b, 0x38, 0x48, 0xb8, 0x28, 0x02, 0x00, 0x00, 0x03, 0x00, 0x00,
            0x00, 0x48, 0x8b, 0x00, 0x48, 0x85, 0xc0, 0x74, 0x2f, 0xff, 0xd0, 0x48, 0xba, 0x38, 0x02, 0x00,
            0x00, 0x03, 0x00, 0x00, 0x00, 0x48, 0x89, 0x02, 0x48, 0xba, 0x10, 0x02, 0x00, 0x00, 0x03, 0x00,
            0x00, 0x00, 0x48, 0xff, 0x02, 0x48, 0xba, 0x20, 0x02, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0x48,
            0xc7, 0x02, 0x03, 0x00, 0x00, 0x00, 0xeb, 0x11, 0x48, 0xba, 0x20, 0x02, 0x00, 0x00, 0x03, 0x00,
            0x00, 0x00, 0x48, 0xc7, 0x02, 0x04, 0x00, 0x00, 0x00, 0x48, 0x83, 0xc4, 0x08, 0x41, 0x5b, 0x41,
            0x5a, 0x41, 0x59, 0x41, 0x58, 0x5f, 0x5e, 0x5a, 0x59, 0x58, 0x9d, 0xff, 0x25, 0x00, 0x00, 0x00,
            0x00
        };

        // rdi = table: qword count, then {handler address, NativeArg_s* context} pairs.
        // Same routine already proven by the turbo stat batch; runs unchanged on the script
        // thread when invoked as a lane job.
        private static readonly byte[] BatchTemplate =
        {
            0x55, 0x48, 0x89, 0xE5, 0x53, 0x41, 0x54, 0x41, 0x55, 0x48, 0x83, 0xEC, 0x08, 0x48, 0x89, 0xFB,
            0x4C, 0x8B, 0x23, 0x48, 0x83, 0xC3, 0x08, 0x4D, 0x85, 0xE4, 0x74, 0x12, 0x48, 0x8B, 0x03, 0x48,
            0x8B, 0x7B, 0x08, 0xFF, 0xD0, 0x48, 0x83, 0xC3, 0x10, 0x49, 0xFF, 0xCC, 0xEB, 0xE9, 0x48, 0x83,
            0xC4, 0x08, 0x41, 0x5D, 0x41, 0x5C, 0x5B, 0x5D, 0xC3
        };

        /// <summary>One handler call inside a lane batch.</summary>
        public struct NativeJob
        {
            public ulong Function;
            public ulong[] Args;
        }

        private sealed class SlotRecord
        {
            public string Program;
            public ulong ProgramAddress;
            public ulong ArrayAddress;
            public int Index;
            public int NativeCount;
            public ulong Handler;
            public ulong SlotAddress;
        }

        private sealed class ProgramRecord
        {
            public ulong Address;
            public string Name;
            public int NativeCount;
            public ulong ArrayAddress;
        }

        private readonly PS4Connection connection;
        private readonly int pid;
        private readonly ulong imageBase;
        private readonly ulong programTableImageVa;
        private readonly ulong playerPedHandler;
        private readonly Action<string> log;
        private readonly object gate = new object();
        private readonly List<SlotRecord> installedSlots = new List<SlotRecord>();

        private ProcessMap map;
        private ulong memory;
        private bool installed;
        private string installedProgramName;

        public Ps5GameThread(PS4Connection connection, int pid, ulong imageBase, ulong programTableImageVa,
                             ulong playerPedHandler, Action<string> log)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (imageBase == 0) throw new ArgumentException("The live image base is required.", nameof(imageBase));
            if (programTableImageVa < ProfileAddressBase)
                throw new ArgumentException("script_program_table must be an image VA (base 0x400000).", nameof(programTableImageVa));
            if (playerPedHandler == 0) throw new ArgumentException("The PLAYER_PED_ID handler address is required.", nameof(playerPedHandler));

            this.connection = connection;
            this.pid = pid;
            this.imageBase = imageBase;
            this.programTableImageVa = programTableImageVa;
            this.playerPedHandler = playerPedHandler;
            this.log = log ?? (_ => { });
        }

        public bool IsInstalled
        {
            get { lock (gate) return installed; }
        }

        /// <summary>Installs the hook and verifies every write. Leaves process memory unchanged on failure.</summary>
        public void Install(string programName)
        {
            lock (gate)
            {
                if (installed)
                    throw new InvalidOperationException("PS5 game-thread lane is already installed.");

                map = connection.GetProcessMaps(pid);
                if (map == null || map.entries == null || map.entries.Length == 0)
                    throw new InvalidOperationException("Could not read the process memory map.");

                List<SlotRecord> slots = FindSlots(programName);
                if (slots.Count == 0)
                    throw new InvalidOperationException($"No PLAYER_PED_ID entry slot found for script program '{programName}'.");

                foreach (SlotRecord rec in slots)
                {
                    MemoryEntry slotMap = MapFor(rec.SlotAddress);
                    if (slotMap == null || !IsWritable(slotMap))
                        throw new InvalidOperationException($"Slot 0x{rec.SlotAddress:X} for {rec.Program} is not in a writable map.");
                    ulong current = ReadUInt64(rec.SlotAddress);
                    if (current != playerPedHandler && !IsExistingLaneThunk(current))
                        throw new InvalidOperationException($"Slot 0x{rec.SlotAddress:X} for {rec.Program} holds 0x{current:X}, expected 0x{playerPedHandler:X}.");
                }

                ulong allocation = connection.AllocateMemory(pid, AllocSize);
                if (allocation == 0)
                    throw new InvalidOperationException("Could not allocate the game-thread lane scratch block.");
                bool slotWriteAttempted = false;
                try
                {
                    string protectError = null;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        try
                        {
                            connection.ChangeProtection(pid, allocation, (uint)AllocSize, PS4DBG.VM_PROTECTIONS.VM_PROT_ALL);
                            protectError = null;
                            break;
                        }
                        catch (Exception ex)
                        {
                            protectError = ex.Message;
                            Thread.Sleep(20);
                        }
                    }
                    if (protectError != null)
                        throw new InvalidOperationException($"Could not set the lane allocation 0x{allocation:X} to RWX: {protectError}");

                    memory = allocation;
                    ulong thunk = memory + StubOffset;
                    byte[] stub = BuildStub(thunk, memory + OrigCellOffset);
                    WriteExact(memory + StubOffset, stub);
                    byte[] back = ReadExact(memory + StubOffset, stub.Length);
                    if (!BytesEqual(back, stub))
                        throw new InvalidOperationException($"Stub write verify failed at 0x{memory + StubOffset:X}.");

                    byte[] capture = BuildCaptureStub(memory);
                    WriteExact(memory + CaptureStubOffset, capture);
                    byte[] captureBack = ReadExact(memory + CaptureStubOffset, capture.Length);
                    if (!BytesEqual(captureBack, capture))
                        throw new InvalidOperationException($"Capture stub write verify failed at 0x{memory + CaptureStubOffset:X}.");

                    WriteExact(memory + BatchCodeOffset, BatchTemplate);
                    byte[] batchBack = ReadExact(memory + BatchCodeOffset, BatchTemplate.Length);
                    if (!BytesEqual(batchBack, BatchTemplate))
                        throw new InvalidOperationException($"Batch routine write verify failed at 0x{memory + BatchCodeOffset:X}.");

                    // A fresh allocation can hold stale bytes from an earlier owner; the batch table
                    // and per-call data must be zeroed before any job can execute with rdi pointing here.
                    byte[] batchScratch = new byte[BatchDataOffset + BatchMax * BatchEntrySize - BatchTableOffset];
                    WriteExact(memory + BatchTableOffset, batchScratch);
                    byte[] batchScratchBack = ReadExact(memory + BatchTableOffset, batchScratch.Length);
                    if (!BytesEqual(batchScratchBack, batchScratch))
                        throw new InvalidOperationException($"Batch scratch zero verify failed at 0x{memory + BatchTableOffset:X}.");

                    WriteUInt64(memory + OrigCellOffset, playerPedHandler);
                    WriteExact(memory + CallCountOffset, new byte[0x18]);
                    WriteExact(memory + JobStateOffset, new byte[0x20]);
                    WriteExact(memory + ArgStructOffset, new byte[0x80]);
                    WriteExact(memory + ArgValuesOffset, new byte[0x100]);
                    WriteExact(memory + ReturnBufOffset, new byte[ReturnBufSize]);

                    List<SlotRecord> written = new List<SlotRecord>();
                    try
                    {
                        foreach (SlotRecord rec in slots)
                        {
                            slotWriteAttempted = true;
                            WriteUInt64(rec.SlotAddress, thunk);
                            ulong check = ReadUInt64(rec.SlotAddress);
                            if (check != thunk)
                                throw new InvalidOperationException($"Slot write verify failed at 0x{rec.SlotAddress:X}: 0x{check:X} != 0x{thunk:X}.");
                            rec.Handler = playerPedHandler;
                            written.Add(rec);
                        }
                    }
                    catch
                    {
                        // Put every slot the lane may have overwritten back to the handler.
                        // The scratch block stays mapped: a slot may already have pointed at it.
                        foreach (SlotRecord rec in slots)
                        {
                            try
                            {
                                MemoryEntry slotMap = MapFor(rec.SlotAddress);
                                if (slotMap == null || !IsWritable(slotMap))
                                    continue;
                                if (ReadUInt64(rec.SlotAddress) == thunk)
                                    WriteUInt64(rec.SlotAddress, playerPedHandler);
                            }
                            catch { }
                        }
                        throw;
                    }

                    installedSlots.Clear();
                    installedSlots.AddRange(written);
                    installedProgramName = programName;
                    installed = true;
                    foreach (SlotRecord rec in written)
                    {
                        log($"PS5 game-thread lane: hooked {rec.Program} PLAYER_PED_ID slot 0x{rec.SlotAddress:X} " +
                            $"(prog 0x{rec.ProgramAddress:X}, idx {rec.Index}/{rec.NativeCount}) -> thunk 0x{thunk:X}.");
                    }
                }
                catch
                {
                    installed = false;
                    memory = 0;
                    installedProgramName = null;
                    if (!slotWriteAttempted)
                    {
                        try { connection.FreeMemory(pid, allocation, AllocSize); } catch { }
                    }
                    else
                    {
                        // A slot may still hold the thunk if its rollback failed; freeing the
                        // block would leave a script thread calling into unmapped memory.
                        log($"PS5 game-thread lane: install failed after a slot write was attempted; scratch 0x{allocation:X} kept mapped.");
                    }
                    throw;
                }
            }
        }

        /// <summary>Runs one native handler on the game thread and returns its 0x100-byte return buffer.</summary>
        public byte[] Execute(ulong function, ulong[] args)
        {
            return RunJob(function, args);
        }

        /// <summary>
        /// Runs a native that returns a char* from a shared temporary buffer. The wrapper copies
        /// the first <see cref="CaptureBytes"/> bytes on the game thread immediately after the
        /// native returns, before another script can overwrite that buffer.
        /// </summary>
        public byte[] ExecuteCaptureString(ulong function, ulong[] args, int length)
        {
            if (length <= 0 || length > CaptureBytes)
                throw new ArgumentOutOfRangeException(nameof(length));
            if (!IsInstalled)
                throw new InvalidOperationException("PS5 game-thread lane is not installed.");

            byte[] retbuf = RunOffsetJob(CaptureStubOffset, function, args);
            byte[] captured = new byte[length];
            Buffer.BlockCopy(retbuf, CaptureDestOffset - ReturnBufOffset, captured, 0, length);
            return captured;
        }

        /// <summary>
        /// Runs a table of native handler calls back-to-back on the game thread in one mailbox
        /// job. Returns the first <see cref="BatchResultSize"/> bytes written to each call's
        /// return buffer. The lane stays locked for the whole batch; callers batch read-only
        /// natives so a scan of dozens of handles pays one mailbox round-trip instead of dozens.
        /// </summary>
        public byte[][] ExecuteBatch(IList<NativeJob> jobs)
        {
            if (jobs == null)
                throw new ArgumentNullException(nameof(jobs));
            if (jobs.Count == 0)
                return new byte[0][];
            if (jobs.Count > BatchMax)
                throw new ArgumentException($"A lane batch carries at most {BatchMax} calls.");
            for (int i = 0; i < jobs.Count; i++)
            {
                if (jobs[i].Function == 0)
                    throw new ArgumentException("A batch call has a null handler address.");
                if (jobs[i].Args != null && jobs[i].Args.Length > BatchArgMax)
                    throw new ArgumentException($"A batch call carries at most {BatchArgMax} arguments.");
            }

            lock (gate)
            {
                if (!installed)
                    throw new InvalidOperationException("PS5 game-thread lane is not installed.");

                // Recover a stale mailbox before this batch table is written, so a lane rotation
                // moves to the fresh allocation first and this table lands in the right block.
                RecoverMailbox(BatchCodeOffset);

                ulong baseMemory = memory;
                ulong dataAddr = baseMemory + BatchDataOffset;
                int dataAt = BatchDataOffset - BatchTableOffset;
                int count = jobs.Count;
                byte[] block = new byte[dataAt + count * BatchEntrySize];
                PutUInt64(block, 0, (ulong)count);
                for (int i = 0; i < count; i++)
                {
                    ulong[] callArgs = jobs[i].Args ?? new ulong[0];
                    ulong ctxAddr = dataAddr + (ulong)(i * BatchEntrySize);
                    int ctx = dataAt + i * BatchEntrySize;
                    PutUInt64(block, 8 + i * 16, jobs[i].Function);
                    PutUInt64(block, 8 + i * 16 + 8, ctxAddr);
                    // NativeArg_s: ReturnValue @0x00, ArgCount @0x08, ArgValues @0x10, ReadCount @0x18
                    PutUInt64(block, ctx + 0x00, ctxAddr + BatchResultAt);
                    PutUInt32(block, ctx + 0x08, (uint)callArgs.Length);
                    PutUInt64(block, ctx + 0x10, ctxAddr + BatchArgsAt);
                    for (int j = 0; j < callArgs.Length; j++)
                        PutUInt64(block, ctx + BatchArgsAt + j * 8, callArgs[j]);
                }

                WriteExact(baseMemory + BatchTableOffset, block);
                RunJobPrepared(BatchCodeOffset, 0, 0, null, BatchTableOffset);
                if (memory != baseMemory)
                    throw new InvalidOperationException("PS5 game-thread lane rotated while running a batch; the batch was not completed.");

                byte[] raw = ReadExact(dataAddr, count * BatchEntrySize);
                byte[][] results = new byte[count][];
                for (int i = 0; i < count; i++)
                {
                    results[i] = new byte[BatchResultSize];
                    Buffer.BlockCopy(raw, i * BatchEntrySize + BatchResultAt, results[i], 0, BatchResultSize);
                }
                return results;
            }
        }

        private byte[] RunJob(ulong handlerAddress, ulong[] args)
        {
            if (args == null)
                args = new ulong[0];
            if (args.Length > JobMaxArgs)
                throw new ArgumentException("Too many native arguments for the game-thread lane.");
            if (handlerAddress == 0)
                throw new ArgumentException("The native handler address is null.", nameof(handlerAddress));

            lock (gate)
            {
                if (!installed)
                    throw new InvalidOperationException("PS5 game-thread lane is not installed.");
                RecoverMailbox(handlerAddress);
                return RunJobPrepared(0, handlerAddress, 0, args, 0);
            }
        }

        private byte[] RunOffsetJob(ulong entryOffset, ulong targetFunction, ulong[] args)
        {
            if (args == null)
                args = new ulong[0];
            if (args.Length > JobMaxArgs)
                throw new ArgumentException("Too many native arguments for the game-thread lane.");
            if (entryOffset == 0)
                throw new ArgumentException("The scratch entry offset is zero.", nameof(entryOffset));
            if (targetFunction == 0)
                throw new ArgumentException("The capture target handler is null.", nameof(targetFunction));

            lock (gate)
            {
                if (!installed)
                    throw new InvalidOperationException("PS5 game-thread lane is not installed.");
                RecoverMailbox(targetFunction);
                return RunJobPrepared((int)entryOffset, 0, targetFunction, args, 0);
            }
        }

        /// <summary>
        /// Arms and waits for one mailbox job. The caller holds <see cref="gate"/> and has already
        /// recovered any stale state, so <see cref="memory"/> cannot rotate inside this call.
        /// </summary>
        private byte[] RunJobPrepared(int entryOffset, ulong handlerAddress, ulong targetFunction,
            ulong[] args, int rdiOffset)
        {
            if (args == null)
                args = new ulong[0];
            ulong baseMemory = memory;
            ulong jobFn = entryOffset != 0 ? baseMemory + (ulong)entryOffset : handlerAddress;
            ulong jobArg = rdiOffset != 0 ? baseMemory + (ulong)rdiOffset : baseMemory + ArgStructOffset;

            // One contiguous write covers the job fields, NativeArg struct, argument slots and
            // return buffer, so arming the mailbox costs a single state write on top of it
            // instead of a dozen small RPC round trips.
            const int setupBase = JobFnOffset;
            const int setupLength = ReturnBufOffset + ReturnBufSize - setupBase;
            byte[] block = new byte[setupLength];
            int argStructAt = ArgStructOffset - setupBase;
            int argValuesAt = ArgValuesOffset - setupBase;

            PutUInt64(block, 0x00, jobFn);                          // JobFn @ 0x228
            PutUInt64(block, 0x08, jobArg);                         // JobArg @ 0x230 (rdi)
            PutUInt64(block, 0x10, targetFunction);                 // JobRax @ 0x238 (capture target)
            if (rdiOffset == 0)
            {
                PutUInt64(block, argStructAt + 0x00, baseMemory + ReturnBufOffset);
                PutUInt32(block, argStructAt + 0x08, (uint)args.Length);
                PutUInt64(block, argStructAt + 0x10, baseMemory + ArgValuesOffset);
                for (int i = 0; i < args.Length; i++)
                    PutUInt64(block, argValuesAt + i * 8, args[i]);
            }
            // The return buffer at the tail of the block is already zero.

            WriteExact(baseMemory + (ulong)setupBase, block);

            // Arm the mailbox last; the hook consumes it on the next PLAYER_PED_ID dispatch.
            WriteUInt64(baseMemory + JobStateOffset, JobStatePending);

            Stopwatch watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < JobTimeoutMs)
            {
                ulong state = ReadUInt64(baseMemory + JobStateOffset);
                if (state == JobStateDone)
                    return ReadExact(baseMemory + ReturnBufOffset, ReturnBufSize);
                if (state == JobStateFail)
                    throw new InvalidOperationException("The game-thread job handler was null.");
                Thread.Sleep(2);
            }

            // Leave the mailbox as-is: a pending/running job will finish when the game
            // resumes, and the next call recovers it (late result or lane rotation).
            throw new TimeoutException($"The game-thread job timed out after {JobTimeoutMs} ms (fn 0x{jobFn:X}).");
        }

        /// <summary>
        /// Makes the mailbox safe to arm again. A stale pending job retires its scratch block and
        /// rotates to a fresh one; a running job is waited on and never has its block freed.
        /// </summary>
        private void RecoverMailbox(ulong pendingFn)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!installed)
                    throw new InvalidOperationException("PS5 game-thread lane is not installed.");

                ulong state = ReadUInt64(memory + JobStateOffset);
                if (state == JobStateIdle || state == JobStateDone || state == JobStateFail)
                    return;

                if (state == JobStatePending)
                {
                    // A pending mailbox was never consumed by the game thread. Give it a short
                    // grace window to complete late, then rotate the whole lane. The old scratch
                    // block stays mapped: the job may have started between the last read and the
                    // slot restore, and it must still have valid code and data to finish on.
                    Stopwatch grace = Stopwatch.StartNew();
                    while (grace.ElapsedMilliseconds < 200)
                    {
                        state = ReadUInt64(memory + JobStateOffset);
                        if (state != JobStatePending)
                            break;
                        Thread.Sleep(2);
                    }
                    if (state == JobStatePending)
                    {
                        string program = string.IsNullOrEmpty(installedProgramName) ? "freemode" : installedProgramName;
                        log($"PS5 game-thread lane: stale pending mailbox (fn 0x{pendingFn:X}); rotating lane.");
                        RotateLane(program);
                        continue;
                    }
                }

                if (state == JobStateRunning)
                {
                    // The handler is executing on the game thread. Wait for it; never rotate or
                    // free the scratch block out from under it.
                    Stopwatch wait = Stopwatch.StartNew();
                    while (wait.ElapsedMilliseconds < 2000)
                    {
                        state = ReadUInt64(memory + JobStateOffset);
                        if (state == JobStateDone || state == JobStateFail || state == JobStateIdle)
                            return;
                        Thread.Sleep(3);
                    }
                    throw new TimeoutException($"The previous game-thread job is still running (state={state}); not starting a new one.");
                }

                if (state == JobStateIdle || state == JobStateDone || state == JobStateFail)
                    return;

                // An impossible mailbox value means the scratch block was reused or corrupted.
                string recoverProgram = string.IsNullOrEmpty(installedProgramName) ? "freemode" : installedProgramName;
                log($"PS5 game-thread lane: unexpected mailbox state 0x{state:X} (fn 0x{pendingFn:X}); rotating lane.");
                RotateLane(recoverProgram);
            }
            throw new InvalidOperationException("PS5 game-thread lane could not be recovered after two rotations.");
        }

        /// <summary>Restores the hooked slot(s) and installs a fresh scratch block. Never frees the old one.</summary>
        private void RotateLane(string program)
        {
            if (string.IsNullOrEmpty(program))
                program = "freemode";

            RestoreInstalledSlots(out bool restoreOk);
            ulong old = memory;
            memory = 0;
            installed = false;
            installedProgramName = null;
            if (old != 0)
                log($"PS5 game-thread lane: retired scratch 0x{old:X} without freeing it" +
                    (restoreOk ? "." : " (a slot restore did not verify; install re-checks it)."));
            Install(program);
        }

        private void RestoreInstalledSlots(out bool restoreOk)
        {
            restoreOk = true;
            if (!installed)
                return;

            ulong thunk = memory + StubOffset;
            foreach (SlotRecord rec in installedSlots)
            {
                try
                {
                    MemoryEntry slotMap = MapFor(rec.SlotAddress);
                    if (slotMap == null || !IsWritable(slotMap))
                    {
                        restoreOk = false;
                        continue;
                    }
                    ulong current = ReadUInt64(rec.SlotAddress);
                    if (current == thunk)
                    {
                        WriteUInt64(rec.SlotAddress, rec.Handler);
                        ulong back = ReadUInt64(rec.SlotAddress);
                        if (back != rec.Handler)
                            restoreOk = false;
                    }
                    else if (current != rec.Handler)
                    {
                        restoreOk = false;
                    }
                }
                catch
                {
                    restoreOk = false;
                }
            }
            installed = false;
            installedSlots.Clear();
        }

        /// <summary>
        /// Restores every hooked slot and retires the scratch allocation. The block is never
        /// freed here: a timed-out job can still be Pending or Running on the script thread, and
        /// freeing or reusing it would leave that job executing unmapped or overwritten memory.
        /// </summary>
        public void Close()
        {
            lock (gate)
            {
                if (memory == 0 && !installed)
                    return;

                ulong old = memory;
                RestoreInstalledSlots(out bool restoreOk);
                memory = 0;
                installedProgramName = null;
                if (old != 0)
                {
                    if (restoreOk)
                        log($"PS5 game-thread lane: retired scratch 0x{old:X} without freeing it (late jobs stay mapped).");
                    else
                        log($"PS5 game-thread lane: retired scratch 0x{old:X} without freeing it; a hooked slot did not restore cleanly.");
                }
            }
        }

        private List<SlotRecord> FindSlots(string programName)
        {
            List<ProgramRecord> programs = ScanPrograms();
            List<SlotRecord> slots = new List<SlotRecord>();
            foreach (ProgramRecord rec in programs)
            {
                if (!string.Equals(rec.Name, programName, StringComparison.Ordinal))
                    continue;

                byte[] raw = ReadExact(rec.ArrayAddress, rec.NativeCount * 8);
                List<int> matches = new List<int>();
                for (int i = 0; i < rec.NativeCount; i++)
                {
                    ulong entry = BitConverter.ToUInt64(raw, i * 8);
                    // A previous session may have left our own thunk in the slot; adopt it so a
                    // stale hook can be replaced and restored cleanly instead of blocking install.
                    // ps4debug allocations live below the game image, so only probe those.
                    if (entry == playerPedHandler || (entry < imageBase && IsExistingLaneThunk(entry)))
                        matches.Add(i);
                }
                if (matches.Count == 0)
                    continue;

                int bad = 0;
                int limit = Math.Max(4, rec.NativeCount / 10);
                for (int i = 0; i < rec.NativeCount; i++)
                {
                    ulong pointer = BitConverter.ToUInt64(raw, i * 8);
                    if (pointer == 0)
                        continue;                           // empty entry slots are normal in a loaded script
                    if (!(pointer >= imageBase && pointer < imageBase + 0x8000000UL))
                    {
                        bad++;
                        if (bad > limit)
                            break;
                    }
                }
                if (bad > limit)
                    continue;

                foreach (int index in matches)
                {
                    slots.Add(new SlotRecord
                    {
                        Program = rec.Name,
                        ProgramAddress = rec.Address,
                        ArrayAddress = rec.ArrayAddress,
                        Index = index,
                        NativeCount = rec.NativeCount,
                        Handler = playerPedHandler,
                        SlotAddress = rec.ArrayAddress + (ulong)(index * 8)
                    });
                }
            }
            return slots;
        }

        private bool IsExistingLaneThunk(ulong address)
        {
            if (address < 0x10000UL)
                return false;
            MemoryEntry entry = MapFor(address);
            if (entry == null || !IsReadable(entry) || (entry.prot & 4) == 0)
                return false;
            if (address + (ulong)StubTemplate.Length > entry.end)
                return false;
            try
            {
                byte[] code = connection.ReadMemory(pid, address, StubTemplate.Length);
                if (code == null || code.Length != StubTemplate.Length)
                    return false;
                for (int i = 0; i < StubTemplate.Length; i++)
                {
                    if (IsPatchedStubByte(i))
                        continue;
                    if (code[i] != StubTemplate[i])
                        return false;
                }
                byte[] orig = connection.ReadMemory(pid, address + OrigCellOffset, 8);
                return orig != null && orig.Length == 8 &&
                       BitConverter.ToUInt64(orig, 0) == playerPedHandler;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPatchedStubByte(int offset)
        {
            // 64-bit scratch addresses patched by BuildStub, plus the final RIP displacement.
            if (offset >= 0x14 && offset < 0x1C) return true;
            if (offset >= 0x21 && offset < 0x29) return true;
            if (offset >= 0x3C && offset < 0x44) return true;
            if (offset >= 0x49 && offset < 0x51) return true;
            if (offset >= 0x5D && offset < 0x65) return true;
            if (offset >= 0x6A && offset < 0x72) return true;
            if (offset >= 0x77 && offset < 0x7F) return true;
            if (offset >= 0x8A && offset < 0x92) return true;
            if (offset >= StubTemplate.Length - 4) return true;
            return false;
        }

        private List<ProgramRecord> ScanPrograms()
        {
            ulong tableVa = imageBase + (programTableImageVa - ProfileAddressBase);
            MemoryEntry tableMap = MapFor(tableVa);
            if (tableMap == null || !IsWritable(tableMap))
                throw new InvalidOperationException($"Program table global 0x{tableVa:X} is not in a writable map.");

            byte[] head = ReadExact(tableVa, 0x18);
            ulong begin = BitConverter.ToUInt64(head, 0);
            ulong end = BitConverter.ToUInt64(head, 8);
            uint count = BitConverter.ToUInt32(head, 16);
            if (begin == 0 || end <= begin || (end - begin) % 16 != 0)
                throw new InvalidOperationException($"Bad program table bounds begin=0x{begin:X} end=0x{end:X} count={count}.");
            ulong entryCount = (end - begin) / 16;
            if (entryCount > MaxPrograms)
                throw new InvalidOperationException($"Program table entry count is implausible: {entryCount}.");

            MemoryEntry beginMap = MapFor(begin);
            MemoryEntry endMap = MapFor(end - 1);
            if (beginMap == null || !IsReadable(beginMap) || endMap == null || !IsReadable(endMap))
                throw new InvalidOperationException($"Program table 0x{begin:X}..0x{end:X} is not mapped.");

            byte[] raw = ReadExact(begin, (int)(end - begin));
            List<ProgramRecord> result = new List<ProgramRecord>();
            for (ulong i = 0; i < entryCount; i++)
            {
                int at = (int)(i * 16);
                ulong prog = BitConverter.ToUInt64(raw, at);
                uint nameHash = BitConverter.ToUInt32(raw, at + 12);
                if (prog == 0 || nameHash == 0)
                    continue;

                MemoryEntry progMap = MapFor(prog);
                if (progMap == null || !IsReadable(progMap) || (progMap.prot & 3) != 3)
                    continue;

                try
                {
                    byte[] header = ReadExact(prog, 0x80);
                    ulong vtable = BitConverter.ToUInt64(header, 0x00);
                    uint codeHash = BitConverter.ToUInt32(header, 0x18);
                    uint nativeCount = BitConverter.ToUInt32(header, 0x2C);
                    ulong array = BitConverter.ToUInt64(header, 0x40);
                    uint nameHashInHeader = BitConverter.ToUInt32(header, 0x58);
                    ulong namePtr = BitConverter.ToUInt64(header, 0x60);

                    if (vtable == 0 || codeHash == 0 || nativeCount < 1 || nativeCount > 0x8000)
                        continue;
                    if (nameHashInHeader != nameHash)
                        continue;

                    MemoryEntry arrayMap = MapFor(array);
                    if (arrayMap == null || !IsReadable(arrayMap) || !IsWritable(arrayMap))
                        continue;
                    ulong arrayBytes = (ulong)nativeCount * 8;
                    if (!(arrayMap.start <= array && array + arrayBytes <= arrayMap.end))
                        continue;
                    if (!(namePtr > 0x100000000UL && namePtr < 0x8000000000UL))
                        continue;

                    byte[] nameRaw = ReadExact(namePtr, 32);
                    int length = Array.IndexOf(nameRaw, (byte)0);
                    if (length < 0)
                        length = nameRaw.Length;
                    if (length == 0)
                        continue;
                    bool printable = true;
                    for (int k = 0; k < length; k++)
                    {
                        if (nameRaw[k] < 32 || nameRaw[k] >= 127)
                        {
                            printable = false;
                            break;
                        }
                    }
                    if (!printable)
                        continue;

                    result.Add(new ProgramRecord
                    {
                        Address = prog,
                        Name = Encoding.ASCII.GetString(nameRaw, 0, length),
                        NativeCount = (int)nativeCount,
                        ArrayAddress = array
                    });
                }
                catch
                {
                    // A single torn or unmapped candidate must not abort discovery.
                }
            }
            return result;
        }

        private byte[] BuildStub(ulong stubAddress, ulong origCell)
        {
            byte[] code = (byte[])StubTemplate.Clone();
            PatchUInt64(code, 0x14, memory + CallCountOffset);
            PatchUInt64(code, 0x21, memory + JobStateOffset);
            PatchUInt64(code, 0x3C, memory + JobArgOffset);
            PatchUInt64(code, 0x49, memory + JobFnOffset);
            PatchUInt64(code, 0x5D, memory + JobRaxOffset);
            PatchUInt64(code, 0x6A, memory + DrainCountOffset);
            PatchUInt64(code, 0x77, memory + JobStateOffset);
            PatchUInt64(code, 0x8A, memory + JobStateOffset);

            long displacement = (long)origCell - ((long)stubAddress + code.Length);
            if (displacement < int.MinValue || displacement > int.MaxValue)
                throw new InvalidOperationException("Stub jump displacement does not fit in 32 bits.");
            PatchInt32(code, code.Length - 4, (int)displacement);
            return code;
        }

        private byte[] BuildCaptureStub(ulong baseAddress)
        {
            // Called through the lane's normal JobFn slot with rdi = NativeArg_s*. The stack is
            // 8-mod-16 on entry, so sub/add rsp,8 keeps the SysV ABI alignment before calling the
            // handler (the main stub does the same around its call).
            //   mov rax, [base + JobRaxOffset]      ; target native handler
            //   sub rsp, 8
            //   call rax
            //   add rsp, 8
            //   mov rax, [base + ReturnBufOffset]   ; char* written to ReturnValue[0]
            //   mov rdx, base + CaptureDestOffset   ; copy destination (return-buffer tail)
            //   test rax, rax
            //   jz +14
            //   mov rcx, [rax]      ; copy 16 bytes before the game thread can reuse it
            //   mov [rdx], rcx
            //   mov rcx, [rax+8]
            //   mov [rdx+8], rcx
            //   ret
            byte[] code = new byte[60];
            int p = 0;
            code[p++] = 0x48; code[p++] = 0xA1;
            PatchUInt64(code, p, baseAddress + JobRaxOffset); p += 8;
            code[p++] = 0x48; code[p++] = 0x83; code[p++] = 0xEC; code[p++] = 0x08;
            code[p++] = 0xFF; code[p++] = 0xD0;
            code[p++] = 0x48; code[p++] = 0x83; code[p++] = 0xC4; code[p++] = 0x08;
            code[p++] = 0x48; code[p++] = 0xA1;
            PatchUInt64(code, p, baseAddress + ReturnBufOffset); p += 8;
            code[p++] = 0x48; code[p++] = 0xBA;
            PatchUInt64(code, p, baseAddress + CaptureDestOffset); p += 8;
            code[p++] = 0x48; code[p++] = 0x85; code[p++] = 0xC0;
            code[p++] = 0x74; code[p++] = 0x0E;
            code[p++] = 0x48; code[p++] = 0x8B; code[p++] = 0x08;
            code[p++] = 0x48; code[p++] = 0x89; code[p++] = 0x0A;
            code[p++] = 0x48; code[p++] = 0x8B; code[p++] = 0x48; code[p++] = 0x08;
            code[p++] = 0x48; code[p++] = 0x89; code[p++] = 0x4A; code[p++] = 0x08;
            code[p++] = 0xC3;
            if (p != code.Length)
                throw new InvalidOperationException("Capture stub length mismatch.");
            return code;
        }

        private static void PatchUInt64(byte[] buffer, int offset, ulong value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 8);
        }

        private static void PatchInt32(byte[] buffer, int offset, int value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 4);
        }

        private static void PutUInt64(byte[] buffer, int offset, ulong value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 8);
        }

        private static void PutUInt32(byte[] buffer, int offset, uint value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 4);
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }
            return true;
        }

        private static bool IsReadable(MemoryEntry entry)
        {
            return entry != null && (entry.prot & 1) != 0;
        }

        private static bool IsWritable(MemoryEntry entry)
        {
            return entry != null && (entry.prot & 2) != 0;
        }

        private MemoryEntry MapFor(ulong address)
        {
            if (map == null || map.entries == null)
                return null;
            foreach (MemoryEntry entry in map.entries)
            {
                if (entry != null && address >= entry.start && address < entry.end)
                    return entry;
            }
            return null;
        }

        private byte[] ReadExact(ulong address, int length)
        {
            string last = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    byte[] data = connection.ReadMemory(pid, address, length);
                    if (data != null && data.Length == length)
                        return data;
                    last = $"short read ({data?.Length ?? 0}/{length})";
                }
                catch (Exception ex)
                {
                    last = ex.Message;
                }
                Thread.Sleep(3);
            }
            throw new InvalidOperationException($"Read of {length} bytes at 0x{address:X} failed: {last}");
        }

        private void WriteExact(ulong address, byte[] data)
        {
            string last = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    connection.WriteMemory(pid, address, data);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex.Message;
                }
                Thread.Sleep(3);
            }
            throw new InvalidOperationException($"Write of {data.Length} bytes at 0x{address:X} failed: {last}");
        }

        private ulong ReadUInt64(ulong address)
        {
            byte[] data = ReadExact(address, 8);
            return BitConverter.ToUInt64(data, 0);
        }

        private void WriteUInt64(ulong address, ulong value)
        {
            WriteExact(address, BitConverter.GetBytes(value));
        }
    }
}
