using System.Collections.Immutable;

namespace CuttingOptimizer.Core;

// 串行运行受限 Worker。统一模式只接收同用料、同根数下的可见推荐，保留旧目标兼容入口。
public sealed class ProductionRun
{
    private readonly OrderSpec order;
    private readonly BatchInput packing;
    private readonly InputSnapshot physical;
    private readonly SolveOptions settings;
    private readonly TimeProvider clock;
    private readonly TimeSpan? inactivity;
    private readonly CancellationTokenSource manual = new();
    private readonly object sync = new();
    private readonly SearchPortfolio[] pools;
    private readonly SolveSession[] proofSessions;
    private readonly VerifiedPlan?[] packedBest;
    private readonly Evidence?[] proofs;
    private readonly List<SearchEvent> events = [];
    private readonly Stagnation stagnation;
    private long started, peak, revision;
    private volatile bool hasStarted;
    private int used;
    private DateTimeOffset began;
    private TimeSpan? first, barsAt, lengthAt;
    private bool? combined;
    private Calculation? current;
    private SolveResult? workerResult;
    private Action<bool, long>? legacyProgress;
    private bool modelLimited;
    private readonly bool preferYield;
    private TimeSpan? methodsAt;
    private readonly StockReachability? reachability;
    private readonly bool targetEnabled;
    private long? independentLower;

    private readonly UnifiedPortfolio? unified;
    private VerifiedPlan? unifiedSeed, remnantSeed;
    private string methodStage = "未启动", remnantStage = "未启动";

    public ProductionRun(OrderSpec order, bool preferYield = false, bool unified = false)
        : this(order, TimeProvider.System, null, preferYield, unifiedOutput: unified) { }

    internal ProductionRun(OrderSpec order, TimeProvider clock, TimeSpan? inactivityOverride, bool preferYield = false,
        bool enableTarget = true, bool unifiedOutput = false)
    {
        this.order = order;
        if (unifiedOutput && !preferYield) throw new ArgumentException("统一方案必须使用用料优先目标。");
        this.preferYield = preferYield;
        unified = unifiedOutput ? new UnifiedPortfolio() : null;
        this.clock = clock;
        settings = order.Settings.Resolve();
        inactivity = settings.Mode == SolveMode.Extreme ? inactivityOverride ?? (order.Extreme ?? new()).Interval : null;
        stagnation = new(inactivity);
        packing = order.Build(true);
        physical = (order.Kerf10 == 0 ? packing : order.Build(false)).Prepare();
        targetEnabled = preferYield && enableTarget && order.Kerf10 == 0;
        reachability = targetEnabled ? new StockReachability(order.Stocks10) : null;
        int count = unifiedOutput || !preferYield && order.Stocks10.Length == 1 ? 1 : 2;
        pools = [.. Enumerable.Range(0, count).Select(i => new SearchPortfolio(i == 1 || preferYield,
            preferYield && i == 1, preferYield))];
        proofSessions = [.. Enumerable.Range(0, count).Select(i => new SolveSession(packing, i == 1 || preferYield, order.Offset))];
        packedBest = new VerifiedPlan?[count];
        proofs = new Evidence?[count];
    }

    public void Stop() => manual.Cancel();
    public TimeSpan Elapsed => hasStarted ? clock.GetElapsedTime(started) : TimeSpan.Zero;
    public TimeSpan? InactivityLimit => inactivity;
    public Calculation? Latest => Volatile.Read(ref current);
    public SolveResult? LastResult { get; private set; }

