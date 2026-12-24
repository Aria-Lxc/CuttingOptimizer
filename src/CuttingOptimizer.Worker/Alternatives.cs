using CuttingOptimizer.Core;

namespace CuttingOptimizer.Worker;

// 在已核对的根数上界内补充不同分组，不产生证明标记。
internal static class Alternatives
{
    internal static IEnumerable<Candidate> Generate(SolveSession session)
    {
        var initial = session.Best ?? throw new CandidateException("缺少已校验方案。");
        var input = initial.Input;
        long capacity = input.Stocks10.Max();
        CandidatePattern Fit(IEnumerable<Cut> cuts)
        {
            var items = cuts.Where(c => c.Quantity != 0).ToArray();
            long used = items.Sum(c => checked(c.Quantity * c.Length10));
            return new(input.Material, input.Stocks10.Where(s => s >= used).Min(), [.. items]);
        }

        if (input.PieceCount <= 10)
        {
            var pieces = input.Demands.SelectMany(d => Enumerable.Repeat(d.Length10, (int)d.Quantity))
                .OrderDescending().ToArray();
            List<List<long>> bars = [];
            IEnumerable<Candidate> Visit(int index)
            {
                if (!session.Request.LengthFirst && bars.Count > session.Best!.Totals.Bars) yield break;
                if (index == pieces.Length)
                {
                    yield return new(input.Id, input.Material,
                        [.. bars.Select(b => Fit(b.Select(x => new Cut(x, 1))))]);
                    yield break;
                }
                long piece = pieces[index];
                for (int i = 0; i < bars.Count; i++)
                {
                    var bar = bars[i];
                    if (bar.Sum() + piece > capacity || bars.Take(i).Any(b => b.SequenceEqual(bar))) continue;
                    bar.Add(piece);
                    foreach (var candidate in Visit(index + 1)) yield return candidate;
                    bar.RemoveAt(bar.Count - 1);
                }
                if (session.Request.LengthFirst || bars.Count < session.Best!.Totals.Bars)
                {
                    bars.Add([piece]);
                    foreach (var candidate in Visit(index + 1)) yield return candidate;
                    bars.RemoveAt(bars.Count - 1);
                }
            }
            foreach (var candidate in Visit(0)) yield return candidate;
            yield break;
        }

        // 大批量只从两个切法中各取一根，尝试转移或交换一件，不展开重复根。
        var groups = initial.Patterns;
        int attempts = 0, emitted = 0;
        for (int i = 0; i < groups.Length; i++)
        for (int j = 0; j < groups.Length; j++)
        {
            var a = groups[i];
            var b = groups[j];
            if (i == j && a.Repeat < 2) continue;
            foreach (var x in a.Cuts)
            foreach (var y in b.Cuts.Prepend(default))
            {
                if (++attempts > 4096 || emitted >= 48) yield break;
                if (x.Length10 == y.Length10) continue;
                long delta = x.Length10 - y.Length10;
                long left = a.Stock10 - a.Waste10 - delta;
                long right = b.Stock10 - b.Waste10 + delta;
                if (left <= 0 || left > capacity || right > capacity) continue;
                List<CandidatePattern> next = [];
                for (int k = 0; k < groups.Length; k++)
                {
                    var g = groups[k];
                    long repeat = g.Repeat - (k == i ? 1 : 0) - (k == j ? 1 : 0);
                    if (repeat > 0) next.Add(new(input.Material, g.Stock10, g.Cuts, repeat));
                }
                next.Add(Fit(Replace(a, x, y)));
                next.Add(Fit(Replace(b, y, x)));
                emitted++;
                yield return new(input.Id, input.Material, [.. next]);
            }
        }
    }

    private static IEnumerable<Cut> Replace(VerifiedPattern pattern, Cut remove, Cut add)
    {
        foreach (var c in pattern.Cuts)
            yield return c == remove ? c with { Quantity = c.Quantity - 1 } : c;
        if (add.Length10 != 0) yield return new Cut(add.Length10, 1);
    }
}
