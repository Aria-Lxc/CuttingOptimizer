namespace CuttingOptimizer.Core;

// 只对当前任务中已校验的方案出具结论。余料下界始终以这一根数为条件。
public sealed class PlanAssessment
{
    private PlanAssessment(PlanTotals totals, long bars, long waste10, string barsSource, string wasteSource,
        bool betterWasteKnown)
    {
        BarLowerBound = bars;
        BarGap = totals.Bars - bars;
        WasteLowerBound10 = waste10;
        WasteGap10 = totals.Waste10 - waste10;
        BarEvidence = barsSource;
        WasteEvidence = wasteSource;
        BetterWasteKnown = betterWasteKnown;
    }

    public long BarLowerBound { get; }
    public long BarGap { get; }
    public long WasteLowerBound10 { get; }
    public long WasteGap10 { get; }
    public bool BarsProven => BarGap == 0;
    public bool AverageProven => BarsProven && WasteGap10 == 0;
    public bool BetterWasteKnown { get; }
    public string BarEvidence { get; }
    public string WasteEvidence { get; }

    internal static PlanAssessment Compute(VerifiedPlan plan, VerifiedPlan best, ExactPacking? exact)
    {
        var input = plan.Input;
        var totals = plan.Totals;
        var (bars, barSource) = BarBound(input);
        var (waste, wasteSource) = WasteBound(input, totals.Bars, best.Totals.Stock10);
        if (exact != null)
        {
            if (exact.Bars < bars) throw new InvalidDataException("根数界与完整分组冲突。");
            if (exact.Bars > bars) (bars, barSource) = (exact.Bars, "完整分组");
            if (exact.Bars == totals.Bars)
            {
                if (exact.Waste10 < waste) throw new InvalidDataException("余料界与完整分组冲突。");
                if (exact.Waste10 > waste) (waste, wasteSource) = (exact.Waste10, "完整分组");
            }
        }
        if (bars > totals.Bars || waste > best.Totals.Waste10)
            throw new InvalidDataException("证明下界超过已校验上界。");
        return new(totals, bars, waste, barSource, wasteSource, best.Totals.Waste10 < totals.Waste10);
    }

    private static long Ceiling(long x, long y) => x / y + (x % y == 0 ? 0 : 1);

    private static (long, string) BarBound(InputSnapshot input)
    {
        long capacity = input.Stocks10.Max();
        long bound = Ceiling(input.Product10, capacity);
        string source = "成品总长与最长定尺";
        long count = 0;
        foreach (var row in input.Demands.OrderByDescending(r => r.Length10))
        {
            count += row.Quantity;
            long byCount = Ceiling(count, capacity / row.Length10);
            if (byCount > bound) (bound, source) = (byCount, "长件装载上限");
        }
        return (bound, source);
    }

    private static (long, string) WasteBound(InputSnapshot input, long bars, long upper)
    {
        long[] stocks = input.Stocks10.Order().ToArray();
        long baseline = checked(bars * stocks[0]);
        long required = Math.Max(input.Product10, baseline);
        if (stocks.Length == 1) return (baseline - input.Product10, "单一定尺");

        // 用每一档至少需要多少根更长定尺，逐档累加长度增量。
        var demands = input.Demands.OrderByDescending(r => r.Length10).ToArray();
        int index = 0;
        long count = 0, longer = 0, forced = baseline, gcd = 0;
        for (int i = stocks.Length - 1; i > 0; i--)
        {
            while (index < demands.Length && demands[index].Length10 > stocks[i - 1])
            {
                var row = demands[index++];
                count += row.Quantity;
                longer = Math.Max(longer, Ceiling(count, stocks[^1] / row.Length10));
            }
            // 短定尺各能容纳 k 件时，超出 B·k 的件数必须由更长定尺补足。
            if ((long)stocks.Length * demands.Length <= 2000000)
            {
                long prefix = 0;
                foreach (var row in demands)
                {
                    prefix += row.Quantity;
                    long shortLimit = stocks[i - 1] / row.Length10;
                    long gain = stocks[^1] / row.Length10 - shortLimit;
                    Int128 missing = prefix - (Int128)bars * shortLimit;
                    if (missing > 0 && gain > 0) longer = Math.Max(longer, Ceiling((long)missing, gain));
                }
            }
            long increment = stocks[i] - stocks[i - 1];
            forced = checked(forced + longer * increment);
            long delta = increment;
            while (delta != 0) (gcd, delta) = (delta, gcd % delta);
        }
        required = Math.Max(required, forced);
        long first = Ceiling(required - baseline, gcd);
        long last = (upper - baseline) / gcd;
        string source = "定尺容量与公约数";
        // 最短定尺作基准，每次换用更长定尺消耗一个位置。只在有界范围内检查可达性。
        if (first < last && last <= 100000 && last * stocks.Length <= 2000000)
        {
            int[] steps = new int[(int)last + 1];
            Array.Fill(steps, int.MaxValue);
            steps[0] = 0;
            foreach (long length in stocks.Skip(1))
            {
                long step = (length - stocks[0]) / gcd;
                if (step > last) break;
                for (int n = (int)step; n < steps.Length; n++)
                {
                    int previous = steps[n - (int)step];
                    if (previous < int.MaxValue) steps[n] = Math.Min(steps[n], previous + 1);
                }
            }
            while (first <= last && (steps[first] == int.MaxValue || steps[first] > bars)) first++;
            source = "可达定尺组合与容量";
        }
        return (checked(baseline + first * gcd - input.Product10), source);
    }
}
