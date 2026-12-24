using System.Globalization;
using System.Text.Json;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Worker;

// 每次从同一个任务目录完整读取一对文件。中途写入、版本不匹配或字段缺失均不能发布。
internal static class PackingCertificate
{
    // 默认的 ReadAllText 会在 Windows 上暂时拒绝求解器重新打开文件写入。
    // 共享读取的内容可能未写完，仍须通过下面的整对证书校验。
    internal static string ReadShared(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static Candidate Read(SolveRequest request, string csv, string json, bool final)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("Output", out var output))
        {
            if (final) throw new InvalidDataException("缺少末次汇总。");
            var updates = root.GetProperty("IntermediaryOutputs");
            if (updates.GetArrayLength() == 0) throw new InvalidDataException("尚无中间汇总。");
            output = updates[updates.GetArrayLength() - 1];
        }
        var summary = output.GetProperty("Solution");
        using var reader = new StringReader(csv);
        Check(reader.ReadLine() == "TYPE,ID,COPIES,BIN,X,LX", "证书列名");
        List<CandidatePattern> patterns = [];
        List<Cut> cuts = [];
        long capacity = 0, used = 0, repeat = 0, bars = 0, stock = 0, product = 0, pieces = 0;
        void Finish()
        {
            if (repeat == 0) return;
            Check(cuts.Count != 0, "空根");
            patterns.Add(new(request.Material, capacity, [.. cuts], repeat, capacity - used));
            cuts.Clear();
        }
        checked
        {
            while (reader.ReadLine() is string line)
            {
                var cells = line.Split(',');
                Check(cells.Length == 6, "证书列数");
                int id = int.Parse(cells[1], NumberStyles.None, CultureInfo.InvariantCulture);
                long count = Number(cells[2]), group = Number(cells[3]), start = Number(cells[4]), length = Number(cells[5]);
                if (cells[0] == "BIN")
                {
                    Finish();
                    Check(group == patterns.Count && start == 0 && count > 0 &&
                        id < request.Stocks10.Length && request.Stocks10[id] == length, "母料编号、长度或次数");
                    (capacity, repeat, used) = (length, count, 0);
                    bars += repeat;
                    stock += length * repeat;
                }
                else
                {
                    Check(cells[0] == "ITEM" && repeat > 0 && group == patterns.Count && count == repeat &&
                        id < request.Demands.Length && request.Demands[id].Length10 == length &&
                        start == used && length <= capacity - used, "切件归属、位置、长度或次数");
                    used += length;
                    pieces += count;
                    product += length * count;
                    cuts.Add(new(length, 1));
                }
            }
            Finish();
            Check(patterns.Count > 0 && summary.GetProperty("NumberOfDifferentBins").GetInt64() == patterns.Count &&
                summary.GetProperty("NumberOfBins").GetInt64() == bars &&
                summary.GetProperty("NumberOfItems").GetInt64() == pieces &&
                summary.GetProperty("BinLength").GetInt64() == stock &&
                summary.GetProperty("ItemLength").GetInt64() == product &&
                summary.GetProperty("FullWaste").GetInt64() == stock - product, "证书与汇总不一致");
        }
        return new(request.SnapshotId, request.Material, [.. patterns]);
    }

    private static long Number(string text) => long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
    private static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }
}
