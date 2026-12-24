using CuttingOptimizer.Core;
using static CuttingOptimizer.Core.InputNumbers;

internal static partial class Program
{
    private static BatchInput Sample()
    {
        var b = new BatchInput("A");
        b.AddStock("5");
        b.AddStock("6");
        b.AddDemand("1", "4");
        b.AddDemand("3", "2");
        return b;
    }

    private static Candidate ValidCandidate(InputSnapshot input) =>
        new(input.Id, "A", [new("A", 50, [new(10, 2), new(30, 1)], 2, 0)]);

    private static void ValidPlans()
    {
        var b = Sample();
        var c = ValidCandidate(b.Prepare());
        var exact = b.Validate(c);
        Equal(new PlanTotals(2, 6, 100, 100, 0, 0, 1), exact.Totals);
        Equal(new StockUsage(50, 2), exact.Usage[0]);
        Equal(new StockUsage(60, 0), exact.Usage[1]);
        Equal(1m, exact.Totals.Utilization);
        var split = new CandidatePattern("A", 50, [new(30, 1), new(10, 1), new(10, 1)]);
        var first = c.Patterns[0] with { Repeat = 1 };
        var result = b.Validate(c with { Patterns = [first, split], ReportedTotals = exact.Totals });
        Equal(2L, result.Patterns.Single().Repeat);
        Equal(2, result.Patterns[0].Cuts.Length);
        Equal(new Cut(10, 2), result.Patterns[0].Cuts[0]);
        var mixed = b.Validate(c with { Patterns = [first, split with { Stock10 = 60 }] });
        Equal(new PlanTotals(2, 6, 110, 100, 10, 1, 2), mixed.Totals);
        Equal(100m / 110m, mixed.Totals.Utilization);
        Equal(1L, mixed.Usage[1].Bars);
        Equal(10L, mixed.Patterns.Single(p => p.Stock10 == 60).Waste10);
        b.AddStock("12");
        var one = b.Validate(new(b.Prepare().Id, "A", [new("A", 120, [new(10, 4), new(30, 2)])]));
        Equal(true, one.Totals.Bars < exact.Totals.Bars && one.Totals.Stock10 > exact.Totals.Stock10);

        b.Clear();
        b.AddStock("6");
        b.AddDemand("2.9", "1");
        b.AddDemand("3", "1");
        var gap = b.Validate(new(b.Prepare().Id, "A", [new("A", 60, [new(29, 1), new(30, 1)])]));
        Equal(1L, gap.Totals.Waste10);
        b.EditDemand(1, "3.1", "1");
        Reject<CandidateException>(() => b.Validate(new(b.Prepare().Id, "A",
            [new("A", 60, [new(31, 1), new(30, 1)])])), "超长");
    }

