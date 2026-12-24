using CuttingOptimizer.Core;
using Google.OrTools.Sat;

namespace CuttingOptimizer.Worker;

// CP-SAT 只找候选。即使完整模型返回 Infeasible 或 Optimal，也不向接收端发送证明。
internal static class RefinementSearch
{
    internal const int PatternTypeLimit = 64;
    private enum Goal { FewerBars, LessStock, FewerTails, SmallerPeak, LongerTail, FewerPatterns, SameSize }

    internal static Refinement Refine(SolveSession session, SolveBudget budget, Action<SolveUpdate> publish)
    {
        var production = session.Request.Production;
        bool extras = production?.Kind == PlanSearch.Extras;
        if (!extras && session.TryExactRefinement(c => publish(new(session.Request.JobId, c, Refinement.Exact)),
            includeEqual: production is not null)) return Refinement.Exact;
        var initial = session.Best!;
        var input = initial.Input;
        bool lengthFirst = session.Request.LengthFirst;
        long offset = session.Request.StockOffset10;
        // B 可能需要更多根。按已验总长和最短实际定尺限制根数。
        long upper = lengthFirst && !extras
            ? Math.Min(input.PieceCount, session.Consumption(initial) / (input.Stocks10.Min() - offset))
            : initial.Totals.Bars;
        // 固定总用料与根数时，任一根余料最多等于该方案的总余料。
        // 先剔除理论上放不进同指标方案的模式，让工法种数模型优先使用有效容量。
        var pool = Patterns(input, extras ? initial.Totals.Waste10 : null);
        if (pool is null && (upper > 96 || upper * (input.Demands.Length + (long)input.Stocks10.Length) > 4096))
            return Refinement.SizeLimit;

        var method = pool == null ? Refinement.ByBar : Refinement.Patterns;
        Goal[] goals = extras ? [Goal.FewerPatterns, Goal.FewerTails, Goal.LongerTail, Goal.SameSize] :
            production != null && input.Stocks10.Length == 1 ? [lengthFirst ? Goal.LessStock : Goal.FewerBars] :
            lengthFirst ? [Goal.LessStock, Goal.FewerBars] : production != null ? [Goal.FewerBars, Goal.LessStock] :
            [Goal.FewerBars, Goal.LessStock, Goal.FewerTails, Goal.SmallerPeak, Goal.LongerTail, Goal.FewerPatterns];
        if (extras && production?.Round > 0) Array.Reverse(goals);
        for (int goalIndex = 0; goalIndex < goals.Length; goalIndex++)
        {
            var goal = goals[goalIndex];
            if (budget.RemainingSeconds <= 0) break;
            var best = session.Best!;
            var bounds = lengthFirst ? null : session.Assess(best);
            if (goal == Goal.FewerBars && bounds?.BarsProven == true) continue;
            if (goal == Goal.LessStock && bounds?.WasteGap10 == 0) continue;
            if (goal is Goal.SmallerPeak or Goal.FewerTails && best.Totals.Waste10 == 0) continue;
            if (goal == Goal.FewerPatterns && (pool is null || best.Totals.PatternCount == 1)) continue;
            if (extras && (goal == Goal.LongerTail && best.Totals.Waste10 == 0 ||
                goal == Goal.SameSize && best.Patterns.All(p => p.Cuts.Length == 1))) continue;

            var model = new CpModel();
            var hint = production is null ? null : best;
            var vars = pool is null ? ByBar(model, input, lengthFirst && !extras ? upper : best.Totals.Bars,
                goal == Goal.SameSize, hint) : ByPattern(model, input, pool, hint);
            var bars = LinearExpr.Sum(vars.Count);
            var stock = LinearExpr.Sum(vars.Length);
            if (extras)
            {
                model.Add(bars == best.Totals.Bars);
                model.Add(stock == best.Totals.Stock10);
                if (goal == Goal.FewerTails) model.Minimize(LinearExpr.Sum(vars.Tails));
                else if (goal == Goal.FewerPatterns) model.Minimize(LinearExpr.Sum(vars.Present));
                else if (goal == Goal.SameSize) model.Minimize(LinearExpr.Sum(vars.Mixed));
                else
                {
                    var peak = model.NewIntVar(0, input.Stocks10.Max(), "longest_tail");
                    model.AddMaxEquality(peak, vars.Peak);
                    model.Maximize(peak);
                }
            }
            else if (lengthFirst)
            {
                var actual = stock - offset * bars;
                if (goal == Goal.LessStock)
                {
                    model.Add(actual < session.Consumption(best));
                    model.Minimize(actual);
                }
                else
                {
                    model.Add(actual == session.Consumption(best));
                    model.Add(bars < best.Totals.Bars);
                    model.Minimize(bars);
                }
            }
            else if (goal == Goal.FewerBars)
            {
                model.Add(bars >= bounds!.BarLowerBound);
                model.Add(bars < best.Totals.Bars);
                model.Minimize(bars);
            }
            else
            {
                // 只在当前已验根数下探索偏好，不把暂定根数当成全局结论。
                model.Add(bars == best.Totals.Bars);
                switch (goal)
                {
                    case Goal.LessStock:
                        model.Add(stock >= input.Product10 + bounds!.WasteLowerBound10);
                        model.Add(stock < best.Totals.Stock10);
                        model.Minimize(stock);
                        break;
                    case Goal.FewerTails:
                        model.Minimize(LinearExpr.Sum(vars.Tails));
                        break;
                    case Goal.FewerPatterns:
                        model.Minimize(LinearExpr.Sum(vars.Present));
                        break;
                    default:
                        var peak = model.NewIntVar(0, input.Stocks10.Max(), "peak");
                        model.AddMaxEquality(peak, vars.Peak);
                        if (goal == Goal.SmallerPeak) model.Minimize(peak);
                        else model.Maximize(peak);
                        break;
                }
            }

            double seconds = production is null ? budget.RefinementSeconds :
                budget.RemainingSeconds * 0.92 / (goals.Length - goalIndex);
            // 工法种数涉及整数开关，多给一个短机会；其他目标继续共享整次预算。
            if (extras && goal == Goal.FewerPatterns && goalIndex == 0)
                seconds = budget.RemainingSeconds * 0.44;
            if (production != null && budget.Options.Mode != SolveMode.Extreme)
                seconds = Math.Min(seconds, extras ? (goal == Goal.FewerPatterns ? 1.15 : 0.5) : 2.0);
            if (seconds <= 0) break;
            string time = double.IsFinite(seconds) ? FormattableString.Invariant($"max_time_in_seconds:{seconds:R} ") : "";
            string diversify = production is null ? "" : $" random_seed:{1 + production.Round * 17 + (lengthFirst ? 7 : 0)}";
            var solver = new CpSolver { StringParameters = time +
                $"num_workers:{budget.Options.Threads} absolute_gap_limit:0 relative_gap_limit:0" + diversify };
            void Receive(Func<IntVar, long> value)
            {
                var candidate = new Candidate(input.Id, input.Material, [.. vars.Extract(value)]);
                var update = new SolveUpdate(session.Request.JobId, candidate, method);
                if (session.Accept(update) || production != null) publish(update);
            }
            using var callback = new Solutions(Receive);
            var status = solver.Solve(model, callback);
            if (callback.Failure != null) throw new InvalidDataException("中间候选校验失败。", callback.Failure);
            if (status == CpSolverStatus.ModelInvalid) throw new InvalidDataException("CP-SAT 模型无效。");
            if (status is CpSolverStatus.Feasible or CpSolverStatus.Optimal) Receive(solver.Value);
        }
        return method;
    }

