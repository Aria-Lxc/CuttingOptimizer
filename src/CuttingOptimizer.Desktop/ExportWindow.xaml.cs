using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Desktop;

// 每项是一条独立历史，用户操作仅作用于临时选择，不回写订单或重新运行求解器。
internal sealed class ExportItem : INotifyPropertyChanged
{
    private readonly ImmutableArray<SearchGroup> groups;
    private readonly SearchOffer[] choices;
    private int groupIndex;
    public string Name { get; }
    public string Stamp { get; }
    public string[] Categories { get; }
    public bool CanChooseGoal => groups.Length > 1;
    public bool CanChooseOffer => Options.Length > 1;
    public bool CanMoveUp { get; private set; }
    public bool CanMoveDown { get; private set; }
    public ImmutableArray<SearchOffer> Options => groups[groupIndex].Offers;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Update(string name) => PropertyChanged?.Invoke(this, new(name));

    public ExportItem(HistoryEntry entry)
    {
        var run = entry.Open();
        groups = [.. MainWindow.GroupsOf(run).Select(group => new SearchGroup(group.Goal,
            [.. group.Offers.Select((offer, i) => group.Offers.Count(o => o.Name == offer.Name) > 1
                ? offer with { Name = $"{offer.Name} · {i + 1}" }
                : offer)]))];
        Name = WorkSheet.MaterialName(run.Order.Material);
        Stamp = entry.Time.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
        Categories = [.. groups.Select(g => MainWindow.NameOf(g.Goal))];
        string? saved = entry.Search?.Selection;
        choices = [.. groups.Select(g => g.Offers.FirstOrDefault(o => o.Key == saved) ?? g.Offers[0])];
        int preferred = entry.Search?.SelectionGoal is { } goal ?
            Array.FindIndex(groups.ToArray(), g => g.Goal == goal) : -1;
        groupIndex = preferred >= 0 ? preferred : Math.Max(0, Array.FindIndex(choices, o => o.Key == saved));
    }

    public int GroupIndex
    {
        get => groupIndex;
        set
        {
            if (value < 0 || value >= groups.Length || value == groupIndex) return;
            groupIndex = value;
            Update(nameof(Options));
            Update(nameof(CanChooseOffer));
            // WPF 替换 ItemsSource 时会先清除旧选项，等控件完成切换后再绑定当前类别的选择。
            _ = Dispatcher.CurrentDispatcher.InvokeAsync(() => Update(nameof(Choice)), DispatcherPriority.DataBind);
        }
    }

    public SearchOffer Choice
    {
        get => choices[groupIndex];
        set
        {
            if (value is null || !Options.Contains(value) || Choice == value) return;
            choices[groupIndex] = value;
            Update(nameof(Choice));
        }
    }

    public void At(int index, int count)
    {
        CanMoveUp = index > 0;
        CanMoveDown = index + 1 < count;
        Update(nameof(CanMoveUp));
        Update(nameof(CanMoveDown));
    }
}

public partial class ExportWindow : Window
{
    private readonly ObservableCollection<ExportItem> items;
    internal VerifiedPlan[] Freeze() => [.. items.Select(r => r.Choice.Plan)];

    internal ExportWindow(Window owner, HistoryEntry[] records)
    {
        if (records.Length is < 1 or > 5 || records.Select(r => r.Id).Distinct().Count() != records.Length)
            throw new InvalidOperationException("需选择 1～5 条不同的计算记录。");
        Owner = owner;
        InitializeComponent();
        Resources = owner.Resources;
        Height = Math.Min(230 + records.Length * 85, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Heading.Text = records.Length == 1 ? "单独导出 Word" : $"合并导出 Word  ·  {records.Length} 条";
        Hint.Text = records.Length == 1 ? "确认本次导出的优化类别及切割方案。" :
            "按从上到下的顺序导出。可分别选择优化类别和切割方案，再用上移、下移调整顺序。";
        items = new(records.Select(r => new ExportItem(r)));
        Orders.ItemsSource = items;
        UpdatePositions();
        Confirm.Click += (_, _) => DialogResult = true;
    }

    private void UpdatePositions()
    {
        for (int i = 0; i < items.Count; i++) items[i].At(i, items.Count);
    }

    private void UpClicked(object sender, RoutedEventArgs args) => Move((FrameworkElement)sender, -1);
    private void DownClicked(object sender, RoutedEventArgs args) => Move((FrameworkElement)sender, 1);

    private void Move(FrameworkElement button, int delta)
    {
        if (button.DataContext is not ExportItem item) return;
        int index = items.IndexOf(item);
        if (index < 0 || index + delta < 0 || index + delta >= items.Count) return;
        items.Move(index, index + delta);
        UpdatePositions();
    }
}