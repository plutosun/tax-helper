using TaxHelper.Domain;

namespace TaxHelper.Validation;

/// <summary>
/// 账本条目校验器。**纯 C#，零 AI 依赖，可完整单测。**
/// <para>
/// 这里只有<b>数据质量校验</b>，没有税法规则。区别很实际：
/// "GST 金额与明细行合计不一致" 是算术问题，答案唯一；
/// "这笔能不能抵扣" 是税法问题，被 ADR-005 排除在系统范围外。
/// </para>
/// <para>
/// 为什么这些逻辑不交给 AI：它们是确定性的。交给模型只会引入随机性
/// （同一张票两次校验结论不同）和成本，换不来任何东西。
/// </para>
/// </summary>
public sealed class EntryValidator(ValidationOptions options)
{
    private readonly ValidationOptions _options = options
        ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// 校验一个条目。返回的问题列表按严重程度降序。
    /// <para>调用方规则：存在 <see cref="ValidationSeverity.Error"/> 时不得保存。</para>
    /// </summary>
    public IReadOnlyList<ValidationIssue> Validate(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var issues = new List<ValidationIssue>();

        CheckExcludeReason(entry, issues);          // BR-07
        CheckRequiredFields(entry, issues);         // BR-06
        CheckAbn(entry, issues);                    // BR-03
        CheckLineItemTotals(entry, issues);         // BR-02
        CheckGst(entry, issues);                    // BR-01
        CheckTaxInvoiceEvidence(entry, issues);     // BR-04
        CheckNetAmount(entry, issues);              // BR-10

        return [.. issues.OrderByDescending(i => i.Severity)];
    }

    /// <summary>
    /// BR-07：<c>TaxTreatment = Exclude</c> 时必须有排除原因。
    /// <para>
    /// 唯一的 Error 级规则。理由：导出的「02-已排除」sheet 每行都要能告诉会计师
    /// 为什么排除。一个没有原因的排除项，对会计师等于一个新的疑问。
    /// </para>
    /// <para>存储层另有 check 约束 <c>ck_entry_exclude_requires_reason</c> 兜底
    /// （ADR-018）——这里负责给出友好提示，约束负责保证绕不过去。</para>
    /// </summary>
    private static void CheckExcludeReason(Entry entry, List<ValidationIssue> issues)
    {
        if (entry.TaxTreatment == TaxTreatment.Exclude && entry.ExcludeReasonId is null)
        {
            issues.Add(new ValidationIssue("BR-07", ValidationSeverity.Error,
                "标记为不计入报税时必须选择排除原因，否则会计师看到这条会不知道为什么排除。",
                nameof(Entry.ExcludeReasonId)));
        }
    }

    /// <summary>
    /// BR-06：缺关键信息 → 需人工补录。
    /// <para>
    /// <c>Purpose</c> 也在其中，而它是三项里唯一 AI 永远补不上的
    /// （票面没有任何线索说明这笔支出的商业用途）。
    /// </para>
    /// </summary>
    private static void CheckRequiredFields(Entry entry, List<ValidationIssue> issues)
    {
        if (entry.TxDate is null)
        {
            issues.Add(new ValidationIssue("BR-06", ValidationSeverity.Warning,
                "缺交易日期。日期决定财年归属，必须补上。", nameof(Entry.TxDate)));
        }

        if (entry.GrossAmount == 0m)
        {
            issues.Add(new ValidationIssue("BR-06", ValidationSeverity.Warning,
                "缺金额。", nameof(Entry.GrossAmount)));
        }

        if (string.IsNullOrWhiteSpace(entry.Purpose))
        {
            issues.Add(new ValidationIssue("BR-06", ValidationSeverity.Warning,
                "缺商业用途说明。这是报税时会计师会问的第一个问题，票面上查不到，只能由你补。",
                nameof(Entry.Purpose)));
        }

        if (string.IsNullOrWhiteSpace(entry.Merchant))
        {
            issues.Add(new ValidationIssue("BR-06", ValidationSeverity.Warning,
                "缺商家名称。", nameof(Entry.Merchant)));
        }
    }

    /// <summary>BR-03：ABN 校验位。填了就必须合法；没填不算问题。</summary>
    private static void CheckAbn(Entry entry, List<ValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(entry.MerchantAbn))
        {
            return;
        }

