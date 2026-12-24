using System.Text.Json;
using CuttingOptimizer.Core;
using CuttingOptimizer.Worker;
using static CuttingOptimizer.Core.InputNumbers;

internal static partial class Program
{
    private static BatchInput Order(long[] stocks, params (long length, long count)[] rows)
    {
        var batch = new BatchInput("铝材 A");
        foreach (long stock in stocks) batch.AddStock(FormatLength10(stock));
        foreach (var row in rows) batch.AddDemand(FormatLength10(row.length), row.count.ToString());
        return batch;
    }

    private static async Task<int> Stage2(string[] args)
    {
        string worker = args[1];
        Run("任务隔离、更新及过期", JobChecks);
        Run("证书、半写与汇总", Certificates);
        async Task<VerifiedPlan> Check(string name, BatchInput batch, long bars, long waste, int minOptions = 1)
        {
            var session = new SolveSession(batch);
            await session.RunAsync(worker);
            Report(name, session);
            Equal(bars, session.Best!.Totals.Bars);
            Equal(waste, session.Best.Totals.Waste10);
            Equal(true, session.Choices.Length >= minOptions);
            return session.Best;
        }
        var conflict = await Check("少根优先", Order([60000, 100000], (30000, 6)), 2, 20000);
        Equal(1000m, conflict.Totals.AverageWasteMm);
        Equal(new StockUsage(100000, 2), conflict.Usage[1]);
        await Check("少根与零余料冲突", Order([60000, 66000], (5000, 143), (1000, 5)), 11, 6000);
        await Check("多定尺混用及不同平均余料", Order([60000, 66000],
            (33000, 1), (31000, 1), (30000, 1), (27000, 1), (5000, 1)), 2, 0, 2);
        await Check("不同切法", Order([60000], (23000, 1), (51000, 1), (46000, 1),
            (55000, 1), (35000, 1), (12000, 1), (13000, 1)), 5, 65000, 3);
        await Check("贪心反例", Order([60000], (36000, 1), (30000, 1), (18000, 1), (12000, 3)), 2, 0);
        await Check("满料", Order([60000], (15005, 1), (44995, 1)), 1, 0);
        await Check("超 0.1 mm", Order([60000], (30000, 1), (30001, 1)), 2, 59999);
        await Check("余 0.1 mm", Order([60000], (59999, 1)), 1, 1);
        await Check("重复行", Order([60000], (15000, 2), (15000, 3)), 2, 45000, 2);
        await Check("单规格万件", Order([60000], (15000, 10000)), 2500, 0);
        await Check("混用万件", Order([60000, 66000], (33000, 2000), (31000, 2000),
            (30000, 2000), (27000, 2000), (5000, 2000)), 4000, 0);
        if (args.Length == 3) await Research(worker, args[2]);
        Console.WriteLine($"PASS Stage2 checks={checks} rejected={rejected}");
        return 0;
    }

    private static void Report(string name, SolveSession session)
    {
        var plans = session.Choices;
        var totals = plans[0].Totals;
        Equal(true, plans.Length is >= 1 and <= 5 && plans.All(p => p.Totals.Bars == totals.Bars));
        Equal(true, plans.Select(p => p.Totals.Waste10).SequenceEqual(plans.Select(p => p.Totals.Waste10).Order()));
        Console.WriteLine($"{name} bars={totals.Bars} wasteMm={FormatLength10(totals.Waste10)} options={plans.Length}");
    }

