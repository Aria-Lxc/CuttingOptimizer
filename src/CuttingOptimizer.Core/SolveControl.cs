using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CuttingOptimizer.Core;

public sealed partial class SolveSession
{
    private readonly CancellationTokenSource manual = new();
    private volatile bool running;
    public bool IsRunning => running;
    public int? WorkerId { get; private set; }
    public SolveResult? Result { get; private set; }

    public void Stop()
    {
        if (running) manual.Cancel();
    }

    // 快速模式先按规格单独装满，再处理各自尾根。压缩重复次数，不展开成逐件清单。
    internal void SeedQuick(Action<ImmutableArray<VerifiedPlan>>? onChange, CancellationToken token)
    {
        long capacity = Request.Stocks10.Max();
        List<CandidatePattern> patterns = [];
        foreach (var row in Request.Demands)
        {
            token.ThrowIfCancellationRequested();
            long perBar = capacity / row.Length10;
            long full = row.Quantity / perBar, left = row.Quantity % perBar;
            if (full > 0) patterns.Add(new(Request.Material, capacity, [new(row.Length10, perBar)], full));
            if (left > 0) patterns.Add(new(Request.Material, capacity, [new(row.Length10, left)]));
        }
        // 先用最短可容纳定尺，避免大量短件的初始汇总因选用过长定尺溢出。
        var stocks = Request.Stocks10.Order().ToArray();
        Int128 total = 0;
        for (int i = 0; i < patterns.Count; i++)
        {
            var p = patterns[i];
            int pos = Array.BinarySearch(stocks, p.Cuts[0].Length10 * p.Cuts[0].Quantity);
            long stock = stocks[pos < 0 ? ~pos : pos];
            total += (Int128)stock * p.Repeat;
            if (total > long.MaxValue) return;
            patterns[i] = p with { Stock10 = stock };
        }
        var seed = new Candidate(Request.SnapshotId, Request.Material, [.. patterns]);
        if (Accept(new(Request.JobId, seed))) onChange?.Invoke(choices);
    }

    public Task<SolveResult> RunWithOptionsAsync(string workerPath, SolveOptions options,
        Action<ImmutableArray<VerifiedPlan>>? onChange = null, CancellationToken cancellation = default,
        Action<VerifiedPlan>? candidate = null) =>
        RunCoreAsync(workerPath, options, false, onChange, cancellation, candidate);

