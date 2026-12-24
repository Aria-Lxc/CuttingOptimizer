using CuttingOptimizer.Core;
using Google.OrTools.Sat;

namespace CuttingOptimizer.Worker;

internal static partial class MethodSearch
{
    // Run on the already verified primary pair; any feasible result is a suggestion only
    // unless the full canonical pool was searched and the method objective proved.
    internal static int RunFixed(SolveSession session, SolveBudget budget, Action<SolveUpdate> publish)
    {
        var request = session.Request;
        var seed = session.Best!;
        var input = seed.Input;
        long target = session.Consumption(seed), bars = seed.Totals.Bars, offset = request.StockOffset10;
        long totalWaste = seed.Totals.Waste10;
        long maxSize = input.Stocks10.Max();
        var rows = input.Demands;
        bool remnants = request.Production!.Kind == PlanSearch.UnifiedRemnants;
        // Small/medium tight extremal orders can miss completeness by only a handful of
        // patterns. Use a small, explicitly bounded stretch only when the worker was
        // already allocated enough memory; forced large/dense cases still take the fallback.
        int limit = budget.Options.Mode == SolveMode.Extreme && budget.Options.MemoryMiB >= 1536 &&
            rows.Length <= 32 && bars <= 128 && totalWaste <= maxSize / 8 ? 15000 : PatternLimit;
        if (rows.Length > RowLimit || bars > int.MaxValue ||
            (Int128)maxSize * input.PieceCount * limit > long.MaxValue / 8)
        {
            Limited();
            TryLocal();
            return 0;
        }
        if (remnants && totalWaste == 0) return 0; // every qualifying plan is already a perfect remnant tie
        if (!remnants && seed.Totals.PatternCount == 1)
        {
            publish(new(request.JobId, new(input.Id, input.Material, ProductionRun.ToPatterns(seed)),
                Refinement.Patterns, MethodsProven: true)); // nonempty order: a single kind is an absolute lower bound
            return 0;
        }
        var pool = ExactStockPatterns.Enumerate(input, offset, totalWaste, bars,
            Math.Min(5, budget.RemainingSeconds * .26), limit);
        string Key(long stock, long[] counts) => $"{stock}:" + string.Join(',',counts);
        var patterns = pool.Rows.ToDictionary(p => Key(p.Stock,p.Counts),
            p => new Pattern(p.Stock,p.Waste,p.Counts,p.Max), StringComparer.Ordinal);
        var incumbent = pool.Complete ? seed : TryLocalAfterLimit();
        var initial = new Dictionary<string,long>(StringComparer.Ordinal);
        foreach (var s in incumbent.Patterns)
        {
            long[] count = [.. rows.Select(r => s.Cuts.FirstOrDefault(c => c.Length10 == r.Length10).Quantity)];
            string key = Key(s.Stock10,count);
            if (!patterns.ContainsKey(key))
                patterns.Add(key,new(s.Stock10,s.Waste10,count,s.Repeat));
            initial.Add(key,s.Repeat);
        }
        if (budget.RemainingSeconds < .1 || patterns.Count == incumbent.Patterns.Length) return 0;
        var selected = patterns.Values.ToList();
        int best = incumbent.Totals.PatternCount;
        var hints = initial;
        if (!remnants)
        {
            // 通用批次搜索不限制带余料的切法数。保留原先适合少尾料结构的快速尝试。
            RepeatedPatterns(incumbent, selected, Math.Min(4,budget.RemainingSeconds*.19), Promote);
            if (offset == 0 && FindBatchSeed(input, selected,
                Enumerable.Range(0,rows.Length).OrderByDescending(i => rows[i].Length10).ToArray(),
                target,(best+1)/2,totalWaste,Math.Min(8,budget.RemainingSeconds * .26)) is { } heuristic)
                foreach (var candidate in heuristic) Promote(candidate);
        }

        void Promote(List<CandidatePattern> candidate)
        {
            if (candidate.Sum(p => p.Repeat) != bars || candidate.Count > best) return;
            var trial = new Candidate(input.Id,input.Material,[.. candidate]);
            var check = SolveSession.Restore(request);
            check.Accept(new(request.JobId,trial));
            if (check.Best is not { } generated || (session.Consumption(generated),generated.Totals.Bars) != (target,bars))
                throw new InvalidDataException("批次候选改变了已校验用料或根数。");
            best = generated.Totals.PatternCount;
            hints = generated.Patterns.ToDictionary(p => Key(p.Stock10,
                [.. rows.Select(r => p.Cuts.FirstOrDefault(c => c.Length10 == r.Length10).Quantity)]),p => p.Repeat);
            publish(new(request.JobId,trial,Refinement.Patterns));
        }

        if (budget.RemainingSeconds < .10) return 0;
        var model = new CpModel();
        var counts = selected.Select(p => model.NewIntVar(0,p.Max,"")).ToArray();
        var used = selected.Select(_ => model.NewBoolVar("")).ToArray();
        var kinds = LinearExpr.Sum(used);
        model.Add(LinearExpr.Sum(counts) == bars);
        model.Add(LinearExpr.WeightedSum(counts,selected.Select(p => p.Stock-offset)) == target);
        model.Add(LinearExpr.WeightedSum(counts,selected.Select(p => p.Waste)) == totalWaste);
        for (int i=0; i<rows.Length; i++)
            model.Add(LinearExpr.WeightedSum(counts,selected.Select(p => p.Counts[i])) == rows[i].Quantity);
        for (int i=0; i<selected.Count; i++)
        {
            var p = selected[i];
            model.Add(counts[i] <= p.Max * used[i]);
            model.Add(counts[i] >= used[i]);
            long hint = hints.GetValueOrDefault(Key(p.Stock,p.Counts));
            model.AddHint(counts[i],hint);
            model.AddHint(used[i],hint>0 ? 1L : 0L);
        }

        if (remnants)
        {
            // 固定总用料和根数，逐级求解，避免倍率溢出或次要指标反超。
            var tails = LinearExpr.WeightedSum(counts,selected.Select(p => p.Waste>0 ? 1L : 0));
            var longest = model.NewIntVar(0,Math.Min(maxSize,totalWaste),"longest_remnant");
            model.AddMaxEquality(longest,selected.Select((p,i) => p.Waste*used[i]));
            model.Add(tails <= incumbent.Totals.BarsWithWaste);
            model.Minimize(tails);
            var first = Solve(.54);
            if (first == null) return 0;
            model.Add(tails == first.Value(tails));
            model.Maximize(longest);
            var second = Solve(.65);
            if (second == null) return 0;
            model.Add(longest == second.Value(longest));
            model.Minimize(kinds);
            Solve(.86);
        }
        else
        {
            model.Add(kinds <= best);
            model.Minimize(kinds);
            Solve(.86);
        }
        return 0;

        CpSolver? Solve(double share)
        {
            double seconds = budget.RemainingSeconds * share;
            if (seconds < .05) return null;
            var solver = new CpSolver
            {
                StringParameters = FormattableString.Invariant(
                    $"max_time_in_seconds:{seconds:R} num_workers:{budget.Options.Threads} random_seed:{37+request.Production.Round*13} absolute_gap_limit:0 relative_gap_limit:0")
            };
            using var callback = new Callback(v => Send(v,false));
            var status = solver.Solve(model,callback);
            if (callback.Failure is not null)
                throw new InvalidDataException("统一方案候选校验失败。",callback.Failure);
            if (status is CpSolverStatus.ModelInvalid or CpSolverStatus.Infeasible)
                throw new InvalidDataException("固定用料和根数的模型不能容纳已校验方案。");
            if (status is not (CpSolverStatus.Feasible or CpSolverStatus.Optimal)) return null;
            Send(solver.Value,!remnants && pool.Complete && status == CpSolverStatus.Optimal);
            if (remnants)
            {
                model.ClearHints();
                for (int i=0;i<counts.Length;i++)
                {
                    model.AddHint(counts[i],solver.Value(counts[i]));
                    model.AddHint(used[i],solver.Value(used[i]));
                }
            }
            return solver;
        }

        VerifiedPlan TryLocalAfterLimit()
        {
            Limited();
            return TryLocal();
        }

        VerifiedPlan TryLocal()
        {
            double seconds = Math.Min(budget.RemainingSeconds*.40,budget.Options.Mode switch
            { SolveMode.Quick => .32, SolveMode.Precise => 1.6, _ => 5.5 });
            return FixedLocalSearch.Run(seed,request,seconds,remnants,publish);
        }

        int Limited()
        {
            publish(new(request.JobId,new(input.Id,input.Material,ProductionRun.ToPatterns(seed)),Refinement.SizeLimit));
            return 0;
        }

        void Send(Func<IntVar,long> answer, bool proven)
        {
            List<CandidatePattern> raw = [];
            for (int i=0; i<counts.Length; i++)
            {
                long n = answer(counts[i]);
                if (n == 0) continue;
                var p = selected[i];
                raw.Add(new(input.Material,p.Stock,[.. rows.Select((r,j) => new Cut(r.Length10,p.Counts[j]))
                    .Where(x => x.Quantity > 0)],n,p.Waste));
            }
            var candidate = new Candidate(input.Id,input.Material,[.. raw]);
            var check = SolveSession.Restore(request);
            check.Accept(new(request.JobId,candidate));
            if (check.Best is not { } plan || (session.Consumption(plan),plan.Totals.Bars) != (target,bars))
                throw new InvalidDataException("候选改变了固定用料或母料根数。");
            if (!remnants && plan.Totals.PatternCount > best) return;
            publish(new(request.JobId,candidate,Refinement.Patterns,proven));
        }
    }
}
