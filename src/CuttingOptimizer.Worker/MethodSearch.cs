using CuttingOptimizer.Core;
using Google.OrTools.Sat;

namespace CuttingOptimizer.Worker;

// Fixed-charge pattern model: nonzero multiplicity counts once regardless of cutting order or bar count.
// Interactions and memory remain isolated in the existing interruptible Windows job.
internal static partial class MethodSearch
{
    private sealed record Pattern(long Stock, long Waste, long[] Counts, long Max);
    private const int PatternLimit = 12000, RowLimit = 64;

    internal static int Run(SolveSession session, SolveBudget budget, Action<SolveUpdate> publish)
    {
        var request = session.Request;
        var seed = session.Best!;
        var input = seed.Input;
        long target = session.Consumption(seed), offset = request.StockOffset10;
        long maxBars = Math.Min(input.PieceCount, target / (input.Stocks10.Min() - offset));
        var stock = input.Stocks10.Order().ToArray();
        long wasteLimit = checked(target - (input.Product10 - offset * maxBars));
        var rows = input.Demands;
        var ordered = Enumerable.Range(0, rows.Length).OrderByDescending(i => rows[i].Length10).ToArray();
        // Minimum physical length at fixed total stock has no overlong bar. For an unproven
        // total, such a bar can be shortened to obtain a better primary solution.
        if (rows.Length > RowLimit || maxBars > int.MaxValue ||
            (Int128)stock[^1] * input.PieceCount * PatternLimit > long.MaxValue / 8)
            return Limited();

        var pool = ExactStockPatterns.Enumerate(input, offset, wasteLimit, maxBars,
            Math.Min(5, budget.RemainingSeconds * .23), PatternLimit);
        if (!pool.Complete || pool.Rows.Count == 0 || budget.RemainingSeconds <= 0) return Limited();
        var patterns = pool.Rows.Select(x => new Pattern(x.Stock, x.Waste, x.Counts, x.Max)).ToList();
        int Limited()
        {
            publish(new(request.JobId, new(input.Id, input.Material, ProductionRun.ToPatterns(seed)), Refinement.SizeLimit));
            return 0;
        }

        var model = new CpModel();
        long Physical(Pattern p) => p.Stock - offset;
        var counts = patterns.Select(p => model.NewIntVar(0, p.Max, "")).ToArray();
        var used = patterns.Select(_ => model.NewBoolVar("")).ToArray();
        var bars = LinearExpr.Sum(counts);
        var methods = LinearExpr.Sum(used);
        var longRemnant = model.NewIntVar(0, stock[^1], "longest_remnant");
        var tails = LinearExpr.WeightedSum(counts, patterns.Select(p => p.Waste > 0 ? 1L : 0L));
        model.Add(LinearExpr.WeightedSum(counts, patterns.Select(Physical)) == target);
        model.Add(bars <= maxBars);
        model.Add(LinearExpr.WeightedSum(counts, patterns.Select(p => p.Waste)) == (target - input.Product10) + offset * bars);
        model.Add(methods <= seed.Totals.PatternCount);
        model.AddMaxEquality(longRemnant, patterns.Select((p, i) => p.Waste * used[i]));
        for (int i = 0; i < rows.Length; i++)
            model.Add(LinearExpr.WeightedSum(counts, patterns.Select(p => p.Counts[i])) == rows[i].Quantity);
        var seedIndex = seed.Patterns.ToDictionary(p => (p.Stock10, string.Join(',',
            rows.Select(r => p.Cuts.FirstOrDefault(c => c.Length10 == r.Length10).Quantity))), p => p.Repeat);
        for (int i = 0; i < patterns.Count; i++)
        {
            var p = patterns[i];
            model.Add(counts[i] <= p.Max * used[i]);
            model.Add(counts[i] >= used[i]);
            long n = seedIndex.GetValueOrDefault((p.Stock, string.Join(',', p.Counts)));
            model.AddHint(counts[i], n);
            model.AddHint(used[i], n > 0 ? 1L : 0L);
        }
        model.AddHint(longRemnant, seed.Patterns.Max(p => p.Waste10));

        var best = (Methods: seed.Totals.PatternCount, Bars: seed.Totals.Bars);
        var bestPatterns = ProductionRun.ToPatterns(seed);
        model.Minimize((maxBars + 1) * methods + bars);
        double seconds = budget.RemainingSeconds;
        if (seconds <= 0) return 0;
        // Complete model, exact integer lexicographic weight. No fixed count or +1 cap.
        // Repeated near-full patterns are an efficient first search space. This is only a feasible
        // heuristic; neither its failure nor its optimum qualifies as a proof.
        bool batchFound = false;
        if (offset == 0 && FindBatchSeed(input, patterns, ordered, target, (best.Methods + 1) / 2,
            wasteLimit, Math.Min(seconds * .50, 12)) is { } batch)
        {
            foreach (var item in batch)
            {
                var verified = SolveSession.Restore(request);
                verified.Accept(new(request.JobId, new(input.Id, input.Material, [.. item])));
                var found = verified.Best!;
                if (session.Consumption(found) != target) throw new InvalidDataException("批量切法未保持固定用料。");
                SendPlan(ProductionRun.ToPatterns(found), found.Totals.Bars, false);
            }
            SetHint(bestPatterns);
            model.Add(methods <= best.Methods);
            batchFound = true;
            seconds = budget.RemainingSeconds;
        }
        if (!batchFound && patterns.Count > 120 && best.Methods > 4 && seconds >= 2.0)
        {
            for (int i = 0; i < patterns.Count; i++)
            {
                model.Add(counts[i] >= 2 * used[i]);
                if (patterns[i].Max < 2) model.Add(used[i] == 0);
            }
            model.Add(LinearExpr.Sum(patterns.Select((p, i) => (p, i)).Where(x => x.p.Waste > 0)
                .Select(x => used[x.i])) <= 2);
            model.Add(methods <= (best.Methods + 1) / 2);
            var restricted = Solve(Math.Min(seconds * .48, 18), false, 11, clearHints: true);
            if (restricted is { } r && r.Status is CpSolverStatus.Feasible or CpSolverStatus.Optimal)
                Receive(r.Solver.Value, false);
            int extra = patterns.Count + patterns.Count(p => p.Max < 2) + 2;
            while (extra-- > 0) model.Model.Constraints.RemoveAt(model.Model.Constraints.Count - 1);
            SetHint(bestPatterns);
        }
        var first = Solve(budget.RemainingSeconds * .80, optimize: true, 0);
        if (first is null) return 0;
        var (status, answer) = first.Value;
        if (status is CpSolverStatus.Optimal)
            Receive(answer.Value, true);
        else if (status == CpSolverStatus.Feasible)
            Receive(answer.Value, false);

        // Keep the cut-count target, not the bar-count tie break, when exploring remnants.
        model.Add(methods == best.Methods);
        model.ClearHints();
        model.Maximize(longRemnant);
        if (Solve(budget.RemainingSeconds * .35, false, 1) is { } longTail &&
            longTail.Status is CpSolverStatus.Feasible or CpSolverStatus.Optimal) Receive(longTail.Solver.Value, false);
        model.Minimize(longRemnant);
        if (Solve(budget.RemainingSeconds * .48, false, 2) is { } shortTail &&
            shortTail.Status is CpSolverStatus.Feasible or CpSolverStatus.Optimal) Receive(shortTail.Solver.Value, false);
        model.Minimize(tails);
        if (Solve(budget.RemainingSeconds * .90, false, 3) is { } fewerTails &&
            fewerTails.Status is CpSolverStatus.Feasible or CpSolverStatus.Optimal) Receive(fewerTails.Solver.Value, false);
        return 0;

        void SetHint(IEnumerable<CandidatePattern> plan)
        {
            model.ClearHints();
            var byPattern = plan.ToDictionary(p => (p.Stock10, string.Join(',',
                rows.Select(r => p.Cuts.FirstOrDefault(c => c.Length10 == r.Length10).Quantity))), p => p.Repeat);
            for (int i = 0; i < patterns.Count; i++)
            {
                var p = patterns[i];
                long n = byPattern.GetValueOrDefault((p.Stock, string.Join(',', p.Counts)));
                model.AddHint(counts[i], n);
                model.AddHint(used[i], n > 0 ? 1L : 0L);
            }
        }

        (CpSolverStatus Status, CpSolver Solver)? Solve(double time, bool optimize, int number, bool clearHints = false)
        {
            if (time <= .02) return null;
            if (clearHints) model.ClearHints();
            var solver = new CpSolver
            {
                StringParameters = FormattableString.Invariant(
                    $"max_time_in_seconds:{time:R} num_workers:{budget.Options.Threads} random_seed:{29 + 11 * request.Production!.Round + number} absolute_gap_limit:0 relative_gap_limit:0")
            };
            using var step = new Callback(v => Receive(v, false));
            var status = solver.Solve(model, step);
            if (step.Failure != null) throw new InvalidDataException("切法候选提取失败。", step.Failure);
            if (status == CpSolverStatus.ModelInvalid || optimize && status == CpSolverStatus.Infeasible)
                throw new InvalidDataException("固定总长切法模型与已验方案不符。");
            return (status, solver);
        }

        void Receive(Func<IntVar, long> value, bool proven)
        {
            List<CandidatePattern> result = [];
            long usedBars = 0;
            for (int i = 0; i < patterns.Count; i++)
            {
                long n = value(counts[i]);
                if (n == 0) continue;
                var p = patterns[i];
                result.Add(new(input.Material, p.Stock, [.. rows.Select((r, j) =>
                    new Cut(r.Length10, p.Counts[j])).Where(c => c.Quantity > 0)], n, p.Waste));
                usedBars += n;
            }
            SendPlan(result, usedBars, proven);
        }

        void SendPlan(IReadOnlyCollection<CandidatePattern> result, long usedBars, bool proven)
        {
            var pair = (result.Count, usedBars);
            if (pair.Item1 > best.Methods) return;
            if (pair.CompareTo(best) < 0)
            {
                best = pair;
                bestPatterns = [..result];
            }
            var candidate = new Candidate(input.Id, input.Material, [.. result]);
            publish(new(request.JobId, candidate, Refinement.Patterns, proven));
        }
    }

    private sealed class Callback(Action<Func<IntVar,long>> pass) : CpSolverSolutionCallback
    {
        internal Exception? Failure { get; private set; }
        public override void OnSolutionCallback()
        {
            try { pass(Value); }
            catch (Exception ex) { Failure = ex; StopSearch(); }
        }
    }
}
