using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using TaxHelper.Data;
using TaxHelper.Domain;

namespace TaxHelper.Export;

/// <summary>
/// 生成交给报税师的 Excel 工作簿。
/// <para>
/// <b>这是系统真正的交付物。</b>需求方的定位是「方便记录可报税 ledger，财年末交给
/// 报税师」—— 上传、识别、归类、确认全都是为这一次交付做的输入管道。
/// 所以判断任何取舍时的标准是：<b>这会让财年末那次交付更清楚还是更混乱。</b>
/// </para>
/// <para>口径定义见 docs/00-scope.md §5。</para>
/// </summary>
public sealed class LedgerWorkbook(AppDbContext db, FinancialYearReport report)
{
    /// <summary>
    /// 生成一个财年的工作簿。
    /// </summary>
    /// <param name="financialYear">
    /// 财年标签如 <c>2026-27</c>。传 <see cref="FinancialYearReport.Unassigned"/>
    /// 可单独导出未归属条目。
    /// </param>
    public async Task<XLWorkbook> BuildAsync(string financialYear, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(financialYear);

        var isUnassigned = financialYear == FinancialYearReport.Unassigned;

        var rows = await db.Entries
            .AsNoTracking()
            .Where(e => isUnassigned ? e.FinancialYear == null : e.FinancialYear == financialYear)
            .Select(e => new Row(
                e.TxDate, e.Direction, e.Merchant, e.MerchantAbn, e.Description, e.Purpose,
                e.Currency, e.GrossAmount, e.GstAmount, e.NetAmount, e.BusinessUsePercent,
                e.Category == null ? null : e.Category.Name,
                e.PaidBy, e.TaxTreatment,
                e.ExcludeReason == null ? null : e.ExcludeReason.Name,
                e.Status, e.AiConfidence, e.NeedsInfo, e.IsTaxInvoice, e.Notes,
                string.Join(" | ", e.Documents.Select(d => d.Document!.OriginalFileName))))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        // 未归属条目也要出现在本财年的「待确认」里：它们缺日期，可能本就属于这一年。
        // 若只按财年过滤，它们会从每一份导出里同时消失 —— 那就是钱不见了。
        var unassignedRows = isUnassigned
            ? []
            : await db.Entries
                .AsNoTracking()
                .Where(e => e.FinancialYear == null)
                .Select(e => new Row(
                    e.TxDate, e.Direction, e.Merchant, e.MerchantAbn, e.Description, e.Purpose,
                    e.Currency, e.GrossAmount, e.GstAmount, e.NetAmount, e.BusinessUsePercent,
                    e.Category == null ? null : e.Category.Name,
                    e.PaidBy, e.TaxTreatment,
                    e.ExcludeReason == null ? null : e.ExcludeReason.Name,
                    e.Status, e.AiConfidence, e.NeedsInfo, e.IsTaxInvoice, e.Notes,
                    string.Join(" | ", e.Documents.Select(d => d.Document!.OriginalFileName))))
                .ToListAsync(ct)
                .ConfigureAwait(false);

        var summary = await report.SummariseAsync(financialYear, confirmedOnly: true, ct)
            .ConfigureAwait(false);

        var wb = new XLWorkbook();

        WriteCoverSheet(wb, financialYear, summary, rows, unassignedRows);
        WriteClaimableSheet(wb, rows);
        WriteExcludedSheet(wb, rows);
        WritePendingSheet(wb, rows, unassignedRows);
        WriteCategorySummarySheet(wb, financialYear, summary);
        WriteGstSummarySheet(wb, financialYear, summary);

        return wb;
    }

