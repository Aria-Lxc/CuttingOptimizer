using System.Diagnostics;
using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using CuttingOptimizer.Core;
using static CuttingOptimizer.Core.InputNumbers;

internal static partial class Program
{
    private static async Task<int> FinalPhase1(string worker)
    {
        Run("方案池：去重、真实优势、五种上限、替换和核心更新", PortfolioRules);
        Run("无有效新解：首解、接受、重复不重置、关闭和自定义", ClockRules);

        var settings = new SolveOptions(SolveMode.Precise, 15000, 2, 512);
        var single = new OrderSpec("同定尺多切法", [60000], [new(1, 10000, 6), new(2, 20000, 3), new(3, 30000, 2)], 0, false, settings);
        var one = await new ProductionRun(single).RunAsync(worker);
        CheckReport(one, 1);
        var alternatives = one.Report!.Groups.Single().Offers;
        Equal(true, alternatives.Length > 1);
        Equal(true, alternatives.Any(a => a.Profile.SingleSizeBars > 0));
        Equal(true, alternatives.Any(a => a.Profile.Methods < 3));

        var split = single with { Stocks10 = [40000, 90000], Demands = [new(1, 40000, 2)] };
        var conflict = await new ProductionRun(split).RunAsync(worker);
        CheckReport(conflict, 2);
        Equal(true, conflict.Report!.Timeline.Events.Any(e => e.Kind == SearchEventKind.Grouping && e.Detail.Contains("合并")));
        Equal(true, conflict.Report!.Timeline.Events.Any(e => e.Kind == SearchEventKind.Grouping && e.Detail.Contains("恢复分开")));
        Equal(90000L, conflict.Plans[0].Plan.Totals.Stock10);
        Equal(80000L, conflict.Plans[1].Plan.Totals.Stock10);
        Equal(1L, conflict.Plans[0].Plan.Totals.Bars);
        Equal(2L, conflict.Plans[1].Plan.Totals.Bars);

        var merged = single with { Stocks10 = [60000, 66000],
            Demands = [new(1, 33000, 1), new(2, 31000, 1), new(3, 30000, 1), new(4, 27000, 1), new(5, 5000, 1)] };
        var together = await new ProductionRun(merged).RunAsync(worker);
        CheckReport(together, 1);
        Equal(GoalGroup.Combined, together.Report!.Groups[0].Goal);
        Equal(true, together.Plans.All(p => p.Proof.Secondary));
        Equal(126000L, together.Plans[0].Plan.Totals.Stock10);

        foreach (long slot in new[] { 0L, 30, 50 })
        foreach (bool between in new[] { true, false })
        {
            var order = single with { Stocks10 = [60000, 66000, 80000], Kerf10 = slot, Between = between,
                Demands = [new(1, 19000, 2), new(2, 23950, 3), new(3, 11970, 4)] };
            var run = await new ProductionRun(order).RunAsync(worker);
            CheckReport(run, run.Comparison is { Saved10: 0, ExtraBars: 0 } ? 1 : 2);
            foreach (var o in run.Report!.Groups.SelectMany(g => g.Offers))
            {
                long bars = o.Plan.Totals.Bars;
                Equal(slot * (9 - (between ? bars : 0)), o.Plan.Totals.KerfLoss10);
            }
        }

        string fixture = Environment.ProcessPath!;
        var waitOrder = new OrderSpec("auto", [60, 100], [new(1, 30, 6)], 0, false,
            new(SolveMode.Extreme, 0, 1, 256));
        var auto = new ProductionRun(waitOrder, TimeProvider.System, TimeSpan.FromMilliseconds(450));
        var stopped = await auto.RunAsync(fixture).WaitAsync(TimeSpan.FromSeconds(12));
        Equal(StopReason.AutoStop, auto.LastResult!.Reason);
        Equal(true, stopped.Report!.Timeline.LastAccepted.HasValue);
        Equal(true, stopped.Report.Timeline.Elapsed < TimeSpan.FromSeconds(5));
        Equal(2, stopped.Plans.Length);
        Equal(true, stopped.Successful);
        Console.WriteLine($"PASS 实际后台重复候选不重置：{stopped.Report.Timeline.Elapsed.TotalMilliseconds:F0}ms 自动停止");

        var early = new ProductionRun(waitOrder with { Material = "idle", Settings = new(SolveMode.Extreme, 750, 1, 256) },
            TimeProvider.System, TimeSpan.FromMilliseconds(100));
        var absent = await early.RunAsync(fixture).WaitAsync(TimeSpan.FromSeconds(6));
        Equal(StopReason.TimeLimit, early.LastResult!.Reason);
        Equal(false, absent.Report!.Timeline.FirstFeasible.HasValue);
        Equal(0, absent.Plans.Length);

        var disabled = new ProductionRun(waitOrder with { Extreme = new(null), Settings = new(SolveMode.Extreme, 950, 1, 256) });
        Equal(null, disabled.InactivityLimit);
        var limited = await disabled.RunAsync(fixture).WaitAsync(TimeSpan.FromSeconds(6));
        Console.WriteLine($"950ms probe firstMs={limited.Report?.Timeline.FirstFeasible?.TotalMilliseconds:F0} elapsedMs={disabled.Elapsed.TotalMilliseconds:F0} plans={limited.Plans.Length}");
        Equal(StopReason.TimeLimit, disabled.LastResult!.Reason);
        Equal(true, limited.Successful);
        Equal(true, limited.Report!.Timeline.LastAccepted.HasValue);

        var marker = Path.Combine(Path.GetTempPath(), "final-phase1-" + Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable("CUT_TEST_MARKER", marker);
            var manual = new ProductionRun(waitOrder with { Material = "stop", Extreme = new(null) });
            var paused = await manual.RunAsync(fixture, (_, _) => manual.Stop()).WaitAsync(TimeSpan.FromSeconds(8));
            Equal(StopReason.Stopped, manual.LastResult!.Reason);
            Equal(true, paused.Successful);
            Equal(false, Alive(int.Parse(File.ReadAllLines(marker)[0])));
        }
        finally { Environment.SetEnvironmentVariable("CUT_TEST_MARKER", null); File.Delete(marker); }

        var invalid = new ProductionRun(waitOrder with { Material = "invalid", Settings = new(SolveMode.Precise, 8000, 1, 256) });
        var safe = await invalid.RunAsync(fixture);
        Equal(StopReason.Failed, invalid.LastResult!.Reason);
        Equal(2, safe.Plans.Length);
        Equal(false, safe.Successful);
        Equal(false, safe.Plans.Any(o => o.Plan.Totals.Pieces != 6));
        Console.WriteLine($"PASS FinalPhase1 core checks={checks} rejected={rejected}");
        return 0;
    }

