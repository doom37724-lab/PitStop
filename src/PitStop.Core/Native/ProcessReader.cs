using System.Runtime.InteropServices;

namespace PitStop.Core.Native;

/// <summary>
/// Reads every running process in ONE cheap Windows call (the same one Task Manager uses):
/// NtQuerySystemInformation(SystemProcessInformation). Read-only.
/// </summary>
public static unsafe class ProcessReader
{
    const int SystemProcessInformation = 5;
    const uint StatusInfoLengthMismatch = 0xC0000004;

    [DllImport("ntdll.dll")]
    static extern uint NtQuerySystemInformation(int infoClass, void* buffer, int length, out int returnLength);

    // SYSTEM_PROCESS_INFORMATION field offsets on 64-bit Windows (stable since Windows 7).
    const int OffNext = 0, OffPrivateWs = 8, OffCreateTime = 32, OffUserTime = 40, OffKernelTime = 48,
              OffImageName = 56, OffPid = 80, OffParent = 88, OffSession = 100, OffReadXfer = 232, OffWriteXfer = 240, OffOtherXfer = 248;

    // Right after each process come its threads (SYSTEM_THREAD_INFORMATION, 80 bytes each on 64-bit): kernel time at 0, user time
    // at 8, thread id at 48. The process part is 256 bytes; the thread count is at 4. Only read for one process, the game in front.
    const int OffThreadCount = 4, ProcessInfoSize = 256, ThreadInfoSize = 80, OffThreadKernel = 0, OffThreadUser = 8, OffThreadId = 48;

    static int _bufferSize = 512 * 1024;

    public static List<ProcSample> ReadAll() => ReadAll(0, out _);

    /// <summary>
    /// Also gives the processor time of each thread of one process (pid 0 = none), from the same answer, so the process isn't
    /// opened or looked inside. Null when that process isn't there or its numbers don't add up.
    /// </summary>
    public static List<ProcSample> ReadAll(int threadsOf, out List<(long id, long cpu)>? threads)
    {
        while (true)
        {
            // Read the size once: ReadAll runs on several threads, and the buffer must be exactly the size Windows is told.
            int size = Volatile.Read(ref _bufferSize);
            var buf = NativeMemory.Alloc((nuint)size);
            try
            {
                uint status = NtQuerySystemInformation(SystemProcessInformation, buf, size, out int needed);
                if (status == StatusInfoLengthMismatch)
                {
                    Volatile.Write(ref _bufferSize, Math.Max(size * 2, needed + 64 * 1024));
                    continue;
                }
                if (status != 0) throw new InvalidOperationException($"NtQuerySystemInformation failed: 0x{status:X8}");
                return Parse((byte*)buf, Math.Clamp(needed, 0, size), threadsOf, out threads);   // only what Windows filled in
            }
            finally { NativeMemory.Free(buf); }
        }
    }

    static List<ProcSample> Parse(byte* start, int size, int threadsOf, out List<(long id, long cpu)>? threads)
    {
        var list = new List<ProcSample>(400);
        threads = null;
        byte* p = start;
        while (true)
        {
            int pid = (int)*(nint*)(p + OffPid);
            if (threadsOf != 0 && pid == threadsOf) threads = Threads(p, start + size);
            if (pid != 0) // pid 0 = "System Idle Process", not a real program
            {
                ushort nameLen = *(ushort*)(p + OffImageName);
                char* namePtr = *(char**)(p + OffImageName + 8);
                string name = namePtr != null && nameLen > 0 ? new string(namePtr, 0, nameLen / 2) : "System";
                long cpu = *(long*)(p + OffUserTime) + *(long*)(p + OffKernelTime);
                long io = *(long*)(p + OffReadXfer) + *(long*)(p + OffWriteXfer) + *(long*)(p + OffOtherXfer);
                list.Add(new ProcSample(pid, name, *(long*)(p + OffCreateTime), cpu, *(long*)(p + OffPrivateWs), io)
                {
                    ParentPid = (int)*(nint*)(p + OffParent),
                    SessionId = (int)*(uint*)(p + OffSession),
                });
            }
            uint next = *(uint*)(p + OffNext);
            if (next == 0) break;
            p += next;
        }
        return list;
    }

    static List<(long, long)>? Threads(byte* p, byte* end)
    {
        uint count = *(uint*)(p + OffThreadCount), next = *(uint*)(p + OffNext);
        byte* first = p + ProcessInfoSize;
        long room = (next != 0 ? p + next : end) - first;   // the threads must fit before the next process (or the end)
        if (count == 0 || count > 100_000 || room < 0 || (long)count * ThreadInfoSize > room) return null;
        var list = new List<(long, long)>((int)count);
        for (int i = 0; i < count; i++)
        {
            byte* t = first + i * ThreadInfoSize;
            list.Add(((long)*(nint*)(t + OffThreadId), *(long*)(t + OffThreadKernel) + *(long*)(t + OffThreadUser)));
        }
        return list;
    }
}
