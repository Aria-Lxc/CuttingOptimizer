using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Desktop;

internal sealed record SavedPlan(bool LengthFirst, ImmutableArray<VerifiedPattern> Patterns,
    PlanTotals Totals, decimal Utilization, ImmutableArray<StockUsage> Usage, Evidence Proof, SolveResult Result);
internal sealed record SavedOffer(string Key, string Name, ImmutableArray<VerifiedPattern> Patterns,
    PlanTotals Totals, PlanProfile Profile, TimeSpan? FoundAt, string Note);
internal sealed record SavedGroup(GoalGroup Goal, ImmutableArray<SavedOffer> Offers);
internal sealed record SavedSearch(SearchTimeline Timeline, ImmutableArray<SavedGroup> Groups, string? Selection,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GoalGroup? SelectionGoal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FewerTailsFirst = false);

internal sealed record HistoryEntry(Guid Id, DateTimeOffset Time, OrderSpec Order,
    ImmutableArray<SavedPlan> Plans, Difference? Comparison,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SavedSearch? Search = null)
{
    public static HistoryEntry Capture(Calculation run, bool stable = false, string? selection = null, GoalGroup? selectionGoal = null)
    {
        if (!run.Successful && !(stable && run.Report?.Timeline.Reason is null && run.Report is not null &&
            run.Plans.Length == run.ExpectedPlanCount))
            throw new InvalidOperationException("没有可保存的完整已校验方案。");
        var snapshot = run.Report;
        var search = snapshot is null ? null : new SavedSearch(snapshot.Timeline,
            [.. snapshot.Groups.Select(g => new SavedGroup(g.Goal, [.. g.Offers.Select(o =>
                new SavedOffer(o.Key, o.Name, o.Plan.Patterns, o.Plan.Totals, o.Profile, o.FoundAt, o.Note))]))],
            snapshot.Groups.SelectMany(g => g.Offers).Any(o => o.Key == selection) ? selection : null,
            snapshot.Groups.Any(g => g.Goal == selectionGoal && g.Offers.Any(o => o.Key == selection))
                ? selectionGoal : null, snapshot.FewerTailsFirst);
        return new(stable && snapshot is not null ? snapshot.Timeline.Id : Guid.NewGuid(),
            stable && snapshot is not null ? snapshot.Timeline.Started : DateTimeOffset.Now,
            run.Order, [.. run.Plans.Select(p =>
                new SavedPlan(p.LengthFirst, p.Plan.Patterns, p.Plan.Totals, p.Plan.Totals.Utilization,
                    p.Plan.Usage, p.Proof, p.Result))], run.Comparison, search);
    }

    public Calculation Open()
    {
        bool revised = Search?.Groups.Any(g => g.Goal == GoalGroup.MinimumMethods) == true;
        bool unified = Search?.Groups.Any(g => g.Goal == GoalGroup.Unified) == true;
        if (unified && revised) throw new InvalidDataException("历史的旧与新方案类型不能混用。");
        int goalCount = unified ? 1 : revised || Order.Stocks10.Length > 1 ? 2 : 1;
        if (Id == Guid.Empty || Plans.IsDefaultOrEmpty || Plans.Length != goalCount)
            throw new InvalidDataException("历史记录不完整。");
        bool legacyStatus = (unified || revised) && Plans.Any(x =>
            x.Proof?.Source.Contains("目标余料带") == true || x.Proof?.Source.Contains("完整定长切法模型") == true ||
            x.Result.Detail.Contains("辅助方案搜索完成") || x.Result.Detail.Contains("核心目标未全部证优"));
        const string historyDetail = "旧版搜索已结束。原始过程记录仅供参考，证明状态以当前复核为准。";
        ImmutableArray<Outcome> outcomes = [.. Plans.Select((item, index) =>
        {
            var plan = Order.Verify(item.Patterns, item.Totals);
            if (item.LengthFirst != (index == 1) || !plan.Usage.SequenceEqual(item.Usage) ||
                item.Utilization != plan.Totals.Utilization || item.Proof is null ||
                item.Result.Elapsed < TimeSpan.Zero || item.Proof.Secondary && !item.Proof.Primary ||
                ((!unified && !revised && !item.LengthFirst || item.Proof.Primary) && item.Proof.BarBound > plan.Totals.Bars) ||
                item.Proof.LengthBound10 > plan.Totals.Stock10)
                throw new InvalidDataException("历史记录统计不一致。");
            // 旧记录可能直接引用了 Worker 的界或切法标记。保留原始归档，回看时不重新求解。
            var proof = item.Proof;
            if ((unified || revised) && proof.Source.Contains("目标余料带"))
                proof = new(0, plan.Totals.Product10, false, false, "旧记录仅复核物料，原求解器下界未经独立验证");
            else if (revised && index == 1 && proof.Source.Contains("完整定长切法模型"))
                proof = proof with { Secondary = false };
            return new Outcome(item.LengthFirst, plan, proof,
                legacyStatus && item.Result.Reason == StopReason.Completed ?
                    item.Result with { Detail = historyDetail } : item.Result);
        })];
        if (revised && (outcomes[0].Plan.Totals.Stock10 != outcomes[1].Plan.Totals.Stock10 ||
            outcomes[0].Plan.Totals.Bars > outcomes[1].Plan.Totals.Bars ||
            outcomes[0].Plan.Totals.PatternCount < outcomes[1].Plan.Totals.PatternCount ||
            outcomes[0].Proof.Primary != outcomes[1].Proof.Primary))
            throw new InvalidDataException("两类同用料方案的指标不一致。");
        SearchReport? report = null;
        if (Search is { } saved)
        {
            var t = saved.Timeline;
            bool shared = !revised && outcomes.Length == 2 &&
                (outcomes[0].Plan.Totals.Bars, outcomes[0].Plan.Totals.Stock10) ==
                (outcomes[1].Plan.Totals.Bars, outcomes[1].Plan.Totals.Stock10);
            if (t.Id == Guid.Empty || t.Elapsed < TimeSpan.Zero || t.Events.IsDefaultOrEmpty || t.Events.Length > 160 ||
                t.FirstFeasible is null || t.Events.Any(e => e.At < TimeSpan.Zero || e.At > t.Elapsed) ||
                !t.Events.Select(x => x.At).SequenceEqual(t.Events.Select(x => x.At).Order()) ||
                saved.Groups.IsDefaultOrEmpty || saved.Groups.Length != (shared ? 1 : goalCount))
                throw new InvalidDataException("历史寻优记录不完整。");
            ImmutableArray<SearchGroup> groups = [.. saved.Groups.Select((g, i) =>
            {
                var allowed = unified ? GoalGroup.Unified : revised ? i == 0 ? GoalGroup.MinimumBars : GoalGroup.MinimumMethods :
                    shared ? GoalGroup.Combined : i == 0 ? GoalGroup.Bars : GoalGroup.Length;
                var core = outcomes[i].Plan;
                var goal = core.Totals;
                if (g.Goal != allowed || g.Offers.IsDefaultOrEmpty || g.Offers.Length > 5 ||
                    g.Offers.Select(o => o.Key).Distinct(StringComparer.Ordinal).Count() != g.Offers.Length ||
                    (unified ? g.Offers.Length < 2 || g.Offers[0].Key != UnifiedRoles.MethodsKey ||
                        g.Offers[1].Key != UnifiedRoles.RemnantsKey || g.Offers[0].Name != UnifiedRoles.MethodsName ||
                        g.Offers[1].Name != UnifiedRoles.RemnantsName :
                        g.Offers[0].Key != SearchOffer.KeyFor(core)))
                    throw new InvalidDataException("历史类别、去重或默认方案不一致。");
                var group = new SearchGroup(g.Goal, [.. g.Offers.Select((o, j) =>
                {
                    var plan = Order.Verify(o.Patterns, o.Totals);
                    var profile = PlanProfile.Measure(plan);
                    bool methodGroup = revised && i == 1;
                    if (plan.Totals.Stock10 != goal.Stock10 ||
                        (methodGroup ? plan.Totals.PatternCount != goal.PatternCount ||
                            plan.Totals.Bars < goal.Bars : plan.Totals.Bars != goal.Bars) ||
                        o.Key != (unified ? UnifiedRoles.KeyAt(j,plan) : SearchOffer.KeyFor(plan)) || o.Profile != profile ||
                        o.FoundAt is TimeSpan at && (at < TimeSpan.Zero || at > t.Elapsed))
                        throw new InvalidDataException("历史备选方案与核心指标或统计不符。");
                    string note = unified && j == 0
                        ? UnifiedRoles.MethodNote(Order, plan.Totals, outcomes[0].Proof) +
                          $" 最长余料 {InputNumbers.FormatLength10(profile.LongestWaste10)} mm / {profile.WasteBars} 根有余料。"
                        : o.Note;
                    return new SearchOffer(o.Key, o.Name, plan, profile, o.FoundAt, note);
                })]);
                if (unified)
                {
                    // 旧 v5 记录按生成时的最长整段优先顺序复核，混合保存后仍保留各自规则。
                    (long,long,int) Rank(PlanProfile p) => saved.FewerTailsFirst
                        ? UnifiedRoles.RemnantRank(p) : (-p.LongestWaste10,p.WasteBars,p.Methods);
                    var a = group.Offers[0];
                    var b = group.Offers[1];
                    if (SearchOffer.KeyFor(a.Plan) != SearchOffer.KeyFor(core) ||
                        group.Offers.Any(x => x.Profile.Methods < a.Profile.Methods ||
                            Rank(x.Profile).CompareTo(Rank(b.Profile)) < 0) ||
                        group.Offers.Skip(2).Any(x => x.Key == SearchOffer.KeyFor(a.Plan) || x.Key == SearchOffer.KeyFor(b.Plan)))
                        throw new InvalidDataException("统一方案的角色或备选与主指标不一致。");
                }
                return group;
            })];
            if (saved.Selection != null && !groups.Any(g => (saved.SelectionGoal == null || g.Goal == saved.SelectionGoal) &&
                g.Offers.Any(o => o.Key == saved.Selection)) || saved.Selection == null && saved.SelectionGoal != null)
                throw new InvalidDataException("历史选择的方案不在记录中。");
            if (legacyStatus && t.Reason == StopReason.Completed)
                t = t with { Detail = historyDetail, Events = [.. t.Events.Select(e =>
                    e.Kind == SearchEventKind.Finished ? e with { Detail = "旧版原始记录　" + e.Detail } : e)] };
            report = new(t, groups, 0, saved.FewerTailsFirst);
        }
        var result = new Calculation(Order, outcomes, report);
        bool recovered = report != null && report.Timeline.Reason is null &&
            outcomes.All(p => p.Result.Reason == StopReason.Searching);
        if ((!result.Successful && !recovered) || result.Comparison != Comparison)
            throw new InvalidDataException("历史方案或对比不完整。");
        return result;
    }
}

