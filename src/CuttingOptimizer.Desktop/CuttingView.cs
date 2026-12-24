using System.Collections.Immutable;
using System.Windows;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Desktop;

public partial class MainWindow
{
    private const int PageSize = 24;
    internal sealed record CutLine(string Number, string Stock, string Formula, string Waste);
    private sealed record VariantChoice(SearchOffer Offer, bool Old, bool ShowMetrics = false)
    {
        public override string ToString() => Old ? "先前选中 · 已非推荐" : ShowMetrics ?
            Offer.Key == UnifiedRoles.RemnantsKey
                ? $"{Offer.Name} · {Offer.Profile.WasteBars} 根有余料 / 最长 {Mm(Offer.Profile.LongestWaste10)} mm"
                : $"{Offer.Name} · {Offer.Profile.Methods} 种 / 最长余料 {Mm(Offer.Profile.LongestWaste10)} mm"
            : Offer.Name;
    }

    private ImmutableArray<SearchGroup> displayGroups = [];
    private Calculation? pendingDisplay;
    private SearchOffer? shownOffer;
    private GoalGroup displayedGoal;
    private bool manualSelection, changingView, pinnedOld;
    private bool draftChanged;

    private static string Rate(PlanTotals t) => t.Stock10 > t.Product10 && t.Utilization > .9999m ? ">99.99%" :
        t.Utilization < .0001m ? "<0.01%" : (t.Utilization * 100).ToString("0.##") + "%";

    internal static string NameOf(GoalGroup goal) => goal switch
    {
        GoalGroup.Bars => "A  根数优先",
        GoalGroup.Length => "B  利用率优先",
        GoalGroup.MinimumBars => "根数最少",
        GoalGroup.Unified => "统一方案",
        GoalGroup.MinimumMethods => "切法最少",
        _ => "根数与利用率兼优"
    };

    private static string ClockText(TimeSpan elapsed) => $"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    private static string SeenAt(TimeSpan? elapsed) => elapsed is { } e ? ClockText(e) : "未记录";
    private string? SelectionKey => !pinnedOld && manualSelection ? shownOffer?.Key : null;

    private void ClearResultSelectors()
    {
        changingView = true;
        try
        {
            Plans.Items.Clear();
            Variants.ItemsSource = null;
            Plans.IsEnabled = Variants.IsEnabled = false;
            Plans.Visibility = Variants.Visibility = Visibility.Collapsed;
            shownOffer = null;
            pendingDisplay = null;
            displayGroups = [];
            manualSelection = pinnedOld = false;
            SearchPanel.Visibility = Visibility.Collapsed;
            SearchEvents.ItemsSource = null;
        }
        finally { changingView = false; }
    }

    internal static ImmutableArray<SearchGroup> GroupsOf(Calculation run) => run.Report?.Groups ?? OldGroups(run);

    private static ImmutableArray<SearchGroup> OldGroups(Calculation run)
    {
        var raw = run.Plans.Select(p => new SearchOffer(SearchOffer.KeyFor(p.Plan), "默认方案", p.Plan,
            PlanProfile.Measure(p.Plan), null, "旧版记录未保存方案发现时间或寻优过程。")).ToArray();
        if (run.Comparison is { ExtraBars: 0, Saved10: 0 })
            return [new(GoalGroup.Combined, raw[0].Key == raw[1].Key ? [raw[0]] :
                [raw[0], raw[1] with { Name = "另一类别原方案" }])];
        return [.. raw.Select((p, i) => new SearchGroup(
            run.Plans[i].LengthFirst ? GoalGroup.Length : GoalGroup.Bars, [p]))];
    }