    public async Task<Calculation> RunAsync(string worker, Action<bool, long>? progress = null)
    {
        if (Interlocked.Exchange(ref used, 1) != 0) throw new InvalidOperationException("每个任务只能运行一次。");
        legacyProgress = progress;
        started = clock.GetTimestamp();
        began = clock.GetUtcNow().ToLocalTime();
        hasStarted = true;
        string mode = settings.Mode switch { SolveMode.Extreme => "极限", SolveMode.Quick => "快速", _ => "精确" };
        Add(new(TimeSpan.Zero, SearchEventKind.Started, null, $"开始{mode}计算"));
        Publish();
        int hardMs = settings.TimeLimitMilliseconds!.Value;
        using var hard = hardMs > 0 ? new CancellationTokenSource(TimeSpan.FromMilliseconds(hardMs), clock) : new CancellationTokenSource();
        using var auto = new CancellationTokenSource();
        using var life = CancellationTokenSource.CreateLinkedTokenSource(manual.Token, hard.Token, auto.Token);
        using var watchEnd = new CancellationTokenSource();
        var watch = WatchAsync();
        string? failure = null;
        try
        {
            // Do not mask a missing Worker with a synthetic preview; retain the established failure behavior.
            if ((settings.Mode == SolveMode.Quick || targetEnabled && File.Exists(worker)) && !life.IsCancellationRequested)
            {
                var initial = new SolveSession(packing, false, order.Offset);
                initial.SeedQuick(null, life.Token);
                if (initial.Best is { } plan) Receive(plan);
            }

            bool targeted = targetEnabled && settings.Mode != SolveMode.Quick;
            // 短预算多定尺订单先给原生省料搜索连续时间，避免探界和多次进程启动挤占首轮。
            bool lengthStarted = unified != null && order.Stocks10.Length > 1 &&
                settings.Mode == SolveMode.Precise && hardMs is > 0 and <= 8000 &&
                packedBest[0] != null && proofSessions[0].ExactLength == null && Ready() && NeedsCore(0);
            if (lengthStarted)
                await Slice(0, PlanSearch.Warm, 0, Clip(Math.Max(1, Math.Min(3600, hardMs * 2 / 3))), yieldWarm: true);
            if (targeted && Ready() && packedBest[0] != null && proofs[0]?.Primary != true)
                await Slice(0, PlanSearch.TargetStock, 0,
                    Clip(settings.Mode == SolveMode.Precise ? 11500 : 17000, 2));
            for (int i = 0; i < pools.Length && Ready() && (!targeted || proofs[0]?.Primary != true); i++)
            {
                int cap = settings.Mode == SolveMode.Quick ? 2500 : 12000;
                await Slice(i, PlanSearch.Warm, 0, Clip(cap, unified != null ? 2 : pools.Length - i));
            }
            // The removed visible bar/method columns must not remove the former length-first
            // packing seed. It can improve the primary objective before fixed-pair optimization.
            if (unified != null && !lengthStarted && order.Stocks10.Length > 1 && Ready() &&
                proofs[0]?.Primary != true && RemainingMs() >= 900)
                await Slice(0, PlanSearch.Warm, 0, Clip(settings.Mode switch
                { SolveMode.Quick => 850, SolveMode.Precise => 7500, _ => 12000 }, 2), yieldWarm: true);

            if (preferYield)
            {
                if (Ready() && NeedsCore(0) && proofSessions[0].ExactLength is { } complete)
                    foreach (var feasible in complete.Candidates)
                    {
                        if (!Ready()) break;
                        Receive(packing.Validate(feasible));
                    }
                // 单定尺的 Warm 已做同一主目标深化，极短余时优先留给固定角色。
                if (Ready() && NeedsCore(0) && (unified == null || order.Stocks10.Length > 1 || RemainingMs() >= 2400))
                    await Slice(0, PlanSearch.Core, 1, Clip(settings.Mode switch
                    {
                        SolveMode.Quick => 600, SolveMode.Precise => 3000, _ => 9000
                    }, 2));
            }
            if (unified != null)
            {
                // Solve tertiary objectives only inside the verified incumbent primary pair.
                // Split time so the remnant seat gets its own search even when method optimization is hard.
                await UnifiedSecondary(0);
                if (settings.Mode == SolveMode.Extreme)
                {
                    int[] rounds = [30000, 90000, 360000, 0];
                    for (int i = 0; i < rounds.Length && Ready() && NeedsCore(0); i++)
                    {
                        var best = unified.Methods?.Plan.Totals;
                        if (targeted && proofs[0]?.Primary != true && packedBest[0] != null)
                            await Slice(0, PlanSearch.TargetStock, i + 1, Clip(25000, 2));
                        if (Ready() && NeedsCore(0))
                            await Slice(0, PlanSearch.Core, i + 2, Clip(rounds[i]));
                        if (best is { } previous && unified.Methods?.Plan.Totals is { } current &&
                            UnifiedRoles.Core(previous) != UnifiedRoles.Core(current)) await UnifiedSecondary(i+1);
                    }
                }
            }
            else if (preferYield)
            {
                if (Ready() && packedBest[1] != null && RemainingMs() >= 800)
                    await Slice(1, PlanSearch.Methods, 0, Clip(settings.Mode switch
                    {
                        SolveMode.Quick => 1250, SolveMode.Precise => 18500, _ => 22000
                    }));
                if (Ready() && packedBest[0] != null && RemainingMs() >= 850)
                    await Slice(0, PlanSearch.Extras, 0, Clip(settings.Mode switch
                    {
                        SolveMode.Quick => 700, SolveMode.Precise => 3600, _ => 18000
                    }));
                if (settings.Mode == SolveMode.Extreme && Ready() && packedBest[0] != null &&
                    proofs[1]?.Secondary != true && RemainingMs() >= 1000)
                    await Slice(0, PlanSearch.Extras, 1, Clip(54000));
                if (settings.Mode == SolveMode.Extreme)
                {
                    int[] rounds = [30000, 90000, 360000, 0];
                    for (int i = 0; i < rounds.Length && Ready() && NeedsCore(0); i++)
                    {
                        long? before = pools[0].Default?.Plan.Totals.Stock10;
                        if (targeted && proofs[0]?.Primary != true && packedBest[0] != null)
                            await Slice(0, PlanSearch.TargetStock, i + 1, Clip(25000, 2));
                        if (Ready() && NeedsCore(0))
                            await Slice(0, PlanSearch.Core, i + 2, Clip(rounds[i]));
                        if (Ready() && packedBest[1] != null && before != pools[0].Default?.Plan.Totals.Stock10)
                            await Slice(1, PlanSearch.Methods, i + 1, Clip(35000));
                    }
                }
                if (settings.Mode != SolveMode.Quick && Ready() && packedBest[1] != null &&
                    proofs[1]?.Secondary != true && RemainingMs() >= 1200)
                    await Slice(1, PlanSearch.Methods, 2,
                        Clip(settings.Mode == SolveMode.Extreme ? 65000 : 6500));
            }
            else
            {
                if (settings.Mode == SolveMode.Extreme)
                {
                    // 有限的不同规模尝试后，尚无法判定的模型获得完整搜索机会。
                    // 每一档先轮流顾及两目标；全部达到独立证明时跳过后续核心步骤。
                    int[] rounds = [30000, 90000, 360000, 0];
                    for (int round = 0; round < rounds.Length && Ready() && Enumerable.Range(0, pools.Length).Any(NeedsCore); round++)
                    {
                        for (int ix = 0; ix < pools.Length && Ready(); ix++)
                        {
                            int i = (ix + round) % pools.Length;
                            if (NeedsCore(i)) await Slice(i, PlanSearch.Core, round + 1, Clip(rounds[round]));
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < pools.Length && Ready(); i++)
                        if (NeedsCore(i) && RemainingMs() >= 900)
                            await Slice(i, PlanSearch.Core, 1, Clip(settings.Mode == SolveMode.Quick ? 900 : 4500, pools.Length - i));
                }

                int extraRounds = settings.Mode == SolveMode.Extreme ? 2 : 1;
                for (int round = 0; round < extraRounds && Ready(); round++)
                {
                    long before = revision;
                    for (int i = 0; i < pools.Length && Ready(); i++)
                    {
                        if (packedBest[i] is null || i == 1 && SameCore()) continue;
                        int cap = settings.Mode switch
                        {
                            SolveMode.Quick => 750, SolveMode.Precise => 2700, _ => round == 0 ? 18000 : 54000
                        };
                        await Slice(i, PlanSearch.Extras, round, Clip(cap, SameCore() ? 1 : pools.Length - i));
                    }
                    if (revision == before) break; // 相同条件下既定搜索没有产生有用变化，不空转。
                }
            }
        }
        catch (OperationCanceledException) when (life.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex.GetBaseException().Message; }
        finally
        {
            watchEnd.Cancel();
            await watch.ConfigureAwait(false);
        }

        lock (sync)
        {
            bool any = first.HasValue;
            (StopReason reason, string detail) = manual.IsCancellationRequested
                ? (StopReason.Stopped, "用户手动停止。")
                : auto.IsCancellationRequested ? (StopReason.AutoStop, $"连续 {inactivity!.Value.TotalMinutes:0} 分钟无有效新解，已自动停止。")
                : hard.IsCancellationRequested || (hardMs > 0 && RemainingMs() == 0)
                    ? (StopReason.TimeLimit, "已达到设定的整单时间上限。")
                : failure != null ? (StopReason.Failed, failure)
                : workerResult is { Reason: StopReason.Failed or StopReason.MemoryLimit } error ? (error.Reason, error.Detail)
                : !any ? (StopReason.NoCandidate, "未找到可展示的已校验方案。")
                : unified != null ? modelLimited
                    ? (StopReason.ModelLimit, "部分模型达到规模上限。")
                    : (StopReason.Completed, "本轮搜索结束。")
                : modelLimited && proofs.Any(p => p?.Secondary != true)
                    ? (StopReason.ModelLimit, "部分深化模型超过规模预算，已保留校验通过的结果。")
                : proofs.All(p => p?.Secondary == true)
                    ? (StopReason.Completed, "核心目标已证明最优。")
                    : (StopReason.Completed, "本轮搜索结束，核心目标未全部证优。");
            if (unified != null && proofs[0] is { } core)
                detail += (core.Primary ? "用料已证最少。" : "用料未证最少。") +
                    (core.Secondary ? "同用料根数已证最少。" : "同用料根数未证最少。") +
                    (UnifiedMethodsProven() ? "切法已证最少。" : "切法未证最少。") +
                    $"切法搜索{methodStage}，余料搜索{remnantStage}。余料仅作推荐。";
            if (reason is StopReason.Failed or StopReason.MemoryLimit && any) detail += " 已保留最后完整有效结果。";
            LastResult = new(reason, detail, Elapsed, settings, peak, workerResult?.ExitCode);
            Add(new(LastResult.Elapsed, SearchEventKind.Finished, null, detail));
            Publish(LastResult);
            return Latest!;
        }

        bool Ready() => !life.IsCancellationRequested && workerResult?.Reason is not (StopReason.Failed or StopReason.MemoryLimit)
            && RemainingMs() > 0;
        long RemainingMs() => hardMs == 0 ? long.MaxValue : Math.Max(0, hardMs - (long)Elapsed.TotalMilliseconds);
        int Clip(int cap, int shares = 1) => hardMs == 0 ? cap :
            (int)Math.Max(1, Math.Min(cap == 0 ? int.MaxValue : cap, RemainingMs() / shares));
        bool NeedsCore(int i) => proofs[i]?.Secondary != true;

        async Task UnifiedSecondary(int round)
        {
            if (!Ready() || unifiedSeed == null || RemainingMs() < 800) return;
            await Slice(0, PlanSearch.UnifiedMethods, round, Clip(settings.Mode switch
            { SolveMode.Quick => 1100, SolveMode.Precise => 9500, _ => 42000 }, 2));
            if (Ready() && RemainingMs() >= 300)
                await Slice(0, PlanSearch.UnifiedRemnants, round, Clip(settings.Mode switch
                { SolveMode.Quick => 740, SolveMode.Precise => 7000, _ => 20000 }));
        }

        async Task Slice(int i, PlanSearch operation, int round, int duration, bool yieldWarm = false)
        {
            if (!Ready()) return;
            bool fixedPrimary = operation is PlanSearch.UnifiedMethods or PlanSearch.UnifiedRemnants;
            var searchSeed = operation switch
            {
                PlanSearch.UnifiedMethods => unifiedSeed,
                PlanSearch.UnifiedRemnants => remnantSeed,
                _ => packedBest[i]
            };
            ImmutableArray<CandidatePattern> seed = searchSeed is { } best ? ToPatterns(best) : [];
            var job = new SolveSession(packing, yieldWarm || i == 1 || preferYield && operation != PlanSearch.Warm,
                order.Offset, new(operation, round, seed, operation == PlanSearch.TargetStock ? independentLower ?? 0 : 0));
            // 即使在极限模式也先用精确模式的短轮，避免长时间堵在第一个核心目标。
            var slice = settings.Mode == SolveMode.Extreme && operation == PlanSearch.Warm
                ? settings with { Mode = SolveMode.Precise, TimeLimitMilliseconds = duration }
                : settings with { TimeLimitMilliseconds = duration };
            var sliceStart = Elapsed;
            workerResult = await job.RunWithOptionsAsync(worker,
                slice, cancellation: life.Token,
                candidate: Receive).ConfigureAwait(false);
            peak = Math.Max(peak, workerResult.PeakMemoryBytes);
            if (unified != null)
            {
                string stage = job.FixedSizeLimited || workerResult.Reason == StopReason.ModelLimit ? "受规模限制" :
                    workerResult.Reason switch
                    {
                        StopReason.TimeLimit => "时间片耗尽",
                        StopReason.Completed => "本轮结束",
                        StopReason.Stopped => "已中断",
                        StopReason.MemoryLimit => "受内存限制",
                        StopReason.NoCandidate => "未返回新方案",
                        _ => "异常结束"
                    };
                if (operation == PlanSearch.UnifiedMethods) methodStage = stage;
                if (operation == PlanSearch.UnifiedRemnants) remnantStage = stage;
                string phase = operation switch
                {
                    PlanSearch.UnifiedMethods => "切法",
                    PlanSearch.UnifiedRemnants => "余料",
                    PlanSearch.TargetStock => "目标用料",
                    PlanSearch.Warm => yieldWarm ? "省料初搜" : "根数初搜",
                    _ => "核心深化"
                };
                lock (sync)
                {
                    Add(new(Elapsed, SearchEventKind.Alternative, GoalGroup.Unified,
                        $"{phase}{stage}，耗时 {(Elapsed-sliceStart).TotalMilliseconds:0} ms，预算 {duration} ms。" +
                        (workerResult.Reason == StopReason.Failed ? workerResult.Detail : "")));
                    Publish();
                }
            }
            modelLimited |= workerResult.Reason == StopReason.ModelLimit || job.Method == Refinement.SizeLimit || job.FixedSizeLimited;
            if (fixedPrimary && job.FixedSizeLimited)
                lock (sync)
                {
                    string follow = job.FixedLocalUpdates == 0 ? "没有可执行的局部邻域或剩余预算。" :
                        $"已尝试同用料、同根数内的两根局部重组，新候选 {job.FixedLocalUpdates-1} 个；不是全局证明。";
                    string role = operation == PlanSearch.UnifiedMethods ? UnifiedRoles.MethodsName : UnifiedRoles.RemnantsName;
                    Add(new(Elapsed,SearchEventKind.Alternative,GoalGroup.Unified,$"{role}的完整模型受限。{follow}"));
                    Publish();
                }
            if (operation == PlanSearch.TargetStock && job.CompleteTarget is { } stockEvidence)
                lock (sync)
                {
                    Add(new(Elapsed, SearchEventKind.TargetSearch, null, "Worker 诊断（不作证明） " + stockEvidence.Trace));
                    Publish();
                }
        }

        async Task WatchAsync()
        {
            try
            {
                while (!watchEnd.IsCancellationRequested && !life.IsCancellationRequested)
                {
                    if (inactivity is null) return;
                    bool reached;
                    lock (sync) reached = stagnation.Reached(Elapsed);
                    if (reached) { auto.Cancel(); return; }
                    await Task.Delay(TimeSpan.FromMilliseconds(100), clock, watchEnd.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (watchEnd.IsCancellationRequested) { }
        }
    }

    private bool UnifiedMethodsProven() => unified?.Methods?.Plan.Totals is { } t &&
        proofs[0] is { } proof && IndependentBounds.Methods(order, t, proof, true);

    private bool SameCore() => !preferYield && pools.Length == 2 && pools[0].Default is { } a && pools[1].Default is { } b &&
        (a.Plan.Totals.Bars, a.Plan.Totals.Stock10) == (b.Plan.Totals.Bars, b.Plan.Totals.Stock10);

    private void Receive(VerifiedPlan packed)
    {
        var plan = order.Decode(packed, physical);
        var t = plan.Totals;
        var now = Elapsed;

        List<int> changed = [];
        lock (sync)
        {
            if (first is null)
            {
                first = now;
                Add(new(now, SearchEventKind.FirstFeasible, null, $"首个完整可行方案：{Summary(t)}"));
            }
            var previous = unified?.Methods?.Plan.Totals;
            if (unified != null)
            {
                if (unified.Receive(plan, now) is not { } entry) return;
                if (unified.Remnants?.Key == entry.Key) remnantSeed = packed;
                if (unified.Methods?.Key == entry.Key)
                {
                    unifiedSeed = packed;
                    methodsAt = now;
                }
                if (previous == null || UnifiedRoles.Core(previous.Value) != UnifiedRoles.Core(t))
                {
                    methodStage = remnantStage = "未启动";
                    RecordCore(0);
                    barsAt = now;
                    if (previous?.Stock10 != t.Stock10) lengthAt = now;
                    changed.Add(0);
                }
                else Add(new(now, SearchEventKind.Alternative, GoalGroup.Unified, $"统一方案更新：{Summary(t)}"));
            }
            else
            {
                var entry = new SearchPortfolio.Entry(plan, SearchOffer.KeyFor(plan), PlanProfile.Measure(plan), now);
                for (int i = 0; i < pools.Length; i++)
                {
                    var goal = GoalAt(i);
                    int before = pools[i].Count;
                    var change = pools[i].Consider(entry);
                    if (change == SearchPortfolio.Change.None) continue;
                    changed.Add(i);
                    if (change == SearchPortfolio.Change.Core)
                    {
                        RecordCore(i);
                        if (i == 0)
                        {
                            barsAt = now;
                            if (preferYield && packed.Totals.Stock10 != packedBest[1]?.Totals.Stock10) lengthAt = now;
                        }
                        else if (preferYield) methodsAt = now;
                        else lengthAt = now;
                    }
                    else
                    {
                        if (preferYield && i == 1 && pools[i].Default?.Key == entry.Key)
                            packedBest[i] = packed;
                        string note = entry.Profile.CompareWith(pools[i].Default!.Profile);
                        string action = pools[i].Count > before ? "加入新备选" : "更优备选替换旧方案";
                        Add(new(now, SearchEventKind.Alternative, goal, $"{action}（{Summary(t)}）：{note}"));
                    }
                }
                if (changed.Count == 0) return;
            }
            stagnation.Accept(now);
            if (!preferYield && pools.Length == 2)
            {
                bool merged = SameCore();
                if (merged != combined && (combined.HasValue || merged))
                    Add(new(now, SearchEventKind.Grouping, null, merged ? "根数和总用料一致，合并显示。" : "核心指标不同，恢复分开显示。"));
                combined = merged;
            }
            if (preferYield && unified == null) RefreshPatternProof();
            Publish();
        }
        foreach (int i in changed) legacyProgress?.Invoke(i == 1, t.Bars);

        void RecordCore(int index)
        {
            packedBest[index] = packed;
            var proofJob = proofSessions[index];
            proofJob.Accept(new(proofJob.Request.JobId,
                new(packed.Input.Id, order.Material, ToPatterns(packed), packed.Totals)));
            proofs[index] = Proof(proofJob, packed);
            Add(new(now, SearchEventKind.Core, GoalAt(index), $"核心指标更新：{Summary(t)}"));
        }
    }

    private GoalGroup GoalAt(int index) => unified != null ? GoalGroup.Unified : preferYield
        ? index == 0 ? GoalGroup.MinimumBars : GoalGroup.MinimumMethods
        : index == 0 ? GoalGroup.Bars : GoalGroup.Length;

    private void RefreshPatternProof()
    {
        if (unified != null || proofs[0] is not { } baseProof || pools[1].Default?.Plan.Totals is not { } methodPlan) return;
        bool certified = IndependentBounds.Methods(order, methodPlan, baseProof, false);
        proofs[1] = baseProof with
        {
            Secondary = certified,
            Source = certified ? baseProof.Source + " / 单一切法整除与容量检验" : baseProof.Source
        };
    }

    private static string Summary(PlanTotals t) =>
        $"{t.Bars} 根，{InputNumbers.FormatLength10(t.Stock10)} mm，{t.PatternCount} 种切法，利用率 {t.Utilization * 100:0.####}%";

    private void Add(SearchEvent item)
    {
        const int limit = 160;
        if (events.Count >= limit)
        {
            int remove = events.FindIndex(x => x.Kind is SearchEventKind.Alternative or SearchEventKind.Grouping);
            events.RemoveAt(remove >= 0 ? remove : 2);
        }
        events.Add(item);
    }

    private void Publish(SolveResult? terminal = null)
    {
        var result = terminal ?? new(StopReason.Searching, "后台寻优中。", Elapsed, settings, peak, null);
        List<Outcome> outcomes = [];
        ImmutableArray<SearchGroup> groups = [];
        if (unified == null)
        {
            for (int i = 0; i < pools.Length; i++)
                if (pools[i].Default is { } p && proofs[i] is { } e) outcomes.Add(new(i == 1, p.Plan, e, result));
            groups = SameCore()
                ? [new(GoalGroup.Combined, pools[0].Offers(pools[1]))]
                : [.. Enumerable.Range(0, pools.Length).Where(i => pools[i].Default != null)
                    .Select(i => new SearchGroup(GoalAt(i), pools[i].Offers()))];
        }
        else if (unified.Methods is { } chosen && proofs[0] is { } mainProof)
        {
            bool methodCertified = UnifiedMethodsProven();
            outcomes = [new(false, chosen.Plan, mainProof, result)];
            groups = [new(GoalGroup.Unified, unified.Offers(methodCertified))];
        }
        if (preferYield && groups.Length == 2)
        {
            var keysA = groups[0].Offers.Select(o => o.Key).ToHashSet();
            var keysB = groups[1].Offers.Select(o => o.Key).ToHashSet();
            groups = [.. groups.Select((g, i) => new SearchGroup(g.Goal, [.. g.Offers.Select(o =>
                (i == 0 ? keysB : keysA).Contains(o.Key) ?
                    o with { Note = "两类均已找到此组合。 " + o.Note } : o)]))];
        }
        var timeline = new SearchTimeline(RunId, began, result.Elapsed, first, stagnation.LastAccepted, barsAt, lengthAt,
            terminal?.Reason, result.Detail, [.. events], methodsAt);
        Volatile.Write(ref current, new(order, [.. outcomes], new(timeline, groups, ++revision, unified != null)));
    }

    private Guid RunId { get; } = Guid.NewGuid();

    public static ImmutableArray<CandidatePattern> ToPatterns(VerifiedPlan plan) =>
        [.. plan.Patterns.Select(p => new CandidatePattern(plan.Input.Material, p.Stock10, p.Cuts, p.Repeat, p.Waste10))];

    private Evidence Proof(SolveSession job, VerifiedPlan packed)
    {
        var t = packed.Totals;
        long stock = job.Consumption(packed);
        if (!job.Request.LengthFirst)
        {
            var a = job.Assess(job.Best!);
            return new(a.BarLowerBound, stock - a.WasteGap10,
                a.BarsProven, a.AverageProven, a.BarEvidence + " / " + a.WasteEvidence);
        }
        if (job.ExactLength is { } exact)
        {
            long minimum = exact.Stock10;
            if (minimum > stock || minimum == stock && exact.Bars > t.Bars)
                throw new InvalidDataException("利用率界与已验结果冲突。");
            return new(exact.Bars, minimum, minimum == stock,
                minimum == stock && exact.Bars == t.Bars, "完整分组");
        }
        if (reachability is { } reachable)
        {
            independentLower ??= reachable.FirstAtLeast(IndependentBounds.Stock(order, physical.Product10)) ?? physical.Product10;
            long lowerBound = independentLower.Value;
            long preciseBars = reachable.BarLowerBound(stock);
            if (lowerBound > stock || preciseBars > t.Bars) throw new InvalidDataException("独立下界与已验结果冲突。");
            bool lengthKnown = stock == lowerBound;
            return new(preciseBars, lowerBound, lengthKnown, lengthKnown && t.Bars == preciseBars,
                "独立单根容量、定尺总长与根数下界");
        }
        long g = 0;
        foreach (long size in order.Stocks10)
            for (long d = size; d != 0;) (g, d) = (d, g % d);
        long required = order.Between ? physical.Product10 : packed.Input.Product10;
        long lower = checked(((required - 1) / g + 1) * g);
        long bars = (stock - 1) / order.Stocks10.Max() + 1;
        return new(bars, lower, lower == stock, lower == stock && bars == t.Bars, "净长、定尺公约数与最长定尺");
    }
}
