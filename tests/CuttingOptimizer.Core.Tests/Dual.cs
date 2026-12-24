using CuttingOptimizer.Core;

internal static partial class Program
{
    private static async Task<int> Dual(string worker)
    {
        // 独立逐件放置，不复用变换公式或动态规划。累计每根净长，按件数直接加锯缝。
        var rng = new Random(1215);
        for (int test = 0; test < 240; test++)
        {
            long[] stocks = test % 2 == 0 ? [600, 1000] : [590, 770, 1030];
            long kerf = new long[] { 0, 30, 50 }[test % 3];
            bool between = test % 4 >= 2;
            var items = Enumerable.Range(0, rng.Next(1, 9)).Select(_ => (long)rng.Next(52, 870)).ToArray();
            var spec = new OrderSpec("核对", [.. stocks],
                [.. items.GroupBy(x => x).Select((g, i) => new DemandRow(i + 1, g.Key, g.Count()))],
                kerf, between, new());
            var lengths = new long[items.Length];
            var counts = new int[items.Length];
            (long, long) a = (long.MaxValue, long.MaxValue), b = a;
            long Load(int n) => lengths[n] + kerf * (counts[n] - (between ? 1 : 0));
            void Visit(int index, int used)
            {
                if (index == items.Length)
                {
                    long total = 0;
                    for (int j = 0; j < used; j++) total += stocks.First(x => x >= Load(j));
                    if (a.CompareTo((used, total)) > 0) a = (used, total);
                    if (b.CompareTo((total, used)) > 0) b = (total, used);
                    return;
                }
                for (int n = 0; n <= used; n++)
                {
                    lengths[n] += items[index];
                    counts[n]++;
                    if (Load(n) <= stocks[^1]) Visit(index + 1, Math.Max(used, n + 1));
                    counts[n]--;
                    lengths[n] -= items[index];
                }
            }
            Visit(0, 0);
            Equal(true, IndependentBounds.Stock(spec,items.Sum()) <= b.Item1);
            foreach (bool length in new[] { false, true })
            {
                var packed = spec.Build(true);
                var job = new SolveSession(packed, length, spec.Offset);
                job.SeedQuick(null, default);
                Equal(true, job.TryExactRefinement());
                var actual = spec.Decode(job.Best!).Totals;
                Equal(length ? b : a, length ? (actual.Stock10, actual.Bars) : (actual.Bars, actual.Stock10));
                Equal(items.Sum(), actual.Product10);
                Equal(kerf * (items.Length - (between ? actual.Bars : 0)), actual.KerfLoss10);
            }
        }
        Console.WriteLine("PASS 独立逐件穷举 240 组 × A/B，2/3 定尺，0/3/5 mm，n 和 n−1");
        var large = new OrderSpec("万件", [60000, 100000], [new(1, 30000, 10000)], 0, false, new());
        var result = await new ProductionRun(large).RunAsync(worker);
        Equal(true, result.Successful);
        Equal(3334L, result.Plans[0].Plan.Totals.Bars);
        Equal(5000L, result.Plans[1].Plan.Totals.Bars);
        Equal(300000000L, result.Plans[1].Plan.Totals.Stock10);
        Equal(false, result.Plans[1].Proof.Secondary);
        Console.WriteLine("PASS 10000 件，A 3334 根，B 5000 根且零余料，同用料根数未证优");
        var three = large with { Stocks10 = [60000, 66000, 100000], Kerf10 = 50, Between = true,
            Demands = [new(1, 29975, 6)] };
        var mixed = await new ProductionRun(three).RunAsync(worker);
        Equal(true, mixed.Successful);
        Equal(2L, mixed.Plans[0].Plan.Totals.Bars);
        Equal(3L, mixed.Plans[1].Plan.Totals.Bars);
        Equal(180000L, mixed.Plans[1].Plan.Totals.Stock10);
        Equal(150L, mixed.Plans[1].Plan.Totals.KerfLoss10);
        Equal(true, mixed.Plans.All(p => p.Proof.Secondary));
        Reject<InputException>(() => new ProductionRun(three with { Demands = [new(1, 100000, 1)], Between = false }));
        Reject<InputException>(() => InputNumbers.ParseKerf10("-1"));
        Reject<InputException>(() => InputNumbers.ParseKerf10("0.01"));
        Reject<CandidateException>(() => three.Verify([new(60000, [new(29975, 2)], 3, 50)]));
        Reject<CandidateException>(() => three.Verify([new(60000, [new(29975, 2)], 2, 0)]));
        Console.WriteLine($"PASS Dual checks={checks} rejected={rejected}");
        return 0;
    }
}