    private static void PortfolioRules()
    {
        var order = new OrderSpec("方案池受控测试", [60000], [new(1, 10000, 6), new(2, 20000, 3), new(3, 30000, 2)],
            0, false, new());
        var pure = order.Verify([new(60000, [new(10000, 6)], 1, 0),
            new(60000, [new(20000, 3)], 1, 0), new(60000, [new(30000, 2)], 1, 0)]);
        var reordered = order.Verify([.. pure.Patterns.Reverse()]);
        Equal(SearchOffer.KeyFor(pure), SearchOffer.KeyFor(reordered));
        var split = order.Verify([new(60000, [new(10000, 6)], 1, 0),
            new(60000, [new(20000, 3)], 1, 0), new(60000, [new(30000, 1), new(30000, 1)], 1, 0)]);
        Equal(SearchOffer.KeyFor(pure), SearchOffer.KeyFor(split));
        var pool = new SearchPortfolio(false);
        // 此用例注入受控指标，仅验证排序/替换；正式候选指标在 CheckReport 中独立复验。
        SearchPortfolio.Entry E(int id, PlanProfile p) => new(pure, id.ToString(), p, TimeSpan.FromSeconds(id));
        var baseline = new PlanProfile(10, 0, 10, 50, 0, 30);
        Equal(SearchPortfolio.Change.Core, pool.Consider(E(0, baseline)));
        Equal(SearchPortfolio.Change.None, pool.Consider(E(9, baseline)));
        var a = E(1, new(8, 0, 10, 50, 0, 30));
        Equal(SearchPortfolio.Change.Alternative, pool.Consider(a));
        Equal(SearchPortfolio.Change.Alternative, pool.Consider(E(2, new(10, 2, 8, 80, 0, 30))));
        Equal(SearchPortfolio.Change.Alternative, pool.Consider(E(3, new(10, 0, 10, 50, 3, 26))));
        Equal(SearchPortfolio.Change.Alternative, pool.Consider(E(4, new(9, 1, 9, 70, 1, 29))));
        Equal(5, pool.Count);
        Equal("0", pool.Default!.Key);
        Equal(SearchPortfolio.Change.Alternative, pool.Consider(E(5, new(7, 0, 10, 55, 0, 30))));
        Equal(5, pool.Count);
        Equal(SearchPortfolio.Change.None, pool.Consider(a));
        Equal(true, pool.Offers()[1].Note.Contains("少 3 种切法"));
        var bulky = order.Verify([new(60000, [new(10000, 1)], 6, 50000),
            new(60000, [new(20000, 1)], 3, 40000), new(60000, [new(30000, 1)], 2, 30000)]);
        Equal(SearchPortfolio.Change.None, pool.Consider(new(bulky, "worse", PlanProfile.Measure(bulky), TimeSpan.Zero)));
        var reset = new SearchPortfolio(false);
        Reset(reset, bulky);
        Equal(SearchPortfolio.Change.Core, reset.Consider(new(pure, "new", PlanProfile.Measure(pure), TimeSpan.FromSeconds(3))));
        Equal(1, reset.Count);

        static void Reset(SearchPortfolio x, VerifiedPlan candidate) =>
            Equal(SearchPortfolio.Change.Core, x.Consider(new(candidate, "old", PlanProfile.Measure(candidate), TimeSpan.Zero)));
    }

