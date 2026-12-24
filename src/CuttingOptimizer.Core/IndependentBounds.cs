namespace CuttingOptimizer.Core;

// 仅用接收端订单计算。对零锯缝，若每根所有可能组合的权值都不超过定尺，
// 则整单权值之和是总用料下界。按容量做无界背包，允许超出订单数量，只会放宽约束。
internal static class IndependentBounds
{
    internal static long Stock(OrderSpec order, long net)
    {
        if (order.Kerf10 != 0 || order.Demands.Length > 64 || order.Stocks10.Length > 8) return net;
        long common = order.Stocks10.Aggregate(StockReachability.Gcd);
        long unit = order.Demands.Aggregate(common, (g, r) => StockReachability.Gcd(g, r.Length10));
        long max = order.Stocks10.Max();
        if (max / unit > 30000 || max > long.MaxValue / 4) return net;
        var rows = order.Demands.OrderByDescending(r => r.Length10).ToArray();
        var best = new long[max / unit + 1];
        long bound = net;
        // 取几个十进制网格试算。网格只产生初始权值，不改变实际尺寸或容量。
        for (long grid = 10; grid <= rows[^1].Length10 && common % grid == 0 && grid <= 10000; grid *= 10)
        {
            Array.Clear(best);
            Int128 sum = 0;
            foreach (var row in rows)
            {
                int size = checked((int)(row.Length10 / unit));
                long weight = (row.Length10 + grid / 2) / grid * grid;
                // 单根放 k 件本规格时，所有已处理规格最多再占 best[剩余容量] 的权值。
                foreach (long stock in order.Stocks10)
                    for (int k = 1, left = (int)(stock / unit) - size; left >= 0; k++, left -= size)
                        weight = Math.Min(weight, (stock - best[left]) / k);
                for (int c = size; c < best.Length; c++)
                    best[c] = Math.Max(best[c], best[c - size] + weight);
                sum += (Int128)weight * row.Quantity;
            }
            if (sum > bound && sum <= long.MaxValue) bound = (long)sum;
        }
        return bound;
    }

    // 只用一种切法时，每根母料和切件数量完全相同，整单各数量均须被根数整除。
    // 旧版切法目标允许不同根数，须检查同总用料下所有可能的单一定尺。
    internal static bool Methods(OrderSpec order, PlanTotals t, Evidence core, bool fixedBars)
    {
        if (!core.Primary || core.LengthBound10 != t.Stock10 || t.PatternCount > 2 ||
            fixedBars && !core.Secondary) return false;
        long least = long.MaxValue;
        foreach (long stock in order.Stocks10)
        {
            if (t.Stock10 % stock != 0) continue;
            long bars = t.Stock10 / stock;
            if (fixedBars && bars != t.Bars || order.Demands.Any(r => r.Quantity % bars != 0)) continue;
            Int128 used = (Int128)order.Kerf10 * (t.Pieces - (order.Between ? bars : 0));
            foreach (var row in order.Demands) used += (Int128)row.Length10 * row.Quantity;
            if (used <= t.Stock10) least = Math.Min(least, bars);
        }
        return t.PatternCount == 1 ? t.Bars == least :
            least == long.MaxValue && core.Secondary && t.Bars == core.BarBound;
    }
}