    internal void ShowCalculation(Calculation run, string? prefer = null, GoalGroup? preferGoal = null)
    {
        if (Plans.IsDropDownOpen || Variants.IsDropDownOpen)
        {
            pendingDisplay = run;
            return;
        }
        pendingDisplay = null;
        if (run.Report is { } report)
            SearchEvents.ItemsSource = report.Timeline.Events.Select(e => $"{ClockText(e.At)}  " +
                (e.Goal is { } g ? NameOf(g) + "：" : "") + e.Detail).ToArray();
        if (run.Plans.IsEmpty) return;
        calculation = run;
        var groups = GroupsOf(run);
        string? key = prefer ?? (manualSelection ? shownOffer?.Key : null);
        if (prefer != null) manualSelection = true;
        int index = -1;
        if (key != null)
        {
            index = Array.FindIndex(groups.ToArray(), g => g.Goal == (preferGoal ?? displayedGoal) && g.Offers.Any(o => o.Key == key));
            if (index < 0) index = Array.FindIndex(groups.ToArray(), g => g.Offers.Any(o => o.Key == key));
        }
        if (index < 0 && manualSelection) index = Array.FindIndex(groups.ToArray(), g => g.Goal == displayedGoal);
        if (index < 0) index = 0;
        bool sameGroups = displayGroups.Select(g => g.Goal).SequenceEqual(groups.Select(g => g.Goal));
        displayGroups = groups;
        changingView = true;
        try
        {
            if (!sameGroups)
            {
                Plans.Items.Clear();
                foreach (var g in groups) Plans.Items.Add(NameOf(g.Goal));
            }
            Plans.SelectedIndex = index;
            Plans.Visibility = groups.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            Plans.IsEnabled = groups.Length > 1;
            var keep = prefer == null ? shownOffer : null;
            if (run.UsesMinimumMethods && keep?.Plan.Totals.Stock10 > groups[index].Offers[0].Plan.Totals.Stock10)
                keep = null;
            SetupVariants(groups[index], key, keep);
        }
        finally { changingView = false; }
        UpdateComparison(run);
        PaintSelected(resetPage: false);
    }

    private void RefreshPending()
    {
        if (pendingDisplay is { } pending) ShowCalculation(pending);
    }

    private void OnGroupSelection()
    {
        if (changingView || Plans.SelectedIndex < 0 || Plans.SelectedIndex >= displayGroups.Length) return;
        manualSelection = true;
        changingView = true;
        try { SetupVariants(displayGroups[Plans.SelectedIndex], null, null); }
        finally { changingView = false; }
        PaintSelected(resetPage: true);
        RememberSelection();
    }

    private void OnVariantSelection()
    {
        if (changingView || Variants.SelectedItem is not VariantChoice) return;
        manualSelection = true;
        PaintSelected(resetPage: true);
        RememberSelection();
    }

