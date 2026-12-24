using System.Diagnostics;
using CuttingOptimizer.Core;

internal static partial class Program
{
    private sealed record IrregularFixture(string Name, long[] Stock10, long[] Pieces10, long Kerf10 = 0, bool Between = false);

    private static IEnumerable<IrregularFixture> GenerateIrregular()
    {
        yield return new("single-odd-tenths", [60003], [37011,22991,30777,29103,59989,777,11823,6731,5029]);
        yield return new("one-long-only", [60003,66111], [63013,36029,23961,22577,19133,5129,10507,7041,3079,1927]);
        yield return new("skew-repetition", [59997,66013], [16473,16473,16473,16473,16473,16473,27193,8999,8999,8111,4657,6033]);
        yield return new("narrow-decimal-remnants", [60001,66001], [37217,22783,42077,23923,39091,26909,19009,18111,11879,10999]);
        yield return new("different-bars-same-gross", [5000,6000], [2000,2000,2000,2000,2000,2000,3000,3000,3000,3000,3000,3000]);
        yield return new("gcd-gap-with-fitting", [60,100], [51,42,36,25,17,12,11,7]);
        yield return new("tiny-unusual-triple-stock", [1147,1559,1903], [597,573,569,421,391,383,359,271,257,191,113,89]);
        yield return new("kerf-per-piece", [60001,66003], [40121,19813,60047,59113,17951,17049,16997,15673,7393], 30);
        yield return new("kerf-between", [60001,66003], [40121,19813,60047,59113,17951,17049,16997,15673,7393], 37, true);
        var random = new Random(20261216);
        for (int index = 0; index < 9; index++)
        {
            long[] stock = (index % 3) switch
            {
                0 => [59997 + index],
                1 => [59997 + index,66007 - index],
                _ => [49573 + index,60019 + index,66011 - index]
            };
            List<long> pieces = [];
            int groups = 3 + index % 2;
            for (int j = 0; j < groups; j++)
            {
                long load = stock[random.Next(stock.Length)] - random.Next(1, 1400);
                int cuts = j == 0 && index % 2 == 0 ? 4 : 3;
                for (int k = 0; k < cuts - 1; k++)
                {
                    long length = random.Next(3900, (int)(load - 3300 * (cuts - k - 1)) / 2 + 1700);
                    pieces.Add(length);
                    load -= length;
                }
                pieces.Add(load);
            }
            for (int j = pieces.Count - 1; j > 0; j--)
            {
                int k = random.Next(j + 1);
                (pieces[k],pieces[j]) = (pieces[j],pieces[k]);
            }
            yield return new($"generated-{index+1:D2}", stock, [.. pieces]);
        }
    }