// 同目录写入、刷盘后原子替换；一个运行 ID 在长算及结束过程中始终只占一条。
internal sealed class HistoryStore(string path, string? legacyPath = null, string? olderPath = null, string? oldestPath = null, string? firstPath = null, string? originalPath = null)
{
    private sealed record Envelope(int Version, HistoryEntry[] Entries, string Digest);
    private static readonly JsonSerializerOptions Json = SolveSession.Protocol;
    internal static HistoryStore Local()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuttingOptimizer-GitHub");
        return new(Path.Combine(dir, "history-v6.json"), Path.Combine(dir, "history-v5.json"), Path.Combine(dir, "history-v4.json"),
            Path.Combine(dir, "history-v3.json"), Path.Combine(dir, "history-v2.json"), Path.Combine(dir, "history.json"));
    }

    private static string Digest(HistoryEntry[] entries) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entries, Json)));

    private FileStream Acquire()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        for (int i = 0; ; i++)
        {
            try { return File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (i < 20) { Thread.Sleep(25); }
        }
    }

    private HistoryEntry[] Read() => Read(out _, false);

    private HistoryEntry[] Read(out bool recovered, bool allowRecovery)
    {
        recovered = false;
        byte[]? bytes = null;
        foreach (var filePath in new[] { path, legacyPath, olderPath, oldestPath, firstPath, originalPath })
        {
            if (filePath is null) continue;
            try { bytes = File.ReadAllBytes(filePath); break; }
            catch (FileNotFoundException) { }
        }
        if (bytes is null) return [];
        var valid = new List<HistoryEntry>();
        try
        {
            Validate(bytes, valid);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!allowRecovery)
                throw new InvalidDataException("历史文件校验失败。下次成功保存将先备份原文件，再保留校验通过的记录。", ex);
            // 未验证整档摘要时 valid 为空。备份失败必须中止，不能覆盖原件。
            using var archive = new FileStream(path + "." + Guid.NewGuid().ToString("N") + ".bad",
                FileMode.CreateNew, FileAccess.Write, FileShare.None);
            archive.Write(bytes);
            archive.Flush(true);
            recovered = true;
        }
        return [.. valid];
    }

    private static void Validate(byte[] bytes, List<HistoryEntry> valid)
    {
        var file = ReadEnvelope(bytes);
        if (file is not { Version: 1 or 2 or 3 or 4 or 5 or 6, Entries.Length: <= 5 } || file.Digest != Digest(file.Entries) ||
            file.Entries.Select(e => e.Id).Distinct().Count() != file.Entries.Length)
            throw new InvalidDataException("历史摘要、版本或记录编号异常。");
        Exception? error = null;
        foreach (var entry in file.Entries)
        {
            try { entry.Open(); valid.Add(entry); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { error ??= ex; }
        }
        if (error != null) throw new InvalidDataException("部分历史记录未通过校验。", error);
    }

    // 早期记录可能省略材料名。先按原始记录验证摘要，再仅补名称，不放宽其他字段的校验。
    private static Envelope? ReadEnvelope(byte[] bytes)
    {
        try
        {
            var file = JsonSerializer.Deserialize<Envelope>(bytes, Json);
            if (file is null || file.Digest != Digest(file.Entries) ||
                file.Entries.All(e => !string.IsNullOrWhiteSpace(e.Order.Material))) return file;
            return NormalizeNames(file);
        }
        catch (JsonException)
        {
            var root = JsonNode.Parse(bytes)!;
            var rows = root["Entries"]!.AsArray();
            if (rows.Count > 5 || root["Version"]!.GetValue<int>() is not (1 or 2 or 3 or 4 or 5 or 6) ||
                Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows, Json))) !=
                    root["Digest"]!.GetValue<string>()) throw;
            bool missing = false;
            foreach (var row in rows)
            {
                var order = row!["Order"]!.AsObject();
                if (order["Material"] is not null) continue;
                order["Material"] = WorkSheet.MaterialName(null);
                missing = true;
            }
            if (!missing) throw;
            return NormalizeNames(root.Deserialize<Envelope>(Json)!);
        }

        static Envelope NormalizeNames(Envelope source)
        {
            HistoryEntry[] entries = [.. source.Entries.Select(e => string.IsNullOrWhiteSpace(e.Order.Material)
                ? e with { Order = e.Order with { Material = WorkSheet.MaterialName(null) } } : e)];
            return source with { Entries = entries, Digest = Digest(entries) };
        }
    }

    public HistoryEntry[] List()
    {
        using var handle = Acquire();
        return Read();
    }

    public bool Add(Calculation run) => Save(HistoryEntry.Capture(run));
    public bool SaveRun(Calculation run, string? selection, GoalGroup? pickedGroup = null) =>
        Save(HistoryEntry.Capture(run, true, selection, pickedGroup));

    private bool Save(HistoryEntry entry)
    {
        using var handle = Acquire();
        entry.Open();
        var old = Read(out bool reset, true);
        Write([.. old.Where(e => e.Id != entry.Id).Prepend(entry).OrderByDescending(e => e.Time).Take(5)]);
        return reset;
    }

    public void Delete(Guid? id)
    {
        using var handle = Acquire();
        Write(id is null ? [] : [.. Read().Where(x => x.Id != id)]);
    }

    public void DeleteChecked(IReadOnlySet<Guid> ids)
    {
        using var handle = Acquire();
        var entries = Read();
        Write([.. entries.Where(e => !ids.Contains(e.Id))]);
    }

    public void Remember(Guid id, string key, GoalGroup? pickedGroup = null)
    {
        using var handle = Acquire();
        var entries = Read();
        int index = Array.FindIndex(entries, e => e.Id == id);
        if (index < 0 || entries[index].Search is not { } saved ||
            (saved.Selection, saved.SelectionGoal) == (key, pickedGroup) ||
            !saved.Groups.Any(g => (pickedGroup == null || g.Goal == pickedGroup) && g.Offers.Any(o => o.Key == key))) return;
        entries[index] = entries[index] with { Search = saved with { Selection = key, SelectionGoal = pickedGroup } };
        Write(entries);
    }

    private void Write(HistoryEntry[] entries)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, new Envelope(entries.Any(e => e.Search?.FewerTailsFirst == true) ? 6 : entries.Any(e => e.Search?.Groups.Any(g => g.Goal == GoalGroup.Unified) == true) ? 5 : entries.Any(e => e.Search?.Groups.Any(g => g.Goal == GoalGroup.MinimumMethods) == true) ? 4 : 2, entries, Digest(entries)), Json);
                stream.Flush(true);
            }
            Validate(File.ReadAllBytes(temp), []);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
