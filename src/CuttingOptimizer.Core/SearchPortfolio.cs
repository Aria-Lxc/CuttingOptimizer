using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text;

namespace CuttingOptimizer.Core;

public sealed record ExtremeSearch(int? StagnationMinutes = 30)
{
    public TimeSpan? Interval => StagnationMinutes switch
    {
        null => null,
        >= 1 and <= 1440 => TimeSpan.FromMinutes(StagnationMinutes.Value),
        _ => throw new InputException("无有效新解停止时间请输入 1～1440 分钟。")
    };
}

public enum GoalGroup { Bars, Length, Combined, MinimumBars, MinimumMethods, Unified }
public enum SearchEventKind { Started, FirstFeasible, Core, Alternative, Grouping, Finished, TargetSearch }
public sealed record SearchEvent(TimeSpan At, SearchEventKind Kind, GoalGroup? Goal, string Detail);
public sealed record SearchTimeline(Guid Id, DateTimeOffset Started, TimeSpan Elapsed,
    TimeSpan? FirstFeasible, TimeSpan? LastAccepted, TimeSpan? BarsBestAt, TimeSpan? LengthBestAt,
    StopReason? Reason, string Detail, ImmutableArray<SearchEvent> Events,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeSpan? MethodsBestAt = null);
public sealed record PlanProfile(int Methods, long ZeroWasteBars, long WasteBars, long LongestWaste10,
    long SingleSizeBars, long SizeOccurrences)
{
    public static PlanProfile Measure(VerifiedPlan plan) => new(plan.Totals.PatternCount,
        plan.Totals.Bars - plan.Totals.BarsWithWaste, plan.Totals.BarsWithWaste,
        plan.Patterns.Max(p => p.Waste10),
        plan.Patterns.Where(p => p.Cuts.Length == 1).Sum(p => p.Repeat),
        plan.Patterns.Sum(p => checked(p.Repeat * p.Cuts.Length)));

    public string CompareWith(PlanProfile basis)
    {
        List<string> good = [], tradeoffs = [];
        Compare(basis.Methods - Methods, "少 {0} 种切法", "多 {0} 种切法");
        Compare(ZeroWasteBars - basis.ZeroWasteBars, "多 {0} 根无余料", "少 {0} 根无余料");
        Compare(LongestWaste10 - basis.LongestWaste10, "最长单根余料增加 {0} mm",
            "最长单根余料减少 {0} mm", true);
        Compare(SingleSizeBars - basis.SingleSizeBars, "多 {0} 根单一尺寸", "少 {0} 根单一尺寸");
        Compare(basis.SizeOccurrences - SizeOccurrences, "各根涉及的尺寸合计少 {0} 种次",
            "各根涉及的尺寸合计多 {0} 种次");
        return string.Join("；", good) + (tradeoffs.Count == 0 ? "" :
            (good.Count == 0 ? "" : "；") + "取舍：" + string.Join("、", tradeoffs));

        void Compare(long diff, string better, string worse, bool length = false)
        {
            if (diff == 0) return;
            string value = length ? InputNumbers.FormatLength10(Math.Abs(diff)) : Math.Abs(diff).ToString();
            (diff > 0 ? good : tradeoffs).Add(string.Format(diff > 0 ? better : worse, value));
        }
    }
}

