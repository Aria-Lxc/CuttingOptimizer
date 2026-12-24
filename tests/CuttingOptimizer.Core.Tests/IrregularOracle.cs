using System.Numerics;

// Independent oracle for small orders. Works on individual piece instances, not on production
// demand rows, candidate pools, numerical-semigroup bounds, CP-SAT, or its proof/status flags.
// All labeled partitions and all fitting stocked sizes are covered; the lowest remaining bit
// fixes the first group and removes only order symmetry.
internal static class IrregularOracle
{
    internal sealed record Answer(long Gross10, int MinBars, int MinMethods, int BarsAtMinMethods,
        long CheckedGroups, long OptimalNodes, int FixedMethods, long LongestRemnant10, int FewestTails, int RemnantMethods);
    private sealed record Choice(long Stock10, string Method, long Waste10);

    internal static Answer Solve(long[] pieces10, long[] stocks10, long kerf10, bool between)
    {
        if (pieces10.Length is < 1 or > 14) throw new ArgumentException("Oracle accepts 1..14 pieces.");
        int count = 1 << pieces10.Length;
        long[] sums = new long[count];
        var groups = new Choice[count][];
        long enumerated = 0;
        for (int mask = 1; mask < count; mask++)
        {
            int one = mask & -mask;
            sums[mask] = sums[mask ^ one] + pieces10[BitOperations.TrailingZeroCount((uint)one)];
            long load = sums[mask] + kerf10 * (BitOperations.PopCount((uint)mask) - (between ? 1 : 0));
            var fit = stocks10.Where(s => s >= load).ToArray();
            if (fit.Length == 0) { groups[mask] = []; continue; }
            string list = string.Join('+', pieces10.Where((_, i) => (mask & (1 << i)) != 0).Order());
            groups[mask] = fit.Select(s => new Choice(s, s + ":" + list, s-load)).ToArray();
            enumerated += fit.Length;
        }

        long[] minGross = new long[count];
        int[] minBars = new int[count];
        Array.Fill(minGross, long.MaxValue, 1, count - 1);
        Array.Fill(minBars, int.MaxValue, 1, count - 1);
        for (int mask = 1; mask < count; mask++)
        {
            int pivot = mask & -mask;
            int rest = mask ^ pivot;
            for (int sub = rest; ; sub = (sub - 1) & rest)
            {
                int group = sub | pivot, remainder = rest ^ sub;
                if (minGross[remainder] != long.MaxValue)
                    foreach (var choice in groups[group])
                    {
                        long gross = choice.Stock10 + minGross[remainder];
                        int bars = minBars[remainder] + 1;
                        if ((gross,bars).CompareTo((minGross[mask],minBars[mask])) < 0)
                            (minGross[mask],minBars[mask]) = (gross,bars);
                    }
                if (sub == 0) break;
            }
        }
        int all = count - 1;
        if (minGross[all] == long.MaxValue) throw new ArgumentException("Oracle found an impossible test fixture.");
        int methods = int.MaxValue, barsAtMinMethods = int.MaxValue;
        long visited = 0;
        HashSet<string> used = new(StringComparer.Ordinal);
        Visit(all, 0);
        int fixedMethods = int.MaxValue, fewestTails = int.MaxValue, remnantMethods = int.MaxValue;
        long longest = -1;
        VisitFixed(all, 0, 0, 0);
        return new(minGross[all], minBars[all], methods, barsAtMinMethods, enumerated, visited,
            fixedMethods,longest,fewestTails,remnantMethods);

        void VisitFixed(int mask, int bars, long longestSoFar, int tails)
        {
            if (bars + minBars[mask] != minBars[all]) return;
            if (mask == 0)
            {
                fixedMethods = Math.Min(fixedMethods,used.Count);
                if ((tails,-longestSoFar,used.Count).CompareTo((fewestTails,-longest,remnantMethods)) < 0)
                    (fewestTails,longest,remnantMethods) = (tails,longestSoFar,used.Count);
                return;
            }
            int pivot = mask & -mask, rest = mask ^ pivot;
            for (int sub = rest; ; sub = (sub - 1) & rest)
            {
                int group = sub | pivot, remainder = rest ^ sub;
                if (minGross[remainder] != long.MaxValue)
                    foreach (var choice in groups[group])
                    {
                        if (choice.Stock10 + minGross[remainder] != minGross[mask]) continue;
                        bool added = used.Add(choice.Method);
                        VisitFixed(remainder,bars+1,Math.Max(longestSoFar,choice.Waste10),tails+(choice.Waste10>0 ? 1 : 0));
                        if (added) used.Remove(choice.Method);
                    }
                if (sub == 0) break;
            }
        }

        void Visit(int mask, int bars)
        {
            visited++;
            if (used.Count > methods || used.Count == methods && bars >= barsAtMinMethods) return;
            if (mask == 0)
            {
                (methods,barsAtMinMethods) = (used.Count,bars);
                return;
            }
            int pivot = mask & -mask, rest = mask ^ pivot;
            for (int sub = rest; ; sub = (sub - 1) & rest)
            {
                int group = sub | pivot, remainder = rest ^ sub;
                if (minGross[remainder] != long.MaxValue)
                    foreach (var choice in groups[group])
                    {
                        if (choice.Stock10 + minGross[remainder] != minGross[mask]) continue;
                        bool added = used.Add(choice.Method);
                        Visit(remainder, bars + 1);
                        if (added) used.Remove(choice.Method);
                    }
                if (sub == 0) break;
            }
        }
    }
}
