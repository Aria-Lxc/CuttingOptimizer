using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using CuttingOptimizer.Core;
using CuttingOptimizer.Desktop;

internal static partial class Program
{
    private static async Task VerifyFinalPhase1(string fixture, string root, string oldHistory)
    {
        string livePath = Path.Combine(root, "live-v2.json");
        var store = new HistoryStore(livePath);
        MainWindow Open(HistoryStore records)
        {
            var w = new MainWindow { UseUnifiedOutput=false, Store = records, WorkerPath = fixture, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -16000, Top = 50, ShowActivated = false, ShowInTaskbar = false,
                Width = 1320, Height = 820, ConfirmStopOnClose = () => true };
            w.Show();
            return w;
        }
        var input = new OrderSpec("ui-live", [60000], [new(1, 10000, 6), new(2, 20000, 3), new(3, 30000, 2)],
            0, false, new(SolveMode.Extreme, 0, 2, 512), new(30));
        // 现有快排在原样例首帧就达到三根，不允许四根候选挤掉它。保留原单单独验证。
        var stable = Open(new HistoryStore(Path.Combine(root,"seed-three.json")));
        stable.LoadOrder(input);
        Click(stable.Run);
        await Until(()=>stable.BarCount.Text.Contains("3 根") && stable.Output.IsVisible,"原单首解即达三根");
        await Task.Delay(1100);
        Check(stable.BarCount.Text.Contains("3 根"),"保留原单满料首解");
        Click(stable.Run);
        await stable.CurrentRun.WaitAsync(TimeSpan.FromSeconds(10));
        stable.Close();
        // 同为 18000 mm，按规格初排四根，后续两个四根候选和一个三根改进可实际触发。
        input=input with { Material="ui-live-rolling", Demands=[new(1,10000,5),new(2,20000,2),new(3,30000,3)] };
        var w = Open(store);
        w.LoadOrder(input);
        Check(w.Mode.SelectedIndex == 2 && w.IdleMinutes.Text == "30" && w.AutoStop.IsChecked == true &&
            w.Unlimited.IsChecked == true, "极限默认不限时、30 分钟自动停止");
        Click(w.Run);
        await Until(() => w.Variants.Items.Count > 1 && w.Output.IsVisible, "运算中出现第二种已验方案");
        Check(!w.CurrentRun.IsCompleted && w.Editor.IsEnabled && w.Export.IsEnabled && w.Plans.IsVisible,
            "后台仍在运算，编辑录入区、查看及导出保持可用");
        string baseline = Path.Combine(root, "LiveDefault.docx");
        w.WriteSelected(baseline);
        w.Variants.SelectedIndex = 1;
        string before = Path.Combine(root, "WhileRunning.docx");
        w.WriteSelected(before);
        Check(Text(before).Contains("6000 mm 母料（4 根）") && !Text(before).SequenceEqual(Text(baseline)),
            "后台导出当前选择而非默认候选");
        w.Material.Text = "下一单未开始";
        w.Stocks.Text = "3000";
        await Until(() => File.Exists(livePath) && store.List().Length == 1, "保存首次已验检查点");
        var chunk = store.List().Single();
        Check(chunk.Search?.Timeline.Reason is null && chunk.Search != null &&
            chunk.Order.Material == input.Material && chunk.Order.Stocks10.SequenceEqual(new[] { 60000L }),
            "检查点仍绑定本次订单快照");
        string crashCopy = Path.Combine(root, "interrupted-v2.json");
        File.Copy(livePath, crashCopy, false);
        var interrupted = new HistoryStore(crashCopy).List().Single();
        Check(interrupted.Search?.Timeline.Reason is null && interrupted.Open().Report!.Groups.All(g => g.Offers.Length > 0),
            "独立重新打开未完成检查点，保留最后已验切法，不重新求解");

        await Until(() => w.BarCount.Text.Contains("3 根") &&
            w.Delta.Text.Contains("18000 mm"), "实长下降后两类同一用料更新");
        string stale = Path.Combine(root, "KeptPrevious.docx");
        w.WriteSelected(stale);
        Check(w.BarCount.Text.Contains("3 根") && Text(before).Contains("6000 mm 母料（4 根）") &&
            Text(stale).Contains("6000 mm 母料（3 根）") && w.SearchState.Text.Contains("下一次"),
            "历史已导出的预览不变，当前两类跟随高利用率，草稿隔离");
        await Capture(w, Path.Combine(root, "Working.png"));
        w.Variants.SelectedIndex = 0;
        string latest = Path.Combine(root, "Current.docx");
        w.WriteSelected(latest);
        Check(w.BarCount.Text.Contains("3 根") && Text(latest).Contains("6000 mm 母料（3 根）"),
            "手动切回最新方案，导出最新核心结果");
        Check(!w.CurrentRun.IsCompleted, "切换和三次导出无需停止后台");
        Click(w.Run);
        await w.CurrentRun.WaitAsync(TimeSpan.FromSeconds(10));
        var final = store.List().Single();
        Check(final.Id == chunk.Id && final.Search?.Timeline.Reason == StopReason.Stopped &&
            final.Open().Plans.All(p => p.Plan.Totals.Bars == 3) && w.Status.Text.Contains("手动停止"),
            "停止后保留最终已验结果，同一次运算只占一条历史");
        w.Close();

        var restored = Open(store);
        restored.WorkerPath = fixture + ".missing";
        restored.Preview(final);
        Check(restored.Output.IsVisible && restored.Export.IsEnabled && restored.SearchEvents.Items.Count >= 4,
            "无 Worker 也可查看新版历史、过程及导出");
        restored.WriteSelected(Path.Combine(root, "Reopened.docx"));
        Check(Text(Path.Combine(root, "Reopened.docx")).SequenceEqual(Text(latest)), "新版历史与即时下料数据一致");
        restored.Close();

        byte[] beforeLegacy = SHA256.HashData(File.ReadAllBytes(oldHistory));
        string migrationPath = Path.Combine(root, "migration-v2.json");
        var migrated = new HistoryStore(migrationPath, oldHistory);
        var old = migrated.List().First();
        Check(old.Search is null && !File.Exists(migrationPath) && old.Open().Successful, "只读兼容原版加校验码的 v1 历史");
        migrated.Add(final.Open());
        var both = migrated.List();
        Check(both.Any(e => e.Search is null) && both.Any(e => e.Search != null) &&
            beforeLegacy.SequenceEqual(SHA256.HashData(File.ReadAllBytes(oldHistory))), "新旧混用且不覆盖旧历史文件");

        var closing = Open(new HistoryStore(Path.Combine(root, "closing-v2.json")));
        closing.LoadOrder(input);
        Click(closing.Run);
        await Until(() => closing.Output.IsVisible && !closing.CurrentRun.IsCompleted, "后台实际启动");
        closing.Close();
        await closing.CurrentRun.WaitAsync(TimeSpan.FromSeconds(10));
        await Until(() => !closing.IsVisible, "确认关闭后等待停止并释放");
        Console.WriteLine($"PASS FinalPhase1 WPF checks={checks}");

        static async Task Until(Func<bool> condition, string target)
        {
            var until = DateTime.UtcNow.AddSeconds(12);
            while (!condition())
            {
                if (DateTime.UtcNow >= until) throw new TimeoutException(target);
                await Task.Delay(35);
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }
}