    private static async Task<int> VerifyIrregular(string worker, string csvPath, int seconds, int? offset = null)
    {
        int cases = 0, missed = 0;
        using var csv = new StreamWriter(csvPath, false) { AutoFlush = true };
        csv.WriteLine("case,stock10,input-pieces10,kerf10,between,piece-count,total-product10,reference-stock10,reference-root-bars,reference-methods,reference-method-bars,app-stock10,app-root-bars,app-methods,app-method-bars,first-ms,run-ms,reference-ms,peak-mib,stock-proven,bars-proven,method-proven,status,partition-types,enumerated-optimal-nodes,verdict");
        foreach (var f in offset.HasValue ? GenerateHoldouts(offset.Value) : GenerateIrregular())
        {
            var exact = Stopwatch.StartNew();
            var reference = IrregularOracle.Solve(f.Pieces10, f.Stock10, f.Kerf10, f.Between);
            exact.Stop();
            var rows = f.Pieces10.GroupBy(n => n).Select((g, i) => new DemandRow(i+1,g.Key,g.LongCount()));
            var input = new OrderSpec(f.Name, [.. f.Stock10], [.. rows], f.Kerf10, f.Between,
                new(SolveMode.Precise, seconds * 1000, 4, 1024));
            var app = new ProductionRun(input, preferYield: true);
            var report = await app.RunAsync(worker);
            var result = app.LastResult!;
            Equal(true, report.Successful);
            Equal(true, report.UsesMinimumMethods);
            var appBars = report.Plans[0];
            var appMethods = report.Plans[1];
            Equal(appBars.Plan.Totals.Stock10, appMethods.Plan.Totals.Stock10);
            foreach (var group in report.Report!.Groups)
                foreach (var option in group.Offers)
                    Recheck(f, option.Plan);

            bool match = appBars.Plan.Totals.Stock10 == reference.Gross10 &&
                appBars.Plan.Totals.Bars == reference.MinBars &&
                appMethods.Plan.Totals.PatternCount == reference.MinMethods;
            if (!match) missed++;
            if (appBars.Proof.Primary) Equal(reference.Gross10, appBars.Plan.Totals.Stock10);
            if (appBars.Proof.Secondary) Equal(reference.MinBars, (int)appBars.Plan.Totals.Bars);
            if (appMethods.Proof.Secondary) Equal(reference.MinMethods, appMethods.Plan.Totals.PatternCount);
            var verdict = match ? "MATCH" : "DIFF";
            csv.WriteLine(FormattableString.Invariant($"{f.Name},{string.Join('|', f.Stock10)},{string.Join('|', f.Pieces10)},{f.Kerf10},{f.Between},{f.Pieces10.Length},{f.Pieces10.Sum()},{reference.Gross10},{reference.MinBars},{reference.MinMethods},{reference.BarsAtMinMethods},{appBars.Plan.Totals.Stock10},{appBars.Plan.Totals.Bars},{appMethods.Plan.Totals.PatternCount},{appMethods.Plan.Totals.Bars},{report.Report.Timeline.FirstFeasible?.TotalMilliseconds:F1},{result.Elapsed.TotalMilliseconds:F1},{exact.Elapsed.TotalMilliseconds:F1},{result.PeakMemoryBytes / 1048576d:F1},{appBars.Proof.Primary},{appBars.Proof.Secondary},{appMethods.Proof.Secondary},{result.Reason},{reference.CheckedGroups},{reference.OptimalNodes},{verdict}"));
            Console.WriteLine($"{verdict} {f.Name} oracle {reference.Gross10}/{reference.MinBars}/{reference.MinMethods} " +
                $"app {appBars.Plan.Totals.Stock10}/{appBars.Plan.Totals.Bars}/{appMethods.Plan.Totals.PatternCount} " +
                $"methodsBars={appMethods.Plan.Totals.Bars}/{reference.BarsAtMinMethods}, end={result.Reason}");
            cases++;
        }
        Console.WriteLine($"Irregular reference cases={cases} match={cases-missed} mismatch={missed} checks={checks}.");
        return missed == 0 ? 0 : 2;
    }

    private static void Recheck(IrregularFixture f, VerifiedPlan plan)
    {
        var desired = f.Pieces10.GroupBy(x => x).ToDictionary(g => g.Key, g => g.LongCount());
        var made = new Dictionary<long,long>();
        HashSet<string> kinds = new(StringComparer.Ordinal);
        long gross=0, bars=0, offcut=0;
        foreach (var p in plan.Patterns)
        {
            Equal(true, f.Stock10.Contains(p.Stock10) && p.Repeat > 0);
            long perBar = p.Cuts.Sum(x => x.Length10 * x.Quantity);
            long strokes = p.Cuts.Sum(x => x.Quantity) - (f.Between ? 1 : 0);
            long remainder = p.Stock10 - perBar - strokes * f.Kerf10;
            Equal(true, remainder >= 0);
            Equal(remainder, p.Waste10);
            gross += p.Stock10 * p.Repeat;
            bars += p.Repeat;
            offcut += remainder * p.Repeat;
            kinds.Add(p.Stock10 + ":" + string.Join('+', p.Cuts.OrderBy(x => x.Length10).Select(x => $"{x.Length10}x{x.Quantity}")));
            foreach (var x in p.Cuts) made[x.Length10] = made.GetValueOrDefault(x.Length10) + x.Quantity * p.Repeat;
        }
        Equal(desired.Count,made.Count);
        foreach (var pair in desired) Equal(pair.Value,made.GetValueOrDefault(pair.Key));
        Equal(f.Pieces10.LongLength,plan.Totals.Pieces);
        Equal(f.Pieces10.Sum(),plan.Totals.Product10);
        Equal(gross,plan.Totals.Stock10);
        Equal(bars,plan.Totals.Bars);
        Equal(offcut,plan.Totals.Waste10);
        Equal(kinds.Count,plan.Totals.PatternCount);
    }
}
