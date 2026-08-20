using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using TaxHelper.Data;
using TaxHelper.Domain;
using TaxHelper.Storage;

// OpenXml 的 Wordprocessing.Document 与领域实体 Document 撞名
using LedgerDocument = TaxHelper.Domain.Document;

namespace TaxHelper.Tools;

/// <summary>
/// 一次性导入旧的 <c>记账本.docx</c>。
/// <para>
/// <b>这个导入器必须承认源数据是脏的。</b>它不是"读一个规整表格"，而是从一份
/// 手工维护了一年多的 Word 表格里尽力还原信息，并把还原不了的部分<b>明确标出来</b>
/// 而不是猜。
/// </para>
/// <para>
/// 实际遇到的每一种乱法都在 <see cref="ParseRow"/> 的注释里列了。
/// </para>
/// </summary>
public sealed partial class LegacyDocxImporter(AppDbContext db, IFileStore fileStore)
{
    /// <summary>
    /// 金额。宽松到能吃下 <c>$ $5,290.91</c> —— 真实数据里有一行是双美元符号加空格。
    /// </summary>
    [GeneratedRegex(@"\$\s*\$?\s*(\d[\d,]*(?:\.\d{1,2})?)", RegexOptions.CultureInvariant)]
    private static partial Regex AmountPattern { get; }

    /// <summary>连续 8 位数字 = <c>yyyyMMdd</c>。</summary>
    [GeneratedRegex(@"\d{8}", RegexOptions.CultureInvariant)]
    private static partial Regex CompactDatePattern { get; }

    public async Task<ImportSummary> ImportAsync(
        string docxPath, bool dryRun, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(docxPath);

        if (!File.Exists(docxPath))
        {
            throw new FileNotFoundException($"找不到 {docxPath}", docxPath);
        }

        // 只读打开：源文件是税务记录，导入过程绝不能改它
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var body = doc.MainDocumentPart?.Document?.Body
            ?? throw new InvalidOperationException("docx 没有正文");

        var summary = new ImportSummary { SourceFile = Path.GetFileName(docxPath) };
        var parsed = new List<(ParsedRow Row, List<string> ImageRelIds)>();

        foreach (var table in body.Descendants<Table>())
        {
            foreach (var tr in table.Elements<TableRow>())
            {
                var cells = tr.Elements<TableCell>()
                    .Select(tc => tc.InnerText.Trim())
                    .ToList();

                if (cells.Count == 0 || cells.All(string.IsNullOrWhiteSpace))
                {
                    continue;
                }

                var imageIds = tr.Descendants<DocumentFormat.OpenXml.Drawing.Blip>()
                    .Select(b => b.Embed?.Value)
                    .Where(id => !string.IsNullOrEmpty(id))
                    .Distinct(StringComparer.Ordinal)
                    .Select(id => id!)
                    .ToList();

                parsed.Add((ParseRow(cells), imageIds));
            }
        }

        summary.RowsFound = parsed.Count;

        foreach (var (row, imageIds) in parsed)
        {
            if (row.Amount is null)
            {
                summary.RowsWithoutAmount++;
            }

            if (row.Date is null)
            {
                summary.RowsWithoutDate++;
            }

            if (string.IsNullOrWhiteSpace(row.Description))
            {
                summary.RowsWithoutDescription++;
            }

            summary.ImagesFound += imageIds.Count;
            summary.Rows.Add(row);

            if (dryRun)
            {
                continue;
            }

            var entry = BuildEntry(row);
            db.Entries.Add(entry);

            foreach (var relId in imageIds)
            {
                var document = await ExtractImageAsync(doc, relId, row, ct).ConfigureAwait(false);
                if (document is null)
                {
                    continue;
                }

                entry.Documents.Add(new EntryDocument
                {
                    DocumentId = document.Id,
                    Role = "旧记账本内嵌图",
                });
                summary.ImagesImported++;
            }

            summary.RowsImported++;
        }

        if (!dryRun)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return summary;
    }

    /// <summary>
    /// 解析一行。<b>每条规则都对应真实数据里的一种乱法。</b>
    /// </summary>
    private static ParsedRow ParseRow(List<string> cells)
    {
        var raw = string.Join(" | ", cells);
        var dateCell = cells.ElementAtOrDefault(0) ?? "";
        var amountCell = cells.ElementAtOrDefault(1) ?? "";
        var noteCell = cells.ElementAtOrDefault(2) ?? "";

        // ---- 日期 ----
        // 三种格式混用：`2025.07.25` / `20260126` / `2025-07-25`。
        // 统一先抽出所有数字再按 yyyyMMdd 解析 —— 分隔符是什么无所谓。
        var digits = new string([.. dateCell.Where(char.IsAsciiDigit)]);
        DateOnly? date = null;
        var m = CompactDatePattern.Match(digits);
        if (m.Success && DateOnly.TryParseExact(
                m.Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            date = d;
        }

        // 日期格子里可能混着描述：真实数据有一行是 `20260320camera` ——
        // 日期和"买了什么"挤在同一格。那个 `camera` 是这条账唯一的描述线索，
        // 丢掉它这条就变成"$264 不知道买了什么"。
        var dateCellLeftover = new string([.. dateCell.Where(ch => !char.IsAsciiDigit(ch))])
            .Trim(' ', '.', '-', '/', '\t');

        // ---- 金额 ----
        decimal? amount = null;
        var am = AmountPattern.Match(amountCell);
        if (am.Success && decimal.TryParse(
                am.Groups[1].Value, NumberStyles.Number,
                CultureInfo.InvariantCulture, out var parsedAmount))
        {
            amount = parsedAmount;
        }

        // ---- 描述 ----
        // 第 2 格是「金额 + 描述」混杂，且顺序不固定：
        //   `购买键盘（amazon）$149`  → 描述在前
        //   `$112.44 手表`            → 金额在前
        //   `$134.58`                 → 只有金额
        // 所以做法是：把匹配到的金额片段从原文里挖掉，剩下的就是描述。
        var amountRemainder = am.Success
            ? amountCell.Remove(am.Index, am.Length).Trim()
            : amountCell.Trim();

        var descriptionParts = new[] { dateCellLeftover, amountRemainder, noteCell }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim());

        return new ParsedRow(
            Date: date,
            Amount: amount,
            Description: string.Join(" ", descriptionParts).Trim(),
            RawText: raw);
    }

