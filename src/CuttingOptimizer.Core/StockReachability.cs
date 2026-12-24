namespace CuttingOptimizer.Core;

/// <summary>Numerical-semigroup reachability for unlimited stock, not a packing certificate.</summary>
public sealed class StockReachability
{
    private const int MaxResidues = 20000;
    private const int MaxArcs = 1000000;
    private readonly long[] sizes;
    private readonly long[]? distance;
    private readonly long step;

    public StockReachability(IEnumerable<long> stockLengths)
    {
        var sorted = stockLengths.Distinct().Order().ToArray();
        if (sorted.Length == 0 || sorted[0] <= 0) throw new ArgumentException("Invalid stock lengths.");
        step = sorted.Aggregate(0L, Gcd);
        sizes = sorted.Select(x => x / step).ToArray();
        long modulus = sizes[0];
        if (modulus <= 1 || modulus > MaxResidues || (Int128)modulus * sizes.Length > MaxArcs || sizes[^1] > long.MaxValue / modulus) return;

        var minima = new long[(int)modulus];
        Array.Fill(minima, long.MaxValue);
        minima[0] = 0;
        var queue = new PriorityQueue<int, long>();
        queue.Enqueue(0, 0);
        while (queue.TryDequeue(out int residue, out long length))
        {
            if (minima[residue] != length) continue;
            for (int i = 1; i < sizes.Length; i++)
            {
                long size = sizes[i];
                if (length > long.MaxValue - size) continue;
                long next = length + size;
                int r = (int)(next % modulus);
                if (next >= minima[r]) continue;
                minima[r] = next;
                queue.Enqueue(r, next);
            }
        }
        // No valid Int64 use can reach a residue for which the minimum exceeds Int64.
        distance = minima;
    }

    public long? FirstAtLeast(long required)
    {
        long q = required <= 0 ? 0 : (required - 1) / step + 1;
        if (distance is null)
            return Physical(sizes[0] == 1 ? q : Math.Max(q, sizes[0]));
        Int128 first = (Int128)long.MaxValue + 1;
        long modulus = sizes[0];
        foreach (long minimum in distance)
        {
            if (minimum == long.MaxValue) continue;
            Int128 value = minimum;
            if (minimum < q) value += (Int128)((q - minimum - 1) / modulus + 1) * modulus;
            if (value < first) first = value;
        }
        return Physical(first);

        long? Physical(Int128 normalized)
            => normalized * step <= long.MaxValue ? (long)(normalized * step) : null;
    }

    // 模数或边数超限时只验证公约数和最短定尺。此时 true 仅表示尚未排除，不能作为可行证明。
    public bool CanRepresent(long length)
    {
        if (length < 0 || length % step != 0) return false;
        long normalized = length / step;
        return normalized == 0 || normalized >= sizes[0] &&
            (distance is null || (distance[(int)(normalized % sizes[0])] is var min && min != long.MaxValue && normalized >= min));
    }

    // Count bound for an exact length; two stock sizes admit a direct linear-congruence solution.
    public long BarLowerBound(long length)
    {
        if (length <= 0) return 0;
        long highest = checked(sizes[^1] * step);
        long ordinary = (length - 1) / highest + 1;
        if (sizes.Length != 2 || length % step != 0) return ordinary;
        long a = sizes[0], b = sizes[1], target = length / step;
        if (a == 1)
        {
            long big = target / b;
            return big + target % b;
        }
        var (r, next) = (b, a);
        Int128 t = 0, newT = 1;
        while (next != 0)
        {
            long quot = r / next;
            (r, next) = (next, r % next);
            (t, newT) = (newT, t - (Int128)quot * newT);
        }
        long shortCount = (long)(((Int128)(target % b) * t % b + b) % b);
        if ((Int128)shortCount * a > target) return ordinary;
        return checked(shortCount + (target - shortCount * a) / b);
    }

    public static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