    private void SetupVariants(SearchGroup group, string? preferred, SearchOffer? prior)
    {
        displayedGoal = group.Goal;
        var choices = group.Offers.Select(o => new VariantChoice(o, false, group.Goal == GoalGroup.Unified)).ToList();
        int index = preferred is null ? 0 : choices.FindIndex(v => v.Offer.Key == preferred);
        if (index == -1 && prior?.Key == preferred && group.Goal != GoalGroup.Unified)
        {
            index = choices.Count;
            choices.Add(new(prior!, true));
        }
        var old = Variants.ItemsSource as VariantChoice[];
        var next = choices.ToArray();
        if (old is null || !old.SequenceEqual(next)) Variants.ItemsSource = next;
        Variants.SelectedIndex = Math.Max(0, index);
        Variants.IsEnabled = choices.Count > 1;
        Variants.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateComparison(Calculation run)
    {
        ComparisonBox.Visibility = run.Plans.Length == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (run.Comparison is not { } diff) return;
        if (run.UsesMinimumMethods)
        {
            var a = run.Plans[0].Plan.Totals;
            var b = run.Plans[1].Plan.Totals;
            string SummaryFor(string name, PlanTotals t) => $"{name}　{t.Bars} 根　{t.PatternCount} 种切法";
            CompareA.Text = SummaryFor("根数最少", a);
            CompareB.Text = SummaryFor("切法最少", b);
            Delta.Text = $"用料均为 {Mm(a.Stock10)} mm，利用率 {Rate(a)}。" +
                (a.Bars == b.Bars && a.PatternCount == b.PatternCount ? "两类核心指标一致，组合可不同。" :
                    $"切法类{(a.Bars == b.Bars ? "根数相同" : $"多 {b.Bars - a.Bars} 根")}、少 {a.PatternCount - b.PatternCount} 种切法。");
            return;
        }
        static string Summary(Outcome p)
        {
            var t = p.Plan.Totals;
            return $"{NameOf(p.LengthFirst ? GoalGroup.Length : GoalGroup.Bars)}　{Rate(t)}　{t.Bars} 根　用料 {Mm(t.Stock10)} mm　余料 {Mm(t.Waste10)} mm";
        }
        CompareA.Text = Summary(run.Plans[0]);
        CompareB.Text = Summary(run.Plans[1]);
        var points = diff.Points is > 0 and < 0.0001m ? "<0.0001" : $"{diff.Points:0.####}";
        Delta.Text = diff.ExtraBars == 0 && diff.Saved10 == 0
            ? "核心指标完全相同；已合并展示，两个目标的独立证明仍保留。"
            : $"B 比 A 多 {diff.ExtraBars} 根，节省 {Mm(diff.Saved10)} mm，利用率提高 {points} 个百分点。";
    }

    private void PaintSelected(bool resetPage)
    {
        if (calculation is not { } view || Variants.SelectedItem is not VariantChoice choice) return;
        bool changed = shownOffer is null || choice.Offer.Key != shownOffer.Key || SearchOffer.KeyFor(choice.Offer.Plan) != SearchOffer.KeyFor(shownOffer.Plan);
        shownOffer = choice.Offer;
        shown = choice.Offer.Plan;
        pinnedOld = choice.Old;
        var t = shown.Totals;
        var p = choice.Offer.Profile;
        BarCount.Text = $"共需 {t.Bars} 根母料";
        PlanTitle.Text = "下料方案 · " + NameOf(displayedGoal).Replace("A  ", "").Replace("B  ", "");
        Metrics.Text = $"母料总长 {Mm(t.Stock10)} mm　成品 {t.Pieces} 件，净长 {Mm(t.Product10)} mm　利用率 {Rate(t)}\n" +
            $"{p.Methods} 种切法　无余料 {p.ZeroWasteBars} 根　有余料 {p.WasteBars} 根　最长余料 {Mm(p.LongestWaste10)} mm\n" +
            $"单一尺寸 {p.SingleSizeBars} 根　每根平均 {(decimal)p.SizeOccurrences / t.Bars:0.##} 种尺寸";
        VariantNote.Text = (choice.Old ? "这是之前选中的旧方案，已不属于当前推荐；可以继续查看或导出。" : choice.Offer.Note) +
            (choice.Offer.FoundAt is { } at ? $"　发现于 {ClockText(at)}" : "");
        Usage.Text = string.Join("    /    ", shown.Usage.Where(u => u.Bars > 0).Select(u => $"{Mm(u.Stock10)} mm × {u.Bars} 根"))
            + $"　锯缝损耗 {Mm(t.KerfLoss10)} mm　总余料 {Mm(t.Waste10)} mm";
        Usage.ToolTip = Usage.Text;
        var item = view.Plans.First(o => o.LengthFirst == (displayedGoal is GoalGroup.Length or GoalGroup.MinimumMethods));
        if (view.UsesUnified)
        {
            var e = item.Proof;
            Proof.Foreground = e.Secondary ? Accent : Paint("#945317");
            Proof.Text = (e.Primary ? "已证最高利用率。" : "当前最高已知利用率，未证明。") +
                (e.Secondary ? "已证同用料根数最少。" : "当前同用料最少已知根数，未证明。");
            Bounds.Text = $"用料下界 {Mm(e.LengthBound10)} mm，差 {Mm(t.Stock10-e.LengthBound10)} mm" +
                (e.Primary ? $"；同用料根数下界 {e.BarBound} 根" : "");
            Bounds.ToolTip = e.Source;
        }
        else if (choice.Old)
        {
            Proof.Foreground = Paint("#945317");
            Proof.Text = "旧方案，不代表当前寻优结果。";
            Bounds.Text = "";
        }
        else if (view.UsesMinimumMethods)
        {
            var e = item.Proof;
            bool methods = displayedGoal == GoalGroup.MinimumMethods;
            Proof.Foreground = e.Secondary ? Accent : Paint("#945317");
            var main = e.Primary ? "已证最高利用率" : "当前最高已知利用率，尚未证优";
            var secondary = methods ? (e.Secondary ? "已证切法最少，同切法数下根数最少" : "目前找到的最少切法") :
                (e.Secondary ? "已证同用料根数最少" : "目前找到的最少根数");
            Proof.Text = $"{main}；{secondary}。";
            Bounds.Text = $"用料下界 {Mm(e.LengthBound10)} mm，差 {Mm(t.Stock10 - e.LengthBound10)} mm" +
                (e.Primary && !methods ? $"　同用料根数下界 {e.BarBound} 根" : "");
            Bounds.ToolTip = e.Source;
        }
        else if (displayedGoal == GoalGroup.Combined)
        {
            Proof.Foreground = view.Plans.All(o => o.Proof.Secondary) ? Accent : Paint("#945317");
            Proof.Text = string.Join("；", view.Plans.Select(o => (o.LengthFirst ? "B " : "A ") + DescribeProof(o)));
            Bounds.Text = string.Join("；", view.Plans.Select(o => BoundsFor(o, t)));
            Bounds.ToolTip = string.Join(" / ", view.Plans.Select(o => o.Proof.Source));
        }
        else
        {
            Proof.Foreground = item.Proof.Secondary ? Accent : Paint("#945317");
            Proof.Text = DescribeProof(item);
            Bounds.Text = BoundsFor(item, t);
            Bounds.ToolTip = item.Proof.Source + "。差距表示可能改善的上限。";
        }
        Termination.Text = item.Result.Reason == StopReason.Searching ? "" :
            (view.UsesUnified ? "" : item.Result.Detail + "　") +
            $"耗时 {item.Result.Elapsed.TotalSeconds:F2} 秒　峰值 {item.Result.PeakMemoryBytes / 1048576.0:F1} MiB";
        Empty.Visibility = Visibility.Collapsed;
        Output.Visibility = Visibility.Visible;
        Export.IsEnabled = !exportWriting;
        if (changed || resetPage)
        {
            UsageBox.ScrollToTop();
            ChangePage(0);
        }
    }

    private static string DescribeProof(Outcome item) => item.LengthFirst
        ? item.Proof.Secondary ? "已证总用料最短且同用料下根数最少" :
            item.Proof.Primary ? "已证总用料最短，同用料下根数未证优" : "当前最佳已知，总用料未证优"
        : item.Proof.Secondary ? "已证根数最少且同根数下总用料最短" :
            item.Proof.Primary ? "已证根数最少，同根数下总用料未证优" : "当前最佳已知，根数未证优";

    private static string BoundsFor(Outcome item, PlanTotals t)
    {
        var a = item.Proof;
        return item.LengthFirst
            ? $"用料下界 {Mm(a.LengthBound10)} mm，差 {Mm(t.Stock10 - a.LengthBound10)} mm" +
                (a.Primary ? $"　同用料根数下界 {a.BarBound}，差 {t.Bars - a.BarBound} 根" : "")
            : $"根数下界 {a.BarBound}，差 {t.Bars - a.BarBound} 根　同根数用料下界 {Mm(a.LengthBound10)} mm，差 {Mm(t.Stock10 - a.LengthBound10)} mm";
    }

    private void UpdateSearchArea(Calculation? run, TimeSpan elapsed, TimeSpan? idle, bool recovered = false)
    {
        if (run?.Report is not { } report)
        {
            SearchPanel.Visibility = Visibility.Collapsed;
            return;
        }
        var trace = report.Timeline;
        SearchPanel.Visibility = Visibility.Visible;
        var headline = recovered ? "已恢复最近安全保存的结果" :
            trace.Reason is null ? (run.Order.Settings.Mode == SolveMode.Extreme ? "极限寻优中" : "后台计算中") : trace.Detail;
        SearchState.Text = $"本单 {run.Order.Material}　{headline}　已用 {ClockText(elapsed)}" +
            (draftChanged ? "　录入区的更改只用于下一次计算" : "");
        if (report.Groups.IsEmpty)
        {
            SearchTiming.Text = "正在寻找首个完整可行方案；尚未开始无有效新解计时。";
            return;
        }
        string counts = string.Join("　", report.Groups.Select(g => $"{NameOf(g.Goal)} {g.Offers.Length}/5 种"));
        string idleText = idle is { } limit && trace.Reason is null && !recovered && trace.LastAccepted is { } last
            ? $"　无有效新解 {ClockText(elapsed - last)}　自动停止剩余 {ClockText(elapsed - last >= limit ? TimeSpan.Zero : limit - (elapsed - last))}"
            : "";
        string best = string.Join("　", run.Plans.Select(p => p.LengthFirst
            ? $"B 当前最高利用率 {Rate(p.Plan.Totals)}" : $"A 当前最少 {p.Plan.Totals.Bars} 根"));
        if (run.UsesMinimumMethods || run.UsesUnified)
        {
            SearchTiming.Text = $"当前利用率 {Rate(run.Plans[0].Plan.Totals)}　{counts}\n首解 {SeenAt(trace.FirstFeasible)}" +
                $"　根数组更新 {SeenAt(trace.BarsBestAt)}　切法组更新 {SeenAt(trace.MethodsBestAt)}" +
                $"　最近新解 {SeenAt(trace.LastAccepted)}{idleText}";
            return;
        }
        SearchTiming.Text = $"{best}　{counts}\n首解 {SeenAt(trace.FirstFeasible)}　根数最佳 {SeenAt(trace.BarsBestAt)}" +
            (run.Plans.Length > 1 ? $"　利用率最佳 {SeenAt(trace.LengthBestAt)}" : "") +
            $"　最近新解 {SeenAt(trace.LastAccepted)}{idleText}";
    }

    private void ChangePage(long number)
    {
        if (shown is null) return;
        bool grouped = GroupCuts.IsChecked == true;
        long count = grouped ? shown.Patterns.Length : shown.Totals.Bars;
        long last = (count - 1) / PageSize;
        page = Math.Clamp(number, 0, last);
        PageLabel.Text = $"{page + 1} / {last + 1}";
        Pages.Visibility = last > 0 ? Visibility.Visible : Visibility.Collapsed;
        Prev.IsEnabled = page > 0;
        Next.IsEnabled = page < last;
        var lines = new List<CutLine>(PageSize);
        long skip = page * PageSize, first = 1;
        foreach (var pattern in shown.Patterns)
        {
            long rows = grouped ? 1 : pattern.Repeat;
            if (skip < rows)
            {
                string formula = string.Join("  +  ", pattern.Cuts.Select(c => $"{Mm(c.Length10)}\u00a0×\u00a0{c.Quantity}"));
                for (long j = skip; j < rows && lines.Count < PageSize; j++)
                {
                    string label = grouped && pattern.Repeat > 1
                        ? $"第 {first}–{first + pattern.Repeat - 1} 根\n共 {pattern.Repeat} 根"
                        : $"第 {first + j} 根";
                    lines.Add(new(label, Mm(pattern.Stock10), formula, Mm(pattern.Waste10)));
                }
                if (lines.Count == PageSize) break;
            }
            first += pattern.Repeat;
            skip = Math.Max(0, skip - rows);
        }
        CutList.ItemsSource = lines;
        CutList.ScrollIntoView(lines[0]);
    }
}
