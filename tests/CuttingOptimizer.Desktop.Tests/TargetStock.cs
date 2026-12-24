using System.IO;
using System.Windows;
using CuttingOptimizer.Core;
using CuttingOptimizer.Desktop;

internal static partial class Program
{
    private static async Task VerifyTargetWindow(string worker, string evidence, string v3)
    {
        int[] lengths = [684,746,820,928,986,1049,1127,1197,1244,1329,1386,1458,1498,
            1564,1639,1717,1793,1864,1948,2039,2116,2187,2260,2375,2492,2683];
        int[] qty = [8,6,10,4,8,12,6,14,8,10,6,12,16,8,10,6,14,8,10,6,8,4,6,8,4,4];
        string file = Path.Combine(evidence, "isolated-v4.json");
        var original = File.ReadAllBytes(v3);
        var store = new HistoryStore(file, v3);
        var prior = store.List().First();
        Check(prior.Open().UsesMinimumMethods && !File.Exists(file), "Read real 1.3.0 history without writing it.");
        var main = new MainWindow
        {
            UseUnifiedOutput = false, WorkerPath = worker, Store = store, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -16000, Top = 50, ShowInTaskbar = false, ShowActivated = false, Width = 1280, Height = 840
        };
        main.Show();
        main.LoadOrder(new("216件·精确寻优", [60000,66000], [.. lengths.Select((l,i) =>
            new DemandRow(i+1,l*10,qty[i]))], 0, false, new(SolveMode.Precise,30000,4,1024)));
        Check(main.InputTotals.Text.Contains("216 件") && main.InputTotals.Text.Contains("328,746 mm"), "Validated input totals before running.");
        Click(main.Run);
        await main.CurrentRun.WaitAsync(TimeSpan.FromSeconds(75));
        var reached = store.List().First();
        var opened = reached.Open();
        var bars = opened.Plans[0];
        var cuts = opened.Plans[1];
        Check(bars.Proof.Primary && bars.Proof.Secondary && bars.Plan.Totals is
            { Bars: 50, Stock10: 3288000, Waste10: 540 }, "WPF found/proved material and lowest bars.");
        Check(cuts.Plan.Totals.Stock10 == 3288000 && cuts.Plan.Totals.PatternCount <= 22,
            "WPF cut count meets the verified upper bound (22).");
        Check(main.Plans.Items.Cast<string>().SequenceEqual(new[]{"根数最少","切法最少"}), "Both goal categories are retained.");
        main.Plans.SelectedIndex=1;
        await Capture(main, Path.Combine(evidence, "216-切法最少.png"));
        string a = Path.Combine(evidence, "216-切法最少.docx");
        string b = Path.Combine(evidence, "216-历史回看.docx");
        main.WriteSelected(a);
        main.Preview(reached);
        main.Plans.SelectedIndex=1;
        main.WriteSelected(b);
        Check(Text(a).SequenceEqual(Text(b)) && original.SequenceEqual(File.ReadAllBytes(v3)),
            "Live and history Word agree; old v3 history is unchanged.");
        var popup = new ExportWindow(main, [reached, prior]);
        popup.Show();
        var parts = popup.Freeze();
        Check(parts.Length == 2 && parts[0].Input.Material == "216件·精确寻优", "New and old histories remain mergeable.");
        WorkSheet.Save(Path.Combine(evidence, "216-新旧合并.docx"),parts);
        popup.Close();
        main.Close();
        Console.WriteLine($"PASS TargetStock WPF checks={checks}");
    }
}