    /// <summary>
    /// 说明页。
    /// <para>
    /// <b>为什么必须有这一页</b>：没有它，报税师看到「可抵扣额」这一列很可能
    /// 会当成系统给出的税务判定。而系统<b>不做税法判断</b>（ADR-005）——
    /// 那一列只是「不含税额 × 用户填的商用比例」的算术结果，用户填几就是几。
    /// </para>
    /// <para>
    /// 把这件事说清楚，比多导出一个 sheet 重要得多。
    /// </para>
    /// </summary>
    private static void WriteCoverSheet(
        XLWorkbook wb, string financialYear, FinancialYearSummary summary,
        List<Row> rows, IReadOnlyList<Row> unassigned)
    {
        var ws = wb.Worksheets.Add("00-说明");
        var r = 1;

        ws.Cell(r, 1).Value = $"ES Software Pty Ltd — 支出/收入记录  {financialYear}";
        ws.Cell(r, 1).Style.Font.SetBold().Font.SetFontSize(14);
        r += 2;

        void Line(string label, string value = "")
        {
            ws.Cell(r, 1).Value = label;
            ws.Cell(r, 2).Value = value;
            r++;
        }

        Line("导出时间", DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        Line("财年", $"{financialYear}（澳洲财年 7月1日 – 次年6月30日）");
        Line("记账币种", "AUD");
        r++;

        ws.Cell(r, 1).Value = "请先读这一段";
        ws.Cell(r, 1).Style.Font.SetBold();
        r++;

        foreach (var note in Disclaimers)
        {
            ws.Cell(r, 1).Value = note;
            ws.Range(r, 1, r, 8).Merge().Style.Alignment.SetWrapText();
            ws.Row(r).Height = 30;
            r++;
        }

        r++;
        ws.Cell(r, 1).Value = "各表说明";
        ws.Cell(r, 1).Style.Font.SetBold();
        r++;

        foreach (var (sheet, desc) in SheetGuide)
        {
            ws.Cell(r, 1).Value = sheet;
            ws.Cell(r, 2).Value = desc;
            ws.Range(r, 2, r, 8).Merge().Style.Alignment.SetWrapText();
            r++;
        }

        r++;
        ws.Cell(r, 1).Value = "本财年概况";
        ws.Cell(r, 1).Style.Font.SetBold();
        r++;

        Line("已确认条目数", summary.EntryCount.ToString());
        Line("待确认条目数", rows.Count(x => IsPending(x)).ToString());
        Line("未归属财年（缺日期）", unassigned.Count == 0
            ? "无"
            : $"{unassigned.Count} 条，含税合计 {unassigned.Sum(x => x.Gross):N2} —— 见 03-待确认");

        if (summary.ForeignCurrency.Count > 0)
        {
            Line("⚠ 外币未换算",
                string.Join("；", summary.ForeignCurrency.Select(f =>
                    $"{f.Currency} {f.EntryCount} 条 合计 {f.GrossAmount:N2}")));
        }

        ws.Column(1).Width = 26;
        ws.Column(2).Width = 60;
    }

    private static readonly string[] Disclaimers =
    [
        "1. 本表是自行整理的记录，不是税务判定。系统只做票面信息抽取和按自定类目归类，"
            + "不判断任何一笔支出能否抵扣。",
        "2. 「可抵扣额」列 = 不含税额 × 商用比例。商用比例是我自己填的估计值，"
            + "需要您复核。GST 金额取自票面，未做抵扣资格判断。",
        "3. 「03-待确认」是我自己也不确定的条目，建议优先看这一页。"
            + "它表示「我不知道」，不是「我判定不能报」。",
        "4. 车辆与 Home Office 类支出没有配套的 logbook / 工时记录，"
            + "凭证完整性请您判断。",
    ];

    private static readonly (string Sheet, string Desc)[] SheetGuide =
    [
        ("01-可报明细", "已确认且我认为应计入报税的条目。含票据文件名，可对照原件。"),
        ("02-已排除", "已确认但不计入报税的条目，每行都带排除原因。"),
        ("03-待确认", "尚未确认、缺关键信息、或识别置信度低的条目。含缺日期而无法归入任何财年的条目。"),
        ("04-财年汇总", "按类目汇总，只统计 01 的口径。合计应与 01 的明细合计一致。"),
        ("05-GST汇总", "GST 收取侧与可抵扣侧合计（BAS 1A / 1B 口径的原始数字）。"),
    ];

    private static void WriteClaimableSheet(XLWorkbook wb, List<Row> rows)
    {
        var ws = wb.Worksheets.Add("01-可报明细");
        string[] headers =
        [
            "日期", "收/支", "商家", "ABN", "描述", "商业用途", "类目",
            "币种", "含税金额", "GST", "不含税", "商用%", "可抵扣额", "可申报GST",
            "付款方式", "Tax Invoice", "票据文件",
        ];
        WriteHeader(ws, headers);

        var r = 2;
        foreach (var x in rows.Where(IsConfirmed)
            .Where(x => x.Treatment == TaxTreatment.Include)
            .OrderBy(x => x.TxDate))
        {
            var c = 1;
            ws.Cell(r, c++).Value = x.TxDate?.ToString("yyyy-MM-dd") ?? "";
            ws.Cell(r, c++).Value = x.Direction == EntryDirection.Income ? "收入" : "支出";
            ws.Cell(r, c++).Value = x.Merchant;
            ws.Cell(r, c++).Value = x.Abn ?? "";
            ws.Cell(r, c++).Value = x.Description;
            ws.Cell(r, c++).Value = x.Purpose ?? "";
            ws.Cell(r, c++).Value = x.Category ?? "(未分类)";
            ws.Cell(r, c++).Value = x.Currency;
            Money(ws.Cell(r, c++), x.Gross);
            Money(ws.Cell(r, c++), x.Gst);
            Money(ws.Cell(r, c++), x.Net);
            ws.Cell(r, c).Value = x.BusinessUse / 100m;
            ws.Cell(r, c++).Style.NumberFormat.SetFormat("0%");
            // 逐行舍入到分：报税师自己 SUM 时不该拿到几分之一分钱
            Money(ws.Cell(r, c++), Domain.Money.ToCents(x.Net * x.BusinessUse / 100m));
            Money(ws.Cell(r, c++), Domain.Money.ToCents(x.Gst * x.BusinessUse / 100m));
            ws.Cell(r, c++).Value = PaidByLabel(x.PaidBy);
            ws.Cell(r, c++).Value = x.IsTaxInvoice switch
            {
                true => "是", false => "否", null => "不确定",
            };
            ws.Cell(r, c++).Value = x.Files;

            // 外币行整行标黄：金额未换算，不能直接相加
            if (!string.Equals(x.Currency, "AUD", StringComparison.OrdinalIgnoreCase))
            {
                ws.Range(r, 1, r, headers.Length).Style.Fill.SetBackgroundColor(XLColor.LightYellow);
            }

            r++;
        }

        AddTotalRow(ws, r, headers.Length, [9, 10, 11, 13, 14]);
        Finish(ws, headers.Length, r);
    }

    private static void WriteExcludedSheet(XLWorkbook wb, List<Row> rows)
    {
        var ws = wb.Worksheets.Add("02-已排除");
        string[] headers =
        [
            "日期", "商家", "描述", "商业用途", "类目", "排除原因",
            "币种", "含税金额", "GST", "付款方式", "票据文件",
        ];
        WriteHeader(ws, headers);

        var r = 2;
        foreach (var x in rows.Where(IsConfirmed)
            .Where(x => x.Treatment == TaxTreatment.Exclude)
            .OrderBy(x => x.TxDate))
        {
            var c = 1;
            ws.Cell(r, c++).Value = x.TxDate?.ToString("yyyy-MM-dd") ?? "";
            ws.Cell(r, c++).Value = x.Merchant;
            ws.Cell(r, c++).Value = x.Description;
            ws.Cell(r, c++).Value = x.Purpose ?? "";
            ws.Cell(r, c++).Value = x.Category ?? "(未分类)";
            // BR-07 保证这一列不会空。空了说明数据库约束被绕过了。
            ws.Cell(r, c++).Value = x.ExcludeReason ?? "⚠ 未填原因";
            ws.Cell(r, c++).Value = x.Currency;
            Money(ws.Cell(r, c++), x.Gross);
            Money(ws.Cell(r, c++), x.Gst);
            ws.Cell(r, c++).Value = PaidByLabel(x.PaidBy);
            ws.Cell(r, c++).Value = x.Files;
            r++;
        }

        AddTotalRow(ws, r, headers.Length, [8, 9]);
        Finish(ws, headers.Length, r);
    }

    private static void WritePendingSheet(
        XLWorkbook wb, List<Row> rows, IReadOnlyList<Row> unassigned)
    {
        var ws = wb.Worksheets.Add("03-待确认");
        string[] headers =
        [
            "日期", "商家", "描述", "类目", "币种", "含税金额", "GST",
            "为什么待确认", "置信度", "票据文件", "系统提示",
        ];
        WriteHeader(ws, headers);

        // 本财年的待确认 + 所有缺日期的（它们无法归入任何财年，
        // 若只按财年过滤会从每一份导出里同时消失）
        var items = rows.Where(IsPending).Concat(unassigned).ToList();

        var r = 2;
        foreach (var x in items.OrderBy(x => x.TxDate ?? DateOnly.MaxValue))
        {
            var c = 1;
            ws.Cell(r, c++).Value = x.TxDate?.ToString("yyyy-MM-dd") ?? "⚠ 缺日期";
            ws.Cell(r, c++).Value = x.Merchant;
            ws.Cell(r, c++).Value = x.Description;
            ws.Cell(r, c++).Value = x.Category ?? "(未分类)";
            ws.Cell(r, c++).Value = x.Currency;
            Money(ws.Cell(r, c++), x.Gross);
            Money(ws.Cell(r, c++), x.Gst);
            ws.Cell(r, c++).Value = string.Join("；", PendingReasons(x));
            ws.Cell(r, c).Value = x.Confidence ?? 0m;
            ws.Cell(r, c++).Style.NumberFormat.SetFormat("0.00");
            ws.Cell(r, c++).Value = x.Files;
            ws.Cell(r, c++).Value = x.Notes ?? "";
            ws.Cell(r, headers.Length).Style.Alignment.SetWrapText();
            r++;
        }

        Finish(ws, headers.Length, r);
        ws.Column(headers.Length).Width = 60;
    }

    private static IEnumerable<string> PendingReasons(Row x)
    {
        if (x.TxDate is null)
        {
            yield return "缺日期，无法归入财年";
        }

        if (x.Status == EntryStatus.PendingReview)
        {
            yield return "未确认";
        }

        if (x.NeedsInfo)
        {
            yield return "缺信息或需逐笔判断";
        }

        if (string.IsNullOrWhiteSpace(x.Purpose))
        {
            yield return "缺商业用途";
        }

        if (!string.Equals(x.Currency, "AUD", StringComparison.OrdinalIgnoreCase))
        {
            yield return $"{x.Currency} 未换算";
        }
    }

    private static void WriteCategorySummarySheet(
        XLWorkbook wb, string financialYear, FinancialYearSummary s)
    {
        var ws = wb.Worksheets.Add("04-财年汇总");
        ws.Cell(1, 1).Value = $"{financialYear} 按类目汇总（只统计 01-可报明细 的口径）";
        ws.Cell(1, 1).Style.Font.SetBold();

        string[] headers = ["类目", "笔数", "含税合计", "GST", "可抵扣额", "可申报GST"];
        WriteHeader(ws, headers, row: 3);

        var r = 4;
        foreach (var c in s.ByCategory)
        {
            ws.Cell(r, 1).Value = c.Category;
            ws.Cell(r, 2).Value = c.EntryCount;
            Money(ws.Cell(r, 3), c.GrossAmount);
            Money(ws.Cell(r, 4), c.GstAmount);
            Money(ws.Cell(r, 5), c.DeductibleAmount);
            Money(ws.Cell(r, 6), c.ClaimableGst);
            r++;
        }

        ws.Cell(r, 1).Value = "合计";
        ws.Cell(r, 1).Style.Font.SetBold();
        for (var col = 2; col <= headers.Length; col++)
        {
            ws.Cell(r, col).FormulaA1 = $"SUM({ws.Cell(4, col).Address}:{ws.Cell(r - 1, col).Address})";
            ws.Cell(r, col).Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin);
            if (col >= 3)
            {
                ws.Cell(r, col).Style.NumberFormat.SetFormat("#,##0.00");
            }
        }

        r += 2;
        ws.Cell(r, 1).Value = "口径核对";
        ws.Cell(r, 1).Style.Font.SetBold();
        r++;
        ws.Cell(r, 1).Value = "支出可抵扣额";
        Money(ws.Cell(r++, 3), s.ExpenseDeductible);
        ws.Cell(r, 1).Value = "收入不含税额";
        Money(ws.Cell(r++, 3), s.IncomeNet);
        ws.Cell(r, 1).Value = "已排除条目（不计入上方）";
        ws.Cell(r, 2).Value = s.ExcludedCount;
        Money(ws.Cell(r++, 3), s.ExcludedGross);

        ws.Columns(1, headers.Length).AdjustToContents();
    }

