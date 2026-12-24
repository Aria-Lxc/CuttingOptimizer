using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CuttingOptimizer.Core;

internal static partial class Program
{
    private static async Task<int> Stage4(string worker)
    {
        Run("调度参数", Scheduling);
        foreach (var mode in new[] { SolveMode.Precise, SolveMode.Quick, SolveMode.Extreme })
        {
            var s = new SolveSession(Order([60000, 100000], (30000, 6)));
            var result = await s.RunWithOptionsAsync(worker, new(mode)).WaitAsync(TimeSpan.FromSeconds(40));
            if (result.Reason != StopReason.Completed) Console.WriteLine(result.Detail);
            Equal(StopReason.Completed, result.Reason);
            Equal(2L, s.Best!.Totals.Bars);
            Equal(true, s.Assess(s.Best).AverageProven);
            Equal(true, result.PeakMemoryBytes > 0);
            Equal(false, s.IsRunning);
            Equal(mode == SolveMode.Quick ? Refinement.None : Refinement.Exact, s.Method);
            Console.WriteLine($"PASS {mode} threads={result.Options.Threads} timeLimitMs={result.Options.TimeLimitMilliseconds} elapsedMs={result.Elapsed.TotalMilliseconds:F0}");
        }

        var never = new CancellationToken(true);
        var before = new SolveSession(Sample());
        Equal(StopReason.Stopped, (await before.RunWithOptionsAsync(worker, new(), cancellation: never)).Reason);
        Equal(null, before.WorkerId);
        var missing = new SolveSession(Sample());
        Equal(StopReason.Failed, (await missing.RunWithOptionsAsync(worker + ".missing", new())).Reason);
        Equal(true, missing.Choices.IsEmpty);

        var cold = new BatchInput("idle");
        cold.AddStock("6");
        cold.AddStock("10");
        cold.AddDemand("3", "6");
        var seed = new SolveSession(cold);
        var coldResult = await seed.RunWithOptionsAsync(Environment.ProcessPath!, new(SolveMode.Quick, 200));
        Equal(StopReason.TimeLimit, coldResult.Reason);
        Equal(2L, seed.Best!.Totals.Bars);
        Equal(6L, seed.Best.Totals.Pieces);
        CheckCleanup(seed);
        Console.WriteLine("PASS 快速模式启动超时保留已校验基础方案");

        await Probe("empty", StopReason.NoCandidate);
        await Probe("idle", StopReason.TimeLimit);
        await Probe("timeout", StopReason.TimeLimit);
        await Probe("stop", StopReason.Stopped);
        await Probe("cancel", StopReason.Stopped);
        await Probe("stale", StopReason.Stale);
        await Probe("crash", StopReason.Failed);
        await Probe("malformed", StopReason.Failed);
        await Probe("invalid", StopReason.Failed);
        await Probe("pressure", StopReason.MemoryLimit);

        // 正式 Worker 和真实求解子进程，不借助故障模拟入口。
        var rng = new Random(417);
        var batch = Order([60000, 66000], Enumerable.Range(0, 150)
            .Select(i => ((long)rng.Next(6000, 37500), i < 100 ? 67L : 66L)).ToArray());
        var live = new SolveSession(batch);
        var stopped = await live.RunWithOptionsAsync(worker, new(SolveMode.Extreme, 0, 2), _ => live.Stop())
            .WaitAsync(TimeSpan.FromSeconds(30));
        Equal(StopReason.Stopped, stopped.Reason);
        Equal(10000L, live.Best!.Totals.Pieces);
        CheckCleanup(live);
        Console.WriteLine($"PASS 真实万件订单中断 pieces={live.Best.Totals.Pieces} elapsedMs={stopped.Elapsed.TotalMilliseconds:F0}");
        var retry = new SolveSession(Sample());
        var recovered = await retry.RunWithOptionsAsync(worker, new SolveOptions());
        Equal(StopReason.Completed, recovered.Reason);
        Equal(2L, retry.Best!.Totals.Bars);
        Console.WriteLine($"PASS Stage4 checks={checks} rejected={rejected}");
        return 0;
    }

