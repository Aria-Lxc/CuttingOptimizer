using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.OrTools.Sat;

namespace CuttingOptimizer.Worker;

// --check 保留阶段 0 固定算例。生产候选走单独的 --solve 路径。
internal static class Program
{
    private const string PackingHash = "1D8CF073C4492B0C1265F0837D29FD11F7B42F3240C9EE7747D83ABF89F7FD9E";

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;
        try
        {
            if (args is not ["--check" or "--solve" or "--packing-only"]) return 2;
            Require(RuntimeInformation.ProcessArchitecture == Architecture.X64, "x64");
            Require(Environment.Version.Major == 10 && !InBundle(typeof(object).Assembly.Location), "Worker 需要共享的 .NET 10 x64 运行时");
            foreach (string dll in new[] { "MSVCP140.dll", "VCRUNTIME140.dll", "VCRUNTIME140_1.dll" })
                Require(File.Exists(Path.Combine(Environment.SystemDirectory, dll)),
                    $"缺少 {dll}，请检查 Microsoft Visual C++ v14 x64 运行库");
            Require(File.Exists(Path.Combine(AppContext.BaseDirectory, "google-ortools-native.dll")),
                "OR-Tools x64 桥接库缺失");
            if (args[0] != "--check") return await PackingRunner.RunAsync(PackingHash, args[0] == "--packing-only");
            var engine = Path.Combine(AppContext.BaseDirectory, "engine", "packingsolver_onedimensional.exe");
            if (!File.Exists(engine)) throw new FileNotFoundException("PackingSolver 缺失");
            using var file = File.OpenRead(engine);
            Require(Convert.ToHexString(SHA256.HashData(file)) == PackingHash, "PackingSolver SHA-256 不符");

            CheckSat();
            var loaded = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().ToArray();
            foreach (var name in new[] { "google-ortools-native.dll", "ortools.dll", "libprotobuf.dll" })
                Require(loaded.Any(m => name.Equals(m.ModuleName, StringComparison.OrdinalIgnoreCase)
                    && InBundle(m.FileName)), name + " 未从 Worker 目录加载");
            Console.WriteLine("CP-SAT x64 本地加载，严格等量与不可行反例通过");
            await CheckPacking(engine, [60000, 66000], [(33000,1),(31000,1),(30000,1),(27000,1),(5000,1)], 126000, 2);
            await CheckPacking(engine, [60000, 100000], [(30000,6)], 180000, 3);
            await CheckPacking(engine, [60000], [(15005,1),(44995,1)], 60000, 1);
            await CheckPacking(engine, [60000], [(30000,1),(30001,1)], 120000, 2);
            await CheckPacking(engine, [60000], [(59999,1)], 60000, 1);
            CheckSat();
            Console.WriteLine("PackingSolver 5 例通过，CP-SAT 再调用通过");
            return 0;
        }
        catch (OutOfMemoryException) when (args is ["--solve" or "--packing-only"]) { return 3; }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException().Message);
            return 1;
        }
    }

    private static bool InBundle(string file) =>
        string.Equals(Path.GetDirectoryName(file), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            StringComparison.OrdinalIgnoreCase);

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    private static void CheckSat()
    {
        // 6000 切两件、10000 切三件。六件 3000 的总长最优解多用一根。
        var model = new CpModel();
        var small = model.NewIntVar(0, 3, "short");
        var large = model.NewIntVar(0, 2, "long");
        model.Add(2 * small + 3 * large == 6);
        model.Minimize(60000 * small + 100000 * large);
        var solver = new CpSolver { StringParameters =
            "num_workers:1 max_time_in_seconds:5 absolute_gap_limit:0 relative_gap_limit:0 cp_model_presolve:false" };
        Require(solver.Solve(model) == CpSolverStatus.Optimal &&
            solver.Value(small) == 3 && solver.Value(large) == 0, "CP-SAT 最短总长");
        model.Add(small == 1); // 1 根短料无法用整数根长料补足剩余 4 件
        Require(solver.Solve(model) == CpSolverStatus.Infeasible, "CP-SAT 严格等量");
    }

    private static async Task CheckPacking(string engine, int[] lengths,
        (int Length,int Qty)[] demand, int total, int count)
    {
        var dir = Directory.CreateTempSubdirectory("下料 验证-");
        try
        {
            string Local(string file) => Path.Combine(dir.FullName, file);
            File.WriteAllLines(Local("items.csv"), demand.Select(p => $"{p.Length},{p.Qty}").Prepend("X,COPIES"));
            File.WriteAllLines(Local("bins.csv"), lengths.Select(l => $"{l},{l},-1").Prepend("X,COST,COPIES"));
            var start = new ProcessStartInfo(engine)
            {
                WorkingDirectory = dir.FullName, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true,
                ArgumentList = { "--items", "items.csv", "--bins", "bins.csv", "--objective",
                    "VariableSizedBinPacking", "--time-limit", "3", "--only-write-at-the-end",
                    "--certificate", "solution.csv", "--output", "result.json" }
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 PackingSolver");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw new TimeoutException("PackingSolver 测试超时");
            }
            await stdout;
            Require(process.ExitCode == 0, $"PackingSolver 退出码 {process.ExitCode} {await stderr}");
            using var json = JsonDocument.Parse(File.ReadAllText(Local("result.json")));
            var s = json.RootElement.GetProperty("Output").GetProperty("Solution");
            var requested = demand.Sum(p => p.Length * p.Qty);
            Require(s.GetProperty("BinLength").GetInt32() == total &&
                s.GetProperty("ItemLength").GetInt32() == requested &&
                s.GetProperty("FullWaste").GetInt32() == total - requested, "固定算例汇总");
            // 仅检查上述四组证书的格式、数量及几何。独立业务校验器留给阶段 1。
            var rows = File.ReadAllLines(Local("solution.csv"));
            Require(rows[0] == "TYPE,ID,COPIES,BIN,X,LX", "证书列名");
            int cap = 0, used = 0, copies = 0, bars = 0, length = 0, group = -1;
            var made = new int[demand.Length];
            checked
            {
                foreach (var row in rows.Skip(1))
                {
                    var a = row.Split(',');
                    Require(a.Length == 6, "证书列数");
                    int id = int.Parse(a[1]), k = int.Parse(a[2]), bin = int.Parse(a[3]);
                    int pos = int.Parse(a[4]), size = int.Parse(a[5]);
                    if (a[0] == "BIN")
                    {
                        Require(size == lengths[id] && k > 0 && pos == 0 && (bars == 0 || used > 0), "母料");
                        (cap, used, copies, group) = (size, 0, k, bin);
                        bars += k;
                        length += k * size;
                    }
                    else
                    {
                        Require(a[0] == "ITEM" && copies > 0 && k == copies && bin == group
                            && size == demand[id].Length && pos == used && used + size <= cap, "切割段");
                        made[id] += k;
                        used += size;
                    }
                }
            }
            Require(used > 0 && bars == count && length == total &&
                made.SequenceEqual(demand.Select(p => p.Qty)), "切割证书与预期不一致");
        }
        finally { dir.Delete(recursive: true); }
    }
}