public sealed record SearchOffer(string Key, string Name, VerifiedPlan Plan, PlanProfile Profile,
    TimeSpan? FoundAt, string Note)
{
    public static string KeyFor(VerifiedPlan plan)
    {
        // 校验器已合并等价母料和同长切件；这里只消除分组出现顺序。
        var key = string.Join(';', plan.Patterns.Select(p =>
            FormattableString.Invariant($"{p.Stock10}/{p.Repeat}/") + string.Join(',',
                p.Cuts.Select(c => FormattableString.Invariant($"{c.Length10}x{c.Quantity}"))))
            .Order(StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }
}

public sealed record SearchGroup(GoalGroup Goal, ImmutableArray<SearchOffer> Offers);
public sealed record SearchReport(SearchTimeline Timeline, ImmutableArray<SearchGroup> Groups, long Revision, bool FewerTailsFirst = false);

// 只从原尺寸完整校验过的方案筛选。排序与接受规则分开，避免同质量换位重复延长倒计时。
internal sealed class SearchPortfolio(bool lengthFirst, bool methodsFirst = false, bool remnantOrder = false)
{
    internal const int Capacity = 5;
    internal enum Change { None, Core, Alternative }
    internal sealed class Entry(VerifiedPlan plan, string key, PlanProfile profile, TimeSpan foundAt)
    {
        public VerifiedPlan Plan { get; } = plan;
        public string Key { get; } = key;
        public PlanProfile Profile { get; } = profile;
        public TimeSpan FoundAt { get; } = foundAt;
        private string? wasteKey;
        public string WasteKey => wasteKey ??= UnifiedRoles.WasteKey(Plan);
    }
    private readonly List<Entry> picks = [];
    private PlanProfile? methods, remnants, sizes;
    private int seatHigh;
    public int Count => picks.Count;
    public Entry? Default => picks.FirstOrDefault();

    public Change Consider(Entry entry)
    {
        if (remnantOrder) return ConsiderRemnants(entry);
        if (Default is not { } current || Order(entry.Plan.Totals).CompareTo(Order(current.Plan.Totals)) < 0)
        {
            picks.Clear();
            picks.Add(entry);
            methods = remnants = sizes = entry.Profile;
            seatHigh = 1;
            return Change.Core;
        }
        if (Order(entry.Plan.Totals) != Order(current.Plan.Totals) ||
            picks.Any(c => c.Key == entry.Key || c.Profile == entry.Profile || Dominates(c.Profile, entry.Profile)))
            return Change.None;
        var profile = entry.Profile;
        if (!BetterAny(profile, current.Profile)) return Change.None;
        var candidates = picks.Skip(1).Where(c => !Dominates(profile, c.Profile)).Append(entry).ToArray();
        var display = Rank(current, candidates);
        bool methodsBetter = Methods(profile).CompareTo(Methods(methods!)) < 0;
        bool remnantsBetter = UnifiedRoles.RemnantRank(profile).CompareTo(UnifiedRoles.RemnantRank(remnants!)) < 0;
        bool sizesBetter = Sizes(profile).CompareTo(Sizes(sizes!)) < 0;
        if (!display.Any(x => x.Entry.Key == entry.Key) ||
            (display.Count <= seatHigh && !methodsBetter && !remnantsBetter && !sizesBetter)) return Change.None;
        picks.Clear();
        picks.AddRange(display.Select(x => x.Entry));
        if (methodsBetter) methods = profile;
        if (remnantsBetter) remnants = profile;
        if (sizesBetter) sizes = profile;
        seatHigh = Math.Max(seatHigh, picks.Count);
        return Change.Alternative;
    }

    private Change ConsiderRemnants(Entry entry)
    {
        if (Default is not { } prior || Order(entry.Plan.Totals).CompareTo(Order(prior.Plan.Totals)) < 0)
        {
            picks.Clear();
            picks.Add(entry);
            return Change.Core;
        }
        if (Order(entry.Plan.Totals) != Order(prior.Plan.Totals) || picks.Any(p => p.Key == entry.Key))
            return Change.None;
        var next = RemnantRanks(picks.Append(entry), methodsFirst);
        if (next.Count == picks.Count && !next.Any(x => x.Entry.Key == entry.Key)) return Change.None;
        picks.Clear();
        picks.AddRange(next.Select(x => x.Entry));
        return Change.Alternative;
    }

    private static List<(Entry Entry, string Name)> RemnantRanks(IEnumerable<Entry> source, bool preferFewerBars)
    {
        var all = source.ToArray();
        List<(Entry Entry, string Name)> result = [];
        void Add(Entry? item, string label)
        {
            if (item != null && result.Count < Capacity && result.All(p => p.Entry.Key != item.Key))
                result.Add((item, label));
        }
        var best = all.MinBy(p => UnifiedRoles.RemnantRank(p.Profile));
        if (preferFewerBars)
        {
            var fewer = all.MinBy(p => (p.Plan.Totals.Bars, p.Profile.WasteBars, -p.Profile.LongestWaste10));
            if (fewer?.Key != best?.Key) Add(fewer, "同切法下根数少");
        }
        Add(best, "余料集中");
        Add(all.MinBy(p => (p.Profile.LongestWaste10, p.Profile.WasteBars)), "最长余料较短");
        Add(all.MinBy(p => (-p.Profile.LongestWaste10, p.Profile.WasteBars)), "最长余料优先");
        Add(all.MinBy(p => (p.Profile.Methods, p.Profile.WasteBars)), "切法较少");
        foreach (var p in all.OrderBy(p => p.Profile.WasteBars).ThenByDescending(p => p.Profile.LongestWaste10)
            .ThenBy(p => p.FoundAt)) Add(p, "同指标备选");
        return result;
    }

    public ImmutableArray<SearchOffer> Offers(SearchPortfolio? other = null)
    {
        if (Default is not { } basis) return [];
        if (remnantOrder)
            return [.. RemnantRanks(picks, methodsFirst).Select(x => new SearchOffer(x.Entry.Key, x.Name,
                x.Entry.Plan, x.Entry.Profile, x.Entry.FoundAt,
                $"最长余料 {InputNumbers.FormatLength10(x.Entry.Profile.LongestWaste10)} mm · {x.Entry.Profile.WasteBars} 根有余料" +
                (x.Entry.Key == basis.Key ? "" : "；" + x.Entry.Profile.CompareWith(basis.Profile))))];
        var eligible = picks.Skip(1).Concat(other?.picks ?? [])
            .DistinctBy(e => e.Key).Where(e => e.Key != basis.Key &&
                e.Profile != basis.Profile && BetterAny(e.Profile, basis.Profile)).ToArray();
        var frontier = eligible.Where(e => !eligible.Any(x => Dominates(x.Profile, e.Profile)));
        return [.. Rank(basis, frontier).Select(x => new SearchOffer(x.Entry.Key, x.Name, x.Entry.Plan, x.Entry.Profile,
            x.Entry.FoundAt, x.Entry.Key == basis.Key ? "其他方案以此为比较基准。" : x.Entry.Profile.CompareWith(basis.Profile)))];
    }

    private (long, long, long) Order(PlanTotals t) => methodsFirst ? (t.Stock10, t.PatternCount, 0) :
        lengthFirst ? (t.Stock10, t.Bars, 0) : (t.Bars, t.Stock10, 0);

    private static bool Dominates(PlanProfile a, PlanProfile b) =>
        a.Methods <= b.Methods && a.WasteBars <= b.WasteBars && a.LongestWaste10 >= b.LongestWaste10 &&
        a.SingleSizeBars >= b.SingleSizeBars && a.SizeOccurrences <= b.SizeOccurrences && a != b;

    private static bool BetterAny(PlanProfile a, PlanProfile b) =>
        a.Methods < b.Methods || a.WasteBars < b.WasteBars || a.LongestWaste10 > b.LongestWaste10 ||
        a.SingleSizeBars > b.SingleSizeBars || a.SizeOccurrences < b.SizeOccurrences;

    private static (int, long, long) Methods(PlanProfile p) => (p.Methods, p.SizeOccurrences, p.WasteBars);
    private static (long, long, int) Sizes(PlanProfile p) => (-p.SingleSizeBars, p.SizeOccurrences, p.Methods);

    private static List<(Entry Entry, string Name)> Rank(Entry basis, IEnumerable<Entry> source)
    {
        var pool = source.ToArray();
        List<(Entry Entry, string Name)> ranked = [(basis, "默认方案")];
        void Leader(Entry? e, string name)
        {
            if (e != null && ranked.All(x => x.Entry.Key != e.Key)) ranked.Add((e, name));
        }
        var p = basis.Profile;
        Leader(pool.Where(e => e.Profile.Methods < p.Methods).MinBy(e => Methods(e.Profile)), "切割方法优先");
        Leader(pool.Where(e => e.Profile.WasteBars < p.WasteBars || e.Profile.LongestWaste10 > p.LongestWaste10)
            .MinBy(e => UnifiedRoles.RemnantRank(e.Profile)), "余料集中优先");
        Leader(pool.Where(e => e.Profile.SingleSizeBars > p.SingleSizeBars || e.Profile.SizeOccurrences < p.SizeOccurrences)
            .MinBy(e => Sizes(e.Profile)), "同尺寸集中优先");
        foreach (var e in pool.OrderByDescending(e => Wins(e.Profile, p)).ThenBy(e => e.FoundAt))
        {
            if (ranked.Count == Capacity) break;
            Leader(e, Wins(e.Profile, p) > 1 ? "综合实用方案" : "特色备选方案");
        }
        return ranked;
    }

    private static int Wins(PlanProfile a, PlanProfile b) =>
        (a.Methods < b.Methods ? 1 : 0) + (a.WasteBars < b.WasteBars ? 1 : 0) +
        (a.LongestWaste10 > b.LongestWaste10 ? 1 : 0) +
        (a.SingleSizeBars > b.SingleSizeBars ? 1 : 0) + (a.SizeOccurrences < b.SizeOccurrences ? 1 : 0);
}

internal sealed class Stagnation(TimeSpan? limit)
{
    public TimeSpan? LastAccepted { get; private set; }
    public void Accept(TimeSpan time) => LastAccepted = time;
    public bool Reached(TimeSpan time) => limit is { } threshold && LastAccepted is { } last && time - last >= threshold;
}
