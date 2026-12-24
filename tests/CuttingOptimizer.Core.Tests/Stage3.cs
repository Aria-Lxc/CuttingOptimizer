using CuttingOptimizer.Core;

internal static partial class Program
{
    private static async Task<int> Stage3(string[] args)
    {
        Run("部分模式、错误证明和过期", ProofChecks);
        Run("条件余料界与整数边界", BoundChecks);
        Run("独立随机对照", RandomChecks);
        async Task<SolveSession> Solve(string label, BatchInput input, Refinement path)
        {
            var session = new SolveSession(input);
            await session.RunAsync(args[1]);
            Report(label, session);
            ShowAssessment(session);
            Equal(path, session.Method);
            return session;
        }

        var hard = await Solve("容量下界不足", Order([60000], (23000, 1), (51000, 1),
            (46000, 1), (55000, 1), (35000, 1), (12000, 1), (13000, 1)), Refinement.Exact);
        Equal(5L, hard.Assess(hard.Best!).BarLowerBound);
        Equal("完整分组", hard.Assess(hard.Best!).BarEvidence);
        Equal(true, hard.Choices.All(p => hard.Assess(p).AverageProven));

        var multi = await Solve("两根多选", Order([60000, 66000], (33000, 1), (31000, 1),
            (30000, 1), (27000, 1), (5000, 1)), Refinement.Exact);
        Equal(true, multi.Assess(multi.Best!).AverageProven);
        Equal(true, multi.Choices.Any(p => multi.Assess(p).BetterWasteKnown && !multi.Assess(p).AverageProven));

        var full = await Solve("万件模式", Order([60000, 100000], (30000, 10000)), Refinement.Patterns);
        Equal(3334L, full.Best!.Totals.Bars);
        Equal(3332L * 100000 + 2L * 60000, full.Best.Totals.Stock10);
        Equal(2L, full.Best.Usage.Single(u => u.Stock10 == 60000).Bars);
        Equal(true, full.Assess(full.Best).AverageProven);

        var aggregate = await Solve("模式截断后按根", Order([60],
            Enumerable.Range(1, 14).Select(i => ((long)i, 1L)).ToArray()), Refinement.ByBar);
        Equal(2L, aggregate.Best!.Totals.Bars);
        Equal(true, aggregate.Assess(aggregate.Best).AverageProven);

        var limit = await Solve("两种模型超过预算", Order([1000],
            Enumerable.Range(501, 65).Select(i => ((long)i, 1L)).ToArray()), Refinement.SizeLimit);
        Equal(65L, limit.Best!.Totals.Bars);
        Equal(true, limit.Assess(limit.Best).BarsProven);
        if (args.Length == 3) await Research(args[1], args[2]);
        Console.WriteLine($"PASS Stage3 checks={checks} rejected={rejected}");
        return 0;
    }

    private static void ShowAssessment(SolveSession session)
    {
        var a = session.Assess(session.Best!);
        Console.WriteLine($"  {session.Method} barLower={a.BarLowerBound} gap={a.BarGap} " +
            $"wasteLower10={a.WasteLowerBound10} gap10={a.WasteGap10} " +
            $"barsProven={a.BarsProven} averageProven={a.AverageProven}");
    }

    private static void ProofChecks()
    {
        var b = Order([60], (36, 1), (30, 1), (18, 1), (12, 3));
        var s = new SolveSession(b);
        var req = s.Request;
        var partial = new Candidate(req.SnapshotId, req.Material, [
            new(req.Material, 60, [new(36, 1), new(18, 1)]),
            new(req.Material, 60, [new(30, 1), new(12, 2)]),
            new(req.Material, 60, [new(12, 1)])]);
        Reject<CandidateException>(() => s.Accept(new(req.JobId, partial with { ClaimsOptimality = true })));
        s.Accept(new(req.JobId, partial, Refinement.Exact));
        var previous = s.Best!;
        var a = s.Assess(previous);
        Equal(2L, a.BarLowerBound);
        Equal(1L, a.BarGap);
        Equal(false, a.BarsProven);
        Equal(0L, a.WasteGap10);
        Equal(false, a.AverageProven);
        Equal(true, s.TryExactRefinement());
        Equal(2L, s.Best!.Totals.Bars);
        Equal(true, s.Assess(s.Best).AverageProven);
        Reject<CandidateException>(() => s.Assess(previous));
        Reject<CandidateException>(() => new SolveSession(b).Assess(s.Best));
        var plan = s.Best;
        b.DeleteDemand(1);
        Reject<CandidateException>(() => s.Assess(plan));
        Reject<CandidateException>(() => s.TryExactRefinement());
    }

