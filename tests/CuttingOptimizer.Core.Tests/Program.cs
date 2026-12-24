using System.Globalization;
using CuttingOptimizer.Core;
using static CuttingOptimizer.Core.InputNumbers;

internal static partial class Program
{
    private static int checks, rejected;

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            if (args is ["--holdout-oracle", var hoWorker, var hoCsv, var hoSeconds, var hoOffset])
                return VerifyIrregular(hoWorker, hoCsv, int.Parse(hoSeconds), int.Parse(hoOffset)).GetAwaiter().GetResult();
            if (args is ["--unified-check",var newWorker,var name,var seconds])
                return VerifyMethodCount(newWorker,name,int.Parse(seconds),unified:true).GetAwaiter().GetResult();
            if (args is ["--extra-oracle",var extraWorker,var extraCsv,var extraOffset])
                return VerifyUnifiedBind(extraWorker,extraCsv,int.Parse(extraOffset),true).GetAwaiter().GetResult();
            if (args is ["--unified-oracle",var uWorker,var uCsv,var uOffset])
                return VerifyUnifiedBind(uWorker,uCsv,int.Parse(uOffset)).GetAwaiter().GetResult();
            if (args is ["--irregular-oracle", var refWorker, var refCsv, var refSeconds])
                return VerifyIrregular(refWorker, refCsv, int.Parse(refSeconds)).GetAwaiter().GetResult();
            if (args is ["--target-worker", var targetWorker]) { CheckTargetWorker(targetWorker).GetAwaiter().GetResult(); return 0; }
            if (args is ["--stock-reachability"]) { CheckStockReachability(); return 0; }
            if (args is ["--pattern-count", var methodWorker, var data, var secs])
                return VerifyMethodCount(methodWorker, data, int.Parse(secs)).GetAwaiter().GetResult();
            if (args is ["--final-phase1", var phaseWorker]) return FinalPhase1(phaseWorker).GetAwaiter().GetResult();
            if (args is ["--bench-final", var benchWorker, var scenario, var limit])
                return BenchmarkFinal(benchWorker, scenario, int.Parse(limit)).GetAwaiter().GetResult();
            if (args is ["--bench-legacy", var oldBundle, var oldCase, var oldLimit])
                return BenchmarkLegacy(oldBundle, oldCase, int.Parse(oldLimit)).GetAwaiter().GetResult();
            if (args is ["--dual", var path]) return Dual(path).GetAwaiter().GetResult();
            if (args is ["--audit-order",var exe,var json,var key,var ms,var mode])
                return AuditOrder(exe,json,key,int.Parse(ms),Enum.Parse<SolveMode>(mode)).GetAwaiter().GetResult();
            if (args is ["--audit-fix"]) return AuditFix().GetAwaiter().GetResult();
            if (args is ["--solve"]) return FixtureWorker();
            if (args is ["--fixture-child"]) { Thread.Sleep(30000); return 0; }
            if (args is ["--stage6", ..]) return Stage6(args).GetAwaiter().GetResult();
            if (args is ["--stage4", var worker]) return Stage4(worker).GetAwaiter().GetResult();
            if (args is ["--stage3", ..]) return Stage3(args).GetAwaiter().GetResult();
            if (args is ["--stage2", ..]) return Stage2(args).GetAwaiter().GetResult();
            Run("定点与数量", Numbers);
            Run("定尺与需求编辑", Editing);
            Run("输入边界与溢出", InputLimits);
            Run("快照与重算", Snapshots);
            Run("多定尺、重复切法与统计", ValidPlans);
            Run("错误注入", InvalidPlans);
            Run("整数边界与压缩重复", PlanLimits);
            Run("小范围逐项对照", CheckSmallCases);
            Console.WriteLine($"PASS Stage1 checks={checks} rejected={rejected}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL {ex}");
            return 1;
        }
    }

    private static void Run(string name, Action action)
    {
        int start = checks, failures = rejected;
        action();
        Console.WriteLine($"PASS {name} checks={checks - start} rejected={rejected - failures}");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"预期 {expected}，实际 {actual}");
        checks++;
    }

    private static void Reject<T>(Action action, string marker = "") where T : Exception
    {
        try { action(); }
        catch (T ex) when (ex.Message.Contains(marker, StringComparison.Ordinal))
        {
            checks++;
            rejected++;
            return;
        }
        throw new Exception($"应拒绝 {typeof(T).Name} {marker}");
    }

    private static void Numbers()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        Equal(1L, ParseLength10(" 000.1000 "));
        Equal(60000L, ParseLength10("6000"));
        Equal(60000L, ParseLength10("6000.000"));
        Equal(long.MaxValue, ParseLength10("922337203685477580.7"));
        Equal("922337203685477580.7", FormatLength10(long.MaxValue));
        Equal("0.0", FormatLength10(0));
        Equal(3L, ParseQuantity(" 003 "));
        Equal(long.MaxValue, ParseQuantity("9223372036854775807"));
        foreach (string? text in new[] { null, "", " ", "0", "-1", "+2", "1,2", "1 0", "2e2", "１", "1\0", "NaN", "9223372036854775808" })
        {
            Reject<InputException>(() => ParseQuantity(text));
            Reject<InputException>(() => ParseLength10(text));
        }
        foreach (var text in new[] { "0.0", ".1", "1.", "1..0", "1.01", "1.100000000000000000000000000000001", "922337203685477580.8" })
            Reject<InputException>(() => ParseLength10(text));
        foreach (var text in new[] { "1.0", "1.2", "2.00" }) Reject<InputException>(() => ParseQuantity(text));
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }

    private static void Editing()
    {
        var b = new BatchInput("A");
        b.AddStock("6");
        b.AddStock("8");
        Equal(true, b.AddStock("6.00").Notice != null);
        Equal(1, b.EditStock(1, "8").Number);
        Equal(80L, b.Stocks10.Single());
        b.EditStock(1, "10");
        b.AddStock("11");
        b.DeleteStock(2);
        Equal(100L, b.Stocks10.Single());
        b.AddDemand("1", "3");
        b.AddDemand("2", "5");
        b.AddDemand("3", "2");
        var added = b.AddDemand("02.000", "1");
        Equal(true, added.Notice != null);
        Equal(2, added.Number);
        Equal(6L, b.Demands[1].Quantity);
        b.EditDemand(2, "2.0", "4");
        Equal(4L, b.Demands[1].Quantity);
        var merged = b.EditDemand(1, "3", "8");
        Equal(true, merged.Notice != null);
        Equal(2, merged.Number);
        Equal(new DemandRow(1, 20, 4), b.Demands[0]);
        Equal(new DemandRow(2, 30, 10), b.Demands[1]);
        b.EditDemand(2, "2", "1");
        Equal(new DemandRow(1, 20, 5), b.Demands.Single());
        b.AddDemand("3", "1");
        b.DeleteDemand(1);
        Equal(new DemandRow(1, 30, 1), b.Demands.Single());
        b.Clear();
        Equal(0, b.Demands.Count);
        Equal(0, b.Stocks10.Count);
    }

    private static void InputLimits()
    {
        Reject<InputException>(() => new BatchInput("  "));
        var b = new BatchInput("A");
        Reject<InputException>(() => b.Prepare());
        Reject<InputException>(() => b.DeleteStock(1));
        Reject<InputException>(() => b.EditDemand(0, "1", "1"));
        b.AddStock("1");
        Reject<InputException>(() => b.Prepare());
        b.AddDemand("1.1", "1");
        Reject<InputException>(() => b.Prepare(), "最长");
        b.EditDemand(1, "0.1", long.MaxValue.ToString());
        Equal(long.MaxValue, b.Prepare().Product10);
        Reject<InputException>(() => b.AddDemand("0.1", "1"), "合并");
        b.AddDemand("0.2", "1");
        Reject<InputException>(() => b.EditDemand(2, "0.1", "1"), "合并");
        Equal(2, b.Demands.Count);
        Equal(long.MaxValue, b.Demands[0].Quantity);
        Equal(new DemandRow(2, 2, 1), b.Demands[1]);
        Reject<InputException>(() => b.Prepare(), "总件数");
        b.DeleteDemand(1);
        b.EditDemand(1, "0.2", long.MaxValue.ToString());
        Reject<InputException>(() => b.Prepare(), "总长");
        b.EditDemand(1, "0.2", (long.MaxValue / 2).ToString());
        b.AddDemand("0.1", "2");
        Reject<InputException>(() => b.Prepare(), "总长");
    }

    private static void Snapshots()
    {
        var b = Sample();
        var first = b.Prepare();
        var c = ValidCandidate(first);
        Equal(6L, first.PieceCount);
        Equal(100L, first.Product10);
        Equal(first.Id, b.Prepare().Id);
        Equal(6L, b.Prepare().PieceCount);
        Reject<InputException>(() => b.EditDemand(1, "1.01", "1"));
        Reject<InputException>(() => b.EditDemand(1, "1", "0"));
        b.EditDemand(1, "1.0", "4");
        b.AddStock("5.00");
        Equal(true, b.IsCurrent(first.Id));
        var verified = b.Validate(c);
        var other = Sample();
        other.Prepare();
        Reject<CandidateException>(() => other.Validate(c), "快照");
        b.EditDemand(1, "1", "1");
        Equal(false, b.IsCurrent(verified.Input.Id));
        Equal(4L, first.Demands[0].Quantity);
        Reject<CandidateException>(() => b.Validate(c), "快照");
        b.EditDemand(1, "1", "4");
        Equal(false, first.Id == b.Prepare().Id);
        Reject<CandidateException>(() => b.Validate(c), "快照");
        var second = ValidCandidate(b.Prepare());
        b.DeleteStock(2);
        Reject<CandidateException>(() => b.Validate(second), "快照");
        var third = ValidCandidate(b.Prepare());
        b.Clear();
        Reject<CandidateException>(() => b.Validate(third), "快照");
    }
}
