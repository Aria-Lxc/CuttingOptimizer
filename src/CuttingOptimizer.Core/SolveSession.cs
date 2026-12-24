using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CuttingOptimizer.Core;

public sealed record SolveRequest(Guid JobId, Guid SnapshotId, string Material,
    ImmutableArray<long> Stocks10, ImmutableArray<DemandRow> Demands,
    SolveOptions? Options = null, long StartTimestamp = 0, bool LengthFirst = false, long StockOffset10 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProductionPlanSearch? Production = null);

public enum PlanSearch { Warm, Core, Extras, Methods, TargetStock, UnifiedMethods, UnifiedRemnants }
public sealed record ProductionPlanSearch(PlanSearch Kind, int Round, ImmutableArray<CandidatePattern> Seed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long LowerBound10 = 0);

public enum Refinement { None, Exact, Patterns, ByBar, SizeLimit, LocalSearch }
public sealed record SolveUpdate(Guid JobId, Candidate Candidate, Refinement Method = Refinement.None,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool MethodsProven = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TargetStockEvidence? TargetEvidence = null);

public sealed record TargetStockEvidence(long LowerBound10, long? Stock10, long? Bars, string Trace);

// 一个任务一个会话，即使输入未改变，重算也不共用候选。
public sealed partial class SolveSession
{
    private readonly BatchInput batch;
    private ImmutableArray<VerifiedPlan> choices = [];
    private int started;
    private ExactPacking? exact;
    private bool exactChecked;

    // Worker 自报的搜索路径、界与最优标记仅供诊断，不授予证明或剪枝权限。
    public Refinement Method { get; private set; }
    internal bool WorkerClaimsMethodMinimum { get; private set; }
    internal TargetStockEvidence? CompleteTarget { get; private set; }
    internal bool FixedSizeLimited { get; private set; }
    internal int FixedLocalUpdates { get; private set; }

    private ExactPacking? Exact(InputSnapshot input)
    {
        if (!exactChecked)
        {
            exact = ExactPacking.TrySolve(input, Request.LengthFirst, Request.StockOffset10);
            exactChecked = true;
        }
        return exact;
    }

    public PlanAssessment Assess(VerifiedPlan plan)
    {
        if (Request.LengthFirst) throw new InvalidOperationException("利用率优先须按实际母料总长判定。");
        if (!Choices.Contains(plan)) throw new CandidateException("方案已过期或不属于当前任务。");
        return PlanAssessment.Compute(plan, Best!, Exact(plan.Input));
    }

    public bool TryExactRefinement(Action<Candidate>? publish = null, bool includeEqual = false)
    {
        if (Best is not { } best) throw new CandidateException("缺少当前输入的有效方案。");
        var result = Exact(best.Input);
        if (result is null) return false;
        foreach (var candidate in result.Candidates)
            if (Accept(new(Request.JobId, candidate)) || includeEqual) publish?.Invoke(candidate);
        return true;
    }

    public SolveSession(BatchInput batch, bool lengthFirst = false, long stockOffset10 = 0,
        ProductionPlanSearch? production = null)
    {
        this.batch = batch;
        var input = batch.Prepare();
        Request = new(Guid.NewGuid(), input.Id, input.Material, input.Stocks10, input.Demands,
            LengthFirst: lengthFirst, StockOffset10: stockOffset10, Production: production);
        CheckOffset();
    }

    private SolveSession(SolveRequest request)
    {
        batch = BatchInput.Restore(request);
        Request = request;
        CheckOffset();
    }

    private void CheckOffset()
    {
        if (Request.StockOffset10 < 0 || Request.StockOffset10 >= Request.Stocks10.Min() ||
            Request.StockOffset10 >= Request.Demands.Min(r => r.Length10))
            throw new InputException("锯缝补偿量无效。");
    }

    public long Consumption(VerifiedPlan plan) =>
        checked(plan.Totals.Stock10 - Request.StockOffset10 * plan.Totals.Bars);

    internal ExactPacking? ExactLength => Request.LengthFirst && Best is { } best ? Exact(best.Input) : null;

    public static SolveSession Restore(SolveRequest request) => new(request);
    public SolveRequest Request { get; }
    public bool IsCurrent => batch.IsCurrent(Request.SnapshotId);
    public ImmutableArray<VerifiedPlan> Choices => IsCurrent ? choices : [];
    public VerifiedPlan? Best => Choices.FirstOrDefault();

    // 先独立校验整份候选，再一次性替换不可变列表，无效候选不破坏已有结果。
    public bool Accept(SolveUpdate update) => Accept(update, null);