    // 基准与生产路径共用 Job、计时、独立校验及资源回收。
    internal async Task<SolveResult> RunCoreAsync(string workerPath, SolveOptions options, bool packingOnly,
        Action<ImmutableArray<VerifiedPlan>>? onChange = null, CancellationToken cancellation = default,
        Action<VerifiedPlan>? candidate = null)
    {
        options = options.Resolve();
        if (!IsCurrent || Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("已启动或输入已过期，请新建任务。");

        long startTime = Stopwatch.GetTimestamp();
        using var timer = new CancellationTokenSource();
        if (options.TimeLimitMilliseconds > 0) timer.CancelAfter(options.TimeLimitMilliseconds.Value);
        using var pressure = new CancellationTokenSource();
        using var stale = new CancellationTokenSource();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(
            manual.Token, cancellation, timer.Token, pressure.Token, stale.Token);
        var token = cancel.Token;
        long peak = 0;
        int? exitCode = null;
        StopReason reason = StopReason.Failed;
        string detail = "计算未完成。";
        DirectoryInfo? folder = null;
        running = true;
        try
        {
            token.ThrowIfCancellationRequested();
            if (options.Mode == SolveMode.Quick && Best is null && Request.Production is null) SeedQuick(onChange, token);
            token.ThrowIfCancellationRequested();
            if (!IsCurrent) throw new CandidateException("输入已过期。");
            using var job = new WorkerJob(options);
            options = options with { Threads = job.Processors };
            folder = Directory.CreateTempSubdirectory($"cut-run-{Request.JobId:N}-");
            var start = new ProcessStartInfo(Path.GetFullPath(workerPath))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8, ArgumentList = { packingOnly ? "--packing-only" : "--solve" }
            };
            start.Environment["TEMP"] = start.Environment["TMP"] = folder.FullName;
            start.Environment["DOTNET_PROCESSOR_COUNT"] = job.Processors.ToString();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 Worker。");
            WorkerId = process.Id;
            try
            {
                job.Attach(process);
                using var registration = token.Register(job.Terminate);
                using var done = new CancellationTokenSource();
                var monitor = WatchAsync();
                try
                {
                    var error = process.StandardError.ReadToEndAsync();
                    var request = Request with { Options = options, StartTimestamp = startTime };
                    await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, Protocol).AsMemory(), token);
                    process.StandardInput.Close();
                    while (await process.StandardOutput.ReadLineAsync(token) is string line)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!IsCurrent) { stale.Cancel(); break; }
                        var update = JsonSerializer.Deserialize<SolveUpdate>(line, Protocol)
                            ?? throw new InvalidDataException("Worker 返回空消息。");
                        bool changed = Accept(update, candidate);
                        Method = update.Method;
                        if (changed) onChange?.Invoke(choices);
                    }
                    await process.WaitForExitAsync(token);
                    exitCode = process.ExitCode;
                    string message = (await error.WaitAsync(token)).Trim();
                    (reason, detail) = exitCode switch
                    {
                        0 when Best is null => (StopReason.NoCandidate, "未收到有效候选。"),
                        0 when Method == Refinement.SizeLimit => (StopReason.ModelLimit, "深化模型超过规模预算。"),
                        0 => (StopReason.Completed, "本轮搜索完成。"),
                        3 => (StopReason.MemoryLimit, "求解进程内存不足。"),
                        4 when Best != null => (StopReason.Completed, "原生搜索未返回新方案，保留已有方案。"),
                        4 => (StopReason.NoCandidate, "当前搜索尚未找到可行方案。"),
                        5 => (StopReason.TimeLimit, "已达到整单时限。"),
                        _ => (StopReason.Failed, $"Worker 异常退出（{exitCode}）。{message}")
                    };
                }
                finally
                {
                    done.Cancel();
                    await monitor;
                }

                async Task WatchAsync()
                {
                    try
                    {
                        while (!done.IsCancellationRequested && !token.IsCancellationRequested)
                        {
                            peak = Math.Max(peak, job.PeakBytes());
                            if (peak >= job.LimitBytes * 95 / 100) { pressure.Cancel(); break; }
                            if (!IsCurrent) { stale.Cancel(); break; }
                            // Worker 异常退出时，残留子进程可能仍持有管道句柄。
                            if (process.HasExited) { job.Terminate(); break; }
                            await Task.Delay(40, done.Token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (done.IsCancellationRequested) { }
                    catch { job.Terminate(); throw; }
                }
            }
            finally
            {
                job.Terminate();
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                exitCode = process.ExitCode;
                peak = Math.Max(peak, job.PeakBytes());
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            reason = StopReason.Failed;
            detail = ex.GetBaseException().Message;
        }
        finally
        {
            running = false;
            timer.CancelAfter(Timeout.Infinite);
        }

        if (!IsCurrent || stale.IsCancellationRequested)
            (reason, detail) = (StopReason.Stale, "输入已改变，旧方案失效。");
        else if (manual.IsCancellationRequested || cancellation.IsCancellationRequested)
            (reason, detail) = (StopReason.Stopped, "已手动停止。");
        else if (pressure.IsCancellationRequested || peak >= ((long)options.MemoryMiB << 20) * 95 / 100)
            (reason, detail) = (StopReason.MemoryLimit, "任务接近内存上限，已停止。");
        else if (timer.IsCancellationRequested)
            (reason, detail) = (StopReason.TimeLimit, "已达到整单时限。");

        // 只清理本次创建的私有目录。进程树刚被终止时，Windows 可能尚未释放文件。
        for (int attempt = 0; folder != null; attempt++)
        {
            try { folder.Delete(recursive: true); break; }
            catch (DirectoryNotFoundException) { break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 5) { detail += " 临时目录未能完全清理。"; break; }
                await Task.Delay(50);
            }
        }
        return Result = new(reason, detail, Stopwatch.GetElapsedTime(startTime), options, peak, exitCode);
    }
}
