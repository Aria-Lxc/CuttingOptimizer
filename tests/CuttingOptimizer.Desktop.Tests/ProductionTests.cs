using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Xml.Linq;
using CuttingOptimizer.Core;
using CuttingOptimizer.Desktop;

internal static partial class Program
{
    private static async Task VerifyProduction(string worker, string dir, string file, bool reopen)
    {
        var store = new HistoryStore(file);
        var w = new MainWindow { UseUnifiedOutput=false, Store = store, WorkerPath = worker, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -16000, Top = 50, ShowActivated = false, ShowInTaskbar = false, Width = 1280, Height = 800 };
        w.Show();
        string Doc(string name) => Path.Combine(dir, name + ".docx");
        if (reopen)
        {
            w.WorkerPath = worker + ".missing";
            var saved = store.List();
            var entry = saved.Single(e => e.Order.Material == "测试");
            w.Preview(entry);
            Check(w.Plans.IsVisible && !w.Editor.IsEnabled && w.Plans.SelectedIndex == 1 && w.BarCount.Text.Contains("3 根"), "跨进程读取独立快照和上次选择的切法类方案");
            w.Plans.SelectedIndex = 0;
            Check(w.BarCount.Text.Contains("3 根"), "根数类同样只保留最高利用率");
            w.Plans.SelectedIndex = 1;
            w.WriteSelected(Doc("HistoryB"));
            Check(Text(Doc("HistoryB")).SequenceEqual(Text(Doc("B"))) && store.List().Length == saved.Length,
                "无 Worker 查看、切换及导出历史不新增记录");
            w.Close();
            var editor = new MainWindow { Store = store, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -16000, ShowInTaskbar = false, ShowActivated = false };
            editor.Show();
            editor.LoadOrder(entry.Order);
            Check(editor.Kerf.Text == "5" && editor.Rule.SelectedIndex == 1 && editor.Rows.Items.Count == 1 &&
                editor.Count.Text.Contains("6 件") && editor.Mode.SelectedIndex == 0 &&
                editor.Seconds.Text == "12" && editor.Threads.Text == "1" && editor.Memory.Text == "512" &&
                !editor.Output.IsVisible, "订单、锯缝及高级参数完整恢复");
            bool confirmation = false;
            var list = new HistoryWindow(editor, _ => confirmation)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000,
                ShowInTaskbar = false, ShowActivated = false
            };
            list.Show();
            Check(list.Records.Items.Count == saved.Length && list.View.IsEnabled, "历史窗口摘要与操作入口");
            Click(list.ClearAll);
            Check(store.List().Length == saved.Length, "取消清空不删除记录");
            confirmation = true;
            editor.Material.Text = "改动";
            list.Records.SelectedIndex = Array.FindIndex(saved, e => e.Id == entry.Id);
            Click(list.Restore);
            Check(editor.Material.Text == "测试" && !list.IsVisible, "从历史窗口恢复原始订单");
            var run = entry.Open();
            for (int i = 0; i < 5; i++) store.Add(run);
            var five = store.List();
            Check(five.Length == 5 && five.All(x => x.Id != entry.Id) &&
                five.Select(x => x.Time).SequenceEqual(five.Select(x => x.Time).OrderDescending()), "第六次淘汰最早记录并倒序");
            list = new HistoryWindow(editor, _ => true)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000,
                ShowInTaskbar = false, ShowActivated = false
            };
            list.Show();
            await Capture(list, Path.Combine(dir, "History.png"));
            list.Records.SelectedIndex = 2;
            Click(list.Delete);
            Check(store.List().Length == 4 && store.List().All(x => x.Id != five[2].Id), "单条删除");
            Click(list.ClearAll);
            Check(store.List().Length == 0 && list.Records.Items.Count == 0, "清空历史");
            list.Close();
            editor.Close();
            File.WriteAllText(file, "{");
            try { store.List(); throw new Exception("损坏文件未拦截"); }
            catch (InvalidDataException) { Check(store.Add(run) && store.List().Length == 1, "损坏提示并重建"); }
            return;
        }
        async Task Calculate()
        {
            Click(w.Run);
            await w.CurrentRun.WaitAsync(TimeSpan.FromSeconds(60));
            if (!w.Output.IsVisible) throw new Exception(w.Status.Text);
        }
        Click(w.Example);
        Check(!w.Rule.IsEnabled, "零锯缝禁用道数选择");
        await Calculate();
        w.WriteSelected(Doc("Mixed"));
        var text = Text(Doc("Mixed"));
        Check(text.Contains("6000 mm 母料（1 根）") && text.Contains("6600 mm 母料（1 根）") &&
            text.Contains("3300 + 2700") && text.Contains("3100 + 3000 + 500"), "两种母料按实际组合分别导出");
        Check(store.List().Length == 1, "双方案只存一条");
        var order = new OrderSpec("测试", [60000], [new(1, 14970, 8)], 30, false, new(SolveMode.Quick, 12000, 1, 512));
        w.LoadOrder(order);
        await Calculate();
        w.WriteSelected(Doc("Single"));
        Check(w.Plans.IsVisible && w.Rule.IsEnabled && w.Usage.Text.Contains("锯缝损耗 24 mm") &&
            Text(Doc("Single")).Contains("1497×4"), "单定尺保留两类标签，3 mm 每件一道");
        store.Delete(null);
        w.LoadOrder(order with { Stocks10 = [60000, 100000], Kerf10 = 50, Between = true,
            Demands = [new(1, 29975, 6)] });
        await Calculate();
        if (!w.Plans.IsVisible || !File.Exists(file)) throw new Exception(w.Status.Text);
        Check(w.Delta.Text.Contains("18000 mm") && w.Delta.Text.Contains("两类核心指标一致") &&
            w.Usage.Text.Contains("锯缝损耗 15 mm") && w.BarCount.Text.Contains("3 根"),
            "两根方案利用率更低，不出现在两个可选组中");
        await Capture(w, Path.Combine(dir, "Conflict.png"));
        w.WriteSelected(Doc("A"));
        w.Plans.SelectedIndex = 1;
        Check(w.Usage.Text.Contains("锯缝损耗 15 mm") && w.BarCount.Text.Contains("3 根"), "切法类同用料并保留 n−1 锯缝");
        w.WriteSelected(Doc("B"));
        Check(Text(Doc("A")).SequenceEqual(new[] { "测试", "6000 mm　3 根", "6000 mm 母料（3 根）",
                "母料数量", "切割方法（mm）", "单根余料", "3 根", "2997.5×2", "0 mm" }) &&
            Text(Doc("B")).SequenceEqual(new[] { "测试", "6000 mm　3 根", "6000 mm 母料（3 根）",
                "母料数量", "切割方法（mm）", "单根余料", "3 根", "2997.5×2", "0 mm" }), "生产单逐字校对，无额外内容");
        w.Material.Text = "已修改";
        Check(!w.Export.IsEnabled && store.List().Single().Order.Material == "测试", "编辑失效且快照不变");
        Click(w.Run);
        Click(w.Run);
        await w.CurrentRun;
        int afterCancel = store.List().Length;
        Check(afterCancel is 1 or 2, "立即停止未获首解不写记录；有完整可行解最多写一条");
        w.WorkerPath = worker + ".missing";
        Click(w.Run);
        await w.CurrentRun;
        Check(store.List().Length == afterCancel && w.Status.Text.Contains("异常"), "异常不产生已完成历史");
        w.Close();
        var merge = new OrderSpec("合并", [60000], [new(1, 12000, 3), new(2, 15000, 6)], 30, false, new());
        var merged = merge.Verify([new(60000, [new(12000, 1), new(15000, 2)], 1, 17910),
            new(60000, [new(15000, 2), new(12000, 1)], 2, 17910)]);
        WorkSheet.Save(Doc("Merge"), merged);
        Check(Text(Doc("Merge")).TakeLast(3).SequenceEqual(new[] { "3 根", "1500×2 + 1200", "1791 mm" }),
            "无序相同切法合并且按单根余料打印");
        var many = new OrderSpec("长表", [60000], [.. Enumerable.Range(1, 85).Select(i =>
            new DemandRow(i, 32000 + i * 10, 1))], 0, false, new());
        var longPlan = many.Verify([.. many.Demands.Select(r =>
            new VerifiedPattern(60000, [new(r.Length10, 1)], 1, 60000 - r.Length10))]);
        WorkSheet.Save(Doc("Pages"), longPlan);
        var lines = Text(Doc("Pages"));
        Check(lines.Length == 6 + 85 * 3 && Enumerable.Range(1, 85).All(i => lines[7 + (i - 1) * 3] == (3200 + i).ToString()
             && lines[8 + (i - 1) * 3] == (2800 - i) + " mm"), "长表 85 种切法逐项核对");
    }

    private static string[] Text(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var xml = zip.GetEntry("word/document.xml")!.Open();
        var doc = XDocument.Load(xml);
        XNamespace w = doc.Root!.Name.Namespace;
        if (zip.Entries.Count != 3 || doc.Descendants(w + "pgSz").Single().Attribute(w + "w")?.Value != "11906" ||
            doc.Descendants(w + "tbl").Any(t => t.Descendants(w + "tblHeader").Any() ||
                t.Descendants(w + "tr").Any(r => !r.Descendants(w + "cantSplit").Any())))
            throw new Exception("文档结构错误");
        return doc.Descendants(w + "t").Select(t => t.Value).Where(s => s.Length > 0).ToArray();
    }
}
