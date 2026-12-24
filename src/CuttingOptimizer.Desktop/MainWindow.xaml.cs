using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CuttingOptimizer.Core;
using static CuttingOptimizer.Core.InputNumbers;

namespace CuttingOptimizer.Desktop;

public partial class MainWindow : Window
{
    // 编辑表只保存成品行。计算时以当前材料、定尺和已提交行生成独立批次。
    private readonly BatchInput draft = new("录入");
    private ProductionRun? session;
    private Calculation? calculation;
    internal HistoryStore Store { get; set; } = HistoryStore.Local();
    private VerifiedPlan? shown;
    private int editing;
    private long page;
    private bool busy, closePending, loadingRow, exportWriting;
    internal Func<bool>? ConfirmStopOnClose { get; set; }
    internal Func<bool>? ConfirmClearOrder { get; set; }
    internal string WorkerPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "worker", "CuttingOptimizer.Worker.exe");
    internal bool UseUnifiedOutput { get; set; } = true;
    internal Task CurrentRun { get; private set; } = Task.CompletedTask;
    private readonly SolidColorBrush Accent = new();
    private static readonly Brush Alert = Paint("#AD422B");
    private static Brush Paint(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
    private static string Mm(long x) => x % 10 == 0 ? (x / 10).ToString() : FormatLength10(x);

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuttingOptimizer-GitHub", "theme.txt")) { }

    internal MainWindow(string preference)
    {
        InitializeComponent();
        InitializeTheme(preference);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Mode.SelectionChanged += (_, _) => ModeDefaults();
        Unlimited.Checked += (_, _) => Seconds.IsEnabled = false;
        Unlimited.Unchecked += (_, _) => Seconds.IsEnabled = true;
        AutoStop.Checked += (_, _) => IdleMinutes.IsEnabled = true;
        AutoStop.Unchecked += (_, _) => IdleMinutes.IsEnabled = false;
        ModeDefaults();
        History.Click += (_, _) => new HistoryWindow(this).ShowDialog();
        Export.Click += (_, _) => ExportCurrent();
        Rule.SelectionChanged += (_, _) => InvalidateOrder();
        Kerf.TextChanged += (_, _) =>
        {
            try { Rule.IsEnabled = ParseKerf10(Kerf.Text) > 0; }
            catch (InputException) { Rule.IsEnabled = false; }
        };
        Example.Click += (_, _) => LoadExample();
        Clear.Click += (_, _) => ResetOrder();
        Commit.Click += (_, _) => CommitRow();
        Edit.Click += (_, _) => EditRow();
        Remove.Click += (_, _) => DeleteRow();
        Rows.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Line }) EditRow(); };
        Rows.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { e.Handled = true; DeleteRow(); }
            if (e.Key == Key.Enter) { e.Handled = true; EditRow(Rows.CurrentColumn == Rows.Columns[2]); }
        };
        foreach (var box in new[] { Material, Stocks, Kerf, LengthInput, Quantity })
            box.TextChanged += (_, _) => { if (!loadingRow) InvalidateOrder(); };
        Stocks.LostKeyboardFocus += (_, _) => Guard(() => ReadStocks(new BatchInput("核对")));
        LengthInput.PreviewKeyDown += DemandKeyDown;
        Quantity.PreviewKeyDown += DemandKeyDown;
        Run.Click += (_, _) =>
        {
            if (busy) StopRun();
            else CurrentRun = CalculateAsync();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (busy) StopRun();
            else if (editing != 0 || LengthInput.IsKeyboardFocused || Quantity.IsKeyboardFocused ||
                LengthInput.Text.Length != 0 || Quantity.Text != "1") ResetEdit();
            else return;
            e.Handled = true;
        };
        Plans.SelectionChanged += (_, _) => OnGroupSelection();
        Variants.SelectionChanged += (_, _) => OnVariantSelection();
        Plans.DropDownClosed += (_, _) => RefreshPending();
        Variants.DropDownClosed += (_, _) => RefreshPending();
        GroupCuts.Checked += (_, _) => ChangePage(0);
        GroupCuts.Unchecked += (_, _) => ChangePage(0);
        Prev.Click += (_, _) => ChangePage(page - 1);
        Next.Click += (_, _) => ChangePage(page + 1);
        Closing += OnClosing;
        ResetEdit();
        RefreshRows();
    }

    private void ModeDefaults()
    {
        var options = new SolveOptions((SolveMode)Mode.SelectedIndex).Resolve();
        Seconds.Text = options.TimeLimitMilliseconds == 0 ? "60" : (options.TimeLimitMilliseconds / 1000).ToString();
        Unlimited.IsChecked = options.TimeLimitMilliseconds == 0;
        Threads.Text = options.Threads.ToString();
        ExtremeOptions.Visibility = options.Mode == SolveMode.Extreme ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Message(string text, bool error = false)
    {
        Status.Text = text;
        Status.ToolTip = text;
        Status.Foreground = error ? Alert : Accent;
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (InputException ex) { Message("输入错误    " + ex.Message, true); }
    }

    private void InvalidateOrder()
    {
        if (busy)
        {
            draftChanged = true;
            return;
        }
        if (session is null && calculation is null) return;
        session = null;
        HideResults("方案已过期", "订单已更改，请重新计算");
        Message("订单已更改，原方案已失效。", true);
    }

    private void HideResults(string title, string hint)
    {
        shown = null;
        calculation = null;
        ComparisonBox.Visibility = Visibility.Collapsed;
        Export.IsEnabled = false;
        PlanTitle.Text = "下料方案";
        ClearResultSelectors();
        CutList.ItemsSource = null;
        Output.Visibility = Visibility.Collapsed;
        Empty.Visibility = Visibility.Visible;
        EmptyTitle.Text = title;
        EmptyHint.Text = hint;
        Elapsed.Text = "";
    }

    private sealed record Line(int Number, string Length, long Amount);

    private void FocusCell(bool quantity)
    {
        var field = quantity ? Quantity : LengthInput;
        field.Focus();
        field.SelectAll();
    }

    private void DemandKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        bool quantity = sender == Quantity;
        switch (e.Key)
        {
            case Key.Right when !quantity:
            case Key.Enter when !quantity:
                FocusCell(true);
                break;
            case Key.Left when quantity:
                FocusCell(false);
                break;
            case Key.Enter:
                if (!e.IsRepeat) CommitRow();
                break;
            case Key.Up:
            case Key.Down:
                Guard(() => MoveRow(e.Key == Key.Down, quantity));
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void MoveRow(bool down, bool quantity)
    {
        // 新行位于已录入行之后。先记下相邻规格，合并引起重编号时仍能找到它。
        int row = editing == 0 ? draft.Demands.Count + 1 : editing;
        int target = row + (down ? 1 : -1);
        if (target < 1) return;
        long? nextLength = target <= draft.Demands.Count ? draft.Demands[target - 1].Length10 : null;
        if (editing == 0 && LengthInput.Text == "" && Quantity.Text == "1")
        {
            if (down) return;
        }
        else if (Rows.SelectedItem is Line current && editing == current.Number &&
            LengthInput.Text == current.Length && Quantity.Text == current.Amount.ToString())
        {
            ResetEdit();
        }
        else SaveRow(); // 无效数据由 Guard 提示，保留原输入及焦点。

        if (nextLength is null) { FocusCell(quantity); return; }
        Rows.SelectedIndex = draft.Demands.Single(r => r.Length10 == nextLength).Number - 1;
        Rows.ScrollIntoView(Rows.SelectedItem);
        EditRow(quantity);
    }

    private void RefreshRows(int select = 0)
    {
        Rows.ItemsSource = draft.Demands.Select(r => new Line(r.Number, Mm(r.Length10), r.Quantity)).ToArray();
        Rows.SelectedIndex = select - 1;
        if (Rows.SelectedItem != null) Rows.ScrollIntoView(Rows.SelectedItem);
        BigInteger pieces = 0, length = 0;
        foreach (var row in draft.Demands)
        {
            pieces += row.Quantity;
            length += (BigInteger)row.Length10 * row.Quantity;
        }
        Count.Text = $"{draft.Demands.Count} 种  ·  {pieces} 件";
        // Unsolved rows can exceed solver limits. Preview exact counts, then let Prepare
        // report the ordinary input limits when the user starts a calculation.
        var whole = BigInteger.DivRem(length, 10, out var tenths);
        string mm = whole.ToString("N0", CultureInfo.InvariantCulture) + (tenths == 0 ? "" : "." + tenths);
        InputTotals.Text = $"总数：{pieces.ToString("N0", CultureInfo.InvariantCulture)} 件　｜　总长：{mm} mm";
    }

    private void FillFields(string length, string amount)
    {
        loadingRow = true;
        try { LengthInput.Text = length; Quantity.Text = amount; }
        finally { loadingRow = false; }
    }

    private void ResetEdit()
    {
        editing = 0;
        FillFields("", "1");
        Commit.Content = "添加";
        Edit.Content = "修改选中行";
        Remove.IsEnabled = true;
        Rows.IsEnabled = true;
        Hint.Text = "← → 切换列　↑ ↓ 保存换行　同长合并";
    }

    private void CommitRow() => Guard(() =>
    {
        SaveRow();
        FocusCell(false);
    });

    private void SaveRow()
    {
        var edit = editing == 0 ? draft.AddDemand(LengthInput.Text, Quantity.Text)
            : draft.EditDemand(editing, LengthInput.Text, Quantity.Text);
        InvalidateOrder();
        ResetEdit();
        RefreshRows(edit.Number);
        Message(edit.Notice ?? $"已保存第 {edit.Number} 行。");
    }

    private void EditRow(bool quantity = false)
    {
        if (editing != 0) { ResetEdit(); return; }
        if (Rows.SelectedItem is not Line line) { Message("请先选中要修改的行。", true); return; }
        if (LengthInput.Text.Length != 0 || Quantity.Text != "1")
        {
            Message("有未提交的成品行，请先添加，或按 Esc 放弃。", true);
            return;
        }
        editing = line.Number;
        FillFields(line.Length, line.Amount.ToString());
        Rows.IsEnabled = Remove.IsEnabled = false;
        Commit.Content = "保存";
        Edit.Content = "取消修改";
        Hint.Text = $"第 {editing} 行　↑ ↓ 保存换行　Esc 取消";
        FocusCell(quantity);
    }

    private void DeleteRow()
    {
        if (Rows.SelectedItem is not Line line) { Message("请先选中要删除的行。", true); return; }
        draft.DeleteDemand(line.Number);
        InvalidateOrder();
        RefreshRows(Math.Min(line.Number, draft.Demands.Count));
        Message($"已删除第 {line.Number} 行。");
    }

    private bool ResetOrder()
    {
        if ((draft.Demands.Count != 0 || LengthInput.Text != "" || Stocks.Text != "" || Material.Text != "") &&
            !(ConfirmClearOrder?.Invoke() ?? MessageBox.Show(this,
                busy ? "只清空下一次计算的录入，当前任务继续。是否清空？" : "当前录入和结果将被清空，是否继续？",
                "清空订单", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes)) return false;
        draft.Clear();
        Material.Clear();
        Stocks.Clear();
        Kerf.Text = "0";
        Rule.SelectedIndex = 0;
        ResetEdit();
        RefreshRows();
        if (busy) draftChanged = true;
        else HideResults("等待计算", "录入订单后开始计算，或载入示例体验方案切换");
        Message(busy ? "下一次计算的录入已清空，当前任务继续。" : "订单已清空。");
        return true;
    }

    private void LoadExample()
    {
        if (!ResetOrder()) return;
        Material.Text = "示例铝型材";
        Stocks.Text = "6000, 6600";
        foreach (var length in new[] { "3300", "3100", "3000", "2700", "500" }) draft.AddDemand(length, "1");
        RefreshRows();
        Message("示例已载入，点击“开始计算”比较两种目标。");
    }

    private void ReadStocks(BatchInput batch)
    {
        if (string.IsNullOrWhiteSpace(Stocks.Text)) throw new InputException("请输入母料净长。");
        bool merged = false;
        foreach (var length in Stocks.Text.Split(',', '，')) merged |= batch.AddStock(length).Notice != null;
        string text = string.Join(", ", batch.Stocks10.Select(Mm));
        if (Stocks.Text != text) Stocks.Text = text;
        if (merged) Message("已合并重复定尺，各定尺均不限根数。");
    }

    private static int Setting(TextBox box, string name, int low, int high)
    {
        if (!int.TryParse(box.Text, out int n) || n < low || n > high)
            throw new InputException($"{name}请输入 {low}～{high} 的整数。");
        return n;
    }

    private void StopRun()
    {
        session?.Stop();
        Run.IsEnabled = false;
        Message("正在停止，请稍候…");
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!busy) return;
        e.Cancel = true;
        if (closePending) return;
        bool confirm = ConfirmStopOnClose?.Invoke() ?? MessageBox.Show(this,
            "仍在计算。是否停止、保留已校验的结果后关闭？", "正在计算",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!confirm) return;
        closePending = true;
        StopRun();
    }

    private async Task CalculateAsync()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        Task<bool>? checkpoint = null;
        long savedRevision = 0;
        TimeSpan savedAt = TimeSpan.Zero;
        string? saveWarning = null;
        try
        {
            if (editing != 0 || LengthInput.Text.Length != 0 || Quantity.Text != "1")
                throw new InputException("有未提交的成品行，请先添加或保存，按 Esc 可放弃。");
            var input = new BatchInput(WorkSheet.MaterialName(Material.Text));
            ReadStocks(input);
            foreach (var r in draft.Demands) input.AddDemand(Mm(r.Length10), r.Quantity.ToString());
            var settings = new SolveOptions((SolveMode)Mode.SelectedIndex,
                Unlimited.IsChecked == true ? 0 : Setting(Seconds, "时限", 1, 2147483) * 1000,
                Setting(Threads, "并发", 0, 32), Setting(Memory, "内存", 128, 65536));
            ExtremeSearch? policy = null;
            if (settings.Mode == SolveMode.Extreme)
            {
                int? minutes = null;
                if (AutoStop.IsChecked == true)
                {
                    if (!int.TryParse(IdleMinutes.Text, out int n) || n is < 1 or > 1440)
                        throw new InputException("无有效新解停止时间请输入 1～1440 分钟。");
                    minutes = n;
                }
                policy = new(minutes);
            }
            input.Prepare();
            var order = new OrderSpec(input.Material, [.. input.Stocks10], [.. input.Demands],
                ParseKerf10(Kerf.Text), Rule.SelectedIndex == 1, settings, policy);
            var job = new ProductionRun(order, preferYield: true, unified: UseUnifiedOutput);
            session = job;
            HideResults("正在计算", "等待首个通过校验的方案…");
            draftChanged = false;
            busy = true;
            History.IsEnabled = false;
            Run.Content = "停止计算";
            Run.Background = Alert;
            Message("后台计算中。可继续录入下一单，按 Esc 可停止。");
            Calculation? rendered = null;

            timer.Tick += (_, _) =>
            {
                var live = job.Latest;
                var elapsed = job.Elapsed;
                Elapsed.Text = $"已用 {ClockText(elapsed)}";
                if (live is null) return;
                if (!ReferenceEquals(rendered, live))
                {
                    ShowCalculation(live);
                    rendered = live;
                }
                UpdateSearchArea(live, elapsed, job.InactivityLimit);
                if (checkpoint is { IsCompleted: true })
                {
                    if (checkpoint.IsFaulted) saveWarning = checkpoint.Exception!.GetBaseException().Message;
                    else if (checkpoint.Result) saveWarning = "历史校验异常，已在本机保留 .bad 备份及校验通过的记录。";
                    checkpoint = null;
                }
                if (checkpoint is null && settings.Mode == SolveMode.Extreme && live.Report is { } report &&
                    report.Timeline.Reason is null && !live.Plans.IsEmpty && report.Revision > savedRevision &&
                    (savedRevision == 0 || elapsed - savedAt >= TimeSpan.FromSeconds(10)))
                {
                    savedRevision = report.Revision;
                    savedAt = elapsed;
                    string? selection = SelectionKey;
                    var pickedGroup = displayedGoal;
                    checkpoint = Task.Run(() => Store.SaveRun(live, selection, pickedGroup));
                }
            };
            timer.Start();
            string worker = WorkerPath;
            var result = await Task.Run(() => job.RunAsync(worker));
            timer.Stop();

            var status = job.LastResult!;
            if (result.Plans.IsEmpty) HideResults("暂无可用方案", "尚未获得通过校验的方案，请检查状态栏。");
            ShowCalculation(result);
            UpdateSearchArea(result, status.Elapsed, job.InactivityLimit);
            Elapsed.Text = $"整单 {status.Elapsed.TotalSeconds:F2} 秒";
            if (checkpoint != null)
            {
                try { if (await checkpoint) saveWarning = "历史校验异常，已在本机保留 .bad 备份及校验通过的记录。"; }
                catch (Exception ex) { saveWarning = ex.GetBaseException().Message; }
            }
            bool failed = status.Reason is StopReason.Failed or StopReason.MemoryLimit;
            if (result.Successful)
            {
                Run.IsEnabled = false;
                Run.Content = "保存历史";
                try
                {
                    string? selection = SelectionKey;
                    var pickedGroup = displayedGoal;
                    if (await Task.Run(() => Store.SaveRun(result, selection, pickedGroup))) saveWarning = "历史校验异常，已在本机保留 .bad 备份及校验通过的记录。";
                }
                catch (Exception ex) { saveWarning = "历史保存失败：" + ex.GetBaseException().Message; }
            }
            Message((failed ? "计算异常：" : "") + status.Detail +
                (!result.Successful && savedRevision == 0 ? " 本次未存入历史。" : "") +
                (saveWarning is null ? "" : " " + saveWarning), failed || saveWarning != null);
        }
        catch (InputException ex) { Message("输入错误    " + ex.Message, true); }
        catch (Exception ex) { Message("计算异常    " + ex.GetBaseException().Message, true); }
        finally
        {
            timer.Stop();
            busy = false;
            Editor.IsEnabled = Settings.IsEnabled = History.IsEnabled = Example.IsEnabled = Run.IsEnabled = true;
            Run.Content = "开始计算";
            Run.Background = Accent;
            if (closePending) _ = Dispatcher.InvokeAsync(Close);
        }
    }
}
