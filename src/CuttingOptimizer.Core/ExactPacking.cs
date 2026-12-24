using System.Collections.Immutable;

namespace CuttingOptimizer.Core;

// 以每种规格的剩余件数作混合进制下标。仅完整计算的表才可成为证明依据。
internal sealed record ExactPacking(long Bars, long Waste10, long Stock10, ImmutableArray<Candidate> Candidates)
{
    private const int MaxStates = 50000;
    private const int MaxTransitions = 2000000;
    private readonly record struct Entry(int Bars, long Score, int Group);

    internal static ExactPacking? TrySolve(InputSnapshot input, bool lengthFirst = false, long stockOffset10 = 0)
    {
        var rows = input.Demands;
        int states = 1, transitions = 1;
        if (input.Stocks10.Max() > long.MaxValue / input.PieceCount) return null;
        int[] stride = new int[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            // 对每个维度，所有状态下子向量取值数之和为 (d+1)(d+2)/2。
            long q = rows[i].Quantity;
            if (q >= MaxStates / states) return null;
            long pairs = (q + 1) * (q + 2) / 2;
            if (pairs > MaxTransitions / transitions) return null;
            stride[i] = states;
            states *= (int)q + 1;
            transitions *= (int)pairs;
        }

        var stocks = input.Stocks10.Order().ToArray();
        long[] load = new long[states], stock = new long[states];
        int[] digits = new int[rows.Length];
        // 四列分别在最少根数下求最短总长、最少有余料根数、最小最大余料、最长可用余料。
        // B 独立遍历所有状态，不受 A 的根数限制。比较实际长度，扣掉虚拟容量。
        int columns = lengthFirst ? 1 : 4;
        var table = new Entry[states, columns];
        for (int state = 1; state < states; state++)
        {
            int anchor = -1;
            for (int i = 0; i < rows.Length; i++)
            {
                digits[i] = Digit(state, i);
                if (digits[i] > 0 && anchor < 0) anchor = i;
            }
            load[state] = checked(load[state - stride[anchor]] + rows[anchor].Length10);
            int pos = Array.BinarySearch(stocks, load[state]);
            if (pos < 0) pos = ~pos;
            if (pos < stocks.Length) stock[state] = stocks[pos];

            // 任一分组必有一根包含首个未满足规格，选该根不会漏掉最优解。
            Visit(anchor, 0);
            void Visit(int i, int group)
            {
                if (i < rows.Length)
                {
                    for (int n = i == anchor ? 1 : 0; n <= digits[i]; n++)
                        Visit(i + 1, group + n * stride[i]);
                    return;
                }
                if (stock[group] == 0) return;
                int rest = state - group;
                long waste = stock[group] - load[group];
                for (int k = 0; k < columns; k++)
                {
                    var child = table[rest, k];
                    int bars = child.Bars + 1;
                    long score = k switch
                    {
                        0 => checked(child.Score + stock[group] - (lengthFirst ? stockOffset10 : 0)),
                        1 => child.Score + (waste > 0 ? 1 : 0),
                        2 => Math.Max(child.Score, waste),
                        _ => Math.Min(child.Score, -waste)
                    };
                    ref var best = ref table[state, k];
                    if (best.Group == 0 || (lengthFirst
                        ? (score, bars).CompareTo((best.Score, best.Bars)) < 0
                        : (bars, score).CompareTo((best.Bars, best.Score)) < 0))
                        best = new(bars, score, group);
                }
            }
        }

        var candidates = ImmutableArray.CreateBuilder<Candidate>();
        for (int k = 0; k < columns; k++)
        {
            Dictionary<int, long> groups = [];
            for (int state = states - 1; state > 0;)
            {
                int group = table[state, k].Group;
                if (group == 0) throw new InvalidDataException("完整分组表缺少可行路径。");
                groups[group] = groups.GetValueOrDefault(group) + 1;
                state -= group;
            }
            var patterns = groups.Select(pair => new CandidatePattern(input.Material, stock[pair.Key],
                [.. rows.Select((r, i) => new Cut(r.Length10, Digit(pair.Key, i))).Where(c => c.Quantity > 0)],
                pair.Value));
            candidates.Add(new(input.Id, input.Material, [.. patterns]));
        }
        var optimum = table[states - 1, 0];
        long waste = checked(optimum.Score + (lengthFirst ? stockOffset10 * optimum.Bars : 0) - input.Product10);
        return new(optimum.Bars, waste, optimum.Score, candidates.ToImmutable());

        int Digit(int code, int i) => code / stride[i] % ((int)rows[i].Quantity + 1);
    }
}