    private static void Scheduling()
    {
        Equal(SolveMode.Precise, new SolveOptions().Resolve().Mode);
        Equal(30000, new SolveOptions().Resolve().TimeLimitMilliseconds);
        Equal(5000, new SolveOptions(SolveMode.Quick).Resolve().TimeLimitMilliseconds);
        Equal(0, new SolveOptions(SolveMode.Extreme).Resolve().TimeLimitMilliseconds);
        Reject<InputException>(() => new SolveOptions(Threads: 33).Resolve());
        Reject<InputException>(() => new SolveOptions(TimeLimitMilliseconds: -1).Resolve());
        Reject<InputException>(() => new SolveOptions(MemoryMiB: 32).Resolve());
        Reject<InputException>(() => new SolveOptions((SolveMode)99).Resolve());
        var r = new SolveSession(Sample()).Request;
        var expired = new SolveBudget(r with { Options = new(TimeLimitMilliseconds: 50),
            StartTimestamp = Stopwatch.GetTimestamp() - Stopwatch.Frequency });
        Equal(0.0, expired.PackingSeconds);
        Equal(0.0, expired.RefinementSeconds);
        var unlimited = new SolveBudget(r with { Options = new(SolveMode.Extreme) });
        Equal(true, double.IsPositiveInfinity(unlimited.RefinementSeconds));
    }

    private static void CheckCleanup(SolveSession session)
    {
        if (session.WorkerId is int pid) Equal(false, Alive(pid));
        Equal(false, Directory.EnumerateDirectories(Path.GetTempPath(), $"cut-run-{session.Request.JobId:N}-*").Any());
    }

    private static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static async Task Probe(string scenario, StopReason expected)
    {
        var batch = new BatchInput(scenario);
        batch.AddStock("6");
        batch.AddStock("10");
        batch.AddDemand("3", "6");
        var session = new SolveSession(batch);
        using var source = new CancellationTokenSource();
        var limit = scenario switch { "idle" => 150, "timeout" => 3000, "stop" => 0, _ => 12000 };
        var options = new SolveOptions(SolveMode.Precise, limit, 1, 128);
        int calls = 0;
        var watch = Stopwatch.StartNew();
        long? firstMs = null;
        string marker = Path.Combine(Path.GetTempPath(), $"probe-{session.Request.JobId:N}");
        try
        {
            Environment.SetEnvironmentVariable("CUT_TEST_MARKER", marker);
            var r = await session.RunWithOptionsAsync(Environment.ProcessPath!, options, plans =>
            {
                firstMs ??= watch.ElapsedMilliseconds;
                calls++;
                if (plans[0].Totals.Bars != 2) return;
                if (scenario == "stop") { session.Stop(); session.Stop(); }
                if (scenario == "cancel") source.Cancel();
                if (scenario == "stale") batch.EditDemand(1, "3", "7");
            }, source.Token).WaitAsync(TimeSpan.FromSeconds(18));
            Console.WriteLine($"{scenario} reason={r.Reason} calls={calls} firstMs={firstMs} peakMiB={r.PeakMemoryBytes / 1048576.0:F1} elapsedMs={r.Elapsed.TotalMilliseconds:F0}");
            Equal(expected, r.Reason);
            Equal(false, session.IsRunning);
            if (scenario is "empty" or "idle" or "stale") Equal(true, session.Choices.IsEmpty);
            else
            {
                Equal(2, calls);
                Equal(2L, session.Best!.Totals.Bars);
                Equal(true, session.Assess(session.Best).BarsProven);
            }
            if (scenario == "pressure") Equal(true, r.PeakMemoryBytes >= 128 * 1048576L * 95 / 100);
            if (scenario is "stop" or "crash")
            {
                var evidence = File.ReadAllLines(marker);
                Equal("1", evidence[1]);
                Equal("1", evidence[2]);
                Equal(false, Alive(int.Parse(evidence[0])));
            }
            if (scenario == "idle") Equal(true, r.Elapsed.TotalSeconds < 5);
            if (scenario == "timeout") Equal(true, r.Elapsed.TotalMilliseconds >= 2900 && r.Elapsed.TotalSeconds < 7);
            CheckCleanup(session);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CUT_TEST_MARKER", null);
            File.Delete(marker);
        }
    }

