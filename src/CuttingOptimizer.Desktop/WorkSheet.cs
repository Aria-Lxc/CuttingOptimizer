using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using CuttingOptimizer.Core;

namespace CuttingOptimizer.Desktop;

// 单份与合并共用已校验、不可变的订单快照。直接写标准 OOXML，运行时无需 Word 或自动化组件。
internal static class WorkSheet
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly int[] Widths = [1550, 6150, 1800];
    private static string Mm(long x) => x % 10 == 0 ? (x / 10).ToString() : InputNumbers.FormatLength10(x);

    internal static void Save(string path, VerifiedPlan plan) => Save(path, [plan]);

    internal static void Save(string path, IReadOnlyList<VerifiedPlan> snapshots)
    {
        var plans = snapshots.ToArray();
        if (plans.Length is < 1 or > 5) throw new InvalidDataException("请选择 1～5 条有效记录。");
        if (!string.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用 .docx 扩展名。");
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                void Part(string name, XElement root)
                {
                    using var stream = zip.CreateEntry(name).Open();
                    root.Save(stream, SaveOptions.DisableFormatting);
                }
                XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
                XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
                Part("[Content_Types].xml", new XElement(ct + "Types",
                    new XElement(ct + "Default", new XAttribute("Extension", "rels"),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    new XElement(ct + "Override", new XAttribute("PartName", "/word/document.xml"),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"))));
                Part("_rels/.rels", new XElement(rel + "Relationships", new XElement(rel + "Relationship",
                    new XAttribute("Id", "rId1"), new XAttribute("Target", "word/document.xml"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"))));
                Part("word/document.xml", Document(plans));
            }
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }

    // 按内容选择档位：先去掉留白，再减字号；正文不低于 10.5 pt。
    private sealed record Layout(int Heading, int Body, int Gap, int Padding, int EstimatedLine);
    private static readonly Layout[] Layouts =
    [
        new(34, 26, 60, 55, 390), new(34, 26, 10, 12, 390),
        new(32, 24, 8, 8, 360), new(28, 21, 0, 6, 315)
    ];
    private const int PageHeight = 14678;
    private sealed record Section(long Stock, long Count, (string Quantity, string Cuts, string Waste)[] Rows);
    internal static string MaterialName(string? name) => string.IsNullOrWhiteSpace(name) ? "未命名材料" : name.Trim();

    private static Section[] Sections(VerifiedPlan plan)
    {
        // VerifiedPlan 已按规范化切法合并；仅对当前订单分组，不跨材料复用统计。
        var groups = plan.Patterns.GroupBy(p => p.Stock10).OrderBy(g => g.Key);
        return groups.Select(group =>
        {
            long bars = group.Sum(p => p.Repeat);
            if (bars != plan.Usage.Single(u => u.Stock10 == group.Key).Bars)
                throw new InvalidDataException("母料数量不一致。");
            return new Section(group.Key, bars, [.. group.OrderByDescending(p => p.Repeat).Select(p =>
            {
                var cuts = p.Cuts.OrderByDescending(c => c.Length10)
                    .Select(c => Mm(c.Length10) + (c.Quantity == 1 ? "" : $"×{c.Quantity}"));
                return ($"{p.Repeat} 根", string.Join(" + ", cuts), Mm(p.Waste10) + " mm");
            })]);
        }).ToArray();
    }

    private static int Estimate(Section section, Layout layout)
    {
        var chars = (Widths[1] - 200) / (layout.Body * 6);
        var lines = section.Rows.Sum(r => 1 + (r.Cuts.Length - 1) / chars);
        return (2 + lines) * layout.EstimatedLine + (2 + section.Rows.Length) *
            (2 * layout.Padding + layout.Gap + 15) + 100;
    }

    private static XElement Document(IReadOnlyList<VerifiedPlan> plans)
    {
        var body = new XElement(W + "body");
        foreach (var plan in plans)
        {
            var sections = Sections(plan);
            int Height(Layout l) => 720 + sections.Length * (l.EstimatedLine + l.Gap) +
                sections.Sum(s => Estimate(s, l));
            var layout = Layouts.FirstOrDefault(l => Height(l) <= PageHeight) ?? Layouts[^1];
            // 仅将短材料或短规格绑在一起，长表由 Word 自然分页，首行始终跟随表头。
            bool keepMaterial = Height(layout) <= PageHeight - 450;
            body.Add(Paragraph(MaterialName(plan.Input.Material), layout.Heading, true, true,
                layout.Gap, before: body.HasElements ? 200 : 0));
            foreach (var section in sections)
                body.Add(Paragraph($"{Mm(section.Stock)} mm　{section.Count} 根", layout.Body,
                    false, true, layout.Gap));
            foreach (var section in sections)
            {
                if (section != sections[0])
                {
                    // 独立段落避免 Word 将相邻的不同规格表合并。不使用空白数据行。
                    body.Add(new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "keepNext"),
                        new XElement(W + "spacing", new XAttribute(W + "line", "100"),
                            new XAttribute(W + "lineRule", "exact"), new XAttribute(W + "after", 0)))));
                }
                body.Add(Table(section, layout, keepMaterial || Estimate(section, layout) < PageHeight / 3,
                    keepMaterial && section != sections[^1]));
            }
        }
        // 显式控制 Word 表尾必需的结束段落，避免默认正文行高将它挤到空白页。
        body.Add(new XElement(W + "p", new XElement(W + "pPr",
            new XElement(W + "spacing", new XAttribute(W + "line", 20),
                new XAttribute(W + "lineRule", "exact"), new XAttribute(W + "after", 0)))));
        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838),
                new XAttribute(W + "orient", "portrait")),
            new XElement(W + "pgMar", new XAttribute(W + "top", 1080), new XAttribute(W + "right", 1200),
                new XAttribute(W + "bottom", 1080), new XAttribute(W + "left", 1200),
                new XAttribute(W + "header", 480), new XAttribute(W + "footer", 480), new XAttribute(W + "gutter", 0))));
        return new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), body);
    }

    private static XElement Table(Section section, Layout layout, bool keepRows, bool keepNext)
    {
        XElement Row(bool heading, bool keep, params string[] values)
        {
            bool title = values.Length == 1;
            return new XElement(W + "tr", new XElement(W + "trPr", new XElement(W + "cantSplit")),
                values.Select((s, i) => new XElement(W + "tc", new XElement(W + "tcPr",
                    Width("tcW", title ? Widths.Sum() : Widths[i]),
                    title ? new XElement(W + "gridSpan", Val("3")) : null,
                    heading ? new XElement(W + "shd", Val("clear"),
                        new XAttribute(W + "fill", title ? "D9E2E5" : "EFF2F3")) : null,
                    new XElement(W + "vAlign", Val("center"))),
                    Paragraph(s, layout.Body, heading, keep, layout.Gap, i != 1 || heading))));
        }

        var table = new XElement(W + "tbl",
            new XElement(W + "tblPr", Width("tblW", Widths.Sum()),
                new XElement(W + "tblBorders", new[] { "top", "left", "bottom", "right", "insideH", "insideV" }
                    .Select(n => new XElement(W + n, Val("single"), new XAttribute(W + "sz", 6),
                        new XAttribute(W + "color", "404040")))),
                new XElement(W + "tblLayout", new XAttribute(W + "type", "fixed")),
                new XElement(W + "tblCellMar", Width("top", layout.Padding), Width("left", 100),
                    Width("bottom", layout.Padding), Width("right", 100))),
            new XElement(W + "tblGrid", Widths.Select(w => new XElement(W + "gridCol", new XAttribute(W + "w", w)))),
            Row(true, true, $"{Mm(section.Stock)} mm 母料（{section.Count} 根）"),
            Row(true, true, "母料数量", "切割方法（mm）", "单根余料"));
        for (int i = 0; i < section.Rows.Length; i++)
        {
            var r = section.Rows[i];
            bool last = i == section.Rows.Length - 1;
            table.Add(Row(false, last ? keepNext : keepRows || i == section.Rows.Length - 2, r.Quantity, r.Cuts, r.Waste));
        }
        return table;
    }

    private static XAttribute Val(string value) => new(W + "val", value);
    private static XElement Width(string name, int width) => new(W + name,
        new XAttribute(W + "w", width), new XAttribute(W + "type", "dxa"));

    // 1.5 倍字号的行距仅作用于每一行文字；未固定表格行高，长切法照常换行、整行分页。
    private static XElement Paragraph(string text, int size, bool bold, bool keep, int gap,
        bool center = false, int before = 0) =>
        new(W + "p", new XElement(W + "pPr", keep ? new XElement(W + "keepNext") : null,
            new XElement(W + "keepLines"), new XElement(W + "snapToGrid", Val("0")),
            new XElement(W + "spacing", new XAttribute(W + "before", before), new XAttribute(W + "after", gap),
                new XAttribute(W + "line", size * 15), new XAttribute(W + "lineRule", "exact")),
            new XElement(W + "jc", Val(center ? "center" : "left"))),
            new XElement(W + "r", new XElement(W + "rPr",
                new XElement(W + "rFonts", new XAttribute(W + "ascii", "Arial"), new XAttribute(W + "hAnsi", "Arial"),
                    new XAttribute(W + "eastAsia", "微软雅黑")), bold ? new XElement(W + "b") : null,
                new XElement(W + "sz", Val(size.ToString()))), new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
}
