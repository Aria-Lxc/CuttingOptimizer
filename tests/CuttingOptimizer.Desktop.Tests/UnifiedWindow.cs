using System.IO;
using System.Windows;
using CuttingOptimizer.Core;
using CuttingOptimizer.Desktop;

internal static partial class Program
{
    private static async Task VerifyUnifiedWindow(string worker,string output,string legacy4)
    {
        await CheckStoppedHistory(worker,output);
        var version4 = File.ReadAllBytes(legacy4);
        var store = new HistoryStore(Path.Combine(output,"isolated-v6.json"),legacy4);
        var old = store.List().First();
        Check(old.Open().UsesMinimumMethods,"1.4 old history category preserved");
        var preference = Path.Combine(output,"theme.txt");
        var main = new MainWindow(preference)
        {
            WorkerPath=worker, Store=store, Left=-16000,Top=45,
            WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,ShowActivated=false,
            Width=1280,Height=840
        };
        main.Show();
        OrderSpec Order(string name,long[] stock,params (long X,long N)[] cuts) =>
            new(name,[.. stock],[.. cuts.Select((x,i)=>new DemandRow(i+1,x.X,x.N))],0,false,
                new(SolveMode.Precise,25000,4,1024));
        async Task<HistoryEntry> Execute(OrderSpec spec)
        {
            main.LoadOrder(spec);
            Click(main.Run);
            await main.CurrentRun.WaitAsync(TimeSpan.FromSeconds(60));
            var current=store.List().First();
            Check(current.Order.Material==spec.Material && current.Open().UsesUnified,"new WPF job uses unified plan");
            Check(main.Plans.Visibility==Visibility.Collapsed && main.Variants.Visibility==Visibility.Visible,
                "single list is visible, old categories hidden");
            Check(main.Variants.Items.Count is >=2 and <=5,"at least two roles; at most five");
            Check(main.Variants.Items[0].ToString()!.Contains("切法最少") &&
                  main.Variants.Items[1].ToString()!.Contains("余料最集中"),"fixed names/order");
            return current;
        }

        var same = await Execute(Order("固定两个入口",[60000],(30000,4)));
        Check(main.Variants.Items.Count==2,"no hard-filled alternatives");
        string a=Path.Combine(output,"同内容-切法.docx"); string b=Path.Combine(output,"同内容-余料.docx");
        main.Variants.SelectedIndex=0;main.WriteSelected(a);
        main.Variants.SelectedIndex=1;main.WriteSelected(b);
        Check(Text(a).SequenceEqual(Text(b)),"identical physical list differs only by role, exports equivalent");
        var reloaded=store.List().First();
        Check(reloaded.Search!.Selection==UnifiedRoles.RemnantsKey,"role selection persisted even on duplicate");
        main.Preview(reloaded);
        Check(main.Variants.SelectedIndex==1,"remembered role returns when reopening");
        main.Close();

        main = new MainWindow(preference)
        {
            WorkerPath=worker, Store=store, Left=-16000,Top=45,
            WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,ShowActivated=false,
            Width=1280,Height=840
        };
        main.Show();
        var fewer = await Execute(Order("少尾料优先",[200],(140,1),(120,1),(100,1),(90,2),(30,1),(20,2)));
        Check(fewer.Search!.FewerTailsFirst && fewer.Open().Report!.Groups.Single().Offers[1].Profile is
            {WasteBars:3,LongestWaste10:100,Methods:4},"v6 prioritizes three tails over a longer single tail");
        main.Variants.SelectedIndex=1;
        Check(main.VariantNote.Text.Contains("有余料的根数少"),"new ranking explained");
        main.WriteSelected(Path.Combine(output,"少尾料.docx"));
        await Capture(main,Path.Combine(output,"少尾料.png"));
        var diverge=await Execute(Order("同料同根各有所长",[200,220],(110,4),(120,1),(90,1),(50,1),(130,1),(100,1)));
        var keep = diverge.Open().Report!.Groups[0].Offers;
        Check(keep[0].Plan.Totals is { Stock10:1040,Bars:5,PatternCount:4 },"method priority reaches known 4 kinds");
        Check(keep[1].Profile is { LongestWaste10:90,Methods:5 },"independent remnant optimization retains 9 mm with 5 kinds");
        Check(keep.All(x=>x.Plan.Totals is {Stock10:1040,Bars:5}),"every option uses the same pair");
        await Capture(main,Path.Combine(output,"统一方案.png"));
        var originalChoice = main.Variants.SelectedIndex;
        Check(!main.ThemePopup.IsOpen, "theme choices initially hidden");
        Click(main.ThemeButton);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Check(main.ThemePopup.IsOpen && main.ThemePicker.Items.Count == 4, "theme button opens four choices");
        foreach (var i in new[] { 0, 1, 2, 3 })
        {
            main.ThemePicker.SelectedIndex = i;
            await Capture(main,Path.Combine(output,$"Theme{i}.png"));
            Check(main.Run.Background.ToString() == main.Export.Background.ToString() &&
                main.Variants.SelectedIndex == originalChoice, "theme keeps actions and plan consistent");
        }
        CaptureElement(main.ThemePanel,Path.Combine(output,"ThemePanel.png"));
        Click(main.ThemeDone);
        Check(!main.ThemePopup.IsOpen, "done closes theme panel");
        var reopened = new MainWindow(preference);
        Check(reopened.ThemePicker.SelectedIndex == 3, "pink preference restored");
        reopened.Close();
        main.Variants.SelectedIndex=1;
        main.WriteSelected(Path.Combine(output,"分歧-余料.docx"));
        Check(main.Proof.Text.Contains("已证最高利用率"),"proof shown independently of role");
        var refreshed=store.List().First();
        Check(refreshed.Search!.Selection==UnifiedRoles.RemnantsKey,"new distinct role selected in saved history");
        var merged=new ExportWindow(main,[refreshed,old]);
        merged.Show();
        var selected=merged.Freeze();
        Check(SearchOffer.KeyFor(selected[0])==SearchOffer.KeyFor(keep[1].Plan),"merged Word picks the chosen remnant role");
        Check(selected[1].Input.Material==old.Order.Material,"legacy 1.4 history still exportable");
        WorkSheet.Save(Path.Combine(output,"新旧合并.docx"),selected);
        merged.Close();
        Check(version4.SequenceEqual(File.ReadAllBytes(legacy4)),"never write v4/production history");
        main.Close();
        Console.WriteLine($"PASS Unified WPF and Word checks={checks}");
    }
}
