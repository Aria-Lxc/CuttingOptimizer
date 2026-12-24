using System.Windows;
using CuttingOptimizer.Core;
using Microsoft.Win32;

namespace CuttingOptimizer.Desktop;

public partial class MainWindow
{
    internal void LoadOrder(OrderSpec order)
    {
        HideResults("等待计算", "已恢复历史输入，可修改后重新计算");
        session = null;
        ResetEdit();
        draft.Clear();
        Material.Text = order.Material;
        Stocks.Text = string.Join(", ", order.Stocks10.Select(Mm));
        Kerf.Text = Mm(order.Kerf10);
        Rule.SelectedIndex = order.Between ? 1 : 0;
        foreach (var row in order.Demands) draft.AddDemand(Mm(row.Length10), row.Quantity.ToString());
        RefreshRows();
        var s = order.Settings;
        Mode.SelectedIndex = (int)s.Mode;
        Unlimited.IsChecked = s.TimeLimitMilliseconds == 0;
        Seconds.Text = s.TimeLimitMilliseconds > 0 ? (s.TimeLimitMilliseconds / 1000).ToString() : "60";
        Threads.Text = s.Threads.ToString();
        Memory.Text = s.MemoryMiB.ToString();
        AutoStop.IsChecked = order.Extreme is null || order.Extreme.StagnationMinutes.HasValue;
        IdleMinutes.Text = order.Extreme?.StagnationMinutes?.ToString() ?? "30";
        Message("已恢复历史输入及计算参数。");
    }

    internal void Preview(HistoryEntry entry)
    {
        LoadOrder(entry.Order);
        previewId = entry.Id;
        Title = $"历史结果 · {entry.Time.LocalDateTime:yyyy-MM-dd HH:mm:ss}";
        Settings.IsEnabled = Editor.IsEnabled = false;
        History.Visibility = Example.Visibility = Run.Visibility = Visibility.Collapsed;
        var run = entry.Open();
        ShowCalculation(run, entry.Search?.Selection, entry.Search?.SelectionGoal);
        UpdateSearchArea(run, run.Report?.Timeline.Elapsed ?? TimeSpan.Zero, null, recovered: run.Report?.Timeline.Reason is null);
        Message(Title + "　只读，可切换方案或导出当前下料单。");
    }

    internal void WriteSelected(string path) =>
        WorkSheet.Save(path, shown ?? throw new InvalidOperationException("请先选择计算方案。"));

    internal static string? PickSheetPath(Window owner, bool merged)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存下料单", FileName = merged ? "合并下料单" : "下料单", Filter = "Word 文档 (*.docx)|*.docx",
            DefaultExt = ".docx", AddExtension = true, OverwritePrompt = true
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    private async void ExportCurrent()
    {
        if (shown is not { } snapshot || exportWriting) return;
        try
        {
            if (PickSheetPath(this, false) is not { } path) return;
            exportWriting = true;
            Export.IsEnabled = false;
            await Task.Run(() => WorkSheet.Save(path, snapshot));
            Message("已导出 " + path);
        }
        catch (Exception ex) { Message("导出失败，请检查文件是否已打开或目录是否可写。 " + ex.Message, true); }
        finally { exportWriting = false; Export.IsEnabled = shown != null; }
    }

    private Guid? previewId;
    private void RememberSelection()
    {
        if (busy || SelectionKey is not { } key || (previewId ?? calculation?.Report?.Timeline.Id) is not Guid id)
            return;
        try { Store.Remember(id, key, displayedGoal); }
        catch (Exception ex) { Message("无法保存方案偏好：" + ex.Message, true); }
    }

    internal static string HistorySummary(HistoryEntry entry)
    {
        var t = entry.Plans[0].Totals;
        string stock = string.Join(" / ", entry.Order.Stocks10.Select(Mm));
        var groups = GroupsOf(entry.Open());
        return $"母料 {stock} mm　成品 {t.Pieces} 件　净长 {Mm(t.Product10)} mm\n" +
            string.Join("　　 ", groups.Select(g =>
            {
                var totals = g.Offers[0].Plan.Totals;
                return $"{NameOf(g.Goal)}　{totals.Bars} 根　{Rate(totals)}　{g.Offers.Length} 种方案";
            }));
    }
}

public partial class HistoryWindow : Window
{
    private readonly MainWindow main;
    private sealed class Row(HistoryEntry entry)
    {
        public HistoryEntry Entry { get; } = entry;
        public string Name => WorkSheet.MaterialName(Entry.Order.Material);
        public string Stamp => Entry.Time.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
        public string Summary { get; } = MainWindow.HistorySummary(entry);
        public bool Marked { get; set; }
    }

    private Row? Selected => Records.SelectedItem as Row;
    private IEnumerable<Row> Rows => Records.Items.Cast<Row>();
    private HistoryEntry[] CheckedRecords => [.. Rows.Where(r => r.Marked).Select(r => r.Entry)];
    private bool writing;
    internal Func<Window, bool, string?> PickPath { get; set; } = MainWindow.PickSheetPath;

