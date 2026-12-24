using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuttingOptimizer.Desktop;

internal static partial class Program
{
    private static int checks;
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args is ["--unified-editor",var editorWorker,var editorDir])
                {
                    await Verify(editorWorker,editorDir,true);
                    Console.WriteLine($"PASS Unified editor checks={checks}");
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--audit-legacy",var destination,.. var sources])
                {
                    CheckLegacyFiles(destination,sources);
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--unified-window",var newWorker,var output,var legacy4])
                {
                    await VerifyUnifiedWindow(newWorker,output,legacy4);
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--target-window", var targetWorker, var outTarget, var legacy3])
                {
                    await VerifyTargetWindow(targetWorker, outTarget, legacy3);
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--pattern-count", var methodWorker, var methodOut, var legacy2])
                {
                    await VerifyMethodWindow(methodWorker, methodOut, legacy2);
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--final-phase2", var worker2, var out2, var old2])
                {
                    await VerifyFinalPhase2(worker2, out2, old2);
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--final-phase1", var fixture, var evidence, var oldHistory])
                {
                    await VerifyFinalPhase1(fixture, evidence, oldHistory);
                    app.Shutdown(0);
                    return;
                }
                if (args.Length == 4)
                {
                    await VerifyProduction(args[0], args[1], args[2], args[3] == "reopen");
                    Console.WriteLine($"PASS Phase2 {args[3]} checks={checks}");
                    app.Shutdown(0);
                    return;
                }
                await Verify(args[0], args[1]);
                Console.WriteLine($"PASS Stage5 checks={checks}");
                app.Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
        checks++;
    }

    private static void Click(Button button)
    {
        if (!button.IsEnabled) throw new Exception($"按钮不可用 {button.Content}");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task Capture(Window window, string path)
    {
        window.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CaptureElement((FrameworkElement)window.Content, path);
    }

    private static void CaptureElement(FrameworkElement root, string path)
    {
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Press(UIElement source, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(source), 0, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(e);
        if (!e.Handled) throw new Exception($"按键未响应 {key}");
    }

    private static async Task Verify(string worker, string dir, bool unified = false)
    {
        var history = new HistoryStore(Path.Combine(Directory.CreateTempSubdirectory("cut-test-").FullName, "history.json"));
        MainWindow Open()
        {
            var w = new MainWindow { UseUnifiedOutput=unified, Store = history, WorkerPath = worker, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -16000, Top = 50, ShowActivated = false, ShowInTaskbar = false, Width = 1280, Height = 800 };
            w.Show();
            return w;
        }
        var w = Open();
        void Add(string length, string count)
        {
            w.LengthInput.Text = length;
            w.Quantity.Text = count;
            Click(w.Commit);
        }
        async Task Calculate()
        {
            Click(w.Run);
            await w.CurrentRun.WaitAsync(TimeSpan.FromSeconds(50));
            if (w.Plans.Items.Count == 0) throw new Exception(w.Status.Text);
        }
        await Capture(w, Path.Combine(dir, "Empty.png"));
        Check(w.Mode.SelectedIndex == 1 && w.Seconds.Text == "30", "默认精确模式");
        Click(w.Run);
        Check(w.Status.Text.Contains("输入错误"), "拒绝空订单");
        Click(w.Example);
        await Calculate();
        MainWindow.CutLine Line(int i) => (MainWindow.CutLine)w.CutList.Items[i];
        if(unified) Check(!w.Plans.IsVisible && w.Variants.Items.Count>=2 && w.CutList.Items.Count==2 &&
            w.BarCount.Text=="共需 2 根母料","统一栏两个角色及两根用料");
        else Check(w.Plans.Items.Count == 2 && w.Plans.IsVisible && w.CutList.Items.Count == 2 && w.BarCount.Text == "共需 2 根母料", "同一最高利用率下保留两类，两根用料不变");
        Check(w.Proof.Text.Contains("已证最高利用率") && w.Usage.Text.Contains("6000 mm × 1"), "最高利用率证明与用量");
        await Capture(w, Path.Combine(dir, "Recommended.png"));
        Check(Line(0) == new MainWindow.CutLine("第 1 根", "6000", "2700\u00a0×\u00a01  +  3300\u00a0×\u00a01", "0")
            && Line(1).Stock == "6600" && Line(1).Waste == "0", "默认逐根列出编号、母料长度、切法和余料");
        if(unified) Check(w.Usage.Text.Contains("总余料 0 mm") && w.VariantNote.Text.Contains("切法") &&
            w.SearchTiming.Text.Contains("100%"),"统一栏满料与切法摘要");
        else Check(w.Usage.Text.Contains("总余料 0 mm") && w.CompareB.Text.Contains("种切法") && w.Delta.Text.Contains("100%"), "同用料两类各有独立摘要");
        Check(w.Proof.Text.Contains("同用料") && w.Bounds.Text.Contains("12600 mm"), "利用率方案独立判定");
        w.Width = 1100;
        w.Height = 720;
        await Capture(w, Path.Combine(dir, "Alternative.png"));
        Press(w.LengthInput, Key.Up);
        Check(w.LengthInput.Text == "500" && w.Output.IsVisible, "空行上移进入末行，浏览不使结果过期");
        Press(w.LengthInput, Key.Down);
        Check(w.LengthInput.Text == "" && w.Rows.IsEnabled && w.Output.IsVisible, "末行下移返回新增，不重复添加");
        w.Material.Text = "新批次";
        Check(w.Plans.Items.Count == 0 && !w.Output.IsVisible && w.EmptyTitle.Text.Contains("过期"), "输入变更后不再显示旧结果");
        Add("3300.01", "1");
        Check(w.Status.Text.Contains("输入错误") && w.Rows.Items.Count == 5, "拒绝超精度");
        Add("3300.00", "1");
        Check(w.Count.Text.Contains("6 件") && w.Status.Text.Contains("合并"), "重复行合并");
        w.Rows.SelectedIndex = 0;
        Click(w.Edit);
        Add("3100", "3");
        Check(w.Rows.Items.Count == 4 && w.Count.Text.Contains("7 件"), "编辑合并与重新编号");
        w.Rows.SelectedIndex = 1;
        Click(w.Remove);
        Check(w.Rows.Items.Count == 3, "删除成品行");
        w.Stocks.Text = "6000,6000,6600";
        w.Mode.SelectedIndex = 0;
        await Calculate();
        Check(w.Stocks.Text == "6000, 6600" && w.Seconds.Text == "5", "快速模式及定尺去重");
        await Calculate();
        Check(w.Count.Text.Contains("6 件"), "重算不累加");
        w.Close();

        w = Open();
        bool Selected(TextBox field) => FocusManager.GetFocusedElement(w) == field &&
            field.SelectionLength == field.Text.Length;
        w.LengthInput.Focus();
        w.LengthInput.Text = "1500";
        Press(w.LengthInput, Key.Right);
        Check(Selected(w.Quantity), "右键全选数量");
        w.Quantity.Text = "3";
        Press(w.Quantity, Key.Left);
        Check(Selected(w.LengthInput) && w.Quantity.Text == "3", "左键返回长度并保留数量");
        Press(w.LengthInput, Key.Down);
        Check(w.Count.Text.Contains("3 件") && Selected(w.LengthInput), "下键保存并进入下一行同列");
        w.LengthInput.Text = "1700";
        Press(w.LengthInput, Key.Enter);
        w.Quantity.Text = "4";
        Press(w.Quantity, Key.Enter);
        Check(w.Rows.Items.Count == 2 && Selected(w.LengthInput), "回车连续录入兼容");
        Press(w.LengthInput, Key.Right);
        Press(w.Quantity, Key.Up);
        Check(Selected(w.Quantity) && w.Quantity.Text == "4", "上移同列全选");
        w.Quantity.Text = "0";
        Press(w.Quantity, Key.Up);
        Check(w.LengthInput.Text == "1700" && w.Quantity.Text == "0" && w.Status.Text.Contains("输入错误")
            && w.Count.Text.Contains("7 件"), "无效数量阻止换行，保留输入");
        w.Quantity.Text = "5";
        Press(w.Quantity, Key.Up);
        Check(w.Count.Text.Contains("8 件") && w.LengthInput.Text == "1500" && Selected(w.Quantity), "修改后上移保存");
        Press(w.Quantity, Key.Up);
        Check(w.LengthInput.Text == "1500" && w.Quantity.Text == "3", "首行上移不越界");
        Press(w.Quantity, Key.Left);
        w.LengthInput.Text = "1700";
        Press(w.LengthInput, Key.Down);
        Check(w.Rows.Items.Count == 1 && w.Quantity.Text == "8" && Selected(w.LengthInput), "合并后仍定位相邻规格");
        Press(w.LengthInput, Key.Down);
        w.Rows.CurrentCell = new DataGridCellInfo(w.Rows.Items[0], w.Rows.Columns[2]);
        w.Rows.SelectedIndex = 0;
        Press(w.Rows, Key.Enter);
        Check(Selected(w.Quantity) && w.Quantity.Text == "8", "表格数量列回车直接修改数量");
        Press(w.Quantity, Key.Escape);
        Check(w.Rows.IsEnabled && w.LengthInput.Text == "" && w.Quantity.Text == "1", "Esc 取消编辑");
        w.Close();

        w = Open();
        w.Material.Text = "验收";
        w.Stocks.Text = "6000";
        Add("1500", "100");
        w.Mode.SelectedIndex = 2;
        Check(w.Unlimited.IsChecked == true && !w.Seconds.IsEnabled, "极限不限时");
        w.Mode.SelectedIndex = 1;
        await Calculate();
        Check(w.CutList.Items.Count == 24 && w.Pages.IsVisible && Line(23).Number == "第 24 根", "默认逐根分页");
        Click(w.Next);
        Check(w.CutList.Items.Count == 1 && w.PageLabel.Text == "2 / 2" && Line(0).Number == "第 25 根", "最后一根");
        Click(w.Prev);
        w.GroupCuts.IsChecked = true;
        Check(w.CutList.Items.Count == 1 && w.Usage.Text.Contains("25 根") && Line(0).Number == "第 1–25 根\n共 25 根"
            && Line(0).Formula == "1500\u00a0×\u00a04", "合并保留编号及每根件数");
        w.GroupCuts.IsChecked = false;
        Check(Line(0).Number == "第 1 根" && w.CutList.Items.Count == 24, "取消合并回第一页");
        w.Rows.SelectedIndex = 0;
        Click(w.Edit);
        Add("5999.9", "1");
        await Calculate();
        Check(Line(0).Waste == "0.1" && w.Usage.Text.Contains("6000 mm × 1"), "余料 0.1 mm 不报满料");
        w.Stocks.Text = "5999.8";
        Click(w.Run);
        await w.CurrentRun;
        Check(w.Status.Text.Contains("最长定尺") && w.Plans.Items.Count == 0, "超出最长定尺拒绝计算");
        w.Stocks.Text = "6000";
        w.Mode.SelectedIndex = 0;
        Click(w.Run);
        Check(w.Editor.IsEnabled && w.Run.Content.ToString() == "停止计算", "后台开放下一次录入并允许停止");
        Click(w.Run);
        await w.CurrentRun;
        Check(w.Status.Text.Contains("手动停止") && w.Editor.IsEnabled, "随时可以停止并恢复界面");
        w.Mode.SelectedIndex = 1;
        w.WorkerPath = worker + ".missing";
        Click(w.Run);
        await w.CurrentRun;
        Check(w.Status.Text.Contains("异常") && w.Plans.Items.Count == 0, "异常无结果不沿用旧方案");
        w.WorkerPath = worker;
        w.ConfirmStopOnClose = () => true;
        Click(w.Run);
        w.Close();
        await w.CurrentRun;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(!w.IsVisible, "关闭窗口时终止并回收任务");
    }
}
