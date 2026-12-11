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

    static int _bufferSize = 512 * 1024;

    public static List<ProcSample> ReadAll()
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
                return Parse((byte*)buf);
            }
            finally { NativeMemory.Free(buf); }
        }
    }

    static List<ProcSample> Parse(byte* p)
    {
        var list = new List<ProcSample>(400);
        while (true)
        {
            int pid = (int)*(nint*)(p + OffPid);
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
}