    // 不让托管异常越过原生回调边界。只向宿主发送已通过校验的变更。
    private sealed class Solutions(Action<Func<IntVar, long>> receive) : CpSolverSolutionCallback
    {
        internal Exception? Failure { get; private set; }

        public override void OnSolutionCallback()
        {
            try { receive(Value); }
            catch (Exception ex)
            {
                Failure = ex;
                StopSearch();
            }
        }
    }

    private sealed class Variables
    {
        public List<LinearExpr> Count { get; } = [];
        public List<LinearExpr> Length { get; } = [];
        public List<LinearExpr> Tails { get; } = [];
        public List<LinearExpr> Peak { get; } = [];
        public List<LinearExpr> Mixed { get; } = [];
        public List<BoolVar> Present { get; } = [];
        public required Func<Func<IntVar, long>, IEnumerable<CandidatePattern>> Extract { get; init; }
    }

    // 只保留完整模式表。超预算时丢弃全部已枚举前缀，按根建模或停止深化。
    private sealed record Pattern(long[] Amounts, long Stock, long Waste, long Limit);
    private static List<Pattern>? Patterns(InputSnapshot input, long? maximumWaste)
    {
        var rows = input.Demands;
        if (rows.Length > PatternTypeLimit || (Int128)input.PieceCount * input.Stocks10.Max() * 2048 > long.MaxValue / 4)
            return null;
        var stocks = input.Stocks10.Order().ToArray();
        long[] amounts = new long[rows.Length];
        List<Pattern> pool = [];
        int visits = 0;
        bool Visit(int i, long load, long limit)
        {
            if (++visits > 60000) return false;
            if (i == rows.Length)
            {
                if (load == 0) return true;
                int pos = Array.BinarySearch(stocks, load);
                long stock = stocks[pos >= 0 ? pos : ~pos];
                long waste = stock - load;
                if (maximumWaste is { } bound && waste > bound) return true;
                if (pool.Count >= 2048) return false;
                pool.Add(new([.. amounts], stock, waste, limit));
                return true;
            }
            var row = rows[i];
            long max = Math.Min(row.Quantity, (stocks[^1] - load) / row.Length10);
            for (long n = 0; n <= max; n++)
            {
                amounts[i] = n;
                long nextLimit = n == 0 ? limit : Math.Min(limit, row.Quantity / n);
                if (!Visit(i + 1, load + row.Length10 * n, nextLimit)) return false;
            }
            return true;
        }
        return Visit(0, 0, input.PieceCount) ? pool : null;
    }