    private static void WriteGstSummarySheet(
        XLWorkbook wb, string financialYear, FinancialYearSummary s)
    {
        var ws = wb.Worksheets.Add("05-GST汇总");
        ws.Cell(1, 1).Value = $"{financialYear} GST 汇总";
        ws.Cell(1, 1).Style.Font.SetBold();
        ws.Cell(2, 1).Value = "以下是 BAS 1A / 1B 口径的原始数字。系统不做 GST 抵扣资格判断，"
            + "也不生成 BAS 申报。";
        ws.Range(2, 1, 2, 4).Merge().Style.Alignment.SetWrapText();

        var r = 4;
        void Row(string label, decimal value, bool bold = false)
        {
            ws.Cell(r, 1).Value = label;
            Money(ws.Cell(r, 2), value);
            if (bold)
            {
                ws.Cell(r, 1).Style.Font.SetBold();
                ws.Cell(r, 2).Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin);
            }

            r++;
        }

        Row("1A  销售侧收取的 GST", s.GstCollected);
        Row("1B  采购侧可抵扣的 GST", s.GstCreditable);
        Row("净额（正=应缴 / 负=应退）", s.GstNet, bold: true);

        r++;
        ws.Cell(r, 1).Value = "说明";
        ws.Cell(r, 1).Style.Font.SetBold();
        r++;
        foreach (var note in GstNotes)
        {
            ws.Cell(r, 1).Value = note;
            ws.Range(r, 1, r, 4).Merge().Style.Alignment.SetWrapText();
            ws.Row(r).Height = 28;
            r++;
        }