    private static void JobChecks()
    {
        var batch = Order([60000, 100000], (30000, 6));
        var session = new SolveSession(batch);
        var req = session.Request;
        var other = new SolveSession(batch);
        SolveUpdate Update(long stock, long pieces, long count) => new(req.JobId, new(req.SnapshotId, req.Material,
            [new(req.Material, stock, [new(30000, pieces)], count)]));
        var shortBars = Update(60000, 2, 3);
        var longBars = Update(100000, 3, 2);
        Equal(true, session.Accept(shortBars));
        Equal(true, session.Accept(longBars));
        Equal(false, session.Accept(shortBars));
        Equal(1, session.Choices.Length);
        Equal(2L, session.Best!.Totals.Bars);
        var best = session.Best;
        Reject<CandidateException>(() => other.Accept(longBars), "任务");
        Reject<CandidateException>(() => session.Accept(Update(100000, 3, 1)), "足量");
        Reject<CandidateException>(() => session.Accept(longBars with
            { Candidate = longBars.Candidate with { ReportedTotals = default(PlanTotals) } }), "汇总");
        Equal(best, session.Best);
        Reject<InputException>(() => SolveSession.Restore(req with { Stocks10 = [1, 1] }));
        Reject<InputException>(() => SolveSession.Restore(req with { Demands = [new(2, 30000, 6)] }));
        batch.EditDemand(1, "3000", "7");
        Reject<CandidateException>(() => session.Accept(longBars), "快照");
        Equal(true, session.Choices.IsEmpty);
        var multi = new SolveSession(Sample());
        var r = multi.Request;
        CandidatePattern a = new("A", 50, [new(10, 1), new(30, 1)]);
        CandidatePattern b = new("A", 60, [new(10, 3), new(30, 1)]);
        bool Offer(params CandidatePattern[] patterns) =>
            multi.Accept(new(r.JobId, new(r.SnapshotId, r.Material, [.. patterns])));
        Equal(true, Offer(a, b));
        Equal(false, Offer(b, a with { Cuts = [new(30, 1), new(10, 1)] }));
        Equal(true, Offer(new CandidatePattern("A", 60, [new(10, 2), new(30, 1)], 2)));
        Equal(2, multi.Choices.Length);
        Equal(0L, multi.Choices[0].Totals.Waste10);
        Equal(10L, multi.Choices[1].Totals.Waste10);
    }