    private static Variables ByPattern(CpModel model, InputSnapshot input, List<Pattern> pool, VerifiedPlan? hint)
    {
        var seeds = hint?.Patterns.ToDictionary(p => (p.Stock10, string.Join(',',
            input.Demands.Select(r => p.Cuts.FirstOrDefault(c => c.Length10 == r.Length10).Quantity))), p => p.Repeat);
        var counts = pool.Select(p => model.NewIntVar(0, p.Limit, "")).ToArray();
        var vars = new Variables { Extract = Extract };
        for (int i = 0; i < input.Demands.Length; i++)
            model.Add(LinearExpr.WeightedSum(counts, pool.Select(p => p.Amounts[i])) == input.Demands[i].Quantity);
        for (int i = 0; i < pool.Count; i++)
        {
            var p = pool[i];
            if (seeds != null && seeds.TryGetValue((p.Stock, string.Join(',', p.Amounts)), out long repeat))
                model.AddHint(counts[i], repeat);
            var present = model.NewBoolVar("");
            model.Add(counts[i] <= p.Limit * present);
            model.Add(counts[i] >= present);
            vars.Present.Add(present);
            vars.Count.Add(counts[i]);
            vars.Length.Add(p.Stock * counts[i]);
            if (p.Waste > 0) vars.Tails.Add(counts[i]);
            if (p.Amounts.Count(n => n > 0) > 1) vars.Mixed.Add(counts[i]);
            vars.Peak.Add(p.Waste * present);
        }
        return vars;

        IEnumerable<CandidatePattern> Extract(Func<IntVar, long> value)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                long repeat = value(counts[i]);
                if (repeat == 0) continue;
                var p = pool[i];
                yield return new(input.Material, p.Stock, [.. input.Demands.Select((row, j) =>
                    new Cut(row.Length10, p.Amounts[j])).Where(c => c.Quantity > 0)], repeat, p.Waste);
            }
        }
    }

    private static Variables ByBar(CpModel model, InputSnapshot input, long upper, bool mix, VerifiedPlan? hint)
    {
        var rows = input.Demands;
        var stocks = input.Stocks10.Order().ToArray();
        List<IntVar[]> counts = [];
        List<BoolVar[]> selections = [];
        var hintRows = hint?.Patterns.OrderByDescending(p => p.Stock10).ToArray() ?? [];
        int hintIndex = 0;
        long hinted = 0;
        var vars = new Variables { Extract = Extract };
        for (int b = 0; b < upper; b++)
        {
            var q = rows.Select(r => model.NewIntVar(0, Math.Min(r.Quantity, stocks[^1] / r.Length10), "")).ToArray();
            counts.Add(q);
            var pick = stocks.Select(_ => model.NewBoolVar("")).ToArray();
            selections.Add(pick);
            if (hintIndex < hintRows.Length)
            {
                var bar = hintRows[hintIndex];
                for (int k = 0; k < q.Length; k++)
                    model.AddHint(q[k], bar.Cuts.FirstOrDefault(c => c.Length10 == rows[k].Length10).Quantity);
                for (int k = 0; k < pick.Length; k++) model.AddHint(pick[k], stocks[k] == bar.Stock10 ? 1L : 0L);
                if (++hinted == bar.Repeat) { hintIndex++; hinted = 0; }
            }
            if (mix)
            {
                var present = q.Select((v, i) =>
                {
                    var nonzero = model.NewBoolVar("");
                    model.Add(v >= 1).OnlyEnforceIf(nonzero);
                    model.Add(v == 0).OnlyEnforceIf(nonzero.Not());
                    return nonzero;
                }).ToArray();
                var mixed = model.NewBoolVar("");
                model.Add(LinearExpr.Sum(present) >= 2).OnlyEnforceIf(mixed);
                model.Add(LinearExpr.Sum(present) <= 1).OnlyEnforceIf(mixed.Not());
                vars.Mixed.Add(mixed);
            }
            var used = model.NewBoolVar("");
            var tail = model.NewBoolVar("");
            var length = LinearExpr.WeightedSum(pick, stocks);
            var load = LinearExpr.WeightedSum(q, rows.Select(r => r.Length10));
            model.Add(LinearExpr.Sum(pick) == used);
            model.Add(load >= used);
            model.Add(load <= length);
            // 强制选最短可用定尺，避免制造长余料。按定尺排序消除根置换。
            for (int i = 1; i < stocks.Length; i++)
                model.Add(load > stocks[i - 1]).OnlyEnforceIf(pick[i]);
            if (b > 0) model.Add(length <= vars.Length[b - 1]);
            model.Add(length - load >= tail);
            model.Add(length - load <= stocks[^1] * tail);
            vars.Count.Add(used);
            vars.Length.Add(length);
            vars.Tails.Add(tail);
            vars.Peak.Add(length - load);
        }
        for (int i = 0; i < rows.Length; i++)
            model.Add(LinearExpr.Sum(counts.Select(q => q[i])) == rows[i].Quantity);
        return vars;

        IEnumerable<CandidatePattern> Extract(Func<IntVar, long> value)
        {
            for (int b = 0; b < counts.Count; b++)
            {
                int selected = Array.FindIndex(selections[b], flag => value(flag) == 1);
                if (selected < 0) continue;
                long stock = stocks[selected];
                yield return new(input.Material, stock, [.. rows.Select((row, i) =>
                    new Cut(row.Length10, value(counts[b][i]))).Where(c => c.Quantity > 0)]);
            }
        }
    }
}