        if (!Abn.IsValid(entry.MerchantAbn))
        {
            issues.Add(new ValidationIssue("BR-03", ValidationSeverity.Warning,
                $"ABN「{entry.MerchantAbn}」校验位不通过，可能是识别错误或票面本无 ABN 而被误填。",
                nameof(Entry.MerchantAbn)));
        }
    }

    /// <summary>
    /// BR-02：明细行合计应等于含税总额。
    /// <para>抓的是"漏了一行"或"某行金额抽错"。已实测有效：mycar 那张票
    /// 1188 + 0 + 0 + 89 = 1277 与总额一致。</para>
    /// </summary>
    private void CheckLineItemTotals(Entry entry, List<ValidationIssue> issues)
    {
        if (entry.LineItems.Count == 0)
        {
            return;
        }

        var sum = entry.LineItems.Sum(l => l.LineTotal);
        var diff = Math.Abs(sum - entry.GrossAmount);
        if (diff > _options.GstRoundingToleranceAud)
        {
            issues.Add(new ValidationIssue("BR-02", ValidationSeverity.Warning,
                $"明细行合计 ${sum:N2} 与含税总额 ${entry.GrossAmount:N2} 相差 ${diff:N2}，"
                + "可能漏了一行或某行金额抽错。",
                nameof(Entry.GrossAmount)));
        }
    }

    /// <summary>
    /// BR-01：GST 校验 —— 本系统最容易写错的一条规则。
    /// <para>
    /// <b>关键：绝不能无条件用「总额 ÷ 11」反推整票 GST。</b>澳洲基本食品 GST-free
    /// （牛奶、水果、面包、肉类），而饼干（confectionery/biscuit goods）和日用品含 GST，
    /// 所以超市收据是混合的，整票反推在数学上就不成立——会在每张超市收据上误报。
    /// </para>
    /// <para>三种情形分别处理：</para>
    /// <list type="number">
    /// <item><b>有明细且全部 taxable</b> → 可以做整票 <c>Gross/11</c> 核对。</item>
    /// <item><b>有明细且含 GST-free 行</b> → <b>不做</b>整票核对，改为核对
    ///       "明细 GST 合计 == 条目 GST"。</item>
    /// <item><b>无明细</b> → 无法校验，出 Info。不当成错误：手工录入的条目本来就没有明细。</item>
    /// </list>
    /// 详见 docs/04-adr.md ADR-009。
    /// </summary>
    private void CheckGst(Entry entry, List<ValidationIssue> issues)
    {
        var tolerance = _options.GstRoundingToleranceAud;

        if (entry.LineItems.Count == 0)
        {
            if (entry.GstAmount != 0m || entry.GrossAmount != 0m)
            {
                issues.Add(new ValidationIssue("BR-01", ValidationSeverity.Info,
                    "无明细行，GST 金额无法交叉校验。", nameof(Entry.GstAmount)));
            }

            return;
        }

        var lineGstSum = entry.LineItems.Sum(l => l.GstAmount);
        var lineGstDiff = Math.Abs(lineGstSum - entry.GstAmount);
        if (lineGstDiff > tolerance)
        {
            issues.Add(new ValidationIssue("BR-01", ValidationSeverity.Warning,
                $"明细 GST 合计 ${lineGstSum:N2} 与条目 GST ${entry.GstAmount:N2} "
                + $"相差 ${lineGstDiff:N2}。",
                nameof(Entry.GstAmount)));
        }

        var hasGstFreeLine = entry.LineItems.Any(l => l.IsGstFree);
        if (hasGstFreeLine)
        {
            // 混合票据。整票 Gross/11 在此不适用 —— 这正是 ADR-009 的要点。
            return;
        }

        // 全部 taxable，才可以做整票核对
        var expected = decimal.Round(entry.GrossAmount / 11m, 2, MidpointRounding.AwayFromZero);
        var diff = Math.Abs(expected - entry.GstAmount);
        if (diff > tolerance)
        {
            issues.Add(new ValidationIssue("BR-01", ValidationSeverity.Warning,
                $"全部明细均为含 GST 项，GST 应约为 ${expected:N2}（总额 ÷ 11），"
                + $"实际 ${entry.GstAmount:N2}，相差 ${diff:N2}。请核对票面。",
                nameof(Entry.GstAmount)));
        }
    }

    /// <summary>
    /// BR-04：金额达到门槛但凭证可能不足。
    /// <para>
    /// <b>只提示凭证是否完整，不判断能否抵扣</b>——后者是税法判断（ADR-005）。
    /// 措辞上刻意说"请会计师确认"而不是"不能抵扣"。
    /// </para>
    /// <para>
    /// <c>IsTaxInvoice</c> 为 <c>null</c>（手工录入，不知道）时<b>不</b>报此项：
    /// "不知道"和"确认没有"是不同的事实，对前者报警是噪音。
    /// </para>
    /// </summary>
    private void CheckTaxInvoiceEvidence(Entry entry, List<ValidationIssue> issues)
    {
        if (entry.Direction != EntryDirection.Expense
            || entry.GrossAmount < _options.TaxInvoiceThresholdAud)
        {
            return;
        }

        var notTaxInvoice = entry.IsTaxInvoice == false;
        var noAbn = string.IsNullOrWhiteSpace(entry.MerchantAbn);

        if (notTaxInvoice || noAbn)
        {
            var what = (notTaxInvoice, noAbn) switch
            {
                (true, true) => "票面既非 tax invoice 也无 ABN",
                (true, false) => "票面非 tax invoice",
                _ => "票面无 ABN",
            };

            issues.Add(new ValidationIssue("BR-04", ValidationSeverity.Warning,
                $"金额 ${entry.GrossAmount:N2} 达到 ${_options.TaxInvoiceThresholdAud:N2} 门槛，"
                + $"但{what}，GST 抵扣凭证可能不足，请会计师确认。",
                nameof(Entry.MerchantAbn)));
        }
    }

    /// <summary>
    /// BR-10：不含税额应等于含税总额减 GST。
    /// <para>
    /// 这条是纯算术恒等式，但值得单独校验：<c>NetAmount</c> 参与
    /// <c>DeductibleAmount</c> 的计算，也就是最终报给会计师的数字。
    /// 三个金额字段互相独立赋值时，任何一处抽错都会让恒等式破裂。
    /// </para>
    /// </summary>
    private void CheckNetAmount(Entry entry, List<ValidationIssue> issues)
    {
        var expected = entry.GrossAmount - entry.GstAmount;
        var diff = Math.Abs(expected - entry.NetAmount);
        if (diff > _options.GstRoundingToleranceAud)
        {
            issues.Add(new ValidationIssue("BR-10", ValidationSeverity.Warning,
                $"不含税额应为 ${expected:N2}（含税 ${entry.GrossAmount:N2} − "
                + $"GST ${entry.GstAmount:N2}），实际 ${entry.NetAmount:N2}。",
                nameof(Entry.NetAmount)));
        }
    }
}