    private static void InvalidPlans()
    {
        var b = Sample();
        var c = ValidCandidate(b.Prepare());
        var p = c.Patterns[0];
        void Bad(Candidate candidate, string reason) =>
            Reject<CandidateException>(() => b.Validate(candidate), reason);
        void BadPattern(CandidatePattern pattern, string reason) =>
            Bad(c with { Patterns = [pattern] }, reason);
        Bad(c with { Material = "a" }, "材料");
        Bad(c with { ClaimsOptimality = true }, "证明");
        Bad(c with { SnapshotId = Guid.Empty }, "快照");
        Bad(c with { Patterns = [] }, "没有切法");
        Bad(c with { Patterns = default }, "没有切法");
        BadPattern(null!, "不能为空");
        BadPattern(p with { Material = "B" }, "材料");
        BadPattern(p with { Stock10 = 51 }, "定尺");
        BadPattern(p with { Cuts = [] }, "不能为空");
        BadPattern(p with { Cuts = default }, "不能为空");
        BadPattern(p with { Cuts = [new(11, 1)] }, "需求以外");
        BadPattern(p with { Cuts = [new(-1, 1)] }, "需求以外");
        foreach (long n in new[] { 0L, -1L })
        {
            BadPattern(p with { Repeat = n }, "重复次数");
            BadPattern(p with { Cuts = [new(10, n)] }, "切件数量");
        }
        BadPattern(p with { ReportedWaste10 = 1 }, "单根余料");
        BadPattern(p with { Repeat = 1 }, "未足量");
        BadPattern(p with { Repeat = 3 }, "过量");
        BadPattern(p with { Cuts = [new(10, 2), new(10, 1)] }, "过量");
        // 总长与总件数正确，第一根却超长，第二根的空余不能借用。
        Bad(c with { Patterns = [new("A", 50, [new(30, 2)]), new("A", 50, [new(10, 4)])] }, "超长");
        var totals = b.Validate(c).Totals;
        foreach (var fake in new[] { totals with { Bars = 1 }, totals with { Pieces = 5 },
            totals with { Stock10 = 101 }, totals with { Product10 = 90 }, totals with { Waste10 = 1 },
            totals with { BarsWithWaste = 1 }, totals with { PatternCount = 2 } })
            Bad(c with { ReportedTotals = fake }, "汇总");

        // 1 + 2 + 2 + 3 与 2 × 4 的总长、总件数都相同，分规格数量不符。
        b.Clear();
        b.AddStock("8");
        b.AddDemand("1", "1");
        b.AddDemand("2", "2");
        b.AddDemand("3", "1");
        Bad(new(b.Prepare().Id, "A", [new("A", 80, [new(20, 4)])]), "过量");
    }

    private static void PlanLimits()
    {
        var b = new BatchInput("A");
        b.AddStock("0.1");
        b.AddDemand("0.1", long.MaxValue.ToString());
        var p = new CandidatePattern("A", 1, [new(1, 1)], long.MaxValue);
        var c = new Candidate(b.Prepare().Id, "A", [p]);
        var result = b.Validate(c);
        Equal(long.MaxValue, result.Totals.Stock10);
        Equal(long.MaxValue, result.Patterns.Single().Repeat);
        Reject<CandidateException>(() => b.Validate(c with { Patterns = [p with { Cuts = [new(1, 2)] }] }), "超出范围");
        b.EditStock(1, "0.2");
        Reject<CandidateException>(() => b.Validate(new(b.Prepare().Id, "A", [p with { Stock10 = 2 }])), "超出范围");
        b.EditStock(1, FormatLength10(long.MaxValue));
        b.EditDemand(1, "0.1", "2");
        var huge = new CandidatePattern("A", long.MaxValue, [new(1, 1)]);
        Reject<CandidateException>(() => b.Validate(new(b.Prepare().Id, "A", [huge, huge])), "超出范围");
    }

    // 两根母料独立列出每种长度的件数，直接用四个整数判断，不复用校验器的计数路径。
    private static void CheckSmallCases()
    {
        var b = new BatchInput("A");
        b.AddDemand("0.1", "3");
        b.AddDemand("0.2", "2");
        b.AddStock("0.3");
        b.AddStock("0.5");
        var input = b.Prepare();
        static CandidatePattern Bar(int stock, int ones, int twos)
        {
            List<Cut> cuts = [];
            if (ones > 0) cuts.Add(new(1, ones));
            if (twos > 0) cuts.Add(new(2, twos));
            return new("A", stock, [.. cuts]);
        }

        int accepted = 0;
        foreach (int x in new[] { 3, 5 })
        foreach (int y in new[] { 3, 5 })
        for (int i = 0; i <= 4; i++)
        for (int j = 0; j <= 3; j++)
        for (int k = 0; k <= 4; k++)
        for (int l = 0; l <= 3; l++)
        {
            var candidate = new Candidate(input.Id, "A", [Bar(x, i, j), Bar(y, k, l)]);
            bool valid = i + k == 3 && j + l == 2 && i + j > 0 && k + l > 0
                && i + 2 * j <= x && k + 2 * l <= y;
            if (!valid) Reject<CandidateException>(() => b.Validate(candidate));
            else
            {
                accepted++;
                Equal((long)x + y - 7, b.Validate(candidate).Totals.Waste10);
            }
        }
        Console.WriteLine($"对照 1600 组，其中可行 {accepted} 组");
    }
}
