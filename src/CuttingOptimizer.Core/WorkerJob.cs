using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CuttingOptimizer.Core;

// Worker 在收到标准输入前不会创建子进程。先纳入 Job，再发送请求，子进程自动继承限制。
internal sealed class WorkerJob : IDisposable
{
    private const int ExtendedLimits = 9;
    private const uint Affinity = 0x10, JobMemory = 0x200, KillOnClose = 0x2000;
    private readonly SafeFileHandle handle;
    public long LimitBytes { get; }
    public int Processors { get; }

    public WorkerJob(SolveOptions options)
    {
        using var host = Process.GetCurrentProcess();
        ulong available = (ulong)host.ProcessorAffinity, mask = 0;
        for (int i = 0; i < options.Threads && available != 0; i++)
        {
            mask |= 1UL << BitOperations.TrailingZeroCount(available);
            available &= available - 1;
        }
        Processors = BitOperations.PopCount(mask);
        if (Processors == 0) throw new InvalidOperationException("当前进程没有可用处理器。");
        LimitBytes = (long)options.MemoryMiB << 20;
        var limits = new Limits { Flags = Affinity | JobMemory | KillOnClose,
            Mask = (nuint)mask, JobMemoryLimit = (nuint)LimitBytes };
        handle = CreateJobObjectW(0, null);
        if (handle.IsInvalid || !SetInformationJobObject(handle, ExtendedLimits, ref limits, Marshal.SizeOf<Limits>()))
        {
            var error = new Win32Exception();
            handle.Dispose();
            throw error;
        }
    }

    public void Attach(Process process)
    {
        if (!AssignProcessToJobObject(handle, process.SafeHandle)) throw new Win32Exception();
    }

    public long PeakBytes()
    {
        if (!QueryInformationJobObject(handle, ExtendedLimits, out var limits, Marshal.SizeOf<Limits>(), 0))
            throw new Win32Exception();
        return (long)limits.PeakJobMemory;
    }

    public void Terminate() => TerminateJobObject(handle, 1);
    public void Dispose() => handle.Dispose();

    // Windows x64 JOBOBJECT_EXTENDED_LIMIT_INFORMATION。IO_COUNTERS 含六个 ULONGLONG。
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Mask;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref Limits data, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int type, out Limits data, int length, nint returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
}