    internal HistoryWindow(MainWindow owner, Func<string, bool>? confirmation = null)
    {
        main = owner;
        Owner = owner;
        InitializeComponent();
        Resources = owner.Resources;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        bool Confirm(string question) => confirmation?.Invoke(question) ??
            MessageBox.Show(this, question, "计算历史", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        View.Click += (_, _) => ShowSaved();
        Records.MouseDoubleClick += (_, e) =>
        {
            if (!e.Handled && e.OriginalSource is FrameworkElement { DataContext: Row }) ShowSaved();
        };
        Records.SelectionChanged += (_, _) => RefreshActions();
        All.Click += (_, _) => MarkAll(true);
        None.Click += (_, _) => MarkAll(false);
        Merge.Click += (_, _) => ExportRecords(CheckedRecords);
        ExportOne.Click += (_, _) => { if (Selected is { } row) ExportRecords([row.Entry]); };
        Restore.Click += (_, _) =>
        {
            if (Selected is not { } row || !Confirm("用历史数据替换当前输入和结果？")) return;
            main.LoadOrder(row.Entry.Order);
            Close();
        };
        Delete.Click += (_, _) =>
        {
            var marked = CheckedRecords;
            if (marked.Length > 0)
            {
                if (Confirm($"确定删除勾选的 {marked.Length} 条历史记录？删除后无法恢复。"))
                    Remove(marked.Select(e => e.Id).ToHashSet());
            }
            else if (Selected is { } row && Confirm($"确定删除当前记录「{row.Name}」？删除后无法恢复。"))
                Remove([row.Entry.Id]);
        };
        ClearAll.Click += (_, _) =>
        {
            if (Confirm("确定清空全部计算历史？清空后无法恢复。")) Remove(null);
        };
        Closing += (_, e) => { if (writing) e.Cancel = true; };
        Reload();
    }

    private void MarkClicked(object sender, RoutedEventArgs args)
    {
        if (sender is System.Windows.Controls.CheckBox { DataContext: Row row } check)
        {
            row.Marked = check.IsChecked == true;
            Records.SelectedItem = row;
            RefreshActions();
        }
    }

    private void IgnoreDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => e.Handled = true;

    private void MarkAll(bool value)
    {
        int index = Records.SelectedIndex;
        foreach (var row in Rows) row.Marked = value;
        Records.Items.Refresh();
        Records.SelectedIndex = index;
        RefreshActions();
    }

    private void RefreshActions()
    {
        int count = Rows.Count(r => r.Marked);
        CountText.Text = $"已选 {count} / {Records.Items.Count} 条";
        All.IsEnabled = count < Records.Items.Count;
        None.IsEnabled = count > 0;
        Merge.IsEnabled = count >= 2 && !writing;
        ClearAll.IsEnabled = Records.Items.Count > 0 && !writing;
        Delete.IsEnabled = (count > 0 || Selected != null) && !writing;
        Delete.Content = count > 0 ? $"删除勾选的 {count} 条" : "删除当前记录";
        View.IsEnabled = Restore.IsEnabled = ExportOne.IsEnabled = Selected != null && !writing;
    }

    private async void ExportRecords(HistoryEntry[] records)
    {
        if (records.Length == 0 || writing) return;
        try
        {
            var choices = new ExportWindow(this, records);
            if (choices.ShowDialog() != true) return;
            var snapshots = choices.Freeze();
            if (PickPath(this, records.Length > 1) is not { } path) return;
            writing = true;
            RefreshActions();
            Note.Text = "正在写入下料单…";
            await Task.Run(() => WorkSheet.Save(path, snapshots));
            Note.Text = $"已导出 {snapshots.Length} 条记录：{path}";
        }
        catch (Exception ex) { Note.Text = "导出失败，请检查文件是否已打开或目录是否可写。" + ex.Message; }
        finally { writing = false; RefreshActions(); }
    }

    private void ShowSaved()
    {
        if (Selected is not { } row || writing) return;
        try
        {
            var preview = new MainWindow { Owner = this, Store = main.Store };
            preview.Preview(row.Entry);
            preview.ShowDialog();
            Reload();
        }
        catch (Exception ex) { Note.Text = ex.Message; }
    }

    private void Remove(HashSet<Guid>? ids)
    {
        try
        {
            if (ids is null) main.Store.Delete(null);
            else main.Store.DeleteChecked(ids);
            Reload();
        }
        catch (Exception ex) { Note.Text = "删除失败。 " + ex.Message; }
    }

    private void Reload()
    {
        var selected = Selected?.Entry.Id;
        var marked = CheckedRecords.Select(e => e.Id).ToHashSet();
        Records.ItemsSource = null;
        try
        {
            var entries = main.Store.List();
            Records.ItemsSource = entries.Select(e => new Row(e) { Marked = marked.Contains(e.Id) }).ToArray();
            Note.Text = entries.Length == 0 ? "暂无计算历史。" :
                "勾选多条可合并导出。双击查看；查看、恢复和单独导出只针对当前高亮行。";
            if (entries.Length > 0) Records.SelectedIndex = Math.Max(0, Array.FindIndex(entries, e => e.Id == selected));
        }
        catch (Exception ex) { Note.Text = "读取失败。 " + ex.Message; }
        RefreshActions();
    }
}