    public bool Accept(SolveUpdate update, Action<VerifiedPlan>? onVerified)
    {
        if (update.JobId != Request.JobId) throw new CandidateException("候选来自其他任务。");
        var plan = batch.Validate(update.Candidate);
        // 对同一组切件只保留能容纳它的最短定尺，不靠换成长料凑选项。
        var stocks = Request.Stocks10;
        if (stocks.Length > 1)
        {
            var fitted = plan.Patterns.Select(p => new CandidatePattern(Request.Material,
                stocks.Where(s => s >= p.Stock10 - p.Waste10).Min(), p.Cuts, p.Repeat)).ToImmutableArray();
            if (!fitted.Select(p => p.Stock10).SequenceEqual(plan.Patterns.Select(p => p.Stock10)))
                plan = batch.Validate(new(Request.SnapshotId, Request.Material, fitted));
        }
        if (Request.Production?.Kind is PlanSearch.UnifiedMethods or PlanSearch.UnifiedRemnants)
        {
            if (update.Method == Refinement.SizeLimit) FixedSizeLimited = true;
            if (update.Method == Refinement.LocalSearch) FixedLocalUpdates++;
        }
        if (update.MethodsProven)
        {
            if (Request.Production?.Kind is not (PlanSearch.Methods or PlanSearch.UnifiedMethods) || update.Method != Refinement.Patterns)
                throw new CandidateException("切法证明与任务不符。");
            WorkerClaimsMethodMinimum = true;
        }
        if (update.TargetEvidence is { } evidence)
        {
            long actual = Consumption(plan);
            if (Request.Production?.Kind != PlanSearch.TargetStock || update.Method != Refinement.Patterns ||
                evidence.LowerBound10 <= 0 || evidence.LowerBound10 > actual ||
                evidence.Stock10.HasValue != evidence.Bars.HasValue ||
                evidence.Stock10 is not null && (evidence.Stock10 != actual ||
                    evidence.LowerBound10 != actual || evidence.Bars != plan.Totals.Bars))
                throw new CandidateException("Invalid target-stock evidence.");
            CompleteTarget = evidence;
        }
        onVerified?.Invoke(plan);
        if (Request.LengthFirst)
        {
            if (!choices.IsEmpty && (Consumption(plan), plan.Totals.Bars)
                .CompareTo((Consumption(choices[0]), choices[0].Totals.Bars)) >= 0) return false;
            choices = [plan];
            return true;
        }
        if (choices.IsEmpty || plan.Totals.Bars < choices[0].Totals.Bars)
        {
            choices = [plan];
            return true;
        }
        if (plan.Totals.Bars > choices[0].Totals.Bars || choices.Any(other => SameCuts(plan, other)))
            return false;

        // 同根数比较总余料，等价于比较平均余料。默认推荐之外，保留其他有用的取舍。
        var ranked = choices.Add(plan).OrderBy(p => p.Totals.Waste10)
            .ThenBy(p => p.Totals.PatternCount).ToArray();
        var leaders = new[] { ranked[0],
            ranked.MinBy(p => p.Totals.BarsWithWaste)!,
            ranked.MinBy(p => p.Patterns.Max(g => g.Waste10))!,
            ranked.MinBy(p => p.Totals.PatternCount)!,
            ranked.MaxBy(p => p.Patterns.Max(g => g.Waste10))! };
        var keep = leaders.Concat(ranked).Distinct().Take(5).ToHashSet();
        if (!keep.Contains(plan)) return false;
        choices = [.. ranked.Where(keep.Contains)];
        return true;
    }

    private static bool SameCuts(VerifiedPlan a, VerifiedPlan b)
    {
        if (a.Totals != b.Totals) return false;
        // 比较规范化切法的多重集合，不依赖母料或切件的出现顺序。
        static IEnumerable<string> Keys(VerifiedPlan p) => p.Patterns.Select(g =>
            $"{g.Stock10}/{g.Repeat}/" + string.Join(',', g.Cuts.Select(c => $"{c.Length10}x{c.Quantity}")));
        return Keys(a).ToHashSet(StringComparer.Ordinal).SetEquals(Keys(b));
    }

    public static readonly JsonSerializerOptions Protocol = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        IgnoreReadOnlyProperties = true
    };

    // 保留阶段 2、3 的调用方式。需要状态和停止控制时使用 RunWithOptionsAsync。
    public async Task RunAsync(string workerPath, Action<ImmutableArray<VerifiedPlan>>? onChange = null)
    {
        var result = await RunWithOptionsAsync(workerPath, new SolveOptions(), onChange);
        if (Best is null || result.Reason is StopReason.Failed or StopReason.MemoryLimit)
            throw new InvalidOperationException(result.Detail);
    }
}
