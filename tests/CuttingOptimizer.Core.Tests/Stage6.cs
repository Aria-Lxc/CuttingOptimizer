using System.Diagnostics;
using CuttingOptimizer.Core;

internal static partial class Program
{
    // 固定整数序列，生成时不依赖随机库版本，也不从真实订单取样。单位 0.1 mm。
    private static BatchInput ScaleOrder(string shape, int pieces)
    {
        long[] sizes = shape switch
        {
            "few" => [33000, 31000, 30000, 27000, 5000],
            "spread" => [.. Enumerable.Range(0, Math.Min(pieces, 150)).Select(i => 6000L + i * 7919 % 31501)],
            "short" => [.. Enumerable.Range(0, 40).Select(i => 510L + i * 157 % 2491)],
            _ => throw new ArgumentException(shape)
        };
        return Order([60000, 66000], sizes.Select((x, i) =>
            (x, (long)(pieces / sizes.Length + (i < pieces % sizes.Length ? 1 : 0)))).ToArray());
    }

    private static async Task<int> Stage6(string[] args)
    {
        int budget = int.Parse(args[3]);
        bool smoke = args[4] == "smoke";
        using var csv = new StreamWriter(args[2], false) { AutoFlush = true };
        csv.WriteLine("shape,pieces,specs,engine,requested,cpus,budgetMs,memoryMiB,reason,method,firstMs,elapsedMs,peakMiB,stopMs,choices,bars,barLower,barGap,wasteMm,wasteLowerMm,wasteGapMm,avgMm");
        int pairs = 0, wins = 0, losses = 0, stops = 0;

        async Task<PlanTotals> Measure(BatchInput order, string shape, int n, int threads, bool baseline, bool stop)
        {
            var s = new SolveSession(order);
            var watch = Stopwatch.StartNew();
            double first = -1, cancelAt = -1;
            var options = new SolveOptions(SolveMode.Precise, budget, threads, 1024);
            var result = await s.RunCoreAsync(args[1], options, baseline, _ =>
            {
                if (first >= 0) return;
                first = watch.Elapsed.TotalMilliseconds;
                if (stop) { cancelAt = watch.Elapsed.TotalMilliseconds; s.Stop(); }
            }).WaitAsync(TimeSpan.FromMilliseconds(budget + 15000));
            double stopMs = stop ? watch.Elapsed.TotalMilliseconds - cancelAt : 0;
            CheckCleanup(s);
            string engine = baseline ? "PackingSolver" : stop ? "Stop" : "Desktop";
            if (s.Best is not { } best || (stop ? result.Reason != StopReason.Stopped :
                result.Reason is not (StopReason.Completed or StopReason.ModelLimit or StopReason.TimeLimit)))
                throw new Exception($"{shape}/{n}/{engine}/{threads}: {result.Reason} {result.Detail}");
            var t = best.Totals;
            var a = s.Assess(best);
            Equal(true, first >= 0 && result.PeakMemoryBytes > 0 && result.Options.Threads <= threads);
            Equal(true, a.BarGap >= 0 && a.WasteGap10 >= 0 && s.Choices.Length is >= 1 and <= 5);
            if (baseline) Equal(Refinement.None, s.Method);
            foreach (var plan in s.Choices)
            {
                Equal(t.Bars, plan.Totals.Bars);
                Equal((long)n, plan.Totals.Pieces);
                Equal(true, plan.Totals.Waste10 >= t.Waste10);
                Equal(plan.Totals.Stock10, plan.Totals.Product10 + plan.Totals.Waste10);
            }
            csv.WriteLine($"{shape},{n},{order.Demands.Count},{engine},{threads},{result.Options.Threads},{budget},{result.Options.MemoryMiB}," +
                $"{result.Reason},{s.Method},{first:F1},{result.Elapsed.TotalMilliseconds:F1},{result.PeakMemoryBytes / 1048576d:F2},{stopMs:F1}," +
                $"{s.Choices.Length},{t.Bars},{a.BarLowerBound},{a.BarGap},{t.Waste10 / 10m},{a.WasteLowerBound10 / 10m},{a.WasteGap10 / 10m},{t.AverageWasteMm:F4}");
            return t;
        }

        async Task Pair(string shape, int n, int threads)
        {
            // 同一份输入交替先后顺序。按根数、总余料比较，不能跨根数用余料定胜负。
            var order = ScaleOrder(shape, n);
            var first = await Measure(order, shape, n, threads, pairs % 2 == 1, false);
            var second = await Measure(order, shape, n, threads, pairs % 2 == 0, false);
            var (app, external) = pairs % 2 == 0 ? (first, second) : (second, first);
            int compare = (app.Bars, app.Waste10).CompareTo((external.Bars, external.Waste10));
            if (compare < 0) wins++;
            if (compare > 0) losses++;
            if (shape == "few")
            {
                // 每五件恰好可分成 6000+6600。四种长件中任取三件均超长。
                Equal(2L * n / 5, app.Bars);
                Equal(0L, app.Waste10);
            }
            pairs++;
            Console.WriteLine($"PASS {shape} n={n} cpu={threads} bars={app.Bars}/{external.Bars} waste10={app.Waste10}/{external.Waste10}");
        }

        int[] sizes = smoke ? [100] : [100, 500, 1000, 2000, 5000, 10000, 12000];
        foreach (int n in sizes)
            foreach (string shape in new[] { "few", "spread", "short" }) await Pair(shape, n, 4);
        if (!smoke)
            foreach (int threads in new[] { 1, 8, 16, 32 })
            {
                await Pair("few", 5000, threads);
                await Pair("spread", 12000, threads);
            }
        foreach (int threads in smoke ? new[] { 4 } : new[] { 1, 4, 8, 16, 32 })
        {
            await Measure(ScaleOrder("spread", 12000), "spread", 12000, threads, false, true);
            stops++;
        }
        Console.WriteLine($"PASS Stage6 pairs={pairs} better={wins} equal={pairs - wins - losses} worse={losses} stops={stops} checks={checks}");
        return 0;
    }
}
