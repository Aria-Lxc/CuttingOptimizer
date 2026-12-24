using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Worker;

internal static class PackingRunner
{
    internal static async Task<int> RunAsync(string expectedHash, bool packingOnly = false)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var request = JsonSerializer.Deserialize<SolveRequest>(Console.ReadLine() ?? "", SolveSession.Protocol)
            ?? throw new InvalidDataException("缺少求解请求。");
        var session = SolveSession.Restore(request);
        if (request.Production is { Seed.IsDefaultOrEmpty: false } production)
            session.Accept(new(request.JobId, new(request.SnapshotId, request.Material, production.Seed)));
        var budget = new SolveBudget(request);
        if (request.Production?.Kind == PlanSearch.TargetStock)
            return TargetStockSearch.Run(session, budget, Send);
        if (request.Production?.Kind is PlanSearch.UnifiedMethods or PlanSearch.UnifiedRemnants)
            return session.Best is not null ? MethodSearch.RunFixed(session, budget, Send) : 4;
        if (request.Production?.Kind == PlanSearch.Methods)
            return session.Best != null ? MethodSearch.Run(session, budget, Send) : 4;
        var engine = Path.Combine(AppContext.BaseDirectory, "engine", "packingsolver_onedimensional.exe");
        using var file = File.OpenRead(engine);
        if (Convert.ToHexString(SHA256.HashData(file)) != expectedHash)
            throw new InvalidDataException("PackingSolver SHA-256 不符。");
        var dir = Directory.CreateTempSubdirectory($"cut-{request.JobId:N}-");
        try
        {
            bool wide = request.Demands.Length > RefinementSearch.PatternTypeLimit;
            if (request.Production?.Kind is null or PlanSearch.Warm || session.Best is null ||
                request.Production?.Kind == PlanSearch.Core && wide)
                await SolveAsync(session, engine, dir.FullName, budget, packingOnly);
            if (budget.RemainingSeconds <= 0) return 5;
            if (session.Best is null) return 4;
            if (packingOnly) return 0;
            bool quick = budget.Options.Mode == SolveMode.Quick;
            var method = quick && request.Production is null ? Refinement.None :
                RefinementSearch.Refine(session, budget, Send);
            if (method == Refinement.SizeLimit && request.Production?.Kind == PlanSearch.Core && !wide)
                await SolveAsync(session, engine, dir.FullName, budget, packingOnly);
            int count = request.Production is null ? (quick ? 12 : int.MaxValue) : (quick ? 24 : 192);
            foreach (var candidate in Alternatives.Generate(session).Take(count))
            {
                if (budget.RemainingSeconds <= 0) return 5;
                var update = new SolveUpdate(request.JobId, candidate, method);
                if (session.Accept(update) || request.Production != null) Send(update);
            }
            foreach (var plan in session.Choices)
            {
                var candidate = new Candidate(request.SnapshotId, request.Material,
                    [.. plan.Patterns.Select(p => new CandidatePattern(request.Material, p.Stock10,
                        p.Cuts, p.Repeat, p.Waste10))], plan.Totals);
                Send(new(request.JobId, candidate, method));
            }
            return 0;
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void Send(SolveUpdate update) =>
        Console.WriteLine(JsonSerializer.Serialize(update, SolveSession.Protocol));

    private static async Task SolveAsync(SolveSession session, string engine, string directory, SolveBudget budget,
        bool packingOnly)
    {
        var request = session.Request;
        string Local(string name) => Path.Combine(directory, name);
        long pieces = request.Demands.Sum(row => row.Quantity);
        long max = request.Stocks10.Max();
        // Windows CLI 用 stol 读取 X 和 COPIES，且按件数为每种定尺分配位置表。
        if (max > int.MaxValue || pieces > int.MaxValue / request.Stocks10.Length)
            throw new InputException("超出当前 Windows CLI 的长度或位置范围。");
        // CLI 只搜第一目标，第二目标在已验首目标固定后单独深化。
        long Cost(long s) => request.LengthFirst ? s - request.StockOffset10 : 1;
        File.WriteAllLines(Local("items.csv"), request.Demands.Select(d =>
            $"{d.Length10},{d.Quantity}").Prepend("X,COPIES"));
        File.WriteAllLines(Local("bins.csv"), request.Stocks10.Select(s =>
            $"{s},{Cost(s)},-1").Prepend("X,COST,COPIES"));
        // 规格过多时无法列出完整模式，按根建模也常超限。把空闲预算留给原生搜索。
        bool wide = request.Demands.Length > RefinementSearch.PatternTypeLimit &&
            budget.Options.Mode != SolveMode.Quick;
        double remaining = budget.RemainingSeconds;
        double seconds = request.Production?.Kind == PlanSearch.Core ? remaining * 0.9 :
            packingOnly && double.IsFinite(remaining) ? remaining * 0.9
            : wide ? Math.Min(12, remaining * 0.9) : budget.PackingSeconds;
        if (seconds <= 0) return;
        var start = new ProcessStartInfo(engine)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "--items", "items.csv", "--bins", "bins.csv", "--objective",
                "VariableSizedBinPacking", "--certificate", "solution.csv",
                "--output", "result.json" }
        };
        if (double.IsFinite(seconds))
        {
            start.ArgumentList.Add("--time-limit");
            start.ArgumentList.Add(seconds.ToString("R", CultureInfo.InvariantCulture));
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动求解器。");
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var error = process.StandardError.ReadToEndAsync();
        string? previous = null;
        void ReadPair(bool final)
        {
            string csv = PackingCertificate.ReadShared(Local("solution.csv"));
            if (!final && csv == previous) return;
            var raw = PackingCertificate.Read(request, csv, PackingCertificate.ReadShared(Local("result.json")), final);
            var update = new SolveUpdate(request.JobId, raw);
            if (session.Accept(update) || request.Production != null) Send(update);
            previous = csv;
        }

        // 原生进程超出分配的搜索时间后允许收尾。整单硬时限和终止由宿主作业对象负责。
        using var timeout = new CancellationTokenSource();
        if (double.IsFinite(seconds)) timeout.CancelAfter(TimeSpan.FromSeconds(seconds + 5));
        try
        {
            var exit = process.WaitForExitAsync(timeout.Token);
            while (await Task.WhenAny(exit, Task.Delay(100)) != exit)
            {
                try { ReadPair(false); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException
                    or KeyNotFoundException or InvalidOperationException or FormatException
                    or OverflowException or CandidateException)
                {
                    // 原生进程分开改写 CSV 和 JSON。保留已验证快照，下一轮重新读取。
                }
                // 只用完整复核过的中间证书提前转入同根数分组搜索。
                if (session.Best is { } plan && (request.LengthFirst
                    ? budget.Options.Mode == SolveMode.Quick || plan.Totals.Waste10 == 0 && request.StockOffset10 == 0
                    : packingOnly || wide || request.Production?.Kind == PlanSearch.Core ? session.Assess(plan).AverageProven :
                        budget.Options.Mode == SolveMode.Quick || session.Assess(plan).BarsProven)) return;
            }
            await exit;
            await output;
            if (process.ExitCode != 0) throw new InvalidOperationException($"求解器退出 {process.ExitCode} {await error}");
            if (previous is null && !File.Exists(Local("solution.csv"))) return;
            ReadPair(true);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException("原生求解进程未按分配的时间片结束。");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            await Task.WhenAll(output, error);
        }
    }

}
