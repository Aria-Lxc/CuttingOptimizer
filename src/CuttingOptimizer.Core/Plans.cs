using System.Collections.Immutable;

namespace CuttingOptimizer.Core;

public sealed class CandidateException(string message) : Exception(message);

// 候选只携带整数定点值。每个切法代表 Repeat 根相同母料，Cuts 为单根用量。
public readonly record struct Cut(long Length10, long Quantity);
public sealed record CandidatePattern(string Material, long Stock10, ImmutableArray<Cut> Cuts,
    long Repeat = 1, long? ReportedWaste10 = null);
public sealed record Candidate(Guid SnapshotId, string Material, ImmutableArray<CandidatePattern> Patterns,
    PlanTotals? ReportedTotals = null, bool ClaimsOptimality = false);

public readonly record struct PlanTotals(long Bars, long Pieces, long Stock10, long Product10,
    long Waste10, long BarsWithWaste, int PatternCount)
{
    // 仅供显示。比较目标用整数，绝不从利用率反推长度。
    public decimal AverageWasteMm => (decimal)Waste10 / Bars / 10;
    public decimal Utilization => (decimal)Product10 / Stock10;
    public long KerfLoss10 => Stock10 - Product10 - Waste10;
}

public readonly record struct StockUsage(long Stock10, long Bars);
public sealed record VerifiedPattern(long Stock10, ImmutableArray<Cut> Cuts, long Repeat, long Waste10);

// 只表示给定输入下可行，不能由调用方通过 with 更换统计或快照。
public sealed class VerifiedPlan
{
    internal VerifiedPlan(InputSnapshot input, ImmutableArray<VerifiedPattern> patterns,
        ImmutableArray<StockUsage> usage, PlanTotals totals)
    {
        Input = input;
        Patterns = patterns;
        Usage = usage;
        Totals = totals;
    }

    public InputSnapshot Input { get; }
    public ImmutableArray<VerifiedPattern> Patterns { get; }
    public ImmutableArray<StockUsage> Usage { get; }
    public PlanTotals Totals { get; }
}
