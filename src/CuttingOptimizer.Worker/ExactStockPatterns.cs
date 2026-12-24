using CuttingOptimizer.Core;

namespace CuttingOptimizer.Worker;

/// <summary>Enumerates canonical nonempty patterns in the target's admissible remnant band.</summary>
internal static class ExactStockPatterns
{
    internal sealed record Row(long Stock, long Waste, long[] Counts, long Max);
    internal sealed record Pool(List<Row> Rows, bool Complete, int Visits);

    internal static Pool Enumerate(InputSnapshot input, long offset, long wasteLimit, long maxBars,
        double seconds, int patternLimit = 14000)
    {
        if (seconds <= 0 || wasteLimit < 0 || input.Demands.Length > 64 || patternLimit <= 0)
            return new([], false, 0);

        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int count = input.Demands.Length;
        var order = Enumerable.Range(0, count).OrderByDescending(x => input.Demands[x].Length10).ToArray();
        var sizes = input.Stocks10.Order().ToArray();
        var edits = new long[count];
        var rows = new List<Row>();
        long[] suffix = new long[count + 1], gcd = new long[count + 1];
        long top = sizes[^1];
        for (int i = count - 1; i >= 0; i--)
        {
            var row = input.Demands[order[i]];
            suffix[i] = (long)Int128.Min(top, (Int128)suffix[i + 1] + (Int128)row.Length10 * row.Quantity);
            gcd[i] = StockReachability.Gcd(gcd[i + 1], row.Length10);
        }

        // Exact bounded subset-sum tails, when compact enough. Reachability uses count limits
        // and a residue-wise sliding window (O(specifications * capacity / gcd)).
        long[]?[] nearest = new long[count + 1][];
        long unit = gcd[0];
        int cap = top / unit <= 28000 && (top / unit + 1) * (count + 1L) <= 1000000
            ? (int)(top / unit) : -1;
        if (cap >= 0)
        {
            bool[] possible = new bool[cap + 1];
            possible[0] = true;
            nearest[count] = Nearest(possible);
            for (int i = count - 1; i >= 0; i--)
            {
                if (TimedOut()) return new(rows, false, 0);
                var item = input.Demands[order[i]];
                int length = checked((int)(item.Length10 / unit));
                int maximum = (int)Math.Min(item.Quantity, cap / length);
                bool[] next = new bool[cap + 1];
                for (int remainder = 0; remainder < length; remainder++)
                {
                    int inWindow = 0;
                    for (int x = remainder, n = 0; x <= cap; x += length, n++)
                    {
                        if (possible[x]) inWindow++;
                        if (n > maximum && possible[x - (maximum + 1) * length]) inWindow--;
                        next[x] = inWindow != 0;
                    }
                }
                possible = next;
                nearest[i] = Nearest(possible);
            }
        }

        int visits = 0;
        long previous = 0;
        foreach (long stock in sizes)
        {
            // Using a longer bar for a fitting group can only worsen physical stock.
            // Hence any minimum-stock packing is representable in this restricted canonical set.
            long lower = Math.Max(previous + 1, stock - wasteLimit);
            if (!Visit(0, 0, maxBars, lower, stock))
                return new(rows, false, visits);
            previous = stock;
        }
        return new(rows, true, visits);

        bool TimedOut() => System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds >= seconds;
        long[] Nearest(bool[] reachable)
        {
            var table = new long[reachable.Length];
            long next = -1;
            for (int i = reachable.Length - 1; i >= 0; i--)
            {
                if (reachable[i]) next = i;
                table[i] = next;
            }
            return table;
        }

        bool Visit(int i, long load, long limit, long lower, long stock)
        {
            if (++visits > 750000 || visits % 1024 == 0 && TimedOut()) return false;
            if (load >= lower)
            {
                long waste = stock - load;
                long repeat = waste > 0 ? Math.Min(limit, wasteLimit / waste) : limit;
                if (repeat > 0)
                {
                    if (rows.Count >= patternLimit) return false;
                    rows.Add(new(stock, waste, [.. edits], repeat));
                }
            }
            if (i == count) return true;
            for (int j = i; j < count; j++)
            {
                long lo = Math.Max(0, lower - load), hi = stock - load;
                long divisor = gcd[j];
                if (lo > suffix[j] || (lo > 0 && (lo - 1) / divisor + 1 > hi / divisor)) break;
                if (nearest[j] is { } table)
                {
                    long min = lo == 0 ? 0 : (lo - 1) / unit + 1;
                    if (min >= table.Length || table[min] < 0 || table[min] > hi / unit) break;
                }
                int index = order[j];
                var item = input.Demands[index];
                long max = Math.Min(item.Quantity, hi / item.Length10);
                if (max == 0) continue;
                long missing = lo - suffix[j + 1];
                long start = missing > 0 ? (missing - 1) / item.Length10 + 1 : 1;
                for (long n = max; n >= start; n--)
                {
                    edits[index] = n;
                    if (!Visit(j + 1, load + n * item.Length10, Math.Min(limit, item.Quantity / n),
                        lower, stock)) return false;
                    edits[index] = 0;
                }
            }
            return true;
        }
    }
}
