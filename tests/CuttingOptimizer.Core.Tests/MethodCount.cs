using CuttingOptimizer.Core;

internal static partial class Program
{
    private static async Task<int> VerifyMethodCount(string worker, string kind, int seconds, bool unified = false)
    {
        static (int,int)[] Simulated202()
        {
            var bands = new (int Bars,int[] Pieces)[]
            {
                (6,[1147,1432,1679,1736]), (5,[986,1137,1313,1527,1633]),
                (5,[891,1084,1391,1497,1732]), (10,[1147,1527,1831,2088]),
                (11,[1327,1534,1769,1967]), (11,[1219,1586,1804,1987])
            };
            return [.. bands.SelectMany(x=>x.Pieces.Select(l=>(Length:l,x.Bars)))
                .GroupBy(x=>x.Length).Select(g=>(g.Key,g.Sum(x=>x.Bars))).OrderBy(x=>x.Key)];
        }
        var sizes = kind switch
        {
            "small" => new[] { (11, 1), (10, 1), (9, 1), (8, 1) },
            "conflict" => [(3000, 6)],
            "bar-tie" => [(5, 20)],
            "labour" => [(2, 12),(3, 12)],
            "decimal" => [(7501, 2), (7469, 2)],
            "176" => [(680,8),(820,12),(950,6),(1080,16),(1200,20),(1350,10),(1460,14),(1500,24),
                (1580,8),(1720,12),(1800,18),(1950,6),(2100,10),(2250,4),(2400,8)],
            "216" or "216-old" => [(684,8),(746,6),(820,10),(928,4),(986,8),(1049,12),(1127,6),(1197,14),
                (1244,8),(1329,10),(1386,6),(1458,12),(1498,16),(1564,8),(1639,10),(1717,6),
                (1793,14),(1864,8),(1948,10),(2039,6),(2116,8),(2187,4),(2260,6),(2375,8),
                (2492,4),(2683,4)],
            "sim-202" => Simulated202(),
            "228" or "228-single" => [(600,22),(900,16),(1000,6),(1170,8),(1200,56),(1350,10),
                (1470,8),(1500,66),(1800,24),(2100,8),(2400,4)],
            _ => throw new ArgumentException(kind)
        };
        long[] stock = kind switch
        {
            "small" => [20],
            "conflict" => [6000,10000],
            "bar-tie" => [10,20],
            "labour" => [5,6],
            "decimal" => [15000,15400],
            "228-single" => [6000],
            _ => [6000,6600]
        };
        long scale = kind == "decimal" ? 1 : 10;
        var order = new OrderSpec(kind,[..stock.Select(x => x*scale)],
            [..sizes.Select((s,i) => new DemandRow(i+1,s.Item1*scale,s.Item2))],kind == "decimal" ? 30 : 0,
            kind == "decimal", new(seconds > 40 ? SolveMode.Extreme : seconds<=5 && unified ? SolveMode.Quick : SolveMode.Precise,seconds*1000,4,1024));
        if (unified)
        {
            var newer = new ProductionRun(order,true,true);
            var unifiedResult = await newer.RunAsync(worker);
            Console.WriteLine($"TERMINATED {newer.LastResult?.Reason}: {newer.LastResult?.Detail}");
            foreach(var eventCheck in unifiedResult.Report!.Timeline.Events)
                Console.WriteLine($"TRACE {eventCheck.At.TotalMilliseconds:F0} {eventCheck.Kind} {eventCheck.Detail}");
            CheckUnified(unifiedResult);
            var t = unifiedResult.Plans[0].Plan.Totals;
            var e = unifiedResult.Plans[0].Proof;
            foreach(var ev in unifiedResult.Report!.Timeline.Events)
                Console.WriteLine($"{ev.At.TotalMilliseconds:F0} {ev.Kind} {ev.Detail}");
            if(kind=="216"){Equal(3288000L,t.Stock10);Equal(50L,t.Bars);Equal(540L,t.Waste10);Equal(true,e.Secondary);Equal(true,t.PatternCount<=22);}
            if(kind=="176"){Equal(2592000L,t.Stock10);Equal(40L,t.Bars);Equal(true,t.PatternCount<=9);}
            if(kind=="228"){Equal(3042000L,t.Stock10);Equal(47L,t.Bars);}
            if(kind=="sim-202")
            {
                Equal(202L,t.Pieces);Equal(3129720L,t.Product10);Equal(24,sizes.Length);
                Equal(true,t.Stock10>=3132000L);
                if(t.Stock10==3132000L)
                {
                    Equal(48L,t.Bars);Equal(true,e.Primary && e.Secondary);
                    Console.WriteLine("Synthetic benchmark reached its independently constructed 313200 mm / 48 bars.");
                }
                else Console.WriteLine($"SYNTHETIC-BENCHMARK GAP: known 313200 mm / 48 bars; found {t.Stock10/10d} mm / {t.Bars} bars. This is not a pass on the known target.");
            }
            if(kind=="labour"){Equal(600L,t.Stock10);Equal(10L,t.Bars);Equal(2,t.PatternCount);}
            Console.WriteLine($"PASS Unified {kind} stock={t.Stock10/10d} bars={t.Bars} methods={t.PatternCount} offer-count={unifiedResult.Report.Groups[0].Offers.Length} proof={e.Primary}/{e.Secondary} reason={newer.LastResult!.Reason} checks={checks}");
            return 0;
        }
        var job = new ProductionRun(order, TimeProvider.System, null, preferYield: true, enableTarget: kind != "216-old");
        var run = await job.RunAsync(worker);
        var result = job.LastResult!;
        Console.WriteLine($"{kind}: {result.Reason} {result.Detail} {result.Elapsed.TotalSeconds:F3}s {result.PeakMemoryBytes/1048576d:F1} MiB");
        foreach(var e in run.Report!.Timeline.Events.Where(e => e.Kind != SearchEventKind.Alternative))
            Console.WriteLine($"{e.At.TotalMilliseconds:F0} {e.Kind} {e.Goal}: {e.Detail}");
        Equal(true, run.Successful);
        Equal(true, run.UsesMinimumMethods);
        Equal(GoalGroup.MinimumBars,run.Report.Groups[0].Goal);
        Equal(GoalGroup.MinimumMethods,run.Report.Groups[1].Goal);
        var bars = run.Plans[0].Plan.Totals;
        var methods = run.Plans[1].Plan.Totals;
        Equal(bars.Stock10,methods.Stock10);
        foreach (var group in run.Report.Groups)
        {
            var baseline = group.Offers[0].Plan.Totals;
            Equal(true, group.Offers.Length is >= 1 and <= 5);
            Equal(group.Offers.Length, group.Offers.Select(o => o.Key).Distinct().Count());
            Console.WriteLine($"{group.Goal} variants={group.Offers.Length} proof={run.Plans[group.Goal==GoalGroup.MinimumBars?0:1].Proof}");
            foreach(var offer in group.Offers)
            {
                var plan=order.Verify(offer.Plan.Patterns,offer.Plan.Totals);
                Equal(baseline.Stock10,plan.Totals.Stock10);
                if(group.Goal==GoalGroup.MinimumMethods)
                {
                    Equal(baseline.PatternCount,plan.Totals.PatternCount);
                    Equal(true,plan.Totals.Bars >= baseline.Bars);
                }
                else Equal(baseline.Bars,plan.Totals.Bars);
                Console.WriteLine($"{offer.Name} @ {offer.FoundAt?.TotalMilliseconds:F0}: {plan.Totals.Bars} bars {plan.Totals.Stock10/10d} mm {plan.Totals.PatternCount} methods " +
                    string.Join('+',plan.Usage.Select(u => $"{u.Stock10/10d}x{u.Bars}")));
                if(group.Goal==GoalGroup.MinimumMethods && offer == group.Offers[0])
                    foreach(var p in plan.Patterns)
                        Console.WriteLine($"  {p.Stock10/10d} x {p.Repeat}: {string.Join('+',p.Cuts.Select(c => $"{c.Length10/10d}x{c.Quantity}"))} | {p.Waste10/10d}");
            }
        }
        if(kind is "216" or "216-old")
        {
            Equal(216L,bars.Pieces);
            Equal(3287460L,bars.Product10);
            if(kind=="216")
            {
                Equal(3288000L,bars.Stock10); Equal(50L,bars.Bars); Equal(540L,bars.Waste10);
                Equal(true,run.Plans[0].Proof.Primary); Equal(true,run.Plans[0].Proof.Secondary);
                Equal(2L,run.Plans[0].Plan.Usage.Single(x=>x.Stock10==60000).Bars);
                Equal(48L,run.Plans[0].Plan.Usage.Single(x=>x.Stock10==66000).Bars);
                Equal(true,methods.PatternCount<=22);
            }
        }
        if(kind=="176")
        {
            Equal(40L,bars.Bars); Equal(2592000L,bars.Stock10);
            Equal(true,methods.PatternCount<=8);
        }
        if(kind=="conflict"){Equal(3L,bars.Bars);Equal(180000L,bars.Stock10); Equal(1,methods.PatternCount);}
        if(kind=="bar-tie"){Equal(5L,bars.Bars);Equal(1000L,bars.Stock10); Equal(5L,methods.Bars); Equal(1,methods.PatternCount); }
        if(kind=="labour"){Equal(10L,bars.Bars);Equal(600L,bars.Stock10); Equal(12L,methods.Bars); Equal(1,methods.PatternCount);}
        if(kind=="small"){Equal(2L,bars.Bars);Equal(400L,bars.Stock10); Equal(2,methods.PatternCount);}
        if(kind=="decimal"){Equal(2L,bars.Bars);Equal(30000L,bars.Stock10); Equal(1,methods.PatternCount);}
        if(kind=="228"){Equal(47L,bars.Bars);Equal(3042000L,bars.Stock10);}
        if(kind=="228-single"){Equal(51L,bars.Bars);Equal(3060000L,bars.Stock10);}
        if(kind is not ("176" or "228" or "228-single" or "216" or "216-old")) Equal(true,run.Plans[1].Proof.Secondary);
        Console.WriteLine($"PASS PatternCount {kind} checks={checks}");
        return 0;
    }
}
