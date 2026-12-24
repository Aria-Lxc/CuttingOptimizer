using System.Collections.Immutable;

namespace CuttingOptimizer.Core;

public readonly record struct DemandRow(int Number, long Length10, long Quantity);
public readonly record struct EditResult(int Number, string? Notice = null);

public sealed class InputSnapshot
{
    internal InputSnapshot(string material, ImmutableArray<long> stocks, ImmutableArray<DemandRow> demands,
        long pieces, long product10)
    {
        Material = material;
        Stocks10 = stocks;
        Demands = demands;
        PieceCount = pieces;
        Product10 = product10;
    }

    public Guid Id { get; internal init; } = Guid.NewGuid();
    public string Material { get; }
    public ImmutableArray<long> Stocks10 { get; }
    public ImmutableArray<DemandRow> Demands { get; }
    public long PieceCount { get; }
    public long Product10 { get; }
}

// 一个编辑器只对应一种材料。编辑和接收结果在拥有该编辑器的同一线程执行。
public sealed class BatchInput
{
    private readonly List<long> stocks = [];
    private readonly List<DemandRow> demands = [];
    private volatile InputSnapshot? current;

    public BatchInput(string material)
    {
        if (string.IsNullOrWhiteSpace(material)) throw new InputException("材料标识不能为空。");
        Material = material;
        Stocks10 = stocks.AsReadOnly();
        Demands = demands.AsReadOnly();
    }

    public string Material { get; }
    public IReadOnlyList<long> Stocks10 { get; }
    public IReadOnlyList<DemandRow> Demands { get; }
    public bool IsCurrent(Guid snapshotId) => current?.Id == snapshotId;

    public EditResult AddStock(string length) => SetStock(null, length);
    public EditResult EditStock(int number, string length) => SetStock(Index(number, stocks.Count), length);

    private EditResult SetStock(int? source, string length)
    {
        long value = InputNumbers.ParseLength10(length);
        int target = stocks.IndexOf(value);
        if (target >= 0)
        {
            if (target == source) return new(target + 1);
            if (source is int index)
            {
                DeleteStock(index + 1);
                if (index < target) target--;
            }
            return new(target + 1, "该定尺已存在，已合并为一个不限量定尺。");
        }
        if (source is int row) stocks[row] = value;
        else stocks.Add(value);
        current = null;
        return new(source + 1 ?? stocks.Count);
    }

    public void DeleteStock(int number)
    {
        stocks.RemoveAt(Index(number, stocks.Count));
        current = null;
    }

    public EditResult AddDemand(string length, string quantity) => SetDemand(null, length, quantity);
    public EditResult EditDemand(int number, string length, string quantity) =>
        SetDemand(Index(number, demands.Count), length, quantity);

    private EditResult SetDemand(int? source, string length, string quantity)
    {
        long value = InputNumbers.ParseLength10(length);
        long count = InputNumbers.ParseQuantity(quantity);
        int target = demands.FindIndex(row => row.Length10 == value);
        if (target >= 0 && target != source)
        {
            // 先校验合计，再移除原行。编辑时只合入本次提交的数量。
            long previous = demands[target].Quantity;
            if (count > long.MaxValue - previous) throw new InputException("同长合并后数量超出范围。");
            if (source is int index)
            {
                DeleteDemand(index + 1);
                if (index < target) target--;
            }
            demands[target] = demands[target] with { Quantity = previous + count };
            current = null;
            return new(target + 1, $"同长需求已合并到第 {target + 1} 行，数量为 {previous + count}。");
        }

        int number = source + 1 ?? demands.Count + 1;
        var replacement = new DemandRow(number, value, count);
        if (source is int row)
        {
            if (demands[row] == replacement) return new(number);
            demands[row] = replacement;
        }
        else demands.Add(replacement);
        current = null;
        return new(number);
    }

    public void DeleteDemand(int number)
    {
        int index = Index(number, demands.Count);
        demands.RemoveAt(index);
        for (int i = index; i < demands.Count; i++) demands[i] = demands[i] with { Number = i + 1 };
        current = null;
    }

    public void Clear()
    {
        stocks.Clear();
        demands.Clear();
        current = null;
    }

    public InputSnapshot Prepare()
    {
        // 编辑操作使 current 失效。同一批次的各个求解会话共享已核对的只读输入。
        if (current is { } snapshot) return snapshot;
        if (stocks.Count == 0 || demands.Count == 0) throw new InputException("请至少输入一种定尺和一行成品需求。");
        if (stocks.Any(s => s <= 0) || stocks.Distinct().Count() != stocks.Count)
            throw new InputException("存在无效或重复定尺。");
        long longest = stocks.Max();
        long pieces = 0, product10 = 0;
        HashSet<long> seen = [];
        try
        {
            foreach (var row in demands)
            {
                if (row.Length10 <= 0 || row.Quantity <= 0 || !seen.Add(row.Length10))
                    throw new InputException($"第 {row.Number} 行需求无效或重复。");
                if (row.Length10 > longest) throw new InputException($"第 {row.Number} 行成品超过最长定尺。");
                pieces = checked(pieces + row.Quantity);
                product10 = checked(product10 + row.Length10 * row.Quantity);
            }
        }
        catch (OverflowException) { throw new InputException("需求总件数或成品总长超出范围。"); }
        return current = new InputSnapshot(Material, [.. stocks], [.. demands], pieces, product10);
    }

    // 只用于 Worker 重新核对传入的数字表。不得把旧候选重新绑定到编辑中的批次。
    internal static BatchInput Restore(SolveRequest request)
    {
        if (request.JobId == Guid.Empty || request.SnapshotId == Guid.Empty ||
            request.Stocks10.IsDefaultOrEmpty || request.Demands.IsDefaultOrEmpty)
            throw new InputException("求解请求不完整。");
        var batch = new BatchInput(request.Material);
        batch.stocks.AddRange(request.Stocks10);
        foreach (var row in request.Demands)
        {
            if (row.Number != batch.demands.Count + 1) throw new InputException("需求行号不连续。");
            batch.demands.Add(row);
        }
        var input = batch.Prepare();
        batch.current = new InputSnapshot(input.Material, input.Stocks10, input.Demands,
            input.PieceCount, input.Product10) { Id = request.SnapshotId };
        return batch;
    }

    public VerifiedPlan Validate(Candidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var snapshot = current;
        if (snapshot is null || snapshot.Id != candidate.SnapshotId)
            throw new CandidateException("输入快照已过期或不属于本批。");
        return PlanValidator.Validate(snapshot, candidate);
    }

    private static int Index(int number, int count) =>
        number >= 1 && number <= count ? number - 1 : throw new InputException("行号无效。");
}
