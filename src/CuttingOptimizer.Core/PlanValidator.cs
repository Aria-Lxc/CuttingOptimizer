using System.Collections.Immutable;

namespace CuttingOptimizer.Core;

internal static class PlanValidator
{
    internal static VerifiedPlan Validate(InputSnapshot input, Candidate candidate, long kerf10 = 0, bool between = false)
    {
        if (candidate.Material != input.Material) throw new CandidateException("候选材料与本批不一致。");
        if (candidate.ClaimsOptimality) throw new CandidateException("候选不能携带最优性证明标记。");
        if (candidate.Patterns.IsDefaultOrEmpty) throw new CandidateException("候选没有切法。");
        try { return Recalculate(input, candidate, kerf10, between); }
        catch (OverflowException) { throw new CandidateException("候选数量或长度运算超出范围。"); }
    }

    private static VerifiedPlan Recalculate(InputSnapshot input, Candidate candidate, long kerf10, bool between)
    {
        var remaining = input.Demands.ToDictionary(row => row.Length10, row => row.Quantity);
        var usage = input.Stocks10.ToDictionary(length => length, _ => 0L);
        var patterns = new Dictionary<PatternKey, VerifiedPattern>();
        long bars = 0, pieces = 0, stock10 = 0, product10 = 0, waste10 = 0, barsWithWaste = 0;
        checked
        {
            foreach (var pattern in candidate.Patterns)
            {
                if (pattern is null || pattern.Cuts.IsDefaultOrEmpty) throw new CandidateException("切法不能为空。");
                if (pattern.Material != input.Material) throw new CandidateException("切法混入其他材料。");
                if (!usage.ContainsKey(pattern.Stock10)) throw new CandidateException("切法使用了未提供的定尺。");
                if (pattern.Repeat <= 0) throw new CandidateException("切法重复次数必须为正数。");

                var counts = new Dictionary<long, long>();
                long used10 = 0;
                foreach (var cut in pattern.Cuts)
                {
                    if (cut.Quantity <= 0) throw new CandidateException("切件数量必须为正数。");
                    if (!remaining.TryGetValue(cut.Length10, out long left))
                        throw new CandidateException("切法包含需求以外的成品长度。");
                    long produced = cut.Quantity * pattern.Repeat;
                    if (produced > left) throw new CandidateException("成品规格生产过量。");
                    remaining[cut.Length10] = left - produced;
                    pieces += produced;
                    used10 += cut.Length10 * cut.Quantity;
                    if (used10 > pattern.Stock10) throw new CandidateException("单根切割超长。");
                    counts[cut.Length10] = counts.GetValueOrDefault(cut.Length10) + cut.Quantity;
                }

                long strokes = counts.Values.Sum() - (between ? 1 : 0);
                long rest10 = pattern.Stock10 - used10 - kerf10 * strokes;
                if (rest10 < 0) throw new CandidateException("计入锯缝后单根超长。");
                if (pattern.ReportedWaste10 is long reported && rest10 != reported)
                    throw new CandidateException("单根余料与复算不符。");
                usage[pattern.Stock10] += pattern.Repeat;
                bars += pattern.Repeat;
                stock10 += pattern.Stock10 * pattern.Repeat;
                product10 += used10 * pattern.Repeat;
                waste10 += rest10 * pattern.Repeat;
                if (rest10 > 0) barsWithWaste += pattern.Repeat;

                ImmutableArray<Cut> cuts = [.. counts.OrderBy(p => p.Key).Select(p => new Cut(p.Key, p.Value))];
                var key = new PatternKey(pattern.Stock10, cuts);
                long repeat = pattern.Repeat;
                if (patterns.TryGetValue(key, out var previous)) repeat += previous.Repeat;
                patterns[key] = new VerifiedPattern(pattern.Stock10, cuts, repeat, rest10);
            }

            if (remaining.Values.Any(n => n != 0)) throw new CandidateException("未足量完成全部成品规格。");
            if (pieces != input.PieceCount || product10 != input.Product10 ||
                stock10 - product10 != waste10 + kerf10 * (pieces - (between ? bars : 0)))
                throw new CandidateException("成品或余料合计不一致。");
        }
        var totals = new PlanTotals(bars, pieces, stock10, product10, waste10, barsWithWaste, patterns.Count);
        if (candidate.ReportedTotals is PlanTotals reportedTotals && reportedTotals != totals)
            throw new CandidateException("候选汇总与复算不符。");
        return new VerifiedPlan(input, [.. patterns.Values],
            [.. input.Stocks10.Select(s => new StockUsage(s, usage[s]))], totals);
    }

    // ImmutableArray 默认按底层数组身份相等，这里必须逐项比较规范化后的切件。
    private readonly record struct PatternKey(long Stock10, ImmutableArray<Cut> Cuts)
    {
        public bool Equals(PatternKey other) => Stock10 == other.Stock10 && Cuts.SequenceEqual(other.Cuts);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Stock10);
            foreach (var cut in Cuts) hash.Add(cut);
            return hash.ToHashCode();
        }
    }
}
