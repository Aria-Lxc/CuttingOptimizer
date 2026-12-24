using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CuttingOptimizer.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0) return new Application().Run(new MainWindow());
        bool unattended = args is ["--check", _];
        if (!unattended && args is not ["--diagnostics"]) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // WPF 的 Closed 可能发生在异步 Startup 返回之后。
        using var closing = new CancellationTokenSource();
        int code = 1;
        app.Startup += async (_, _) =>
        {
            var status = new TextBlock
            {
                Text = "正在运行固定算例…", FontSize = 16, LineHeight = 27,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24),
                Foreground = Brushes.MidnightBlue
            };
            var window = new Window
            {
                Title = "型材下料优化 · 运行环境检查",
                Width = 560, Height = 300, Content = status,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            if (!unattended) window.Closed += (_, _) => { closing.Cancel(); app.Shutdown(code); };
            if (!unattended) window.Show();
            string message;
            try
            {
                var result = await CheckWorker(closing.Token);
                message = "运行环境检查通过\nWPF x64 共享 .NET 10 运行时加载通过\n" + result
                    + "\n仅供环境验证，正常启动可打开下料工作台。";
                code = 0;
            }
            catch (Exception ex)
            {
                message = "依赖检查未通过\n" + ex.GetBaseException().Message;
                status.Foreground = Brushes.DarkRed;
            }
            status.Text = message;
            if (unattended)
            {
                try
                {
                    using var stream = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write);
                    using var writer = new StreamWriter(stream, Encoding.UTF8);
                    writer.WriteLine(message);
                }
                catch (Exception) { code = 3; }
                app.Shutdown(code);
            }
        };
        return app.Run();
    }

    private static async Task<string> CheckWorker(CancellationToken closing)
    {
        var root = AppContext.BaseDirectory;
        foreach (var lib in new[] { typeof(Application).Assembly, typeof(object).Assembly })
            if (Environment.Version.Major != 10 || !Environment.Is64BitProcess || string.Equals(Path.GetDirectoryName(lib.Location), Path.TrimEndingDirectorySeparator(root),
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请安装 .NET 10 Desktop Runtime x64 并使用共享运行时");
        string folder = Path.Combine(root, "worker");
        string exe = Path.Combine(folder, "CuttingOptimizer.Worker.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("计算进程缺失");
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { "--check" }
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("计算进程启动失败");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(closing);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        using var registration = limit.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
        });
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (limit.IsCancellationRequested) throw new TimeoutException("检查被取消或超时");
        if (process.ExitCode != 0) throw new InvalidOperationException($"计算进程退出码 {process.ExitCode}，{(await error).Trim()}");
        var text = (await output).Trim();
        if (text.Length == 0) throw new InvalidDataException("计算进程未返回检查结果");
        return text;
    }
}
