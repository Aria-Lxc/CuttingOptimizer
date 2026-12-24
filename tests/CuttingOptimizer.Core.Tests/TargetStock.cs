using CuttingOptimizer.Core;

internal static partial class Program
{
    private static void CheckStockReachability()
    {
        Equal(18L, new StockReachability([6, 7]).FirstAtLeast(15));
        Equal(12L, new StockReachability([6, 10]).FirstAtLeast(11));
        var test = new StockReachability([60000, 66000]);
        Equal(3288000L, test.FirstAtLeast(3287460));
        Equal(50L, test.BarLowerBound(3288000));
        Equal(50L, test.BarLowerBound(3294000));
        var rng = new Random(43233);
        for (int fixture = 0; fixture < 80; fixture++)
        {
            long a = rng.Next(2, 25), b = rng.Next(25, 44), c = rng.Next(44, 71);
            long[] stock = fixture % 2 == 0 ? [a, b] : [a, b, c];
            int[] min = new int[243];
            Array.Fill(min, int.MaxValue);
            min[0] = 0;
            for (int i = 1; i < min.Length; i++)
                foreach (long s in stock)
                    if (i >= s && min[i - s] != int.MaxValue) min[i] = Math.Min(min[i], min[i - s] + 1);
            var reach = new StockReachability(stock);
            for (int i = 0; i <= 172; i++)
            {
                int next = i; while (min[next] == int.MaxValue) next++;
                Equal((long?)next, reach.FirstAtLeast(i));
                Equal(min[i] != int.MaxValue, reach.CanRepresent(i));
                if (min[i] != int.MaxValue)
                    Equal(true, reach.BarLowerBound(i) <= min[i]);
                if (stock.Length == 2 && min[i] != int.MaxValue)
                    Equal((long)min[i], reach.BarLowerBound(i));
            }
        }
        Console.WriteLine($"PASS stock reachability checks={checks}");
    }

    private static async Task CheckTargetWorker(string worker)
    {
        var batch = new BatchInput("target-proof");
        batch.AddStock("10");
        batch.AddDemand("6", "4");
        var seed = new SolveSession(batch, lengthFirst: true);
        seed.SeedQuick(null, CancellationToken.None);
        var target = new SolveSession(batch, true, 0, new(PlanSearch.TargetStock, 0, ProductionRun.ToPatterns(seed.Best!)));
        var result = await target.RunWithOptionsAsync(worker, new(SolveMode.Precise, 12000, 2, 512));
        Equal(StopReason.Completed, result.Reason);
        Equal(400L, target.Best!.Totals.Stock10);
        Equal(400L, target.CompleteTarget!.LowerBound10);
        Equal(true, target.CompleteTarget.Trace.Contains("300:"));
        Equal(true, target.CompleteTarget.Trace.Contains("infeasible"));
        Equal(4L, target.CompleteTarget.Bars);

        var wide = new BatchInput("target-partial");
        wide.AddStock("1000");
        for (int i = 0; i < 65; i++) wide.AddDemand((200+i).ToString(), "1");
        var old = new SolveSession(wide, true);
        old.SeedQuick(null, CancellationToken.None);
        var limited = new SolveSession(wide, true, 0, new(PlanSearch.TargetStock, 0, ProductionRun.ToPatterns(old.Best!)));
        result = await limited.RunWithOptionsAsync(worker, new(SolveMode.Precise, 4000, 2, 256));
        Equal(StopReason.Completed, result.Reason);
        Equal(old.Best!.Totals, limited.Best!.Totals);
        Equal(true, limited.CompleteTarget!.Trace.Contains("limited"));
        Equal(true, limited.CompleteTarget.Bars is null);
        Equal(true, limited.CompleteTarget.LowerBound10 < limited.Best.Totals.Stock10);

        var dense = new BatchInput("target-pattern-cap");
        dense.AddStock("600");
        for (int i = 0; i < 26; i++) dense.AddDemand((55+i).ToString(), "8");
        var initial = new SolveSession(dense, true);
        initial.SeedQuick(null, CancellationToken.None);
        var capped = new SolveSession(dense, true, 0, new(PlanSearch.TargetStock, 0, ProductionRun.ToPatterns(initial.Best!)));
        result = await capped.RunWithOptionsAsync(worker, new(SolveMode.Precise, 5000, 2, 256));
        Equal(true, result.Reason is StopReason.Completed or StopReason.TimeLimit);
        Equal(208L, capped.Best!.Totals.Pieces);
        Equal(true, capped.CompleteTarget!.Trace.Contains("limited"));
        Equal(true, capped.CompleteTarget.LowerBound10 <= capped.Best.Totals.Stock10);

        var stopped = new SolveSession(batch, true, 0, new(PlanSearch.TargetStock, 0, ProductionRun.ToPatterns(seed.Best!)));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        result = await stopped.RunWithOptionsAsync(worker, new(SolveMode.Extreme, 12000, 2, 512), cancellation: cancel.Token);
        Equal(StopReason.Stopped, result.Reason);
        Equal(true, stopped.CompleteTarget is null);
        Console.WriteLine($"PASS target worker proof, limit, and cancellation checks={checks}");
    }

}