        if (s.ForeignCurrency.Count > 0)
        {
            r++;
            ws.Cell(r, 1).Value = "⚠ 以下外币条目金额未换算，未计入上方合计";
            ws.Cell(r, 1).Style.Font.SetBold().Font.SetFontColor(XLColor.DarkRed);
            r++;
            foreach (var f in s.ForeignCurrency)
            {
                ws.Cell(r, 1).Value = $"{f.Currency}（{f.EntryCount} 条）";
                Money(ws.Cell(r, 2), f.GrossAmount);
                r++;
            }
        }

        ws.Column(1).Width = 36;
        ws.Column(2).Width = 16;
    }

    private static readonly string[] GstNotes =
    [
        "GST 金额取自票面，不是用「含税额 ÷ 11」反推的 —— 澳洲基本食品 GST-free 而饼干、"
            + "日用品含 GST，混合票据整票反推不成立。",
        "已按商用比例折算。商用比例是我自己填的估计值，需要您复核。",
        "罚款、政府规费等无 GST 的支出，GST 列为 0 属正常。",
    ];

    // ---------------------------------------------------------------- 工具

    private static bool IsConfirmed(Row x) =>
        x.Status is EntryStatus.Confirmed or EntryStatus.Locked;

    private static bool IsPending(Row x) =>
        x.Status == EntryStatus.PendingReview || x.NeedsInfo;

    private static void WriteHeader(IXLWorksheet ws, string[] headers, int row = 1)
    {
        for (var i = 0; i < headers.Length; i++)
        {
            ws.Cell(row, i + 1).Value = headers[i];
        }

        var range = ws.Range(row, 1, row, headers.Length);
        range.Style.Font.SetBold();
        range.Style.Fill.SetBackgroundColor(XLColor.LightGray);
        range.Style.Border.SetBottomBorder(XLBorderStyleValues.Thin);
    }

    private static void Money(IXLCell cell, decimal value)
    {
        // 所有写入 Excel 的金额都过一遍分币舍入。
        // 显示格式 "#,##0.00" 只影响观感，底层值必须本身就是合法的分币金额。
        cell.Value = Domain.Money.ToCents(value);
        cell.Style.NumberFormat.SetFormat("#,##0.00");
    }

    private static void AddTotalRow(IXLWorksheet ws, int row, int columnCount, int[] sumColumns)
    {
        if (row <= 2)
        {
            return;   // 没有数据行，不加合计
        }

        ws.Cell(row, 1).Value = "合计";
        ws.Cell(row, 1).Style.Font.SetBold();

        foreach (var col in sumColumns)
        {
            ws.Cell(row, col).FormulaA1 =
                $"SUM({ws.Cell(2, col).Address}:{ws.Cell(row - 1, col).Address})";
            ws.Cell(row, col).Style.Font.SetBold()
                .NumberFormat.SetFormat("#,##0.00");
            ws.Cell(row, col).Style.Border.SetTopBorder(XLBorderStyleValues.Thin);
        }
    }

    private static void Finish(IXLWorksheet ws, int columnCount, int lastRow)
    {
        // 冻结表头 + 自动筛选：报税师拿到手第一件事就是筛和排序
        ws.SheetView.FreezeRows(1);
        if (lastRow > 2)
        {
            ws.Range(1, 1, lastRow - 1, columnCount).SetAutoFilter();
        }

        ws.Columns(1, columnCount).AdjustToContents(minWidth: 8, maxWidth: 42);
    }

    private static string PaidByLabel(PaidBy p) => p switch
    {
        PaidBy.CompanyCard => "公司卡",
        PaidBy.PersonalCard => "个人卡代付",
        PaidBy.Cash => "现金",
        PaidBy.DirectDebit => "直接扣款",
        _ => "未记录",
    };

    private sealed record Row(
        DateOnly? TxDate, EntryDirection Direction, string Merchant, string? Abn,
        string Description, string? Purpose, string Currency,
        decimal Gross, decimal Gst, decimal Net, decimal BusinessUse,
        string? Category, PaidBy PaidBy, TaxTreatment Treatment, string? ExcludeReason,
        EntryStatus Status, decimal? Confidence, bool NeedsInfo, bool? IsTaxInvoice,
        string? Notes, string Files);
}