    private static void ClockRules()
    {
        var gate = new Stagnation(TimeSpan.FromMinutes(30));
        Equal(false, gate.Reached(TimeSpan.FromHours(2)));
        gate.Accept(TimeSpan.FromMinutes(1));
        Equal(false, gate.Reached(TimeSpan.FromMinutes(30)));
        gate.Accept(TimeSpan.FromMinutes(20));
        Equal(false, gate.Reached(TimeSpan.FromMinutes(49)));
        Equal(true, gate.Reached(TimeSpan.FromMinutes(50)));
        var disabled = new Stagnation(null);
        disabled.Accept(TimeSpan.FromMinutes(1));
        Equal(false, disabled.Reached(TimeSpan.FromDays(7)));
        Equal(TimeSpan.FromMinutes(120), new ExtremeSearch(120).Interval);
        Reject<InputException>(() => _ = new ExtremeSearch(0).Interval);
    }

    private static void CheckReport(Calculation run, int groups)
    {
        if (!run.Successful)
            throw new Exception(run.Report?.Timeline.Detail ?? "无寻优报告");
        var report = run.Report!;
        Equal(groups, report.Groups.Length);
        Equal(true, report.Timeline.FirstFeasible.HasValue);
        Equal(true, report.Timeline.LastAccepted >= report.Timeline.FirstFeasible);
        Equal(true, report.Timeline.Events.Select(e => e.At).SequenceEqual(report.Timeline.Events.Select(e => e.At).Order()));
        foreach (var g in report.Groups)
        {
            Equal(true, g.Offers.Length is >= 1 and <= 5);
            Equal(g.Offers.Length, g.Offers.Select(a => a.Key).Distinct().Count());
            foreach (var o in g.Offers)
            {
                var core = g.Offers[0].Plan.Totals;
                Equal((core.Stock10, core.Utilization), (o.Plan.Totals.Stock10, o.Plan.Totals.Utilization));
                if(g.Goal == GoalGroup.MinimumMethods) Equal(core.PatternCount, o.Plan.Totals.PatternCount);
                else Equal(core.Bars, o.Plan.Totals.Bars);
                var physical = run.Order.Verify(o.Plan.Patterns, o.Plan.Totals);
                Equal(physical.Totals, o.Plan.Totals);
                Equal(o.Profile, PlanProfile.Measure(physical));
                var made = o.Plan.Patterns.SelectMany(p => p.Cuts.Select(c => (c.Length10, Count: c.Quantity * p.Repeat)))
                    .GroupBy(x => x.Length10).ToDictionary(x => x.Key, x => x.Sum(c => c.Count));
                Equal(run.Order.Demands.Length, made.Count);
                foreach (var row in run.Order.Demands) Equal(row.Quantity, made[row.Length10]);
                foreach (var p in physical.Patterns)
                    Equal(p.Stock10 - p.Cuts.Sum(c => c.Length10 * c.Quantity) -
                        run.Order.Kerf10 * (p.Cuts.Sum(c => c.Quantity) - (run.Order.Between ? 1 : 0)), p.Waste10);
            }
        }
    }