    // 仅测试可执行文件支持此替身，不在正式程序中添加故障开关。
    private static int FixtureWorker()
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        var request = JsonSerializer.Deserialize<SolveRequest>(Console.ReadLine()!, SolveSession.Protocol)!;
        var scenario = request.Material;
        if (scenario == "audit-clock")
        {
            var hidden = new Candidate(request.SnapshotId, scenario, [
                new(scenario,100,[new(60,1),new(30,1)]), new(scenario,100,[new(50,1),new(40,1)])]);
            var visible = new Candidate(request.SnapshotId, scenario, [
                new(scenario,100,[new(60,1),new(40,1)]), new(scenario,100,[new(50,1),new(30,1)])]);
            foreach (var plan in new[]{visible,hidden,hidden})
                Console.WriteLine(JsonSerializer.Serialize(new SolveUpdate(request.JobId,plan), SolveSession.Protocol));
            return 0;
        }
        if (scenario is "audit-length" or "audit-method")
        {
            var task = request.Production!;
            bool length = scenario == "audit-length";
            if (task.Kind == (length ? PlanSearch.TargetStock : PlanSearch.UnifiedMethods))
            {
                var claim = new SolveUpdate(request.JobId, new(request.SnapshotId, scenario, task.Seed),
                    Refinement.Patterns, !length, TargetEvidence: length ?
                        new TargetStockEvidence(100000000,100000000,1000,"fault-injection") : null);
                Console.WriteLine(JsonSerializer.Serialize(claim, SolveSession.Protocol));
            }
            return 0;
        }
        if (scenario == "ui-live-rolling")
        {
            void Emit(params (long Repeat,Cut[] Pieces)[] lines) =>
                Console.WriteLine(JsonSerializer.Serialize(new SolveUpdate(request.JobId,
                    new Candidate(request.SnapshotId,scenario,[.. lines.Select(l =>
                        new CandidatePattern(scenario,60000,[..l.Pieces],l.Repeat))])),SolveSession.Protocol));
            Emit((1,[new(10000,5)]),(1,[new(20000,2)]),(1,[new(30000,2)]),(1,[new(30000,1)]));
            Thread.Sleep(400);
            Emit((1,[new(10000,1)]),(2,[new(10000,1),new(20000,1),new(30000,1)]),
                (1,[new(10000,2),new(30000,1)]));
            Thread.Sleep(3800);
            Emit((1,[new(30000,2)]),(1,[new(30000,1),new(20000,1),new(10000,1)]),
                (1,[new(10000,4),new(20000,1)]));
            Thread.Sleep(20000);
            return 0;
        }
        if (scenario == "ui-live")
        {
            void Plan(params (long Length, long Repeat, Cut[] Pieces)[] lines) =>
                Console.WriteLine(JsonSerializer.Serialize(new SolveUpdate(request.JobId,
                    new Candidate(request.SnapshotId, scenario, [.. lines.Select(l =>
                        new CandidatePattern(scenario, l.Length, [.. l.Pieces], l.Repeat))])), SolveSession.Protocol));
            Plan((60000, 1, [new(10000, 6)]), (60000, 1, [new(20000, 3)]), (60000, 2, [new(30000, 1)]));
            Thread.Sleep(400);
            Plan((60000, 1, [new(10000, 1)]), (60000, 2, [new(10000, 1), new(20000, 1), new(30000, 1)]),
                (60000, 1, [new(10000, 3), new(20000, 1)]));
            Thread.Sleep(3800);
            Plan((60000, 1, [new(10000, 6)]), (60000, 1, [new(20000, 3)]), (60000, 1, [new(30000, 2)]));
            Thread.Sleep(20000);
            return 0;
        }
        if (scenario == "empty") return 0;
        if (scenario == "idle") { Thread.Sleep(20000); return 0; }
        if (scenario is "stop" or "crash")
        {
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--fixture-child" }
            })!;
            using var self = Process.GetCurrentProcess();
            File.WriteAllLines(Environment.GetEnvironmentVariable("CUT_TEST_MARKER")!,
                [child.Id.ToString(), BitOperations.PopCount((ulong)self.ProcessorAffinity).ToString(),
                 BitOperations.PopCount((ulong)child.ProcessorAffinity).ToString()]);
        }
        void Send(long stock, long qty, long bars)
        {
            var c = new Candidate(request.SnapshotId, scenario, [new(scenario, stock, [new(30, qty)], bars)]);
            Console.WriteLine(JsonSerializer.Serialize(new SolveUpdate(request.JobId, c), SolveSession.Protocol));
        }
        Send(60, 2, 3);
        Send(100, 3, 2);
        if (scenario == "auto")
        {
            for (int i = 0; i < 20; i++)
            {
                Thread.Sleep(50);
                Send(100, 3, 2);
                Send(60, 2, 3);
            }
        }
        if (scenario == "crash") return 42;
        if (scenario == "malformed") { Console.Write("{"); return 0; }
        if (scenario == "invalid") { Send(100, 3, 1); return 0; }
        if (scenario == "pressure")
        {
            // 在受限子进程中逐步申请到 95% 预警，避免给测试宿主施加压力。
            var blocks = new List<nint>();
            try
            {
                for (int i = 0; i < 256; i++)
                {
                    blocks.Add(Marshal.AllocHGlobal(512 * 1024));
                    Thread.Sleep(8);
                }
            }
            finally { foreach (var block in blocks) Marshal.FreeHGlobal(block); }
        }
        Thread.Sleep(20000);
        return 0;
    }
}
