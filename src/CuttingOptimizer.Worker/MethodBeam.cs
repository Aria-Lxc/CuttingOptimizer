
using System.Diagnostics;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Worker;

internal static partial class MethodSearch
{
    private sealed record PackedPattern(Pattern Pattern, (int Index, long Count)[] Cuts);
    private sealed record Batch(PackedPattern Item, long Repeat, Batch? Previous);
    private sealed record BeamState(long[] Left, long Stock, long Product, long Waste, int TailKinds, Batch? Tail, long Rank);

    // Bounded batch beam is a fast upper bound, never a proof. Prefer patterns reused at least
    // twice, scarce remaining specifications, and full batches. A complete model follows it.
    private static List<List<CandidatePattern>>? FindBatchSeed(InputSnapshot input, List<Pattern> patterns,
        int[] dimensions, long target, int methodCeiling, long waste, double allotted)
    {
        if (allotted < .06 || methodCeiling < 2 || patterns.Count < 96 || input.Demands.Length > 28 ||
            input.PieceCount > 2500 || target > long.MaxValue / 100 || waste <= 0) return null;
        int limit = Math.Min(methodCeiling, 12);
        const int width = 1500;
        List<List<CandidatePattern>> winners = [];
        HashSet<string> seen = [];
        long bestBars = long.MaxValue;
        long lowerBars = (target - 1) / input.Stocks10.Max() + 1;
        int bestMethods = int.MaxValue;
        long started = Stopwatch.GetTimestamp();
        int visits = 0;
        bool Over() => ++visits % 256 == 0 && Stopwatch.GetElapsedTime(started).TotalSeconds >= allotted;
        var rows = input.Demands;
        var stock = input.Stocks10.Order().ToArray();
        long gcd = 0;
        foreach (long size in stock)
            for (long a = size; a != 0;) (gcd, a) = (a, gcd % a);
        if (target / gcd > 250000) return null;
        var possible = new bool[(int)(target / gcd) + 1];
        var steps = stock.Select(x => (int)(x / gcd)).ToArray();
        possible[0] = true;
        for (int i = 1; i < possible.Length; i++)
            possible[i] = steps.Any(step => i >= step && possible[i - step]);
        var ordered = patterns.Where(p => p.Max >= 2)
            .Order(Comparer<Pattern>.Create((a, b) =>
            {
                foreach (int k in dimensions)
                {
                    int order = b.Counts[k].CompareTo(a.Counts[k]);
                    if (order != 0) return order;
                }
                return a.Stock.CompareTo(b.Stock);
            })).Select(p => new PackedPattern(p,
                [.. dimensions.Where(i => p.Counts[i] > 0).Select(i => (i, p.Counts[i]))])).ToArray();
        var options = rows.Select((_, i) => ordered.Where(p => p.Pattern.Counts[i] > 0).ToArray()).ToArray();
        BeamState[] beam = [new([.. rows.Select(r => r.Quantity)], target, input.Product10, waste, 2, null, 0)];
        for (int depth = 0; depth < limit && beam.Length > 0; depth++)
        {
            var next = new Dictionary<(string, long), BeamState>(StringTupleComparer.Instance);
            foreach (var s in beam)
            {
                if (Over()) return winners.Count == 0 ? null : winners;
                int pivot = -1;
                long best = long.MaxValue;
                foreach (int i in dimensions)
                {
                    if (s.Left[i] == 0) continue;
                    long rank = s.Left[i] * options[i].Length;
                    if (rank >= best) continue;
                    best = rank;
                    pivot = i;
                }
                if (pivot < 0) continue;
                foreach (var option in options[pivot])
                {
                    if (Over()) return winners.Count == 0 ? null : winners;
                    var p = option.Pattern;
                    if (p.Waste > 0 && (s.TailKinds == 0 || s.Waste / 2 < p.Waste)) continue;
                    long max = Math.Min(p.Max, s.Stock / p.Stock);
                    if (p.Waste > 0) max = Math.Min(max, s.Waste / p.Waste);
                    foreach (var cut in option.Cuts) max = Math.Min(max, s.Left[cut.Index] / cut.Count);
                    for (long n = max; n >= 2; n--)
                    {
                        long remainder = s.Stock - n * p.Stock;
                        if (!possible[remainder / gcd]) continue;
                        int tails = s.TailKinds - (p.Waste > 0 ? 1 : 0);
                        long tailWaste = s.Waste - n * p.Waste;
                        if (tails == 0 && tailWaste > 0) continue;
                        if (option.Cuts.Any(c => s.Left[c.Index] - n * c.Count == 1)) continue;
                        if (remainder == 0)
                        {
                            var batches = new List<CandidatePattern>();
                            for (Batch? b = new(option, n, s.Tail); b != null; b = b.Previous)
                                batches.Add(new(input.Material, b.Item.Pattern.Stock,
                                    [.. b.Item.Cuts.Select(c => new Cut(rows[c.Index].Length10, c.Count))],
                                    b.Repeat, b.Item.Pattern.Waste));
                            long bars = batches.Sum(x => x.Repeat);
                            string Key(CandidatePattern x) => $"{x.Stock10}/{x.Repeat}/" +
                                string.Join(',', x.Cuts.Select(y => $"{y.Length10}x{y.Quantity}"));
                            string keyOf = string.Join(';', batches.Select(Key).Order(StringComparer.Ordinal));
                            int methods = batches.Count;
                            if ((methods, bars).CompareTo((bestMethods, bestBars)) < 0)
                            {
                                winners.Clear();
                                seen.Clear();
                                bestMethods = methods;
                                bestBars = bars;
                            }
                            if ((methods, bars) == (bestMethods, bestBars) && winners.Count < 8 && seen.Add(keyOf))
                                winners.Add(batches);
                            if (winners.Count >= 8 && bestBars == lowerBars) return winners;
                            continue;
                        }
                        if (depth + 1 == limit || next.Count >= width * 72) continue;
                        long[] left = [.. s.Left];
                        foreach (var cut in option.Cuts) left[cut.Index] -= n * cut.Count;
                        long product = s.Product - n * (p.Stock - p.Waste);
                        var key = (string.Join(',', left), remainder);
                        long score = product + left.Count(x => x > 0) * (stock[0] * 11 / 30) -
                            tails * (stock[0] / 20) + tailWaste;
                        if (!next.TryGetValue(key, out var old) || score < old.Rank)
                            next[key] = new(left, remainder, product, tailWaste, tails, new(option, n, s.Tail), score);
                    }
                }
            }
            if (winners.Count > 0) return winners;
            beam = [.. next.Values.OrderBy(x => x.Rank).Take(width)];
        }
        return null;
    }

    private sealed class StringTupleComparer : IEqualityComparer<(string, long)>
    {
        internal static readonly StringTupleComparer Instance = new();
        public bool Equals((string, long) x, (string, long) y) => x.Item2 == y.Item2 && x.Item1 == y.Item1;
        public int GetHashCode((string, long) x) => HashCode.Combine(x.Item1, x.Item2);
    }
}
