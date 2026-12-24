using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using CuttingOptimizer.Core;
using CuttingOptimizer.Desktop;

internal static partial class Program
{
    private static async Task VerifyFinalPhase2(string worker, string dir, string oldPath)
    {
        string FileAt(string name) => Path.Combine(dir, name);
        string Doc(string name) => FileAt(name + ".docx");
        string file = FileAt("isolated-v2.json");
        var store = new HistoryStore(file, oldPath);
        var oldBytes = File.ReadAllBytes(oldPath);
        var legacy = store.List().Single();
        Check(legacy.Search == null && legacy.Open().Successful, "读取 v1 历史并复验");
        var options = new SolveOptions(SolveMode.Precise, 15000, 2, 512);
        var frame = new OrderSpec("框", [60000], [new(1, 10000, 6), new(2, 20000, 3), new(3, 30000, 2)],
            0, false, options);
        async Task<HistoryEntry> Compute(OrderSpec order, bool lastOffer = false)
        {
            var result = await new ProductionRun(order).RunAsync(worker);
            if (!result.Successful) throw new Exception("缺少完整结果：" + order.Material);
            string? selection = lastOffer ? result.Report!.Groups.Last().Offers.Last().Key : null;
            store.SaveRun(result, selection);
            return store.List().Single(e => e.Id == result.Report!.Timeline.Id);
        }
        var a = await Compute(frame, true);
        var b = await Compute(frame with { Material = "中挺", Stocks10 = [40000, 90000], Demands = [new(1, 40000, 2)] }, true);
        var c = await Compute(frame with { Material = "扇", Stocks10 = [60000, 66000],
            Demands = [new(1, 33000, 1), new(2, 31000, 1), new(3, 30000, 1), new(4, 27000, 1), new(5, 5000, 1)] });
        var other = await Compute(frame with { Demands = [new(1, 14970, 8)], Kerf10 = 30 });
        Check(store.List().Length == 5 && store.List().Count(e => e.Order.Material == "框") == 2 &&
            oldBytes.SequenceEqual(File.ReadAllBytes(oldPath)), "五条新旧记录共存、同名不覆盖、v1 文件不改");
        var original = File.ReadAllBytes(file);
        var batch = new[] { a, b, c, other, legacy };
        var main = new MainWindow { Store = store, WorkerPath = worker + ".missing", WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -16000, Top = 50, ShowActivated = false, ShowInTaskbar = false };
        main.Show();
        main.Material.Text = "改过的草稿";
        bool confirm = false;
        var history = new HistoryWindow(main, _ => confirm) { WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -16000, Top = 50, ShowActivated = false, ShowInTaskbar = false };
        history.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(history.Records.Items.Count == 5 && !history.Merge.IsEnabled, "未选记录不能合并");
        Click(history.All);
        Check(history.CountText.Text == "已选 5 / 5 条" && history.Merge.IsEnabled && history.ExportOne.IsEnabled, "全选和单条操作并存");
        await Capture(history, FileAt("History.png"));
        Click(history.None);
        Check(!history.Merge.IsEnabled && !history.None.IsEnabled, "取消全选");
        history.UpdateLayout();
        var boxes = Children<CheckBox>(history.Records).ToArray();
        Check(boxes.Length == 5, "历史五行均提供勾选入口");
        static void Toggle(CheckBox box)
        {
            box.IsChecked = !box.IsChecked;
            box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        Toggle(boxes[0]);
        Check(!history.Merge.IsEnabled && history.CountText.Text.StartsWith("已选 1"), "单选时合并不可用");
        Toggle(boxes[1]);
        Check(history.Merge.IsEnabled && history.CountText.Text.StartsWith("已选 2"), "勾选两条可合并");
        Click(history.Delete);
        Check(File.ReadAllBytes(file).SequenceEqual(original), "取消批量删除不改变历史");

        var popup = new ExportWindow(history, batch) { Left = -16000, Top = 60, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false, ShowActivated = false };
        popup.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var items = popup.Orders.Items.Cast<ExportItem>().ToArray();
        Check(items[0].CanChooseOffer && items[0].Choice.Key == a.Search!.Selection &&
            items[1].GroupIndex == 1 && items[1].Choice.Key == b.Search!.Selection &&
            items[2].Categories.Single().Contains("兼优") && !items[3].CanChooseOffer, "历史选择回显、兼优、单方案和多方案");
        var goals = Children<ComboBox>(popup.Orders).Where(x => x.Name == "Goal").ToArray();
        var offers = Children<ComboBox>(popup.Orders).Where(x => x.Name == "Offer").ToArray();
        Check(goals.Length == 5 && offers.Length == 5 && !goals[3].IsEnabled && !offers[3].IsEnabled, "单方案无需选择");
        goals[1].SelectedIndex = 0;
        offers[0].SelectedIndex = 0;
        Check(popup.Freeze()[1].Totals.Bars == 1 && items[0].Choice.Key != a.Search!.Selection &&
            items[2].Choice.Plan.Totals.Bars == 2, "真实下拉框独立改选并隔离其他行");
        goals[1].SelectedIndex = 1;
        offers[0].SelectedIndex = offers[0].Items.Count - 1;
        Check(popup.Freeze()[1].Totals.Bars == 2 && items[0].Choice.Key == a.Search!.Selection, "切回类别和备选");
        var down = Children<Button>(popup.Orders).First(x => x.Name == "Down");
        Click(down);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(popup.Freeze()[0].Input.Material == "中挺" && popup.Freeze()[1].Input.Material == "框", "下移调整顺序");
        Click(Children<Button>(popup.Orders).First(x => x.Name == "Up" && ReferenceEquals(x.DataContext, items[0])));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(popup.Freeze().Select(p => p.Input.Material).SequenceEqual(batch.Select(e => e.Order.Material)), "上移还原，顺序与数据关联");
        await Capture(popup, FileAt("Choices.png"));
        Check(Children<ComboBox>(popup.Orders).Where(x => x.Name == "Offer").All(x =>
            x.SelectedItem is SearchOffer chosen && chosen.Key == ((ExportItem)x.DataContext).Choice.Key),
            "切换类别、调整次序后实际方案控件无空值且与最终导出选择一致");
        var selected = popup.Freeze();
        popup.Close();

        foreach (int n in new[] { 2, 3, 5 })
        {
            var part = selected.Take(n).ToArray();
            if (n == 2) Array.Reverse(part);
            string output = Doc(n == 3 ? "框中挺扇合并" : $"合并{n}条");
            WorkSheet.Save(output, part);
            var expected = new List<string>();
            foreach (var p in part)
            {
                var name = Doc("对照" + Array.IndexOf(selected, p));
                WorkSheet.Save(name, p);
                expected.AddRange(Text(name));
            }
            Check(Text(output).SequenceEqual(expected), $"{n} 条合并逐字段等于按确认顺序单独导出");
        }
        Check(File.ReadAllBytes(file).SequenceEqual(original) && File.ReadAllBytes(oldPath).SequenceEqual(oldBytes),
            "导出不新增历史、不改选择或原始 v1");
        bool cancelled = false;
        _ = history.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var dialog = Application.Current.Windows.OfType<ExportWindow>().Single();
            cancelled = dialog.Orders.Items.Count == 2;
            dialog.DialogResult = false;
        });
        Click(history.Merge);
        Check(cancelled && File.ReadAllBytes(file).SequenceEqual(original), "实际合并入口取消不改变历史");
        // 真实历史入口、确认与后台写入；只把系统保存路径对话框替换成隔离测试路径。
        history.PickPath = (_, merged) => Doc(merged ? "入口合并" : "入口单次");
        async Task ConfirmDialog(Button button, string path, string[] expected)
        {
            _ = history.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var dialog = Application.Current.Windows.OfType<ExportWindow>().Single();
                if (dialog.Orders.Items.Count > 1)
                    Click(Children<Button>(dialog.Orders).First(x => x.Name == "Down"));
                Click(dialog.Confirm);
            });
            Click(button);
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!button.IsEnabled && DateTime.UtcNow < until) await Task.Delay(25);
            Check(File.Exists(path) && Text(path).SequenceEqual(expected) &&
                File.ReadAllBytes(file).SequenceEqual(original), "实际入口与单份逐字段相同：" + Path.GetFileName(path));
        }
        await ConfirmDialog(history.Merge, Doc("入口合并"), [.. Text(Doc("对照2")), .. Text(Doc("对照3"))]);
        await ConfirmDialog(history.ExportOne, Doc("入口单次"), Text(Doc("对照2")));
        confirm = true;
        Click(history.Delete);
        Check(store.List().Length == 3 && store.List().All(e => e.Id != other.Id && e.Id != c.Id), "确认按勾选 ID 一次删除");
        history.Close();
        main.Close();

        var blank = new MainWindow { Store = new HistoryStore(FileAt("blank.json")), WorkerPath = worker,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        blank.Show();
        blank.LoadOrder(frame with { Material = "  " });
        Click(blank.Run);
        await blank.CurrentRun.WaitAsync(TimeSpan.FromSeconds(30));
        blank.WriteSelected(Doc("空名称"));
        Check(Text(Doc("空名称"))[0] == "未命名材料", "空材料名回退");
        blank.Close();

        var json = JsonNode.Parse(oldBytes)!;
        var entries = json["Entries"]!.AsArray();
        entries[0]!["Order"]!.AsObject().Remove("Material");
        json["Digest"] = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entries, SolveSession.Protocol)));
        string missing = FileAt("missing.json");
        File.WriteAllBytes(missing, JsonSerializer.SerializeToUtf8Bytes(json, SolveSession.Protocol));
        var archived = new HistoryStore(missing).List().Single();
        Check(archived.Order.Material == "未命名材料" && archived.Open().Successful, "缺名称 v1 先校验摘要后回退");
        json["Digest"] = "invalid";
        File.WriteAllBytes(missing, JsonSerializer.SerializeToUtf8Bytes(json, SolveSession.Protocol));
        try { new HistoryStore(missing).List(); throw new Exception("未拦截损坏旧记录"); }
        catch (InvalidDataException) { Check(true, "缺名称时仍拒绝错误摘要"); }
        var custom = frame with { Material = "65 系列 & 南区 <A> 立柱" };
        var actual = custom.Verify(selected[0].Patterns);
        WorkSheet.Save(Doc("自定义"), actual);
        Check(Text(Doc("自定义"))[0] == custom.Material, "自定义名称及 XML 转义");
        WorkSheet.Save(Doc("单材料"), selected[0]);
        Check(Text(Doc("单材料"))[0] == "框" && !Text(Doc("单材料")).Contains("母料需求"), "材料名来自订单，不读当前草稿");
        var big = LongSheet("框", 85, false);
        WorkSheet.Save(Doc("多页连续表格"), big);
        WorkSheet.Save(Doc("多定尺长表"), LongSheet("扇", 95, true));
        WorkSheet.Save(Doc("多页合并"), [selected[1], big, selected[2], selected[3]]);
        WorkSheet.Save(Doc("多定尺短表"), selected[2]);
        foreach (int n in new[] { 25, 32, 35, 36, 37, 38, 39, 40, 41, 42, 43 })
            WorkSheet.Save(Doc("分页边界" + n), LongSheet("中挺", n, false));
        foreach (var path in Directory.GetFiles(dir, "*.docx"))
        {
            using var zip = ZipFile.OpenRead(path);
            using var xml = zip.GetEntry("word/document.xml")!.Open();
            var doc = XDocument.Load(xml);
            XNamespace w = doc.Root!.Name.Namespace;
            Check(doc.Descendants(w + "sz").All(s => (int)s.Attribute(w + "val")! >= 21) &&
                !doc.Descendants(w + "tblHeader").Any() && doc.Descendants(w + "tr").All(r => r.Descendants(w + "cantSplit").Any())
                && Text(path).All(t => t != "母料需求" && !t.Contains("优先") && !t.Contains("利用率") && !t.Contains('%')),
                "字号和结构：" + Path.GetFileName(path));
        }
        Console.WriteLine($"PASS FinalPhase2 WPF+DOCX checks={checks}");
    }

    private static VerifiedPlan LongSheet(string name, int count, bool two)
    {
        var order = new OrderSpec(name, two ? [60000, 66000] : [60000],
            [.. Enumerable.Range(1, count).Select(i => new DemandRow(i, 32000 + i * 10, 1))], 0, false, new());
        return order.Verify([.. order.Demands.Select(r =>
        {
            long stock = two && r.Number > count / 2 ? 66000 : 60000;
            return new VerifiedPattern(stock, [new(r.Length10, 1)], 1, stock - r.Length10);
        })]);
    }

    private static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;
            foreach (var descendant in Children<T>(child)) yield return descendant;
        }
    }
}