    private static void Certificates()
    {
        var session = new SolveSession(Order([60000], (30000, 4)));
        const string csv = "TYPE,ID,COPIES,BIN,X,LX\nBIN,0,2,0,0,60000\nITEM,0,2,0,0,30000\nITEM,0,2,0,30000,30000\n";
        const string solution = """{"Solution":{"NumberOfBins":2,"NumberOfDifferentBins":1,"NumberOfItems":4,"BinLength":120000,"ItemLength":120000,"FullWaste":0}}""";
        string final = "{\"Output\":" + solution + "}";
        string live = "{\"IntermediaryOutputs\":[" + solution + "]}";
        Candidate Read(string text, string summary, bool done = true) =>
            PackingCertificate.Read(session.Request, text, summary, done);
        string temp = Path.GetTempFileName();
        try
        {
            using var writer = File.Open(temp, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            writer.Write(System.Text.Encoding.UTF8.GetBytes(csv[..^4]));
            writer.Flush();
            Reject<InvalidDataException>(() => Read(PackingCertificate.ReadShared(temp), live, false));
            writer.Write(System.Text.Encoding.UTF8.GetBytes(csv[^4..]));
            writer.Flush();
            Equal(csv, PackingCertificate.ReadShared(temp));
        }
        finally { File.Delete(temp); }
        Equal(true, session.Accept(new(session.Request.JobId, Read(csv, live, false))));
        Equal(false, session.Accept(new(session.Request.JobId, Read(csv, final))));
        Reject<InvalidDataException>(() => Read(csv, live));
        Reject<JsonException>(() => Read(csv, final[..^2], false));
        Reject<InvalidDataException>(() => Read(csv[..^4], final));
        foreach (var bad in new[] { csv.Replace("COPIES", "N"), csv.Replace("BIN,0", "BIN,1"),
            csv.Replace("60000", "59999"), csv.Replace("ITEM,0", "ITEM,1"),
            csv.Replace("ITEM,0,2", "ITEM,0,1"), csv.Replace("ITEM,0,2,0", "ITEM,0,2,1"),
            csv.Replace(",30000,30000", ",29999,30000"), csv.Replace("ITEM", "PART") })
            Reject<InvalidDataException>(() => Read(bad, final));
        foreach (var field in new[] { "NumberOfBins", "NumberOfDifferentBins", "NumberOfItems", "BinLength", "ItemLength", "FullWaste" })
            Reject<InvalidDataException>(() => Read(csv, final.Replace(field + "\":", field + "\":9")));
        Equal(2L, session.Best!.Totals.Bars);
    }

    // 独立真值仅枚举已装长度的无序集合，不调用生产分组、排序或证书代码。
    private static (long Bars, long Waste, int Few, long SmallPeak, long Longest) Oracle(long[] stocks, long[] items)
    {
        var states = new List<long[]> { Array.Empty<long>() };
        foreach (long item in items)
        {
            Dictionary<string, long[]> next = [];
            foreach (var loads in states)
            for (int i = 0; i <= loads.Length; i++)
            {
                long[] copy = i == loads.Length ? [.. loads, 0] : [.. loads];
                copy[i] += item;
                if (copy[i] > stocks.Max()) continue;
                Array.Sort(copy);
                next.TryAdd(string.Join(',', copy), copy);
            }
            states = [.. next.Values];
        }
        int bars = states.Min(s => s.Length);
        var tails = states.Where(s => s.Length == bars)
            .Select(s => s.Select(x => stocks.Where(l => l >= x).Min() - x).ToArray()).ToArray();
        return (bars, tails.Min(t => t.Sum()), tails.Min(t => t.Count(x => x > 0)),
            tails.Min(t => t.Max()), tails.Max(t => t.Max()));
    }

    private static async Task Research(string worker, string root)
    {
        var lines = File.ReadAllLines(Path.Combine(root, "oracle.jsonl"));
        Equal(300, lines.Length);
        int matches = 0, multi = 0;
        await Parallel.ForEachAsync(lines, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (line, _) =>
        {
            using var doc = JsonDocument.Parse(line);
            var data = doc.RootElement[0].Deserialize<long[][]>()!;
            var rows = data.Skip(1).Select(r => (r[0], r[1])).ToArray();
            var expected = Oracle(data[0], rows.SelectMany(r => Enumerable.Repeat(r.Item1, (int)r.Item2)).ToArray());
            var session = new SolveSession(Order(data[0], rows));
            await session.RunAsync(worker);
            var totals = session.Best!.Totals;
            if ((totals.Bars, totals.Waste10) != (expected.Bars, expected.Waste) || session.Choices.Any(p => p.Totals.Bars != expected.Bars))
                throw new Exception($"R0 差异，预期 {expected}，实际 {totals}");
            CheckOracle(session, expected);
            if (session.Choices.Length > 1) Interlocked.Increment(ref multi);
            if (Interlocked.Increment(ref matches) % 50 == 0) Console.WriteLine($"R0 {matches}/300");
        });
        Equal(300, matches);
        Console.WriteLine($"PASS R0 300/300 根数和平均余料均与新目标独立枚举一致，有余料根数和两种最大余料取舍均符合枚举，多方案 {multi} 组");
        foreach (int n in new[] { 20, 80, 150 })
        {
            string[] Read(string file) => File.ReadAllLines(Path.Combine(root, "perf", $"{n}_0", file)).Skip(1).ToArray();
            var stocks = Read("bins.csv").Select(r => long.Parse(r.Split(',')[0])).ToArray();
            var rows = Read("items.csv").Select(r => r.Split(',')).Select(r => (long.Parse(r[0]), long.Parse(r[1]))).ToArray();
            var session = new SolveSession(Order(stocks, rows));
            await session.RunAsync(worker);
            Equal(10000L, session.Best!.Totals.Pieces);
            Report($"R0 {n} 规格万件", session);
            ShowAssessment(session);
        }
    }
}