    private static Entry BuildEntry(ParsedRow row)
    {
        var notes = new List<string>
        {
            // 保留原文：解析出错时能对照原始记录，而不必回去翻 docx
            $"由旧记账本.docx 导入。原文：{row.RawText}",
        };

        if (row.Date is null)
        {
            notes.Add("原记录的日期无法解析，需人工补录（日期决定财年归属）。");
        }

        if (row.Amount is null)
        {
            notes.Add("原记录没有金额，需人工补录。");
        }

        if (string.IsNullOrWhiteSpace(row.Description))
        {
            notes.Add("原记录没有描述，需人工补录买了什么。");
        }

        notes.Add("旧记账本没有「商业用途」这一列，18 行全部缺失 —— 这是导入后最主要的补录工作，"
            + "也是报税师会问的第一个问题。");

        return new Entry
        {
            Direction = EntryDirection.Expense,
            TxDate = row.Date,
            Merchant = string.Empty,          // 旧表没有商家列
            Description = string.IsNullOrWhiteSpace(row.Description)
                ? "(旧记账本未记描述)"
                : row.Description,
            Purpose = null,                    // 旧表根本没有这一列
            GrossAmount = row.Amount ?? 0m,
            GstAmount = 0m,                    // 旧表没有 GST 列，不猜
            NetAmount = row.Amount ?? 0m,
            Currency = "AUD",
            IsTaxInvoice = null,               // 不知道，不是"确认没有"
            Status = EntryStatus.PendingReview,
            NeedsInfo = true,                  // 全部需要人工过一遍
            Notes = string.Join("\n", notes),
        };
    }

    /// <summary>
    /// 把内嵌图片抽出来存进 <see cref="IFileStore"/>。
    /// <para>
    /// <b>为什么必须做</b>：这 9 张图可能是对应支出的<b>唯一凭证副本</b>。
    /// 它们只存在于 docx 内部，既不可搜索也不可导出。丢了就再也找不回来。
    /// </para>
    /// <para>
    /// 跳过 <c>.emf</c>：docx 里有 5 个 EMF 文件，都是 OLE 嵌入对象的预览图标，
    /// 不是票据。把它们当凭证存进来只会污染票据库。
    /// </para>
    /// </summary>
    private async Task<LedgerDocument?> ExtractImageAsync(
        WordprocessingDocument doc, string relId, ParsedRow row, CancellationToken ct)
    {
        if (doc.MainDocumentPart?.GetPartById(relId) is not ImagePart part)
        {
            return null;
        }

        var ext = MimeToExtension(part.ContentType);
        if (ext is null)
        {
            return null;   // EMF/WMF 等非票据格式
        }

        await using var stream = part.GetStream();
        var name = $"记账本内嵌-{row.Date?.ToString("yyyyMMdd") ?? "无日期"}"
            + $"-{row.Amount?.ToString("0.##", CultureInfo.InvariantCulture) ?? "无金额"}{ext}";

        var stored = await fileStore.PutAsync(stream, name, ct).ConfigureAwait(false);

        // 同一张图可能已经存在（BR-08）—— 比如上一次导入跑过一半
        var existing = db.Documents.Local.FirstOrDefault(x => x.Sha256 == stored.Sha256)
            ?? await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
                .FirstOrDefaultAsync(db.Documents, x => x.Sha256 == stored.Sha256, ct)
                .ConfigureAwait(false);

        if (existing is not null)
        {
            return existing;
        }

        var document = new LedgerDocument
        {
            Sha256 = stored.Sha256,
            StorageKey = stored.StorageKey,
            OriginalFileName = name,
            MimeType = part.ContentType,
            SizeBytes = stored.SizeBytes,
            PageCount = 1,
            SourceKind = DocumentSourceKind.LegacyEmbedded,
        };

        db.Documents.Add(document);
        return document;
    }

    private static string? MimeToExtension(string contentType) => contentType switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        // EMF/WMF 是 OLE 对象的预览图标，不是票据
        _ => null,
    };

    public sealed record ParsedRow(
        DateOnly? Date, decimal? Amount, string Description, string RawText);

    public sealed class ImportSummary
    {
        public string SourceFile { get; set; } = "";
        public int RowsFound { get; set; }
        public int RowsImported { get; set; }
        public int RowsWithoutDate { get; set; }
        public int RowsWithoutAmount { get; set; }
        public int RowsWithoutDescription { get; set; }
        public int ImagesFound { get; set; }
        public int ImagesImported { get; set; }
        public List<ParsedRow> Rows { get; } = [];

        public decimal TotalAmount => Rows.Sum(r => r.Amount ?? 0m);
    }
}
