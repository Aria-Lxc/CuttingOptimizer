using System.Collections.Immutable;

namespace CuttingOptimizer.Core;

// Each role is an independent seat. Stable role IDs deliberately survive a duplicate plan
// and algorithm updates; only optional seats use the canonical cutting list as identity.
public static class UnifiedRoles
{
    public const string MethodsKey = "role:methods";
    public const string RemnantsKey = "role:remnants";
    public const string MethodsName = "切法最少";
    public const string RemnantsName = "余料最集中";
    public static string KeyAt(int index, VerifiedPlan plan) => index switch
    {
        0 => MethodsKey,
        1 => RemnantsKey,
        _ => SearchOffer.KeyFor(plan)
    };

    public static (long Stock, long Bars) Core(PlanTotals t) => (t.Stock10, t.Bars);
    public static (long Tails, long Longest, int Methods) RemnantRank(PlanProfile p) =>
        (p.WasteBars, -p.LongestWaste10, p.Methods);
    public static (int Methods, long Longest, long Tails) MethodRank(PlanProfile p) =>
        (p.Methods, -p.LongestWaste10, p.WasteBars);

    public static string MethodNote(OrderSpec order, PlanTotals totals, Evidence proof) =>
        MethodNote(IndependentBounds.Methods(order, totals, proof, true));

    internal static string MethodNote(bool proven) => proven
        ? "同用料、同根数下已证明切法种类最少。" : "同用料、同根数下，当前找到的最少切法；未证明不能更少。";

    public static string WasteKey(VerifiedPlan plan) =>
        string.Join(';', plan.Patterns.GroupBy(p => p.Waste10).OrderBy(g => g.Key)
            .Select(g => FormattableString.Invariant($"{g.Key}x{g.Sum(p => p.Repeat)}")));
}

internal sealed class UnifiedPortfolio
{
    private readonly List<SearchPortfolio.Entry> known = [];
    private ImmutableArray<SearchPortfolio.Entry> display = [];
    public SearchPortfolio.Entry? Methods => display.IsEmpty ? null : display[0];
    public SearchPortfolio.Entry? Remnants => display.IsEmpty ? null : display[1];
    // 主指标落后的已验方案无需再生成切法键，重复方案也无需再统计分布。
    public SearchPortfolio.Entry? Receive(VerifiedPlan plan, TimeSpan now)
    {
        if (Methods is { } current)
        {
            int compare = UnifiedRoles.Core(plan.Totals).CompareTo(UnifiedRoles.Core(current.Plan.Totals));
            if (compare > 0) return null;
            if (compare < 0) known.Clear();
        }

        var key = SearchOffer.KeyFor(plan);
        if (known.Any(x => x.Key == key)) return null;
        var input = new SearchPortfolio.Entry(plan, key, PlanProfile.Measure(plan), now);
        var all = known.Append(input).ToArray();
        var byMethods = all.OrderBy(x => UnifiedRoles.MethodRank(x.Profile)).ThenBy(x => x.FoundAt).ToArray();
        var byRemnants = all.OrderBy(x => UnifiedRoles.RemnantRank(x.Profile)).ThenBy(x => x.FoundAt).ToArray();
        var m = byMethods[0];
        var r = byRemnants[0];
        var extra = all.Where(x => x.Key != m.Key && x.Key != r.Key && WorthKeeping(x, m, r))
            .OrderBy(x => x.Profile.WasteBars).ThenBy(x => x.Profile.Methods)
            .ThenByDescending(x => x.Profile.LongestWaste10).ThenBy(x => x.FoundAt);
        List<SearchPortfolio.Entry> next = [m,r];
        foreach (var option in extra)
        {
            if (next.Count >= SearchPortfolio.Capacity) break;
            // 包括两个固定角色在内，指标相同才需要比较完整余料分布。
            if (next.All(x => x.Profile != option.Profile || x.WasteKey != option.WasteKey))
                next.Add(option);
        }

        known.Clear();
        // Bounded Pareto reservoir: retain both leaders and rank/sample alternatives from
        // multiple directions. No display side-effect if an accepted plan does not improve a seat.
        known.AddRange(next.Concat(byMethods.Take(8)).Concat(byRemnants.Take(8))
            .Concat(all.OrderBy(x => x.Profile.WasteBars).ThenByDescending(x => x.Profile.SingleSizeBars).Take(5))
            .DistinctBy(x => x.Key).Take(24));
        bool changed = !display.Select(x => x.Key).SequenceEqual(next.Select(x => x.Key));
        display = [.. next];
        return changed ? input : null;
    }

    private static bool WorthKeeping(SearchPortfolio.Entry e, SearchPortfolio.Entry m, SearchPortfolio.Entry r)
    {
        var p = e.Profile;
        return p.WasteBars < Math.Max(m.Profile.WasteBars,r.Profile.WasteBars) ||
            p.LongestWaste10 > m.Profile.LongestWaste10 && p.Methods < r.Profile.Methods ||
            p.SingleSizeBars > Math.Max(m.Profile.SingleSizeBars,r.Profile.SingleSizeBars) ||
            p.SizeOccurrences < Math.Min(m.Profile.SizeOccurrences,r.Profile.SizeOccurrences) ||
            UnifiedRoles.MethodRank(p) == UnifiedRoles.MethodRank(m.Profile) && e.WasteKey != m.WasteKey;
    }

    public ImmutableArray<SearchOffer> Offers(bool methodsProven)
    {
        if (display.IsEmpty) return [];
        return [.. display.Select((e, i) => new SearchOffer(i < 2 ? UnifiedRoles.KeyAt(i,e.Plan) : e.Key,
            i switch { 0 => UnifiedRoles.MethodsName, 1 => UnifiedRoles.RemnantsName, _ => $"备选 {i-1}" },
            e.Plan,e.Profile,e.FoundAt,
            (i switch
            {
                0 => UnifiedRoles.MethodNote(methodsProven),
                1 => "同用料、同根数下先选有余料的根数少，再选最长余料长，最后选切法少。仅按当前结果推荐。",
                _ => e.Profile.CompareWith(display[0].Profile)
            }) + $" 最长余料 {InputNumbers.FormatLength10(e.Profile.LongestWaste10)} mm / {e.Profile.WasteBars} 根有余料。"))];
    }
}
