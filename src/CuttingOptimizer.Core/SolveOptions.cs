using System.Diagnostics;

namespace CuttingOptimizer.Core;

public enum SolveMode { Quick, Precise, Extreme }
public enum StopReason { Completed, ModelLimit, Stopped, TimeLimit, MemoryLimit, Stale, NoCandidate, Failed, AutoStop, Searching }

// null 使用模式默认时限，0 表示没有总时限。CPU 和内存约束按整个任务进程树计算。
public sealed record SolveOptions(SolveMode Mode = SolveMode.Precise, int? TimeLimitMilliseconds = null,
    int Threads = 0, int MemoryMiB = 1024)
{
    public SolveOptions Resolve()
    {
        if (!Enum.IsDefined(Mode)) throw new InputException("计算模式无效。");
        if (TimeLimitMilliseconds < 0) throw new InputException("时间限制不能为负。");
        if (Threads is < 0 or > 32) throw new InputException("并发数应为 1～32，0 表示自动。");
        if (MemoryMiB is < 128 or > 65536) throw new InputException("内存上限应为 128～65536 MiB。");
        int threads = Threads == 0 ? Mode switch
        {
            SolveMode.Quick => 1, SolveMode.Precise => 4, _ => 8
        } : Threads;
        return this with
        {
            Threads = Math.Min(Environment.ProcessorCount, threads),
            TimeLimitMilliseconds = TimeLimitMilliseconds ?? Mode switch
            {
                SolveMode.Quick => 5000, SolveMode.Precise => 30000, _ => 0
            }
        };
    }
}

public sealed record SolveResult(StopReason Reason, string Detail, TimeSpan Elapsed, SolveOptions Options,
    long PeakMemoryBytes, int? ExitCode);

// 进程间共用本机单调时钟。原生时间片不能重新启动整单计时。
public sealed class SolveBudget(SolveRequest request)
{
    public SolveOptions Options { get; } = (request.Options ?? new SolveOptions()).Resolve();
    private readonly long start = request.StartTimestamp > 0 ? request.StartTimestamp : Stopwatch.GetTimestamp();

    public double RemainingSeconds => Options.TimeLimitMilliseconds is > 0
        ? Math.Max(0, Options.TimeLimitMilliseconds.Value / 1000.0 - Stopwatch.GetElapsedTime(start).TotalSeconds)
        : double.PositiveInfinity;

    public double PackingSeconds => Math.Min(RemainingSeconds * 0.6, Options.Mode switch
    {
        SolveMode.Quick => 0.75, SolveMode.Precise => 2, _ => 12
    });

    public double RefinementSeconds => Options.Mode == SolveMode.Extreme
        ? RemainingSeconds : Math.Min(0.5, RemainingSeconds);
}