    private static OrderSpec ShopCase(bool dual, SolveOptions s)
    {
        // 2026-12-14 原始的 228 件模拟工程用户对比清单；不在产品求解器内做特殊处理。
        (long Size, long Count)[] cuts = [(600,22),(900,16),(1000,6),(1170,8),(1200,56),(1350,10),
            (1470,8),(1500,66),(1800,24),(2100,8),(2400,4)];
        return new("原始228件模拟工程", dual ? [60000, 66000] : [60000],
            [.. cuts.Select((c, i) => new DemandRow(i + 1, c.Size * 10, c.Count))], 0, false, s);
    }

    private static async Task<int> BenchmarkFinal(string worker, string scenario, int seconds)
    {
        bool dual = scenario != "single";
        bool extreme = scenario is "extreme" or "stability" or "target-endurance";
        var options = new SolveOptions(extreme ? SolveMode.Extreme : SolveMode.Precise, seconds == 0 ? 0 : seconds * 1000, 4, 1024);
        var order = ShopCase(dual, options);
        if (scenario is "stability" or "target-endurance")
        {
            var rng = new Random(417);
            var batch = new BatchInput("合成万件长时");
            foreach (var st in order.Stocks10) batch.AddStock(FormatLength10(st));
            for (int i = 0; i < 150; i++) batch.AddDemand(FormatLength10(rng.Next(6000, 37500)), (i < 100 ? 67 : 66).ToString());
            order = new(batch.Material, [.. batch.Stocks10], [.. batch.Demands], 0, false, options, new(null));
        }
        var job = new ProductionRun(order, preferYield: scenario=="target-endurance");
        using var observed = new CancellationTokenSource();
        var measuring = Task.Run(async () =>
        {
            long previous = -1;
            int tick = 0;
            while (!observed.IsCancellationRequested)
            {
                var latest = job.Latest;
                if (latest?.Report is { } report && (report.Revision != previous || tick % 10 == 0))
                {
                    previous = report.Revision;
                    long working = 0, cpu = 0;
                    int alive = 0;
                    string folder = Path.GetDirectoryName(worker)!;
                    foreach (string name in new[] { "CuttingOptimizer.Worker", "packingsolver_onedimensional" })
                    foreach (var process in Process.GetProcessesByName(name))
                    {
                        using (process)
                        try
                        {
                            if (process.MainModule?.FileName.StartsWith(folder + Path.DirectorySeparatorChar,
                                StringComparison.OrdinalIgnoreCase) != true) continue;
                            alive++;
                            working += process.WorkingSet64;
                            cpu += (long)process.TotalProcessorTime.TotalMilliseconds;
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    }
                    Console.WriteLine($"SNAPSHOT elapsedMs={job.Elapsed.TotalMilliseconds:F0} offers={report.Groups.Sum(x => x.Offers.Length)} " +
                        $"hostMiB={Environment.WorkingSet / 1048576} nativeMiB={working / 1048576} runningProcesses={alive} activeCpuMs={cpu}");
                }
                tick++;
                await Task.Delay(1000);
            }
        });
        try
        {
            var result = await job.RunAsync(worker);
            if (result.Plans.IsEmpty) throw new Exception(job.LastResult!.Detail);
            CheckReport(result, result.Report!.Groups.Length);
            foreach (var item in result.Plans)
            {
                var t = item.Plan.Totals;
                Console.WriteLine($"RESULT {scenario} {(item.LengthFirst ? "B" : "A")} bars={t.Bars} stock10={t.Stock10} product10={t.Product10} waste10={t.Waste10} utilization={t.Utilization:P6} proof={item.Proof.Primary}/{item.Proof.Secondary}");
            }
            foreach (var g in result.Report.Groups)
            foreach (var o in g.Offers)
                Console.WriteLine($"OFFER {g.Goal} {o.Name} atMs={o.FoundAt!.Value.TotalMilliseconds:F0} methods={o.Profile.Methods} wasteBars={o.Profile.WasteBars} longestWaste10={o.Profile.LongestWaste10} singleSizeBars={o.Profile.SingleSizeBars}");
            foreach (var e in result.Report.Timeline.Events)
                Console.WriteLine($"EVENT {e.At.TotalMilliseconds:F0}ms {e.Kind} {e.Goal} {e.Detail}");
            Console.WriteLine($"STOP {job.LastResult!.Reason} elapsedMs={job.LastResult.Elapsed.TotalMilliseconds:F0} workerPeakMiB={job.LastResult.PeakMemoryBytes / 1048576.0:F1} checks={checks}");
            string workRoot = Path.GetDirectoryName(worker)!;
            foreach (string name in new[] { "CuttingOptimizer.Worker", "packingsolver_onedimensional" })
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                try
                {
                    if (process.MainModule?.FileName.StartsWith(workRoot + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase) == true)
                        throw new IOException("求解进程未释放：" + process.Id);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            Console.WriteLine("PASS 仅本次候选包路径下无残留 Worker 或原生求解进程");
            return 0;
        }
        finally { observed.Cancel(); await measuring; }
    }

    // 通过已封存包中的原始 Core/Worker 执行，不重写旧版算法以制造有利对照。
    private static async Task<int> BenchmarkLegacy(string root, string scenario, int seconds)
    {
        var path = Path.GetFullPath(Path.Combine(root, "worker", "CuttingOptimizer.Core.dll"));
        var worker = Path.GetFullPath(Path.Combine(root, "worker", "CuttingOptimizer.Worker.exe"));
        var ctx = new AssemblyLoadContext("legacy-benchmark", isCollectible: true);
        var asm = ctx.LoadFromAssemblyPath(path);
        try
        {
            Type Old(string s) => asm.GetType("CuttingOptimizer.Core." + s, throwOnError: true)!;
            object Get(object o, string p) => o.GetType().GetProperty(p, BindingFlags.Public | BindingFlags.Instance)!.GetValue(o)!;
            bool dual = scenario != "single";
            var test = ShopCase(dual, new());
            var rowType = Old("DemandRow");
            var a = Array.CreateInstance(rowType, test.Demands.Length);
            for (int i = 0; i < a.Length; i++)
            {
                var r = test.Demands[i];
                a.SetValue(Activator.CreateInstance(rowType, r.Number, r.Length10, r.Quantity), i);
            }
            var fromArray = typeof(ImmutableArray).GetMethods().Single(m => m.Name == "CreateRange" &&
                m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1 && m.GetParameters() is [var p] &&
                p.ParameterType.IsGenericType && p.ParameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            var rows = fromArray.MakeGenericMethod(rowType).Invoke(null, [a]);
            var options = Old("SolveOptions").GetConstructors().Single(c => c.GetParameters().Length == 4)
                .Invoke([Enum.ToObject(Old("SolveMode"), (int)SolveMode.Precise), seconds * 1000, 4, 1024]);
            var order = Activator.CreateInstance(Old("OrderSpec"), test.Material, test.Stocks10, rows, 0L, false, options)!;
            var run = Activator.CreateInstance(Old("ProductionRun"), order)!;
            var start = Stopwatch.StartNew();
            var task = (Task)run.GetType().GetMethod("RunAsync")!.Invoke(run, [worker, null])!;
            await task;
            double elapsed = start.Elapsed.TotalMilliseconds;
            object result = Get(task, "Result");
            object last = Get(run, "LastResult");
            foreach (var item in (IEnumerable)Get(result, "Plans"))
            {
                var totals = Get(Get(item, "Plan"), "Totals");
                var proof = Get(item, "Proof");
                Console.WriteLine($"LEGACY {scenario} {((bool)Get(item, "LengthFirst") ? "B" : "A")} bars={Get(totals, "Bars")} " +
                    $"stock10={Get(totals, "Stock10")} product10={Get(totals, "Product10")} waste10={Get(totals, "Waste10")} " +
                    $"methods={Get(totals, "PatternCount")} proof={Get(proof, "Primary")}/{Get(proof, "Secondary")}");
            }
            Console.WriteLine($"LEGACY STOP {Get(last, "Reason")} elapsedMs={elapsed:F0} workerPeakMiB={(long)Get(last, "PeakMemoryBytes") / 1048576.0:F1}");
            return (bool)Get(result, "Successful") ? 0 : 2;
        }
        finally { ctx.Unload(); }
    }
}
