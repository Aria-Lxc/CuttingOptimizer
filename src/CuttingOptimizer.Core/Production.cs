using System.Collections.Immutable;
using System.Text.Json.Serialization;
using static CuttingOptimizer.Core.InputNumbers;

namespace CuttingOptimizer.Core;

public sealed record OrderSpec(string Material, ImmutableArray<long> Stocks10, ImmutableArray<DemandRow> Demands,
    long Kerf10, bool Between, SolveOptions Settings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExtremeSearch? Extreme = null)
{
    internal long Offset => Between ? Kerf10 : 0;

    internal BatchInput Build(bool packing)
    {
        if (Kerf10 < 0 || Stocks10.IsDefaultOrEmpty || Demands.IsDefaultOrEmpty)
            throw new InputException("锯缝或订单不完整。");
        Settings.Resolve();
        var batch = new BatchInput(Material);
        try
        {
            foreach (long stock in Stocks10)
                batch.AddStock(FormatLength10(checked(stock + (packing ? Offset : 0))));
            foreach (var r in Demands)
                batch.AddDemand(FormatLength10(checked(r.Length10 + (packing ? Kerf10 : 0))), r.Quantity.ToString());
        }
        catch (OverflowException) { throw new InputException("计入锯缝后长度超出范围。"); }
        if (batch.Stocks10.Count != Stocks10.Length || batch.Demands.Count != Demands.Length ||
            Demands.Where((r, i) => r.Number != i + 1).Any()) throw new InputException("订单行重复或编号错误。");
        batch.Prepare();
        return batch;
    }

    // 历史和实时结果共用实长校验。单根按实际件数扣锯缝，重新核对净长、余料及每种成品。
    public VerifiedPlan Verify(ImmutableArray<VerifiedPattern> patterns, PlanTotals? totals = null)
    {
        return Verify(patterns, totals, Build(false).Prepare());
    }

    private VerifiedPlan Verify(ImmutableArray<VerifiedPattern> patterns, PlanTotals? totals, InputSnapshot original)
    {
        return PlanValidator.Validate(original, new(original.Id, Material,
            [.. patterns.OrderBy(p => p.Stock10).Select(p => new CandidatePattern(Material, p.Stock10, p.Cuts, p.Repeat, p.Waste10))],
            totals), Kerf10, Between);
    }

    internal VerifiedPlan Decode(VerifiedPlan packed, InputSnapshot? original = null)
    {
        var physical = Verify([.. packed.Patterns.Select(p => new VerifiedPattern(p.Stock10 - Offset,
            [.. p.Cuts.Select(c => new Cut(c.Length10 - Kerf10, c.Quantity))], p.Repeat, p.Waste10))],
            null, original ?? Build(false).Prepare());
        if (physical.Totals.Stock10 != checked(packed.Totals.Stock10 - Offset * packed.Totals.Bars))
            throw new CandidateException("实际用料与求解模型不符。");
        return physical;
    }
}

public sealed record Evidence(long BarBound, long LengthBound10, bool Primary, bool Secondary, string Source);
public sealed record Outcome(bool LengthFirst, VerifiedPlan Plan, Evidence Proof, SolveResult Result);
public sealed record Difference(long ExtraBars, long Saved10, decimal Points)
{
    public static Difference Between(PlanTotals a, PlanTotals b) =>
        new(b.Bars - a.Bars, a.Stock10 - b.Stock10, (b.Utilization - a.Utilization) * 100);
}

public sealed record Calculation(OrderSpec Order, ImmutableArray<Outcome> Plans, SearchReport? Report = null)
{
    public Difference? Comparison => Plans.Length == 2
        ? Difference.Between(Plans[0].Plan.Totals, Plans[1].Plan.Totals) : null;

    public bool UsesMinimumMethods => Report?.Groups.Any(g => g.Goal == GoalGroup.MinimumMethods) == true;

    public bool UsesUnified => Report?.Groups.Any(g => g.Goal == GoalGroup.Unified) == true;
    public int ExpectedPlanCount => UsesUnified ? 1 : UsesMinimumMethods || Order.Stocks10.Length > 1 ? 2 : 1;

    public bool Successful => Plans.Length == ExpectedPlanCount &&
        Plans.All(p => p.Result.Reason is StopReason.Completed or StopReason.ModelLimit or StopReason.TimeLimit or StopReason.Stopped or StopReason.AutoStop);
}