    private static void BoundChecks()
    {
        var s = new SolveSession(Order([6, 10], (6, 2000), (4, 1000), (2, 1000)));
        var r = s.Request;
        var a = new CandidatePattern(r.Material, 10, [new(6, 1), new(4, 1)], 1000);
        var b = new CandidatePattern(r.Material, 10, [new(6, 1), new(2, 1)], 1000);
        s.Accept(new(r.JobId, new(r.SnapshotId, r.Material, [a, b])));
        var first = s.Best!;
        Equal(false, s.TryExactRefinement());
        Equal(true, s.Assess(first).BarsProven);
        Equal(false, s.Assess(first).AverageProven);
        Equal(2000L, s.Assess(first).WasteGap10);
        s.Accept(new(r.JobId, new(r.SnapshotId, r.Material, [a,
            new(r.Material, 10, [new(6, 1), new(2, 2)], 500), new(r.Material, 6, [new(6, 1)], 500)])));
        Equal(true, s.Assess(s.Best!).AverageProven);
        Equal(true, s.Assess(first).BetterWasteKnown);
        Equal(false, s.Assess(first).AverageProven);

        var zero = new SolveSession(Order([6, 10], (3, 6000)));
        var z = zero.Request;
        zero.Accept(new(z.JobId, new(z.SnapshotId, z.Material, [new(z.Material, 6, [new(3, 2)], 3000)])));
        Equal(0L, zero.Best!.Totals.Waste10);
        Equal(1000L, zero.Assess(zero.Best).BarGap);
        Equal(false, zero.Assess(zero.Best).AverageProven);

        var big = new SolveSession(Order([1, long.MaxValue], (1, long.MaxValue)));
        var g = big.Request;
        big.Accept(new(g.JobId, new(g.SnapshotId, g.Material, [new(g.Material, 1, [new(1, 1)], long.MaxValue)])));
        Equal(long.MaxValue - 1, big.Assess(big.Best!).BarGap);
        Equal(false, big.TryExactRefinement());
    }

    private static void RandomChecks()
    {
        var rng = new Random(1403);
        for (int trial = 0; trial < 120; trial++)
        {
            long[] stocks = [12, 17, 21];
            var pieces = Enumerable.Range(0, rng.Next(4, 10)).Select(_ => (long)rng.Next(1, 22)).ToArray();
            var session = new SolveSession(Order(stocks, pieces.Select(x => (x, 1L)).ToArray()));
            var r = session.Request;
            session.Accept(new(r.JobId, new(r.SnapshotId, r.Material,
                [.. pieces.Select(x => new CandidatePattern(r.Material, 21, [new(x, 1)]))])));
            Equal(true, session.TryExactRefinement());
            CheckOracle(session, Oracle(stocks, pieces));
        }
    }

    private static void CheckOracle(SolveSession session,
        (long Bars, long Waste, int Few, long SmallPeak, long Longest) expected)
    {
        var choices = session.Choices;
        var best = choices[0];
        long Peak(VerifiedPlan p) => p.Patterns.Max(g => g.Waste10);
        if (best.Totals.Bars != expected.Bars || best.Totals.Waste10 != expected.Waste ||
            choices.Min(p => p.Totals.BarsWithWaste) != expected.Few ||
            choices.Min(Peak) != expected.SmallPeak || choices.Max(Peak) != expected.Longest)
            throw new Exception($"分组偏好与枚举不符，预期 {expected}");
        foreach (var plan in choices)
        {
            var a = session.Assess(plan);
            if (!a.BarsProven || a.BarLowerBound != expected.Bars || a.WasteLowerBound10 != expected.Waste ||
                a.AverageProven != (plan.Totals.Waste10 == expected.Waste))
                throw new Exception("独立证明与枚举不符。");
        }
    }
}
