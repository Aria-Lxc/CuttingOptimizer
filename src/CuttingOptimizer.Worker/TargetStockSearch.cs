using System.Diagnostics;
using CuttingOptimizer.Core;
using Google.OrTools.Sat;

namespace CuttingOptimizer.Worker;

internal static class TargetStockSearch
{
    internal static int Run(SolveSession session, SolveBudget budget, Action<SolveUpdate> publish)
    {
        var request = session.Request;
        if (session.Best is null) return 4; // an independently verified upper solution is mandatory
        var input = session.Best.Input;
        long offset = request.StockOffset10;
        if (offset != 0) return 0; // between-pieces kerf uses the existing exact/fallback path
        var reachability = new StockReachability(input.Stocks10);
        if (reachability.FirstAtLeast(Math.Max(input.Product10, request.Production!.LowerBound10)) is not long first)
            return 0;
        long provenBound = first;
        long upper = session.Consumption(session.Best);
        int limit = 4;
        double remaining = budget.RemainingSeconds;
        int workLimit = Math.Min(25000, budget.Options.MemoryMiB * 80);
        var deadline = Stopwatch.GetTimestamp();
        var trace = new List<string>();
        long? barsProven = null;
        long? stockProven = null;

        for (long trial = first; trial <= upper && limit-- > 0 && remaining >= .14;)
        {
            double cap = Math.Min(remaining * .92, Math.Min(12, remaining * (limit == 3 ? .87 : .88)));
            var started = Stopwatch.GetTimestamp();
            long waste = trial - input.Product10;
            long maxBars = Math.Min(input.PieceCount, trial / input.Stocks10.Min());
            var generated = ExactStockPatterns.Enumerate(input, offset, waste, maxBars, cap * .42, workLimit);
            bool complete = generated.Complete;
            var patterns = generated.Rows;
            bool feasible = false, impossible = false, fixedBars = false;
            long stockLowerBars = reachability.BarLowerBound(trial);
            if (patterns.Count == 0)
                impossible = complete;
            else if ((Int128)input.PieceCount * input.Stocks10.Max() * patterns.Count <= long.MaxValue / 8)
            {
                long step = input.Demands.Select(r => r.Quantity).Aggregate(0L, StockReachability.Gcd);
                // If the demand and target both scale, solve their quotient as an optional seed.
                // The unsplit model remains necessary for general feasibility and proof.
                long scale = 1;
                for (int d = (int)Math.Min(8, step); d >= 2; d--)
                    if (step % d == 0 && trial % d == 0 && reachability.CanRepresent(trial / d))
                    { scale = d; break; }
                Report(FormattableString.Invariant($"{trial}:{patterns.Count}:{generated.Visits}:pool:{(complete ? "complete" : "limited")}"));
                if (scale != 1 && cap >= .30)
                {
                    long lower = reachability.BarLowerBound(trial / scale);
                    long average = Math.Max(1, waste / scale / Math.Max(1, lower));
                    foreach (long extra in new[] { average * 3, average * 7, waste / scale }.Distinct())
                    {
                        double left = Math.Max(0, cap * .72 - Stopwatch.GetElapsedTime(started).TotalSeconds);
                        if (left <= .08 || fixedBars) break;
                        Attempt(scale, Math.Min(left, cap * .25), extra, fixBars: true);
                    }
                }
                if (!fixedBars)
                {
                    var full = Attempt(1, Math.Max(0, cap - Stopwatch.GetElapsedTime(started).TotalSeconds));
                    impossible = complete && full == CpSolverStatus.Infeasible && !feasible;
                    fixedBars |= complete && full == CpSolverStatus.Optimal;
                }
            }

    
            CpSolverStatus? Attempt(long scale, double time, long? band = null, bool fixBars = false)
            {
                if (time <= .025) return null;
                var active = patterns.Where(p => p.Max >= scale && (!band.HasValue || p.Waste <= band.Value)).ToArray();
                if (active.Length == 0) return CpSolverStatus.Infeasible;
                var model = new CpModel();
                var counts = active.Select(p => model.NewIntVar(0, p.Max / scale, "")).ToArray();
                var bars = LinearExpr.Sum(counts);
                long target = trial / scale;
                model.Add(LinearExpr.WeightedSum(counts, active.Select(p => p.Stock)) == target);
                model.Add(LinearExpr.WeightedSum(counts, active.Select(p => p.Waste)) == waste / scale);
                for (int i = 0; i < input.Demands.Length; i++)
                    model.Add(LinearExpr.WeightedSum(counts, active.Select(p => p.Counts[i])) == input.Demands[i].Quantity / scale);
                long lower = reachability.BarLowerBound(target);
                model.Add(bars >= lower);
                model.Add(bars <= maxBars / scale);
                if (session.Consumption(session.Best!) == trial)
                    model.Add(bars <= session.Best!.Totals.Bars / scale);
                if (fixBars)
                {
                    model.Add(bars == lower);
                    if (input.Stocks10.Length == 2)
                    {
                        long hi = input.Stocks10.Max(), lo = input.Stocks10.Min();
                        long n = (long)(((Int128)hi * lower - target) / (hi - lo));
                        var shortBars = LinearExpr.Sum(counts.Where((_, i) => active[i].Stock == lo));
                        model.Add(shortBars == n);
                    }
                }
                else model.Minimize(bars);
                var solver = new CpSolver
                {
                    StringParameters = FormattableString.Invariant(
                        $"max_time_in_seconds:{time:R} num_workers:{budget.Options.Threads} cp_model_probing_level:0 random_seed:{37 + request.Production!.Round} absolute_gap_limit:0 relative_gap_limit:0")
                };
                using var callback = new CandidateCallback(Read);
                var status = solver.Solve(model, callback);
                if (callback.Failure is not null)
                    throw new InvalidDataException("Target-stock candidate failed validation.", callback.Failure);
                if (status == CpSolverStatus.ModelInvalid)
                    throw new InvalidDataException("Target-stock model is invalid.");
                if (status is CpSolverStatus.Optimal or CpSolverStatus.Feasible) Read(solver.Value);
                return status;
    
                void Read(Func<IntVar, long> value)
                {
                    var result = new List<CandidatePattern>();
                    long used = 0;
                    for (int i = 0; i < counts.Length; i++)
                    {
                        long n = value(counts[i]) * scale;
                        if (n <= 0) continue;
                        used += n;
                        var p = active[i];
                        result.Add(new(input.Material, p.Stock, [.. input.Demands.Select((r, j) =>
                            new Cut(r.Length10, p.Counts[j])).Where(c => c.Quantity > 0)], n, p.Waste));
                    }
                    var update = new SolveUpdate(request.JobId, new(input.Id, input.Material, [.. result]), Refinement.Patterns);
                    session.Accept(update);
                    feasible = true;
                    fixedBars |= used == stockLowerBars;
                    publish(update);
                }
            }

            string result = feasible ? fixedBars ? "feasible/min-bars" : "feasible" :
                impossible ? "infeasible" : complete ? "unknown" : "limited";
            trace.Add(FormattableString.Invariant($"{trial}:{patterns.Count}:{generated.Visits}:{result}:{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}ms"));
            if (feasible)
            {
                if (fixedBars && provenBound == trial)
                {
                    stockProven = trial;
                    barsProven = session.Best!.Totals.Bars;
                }
                break;
            }
            if (trial == long.MaxValue || reachability.FirstAtLeast(trial + 1) is not long next) break;
            if (impossible && trial == provenBound) provenBound = next;
            trial = next;
            remaining = budget.RemainingSeconds;
            if (Stopwatch.GetElapsedTime(deadline).TotalSeconds > 24) break;
        }
        if (trace.Count == 0) return 0;
        if (provenBound > session.Consumption(session.Best!))
            throw new InvalidDataException("Target model contradicted an independently verified plan.");
        Report(string.Join("; ", trace));
        return 0;

        void Report(string detail)
        {
            var best = session.Best!;
            var evidence = new TargetStockEvidence(provenBound, stockProven, barsProven, detail);
            publish(new(request.JobId, new(input.Id, input.Material, ProductionRun.ToPatterns(best)),
                Refinement.Patterns, TargetEvidence: evidence));
        }

    }

    private sealed class CandidateCallback(Action<Func<IntVar, long>> receive) : CpSolverSolutionCallback
    {
        internal Exception? Failure { get; private set; }
        public override void OnSolutionCallback()
        {
            try { receive(Value); }
            catch (Exception error) { Failure = error; StopSearch(); }
        }
    }
}
