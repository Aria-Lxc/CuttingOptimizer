using System.IO;
using System.Windows;
using CuttingOptimizer.Core;
using CuttingOptimizer.Desktop;

internal static partial class Program
{
    private static async Task VerifyMethodWindow(string worker, string evidence, string v2)
    {
        int[] lengths = [680,820,950,1080,1200,1350,1460,1500,1580,1720,1800,1950,2100,2250,2400];
        int[] qty = [8,12,6,16,20,10,14,24,8,12,18,6,10,4,8];
        string file = Path.Combine(evidence, "isolated-new.json");
        var backup = File.ReadAllBytes(v2);
        var store = new HistoryStore(file, v2);
        var old = store.List().First();
        Check(!old.Open().UsesMinimumMethods && !File.Exists(file),
            "读取实际 v2 旧类并保留原含义，不重写历史");
        var main = new MainWindow
        {
            UseUnifiedOutput = false, WorkerPath = worker, Store = store, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -16000, Top = 50, ShowInTaskbar = false, ShowActivated = false, Width = 1280, Height = 840
        };
        main.Show();
        bool HasTotals(string piecesText, string lengthText) => main.InputTotals.Text ==
            $"总数：{piecesText} 件　｜　总长：{lengthText} mm";
        void SaveRow(string length, string quantity)
        {
            main.LengthInput.Text = length;
            main.Quantity.Text = quantity;
            Click(main.Commit);
        }
        Check(HasTotals("0","0"), "统计：空表零件零长");
        SaveRow("1200.1","2");
        Check(HasTotals("2","2,400.2"), "统计：新增保留 0.1 毫米精度");
        SaveRow("1200.10","1");
        Check(HasTotals("3","3,600.3") && main.Rows.Items.Count == 1, "统计：同长合并只计一次");
        SaveRow("950.05","3");
        Check(HasTotals("3","3,600.3") && main.Rows.Items.Count == 1, "统计：非法或未提交内容不计");
        main.LengthInput.Text = "";
        main.Quantity.Text = "1";
        main.Rows.SelectedIndex = 0;
        Click(main.Edit);
        SaveRow("1250.2","2");
        Check(HasTotals("2","2,500.4"), "统计：修改后用新行，不累加原行");
        SaveRow("700.1","3");
        Check(HasTotals("5","4,600.7"), "统计：第二规格和小数合计");
        Click(main.Remove);
        Check(HasTotals("2","2,500.4"), "统计：删行立即扣除");
        main.ConfirmClearOrder = () => false;
        Click(main.Clear);
        Check(HasTotals("2","2,500.4"), "统计：取消清空保持原总量");
        main.ConfirmClearOrder = () => true;
        Click(main.Clear);
        Check(HasTotals("0","0"), "统计：确认清空后归零");
        main.LoadOrder(new("176 件工厂对照", [60000,66000], [.. lengths.Select((l,i) =>
            new DemandRow(i+1,l*10,qty[i]))], 0, false, new(SolveMode.Precise,30000,4,1024)));
        Check(HasTotals("176","258,780"), "统计：计算前 176 件、258,780 mm");
        await Capture(main, Path.Combine(evidence, "输入合计.png"));
        Click(main.Run);
        await main.CurrentRun.WaitAsync(TimeSpan.FromSeconds(70));
        Check(main.Output.IsVisible && main.Plans.Items.Cast<string>().SequenceEqual(new[]{"根数最少","切法最少"}),
            "主窗口新单只显示两个新目标");
        Check(main.Delta.Text.Contains("259200 mm") && main.Delta.Text.Contains("99.84%"),
            "两个类别均使用 259.2 米，显示同利用率");
        Check(main.BarCount.Text.Contains("40 根") && main.Proof.Text.Contains("已证最高利用率"),
            "根数类：40 根及已证实长");
        main.Plans.SelectedIndex = 1;
        var saved = store.List().First();
        var current = saved.Open();
        var found = current.Report!.Groups[1].Offers[0].Plan;
        Check(current.UsesMinimumMethods && found.Totals.PatternCount <= 8 &&
            main.Metrics.Text.Contains($"{found.Totals.PatternCount} 种切法"),
            "真实切法类结果少于等于网站 8 种");
        Check(main.Proof.Text.Contains(current.Plans[1].Proof.Secondary ? "已证切法最少" : "目前找到"),
            "已证和目前找到不混淆");
        string path = Path.Combine(evidence, "176切法少.docx");
        main.WriteSelected(path);
        Check(Text(path).Contains("176 件工厂对照") && Text(path).Contains("6000 mm　" + found.Usage.First(u => u.Stock10 == 60000).Bars + " 根"),
            "从新类别导出 Word 内容");
        await Capture(main, Path.Combine(evidence, "切法最少.png"));
        main.Plans.SelectedIndex = 0;
        await Capture(main, Path.Combine(evidence, "根数最少.png"));
        main.Preview(saved);
        string[] items = ["根数最少","切法最少"];
        Check(main.Plans.Items.Cast<string>().SequenceEqual(items), "历史打开仍显示新类别");
        Check(HasTotals("176","258,780"), "统计：打开历史回填成品净长");
        main.Plans.SelectedIndex = 1;
        string alt = Path.Combine(evidence, "176历史切法.docx");
        main.WriteSelected(alt);
        Check(Text(path).SequenceEqual(Text(alt)) && backup.SequenceEqual(File.ReadAllBytes(v2)),
            "历史与实时 Word 逐字段一致，v2 源文件不改");
        var popup = new ExportWindow(main, [saved, old]);
        popup.Show();
        Check(popup.Freeze().Length == 2 &&
            popup.Freeze()[0].Input.Material == "176 件工厂对照",
            "v3 与 v2 同时进入合并选择并保持原订单");
        popup.Close();
        main.Close();
        Console.WriteLine($"PASS PatternCount WPF checks={checks}");
    }
}
