using TaxHelper.Domain;
using TaxHelper.Validation;

namespace TaxHelper.Tests.Unit;

/// <summary>
/// 数据质量校验器。用例尽量取自 <c>C:\pluto\报税2026-2027\ES</c> 下的真实票据，
/// 因为真实数据的形状比构造数据更能暴露问题。
/// </summary>
public sealed class EntryValidatorTests
{
    private static readonly ValidationOptions Options = new();
    private static readonly EntryValidator Validator = new(Options);

    private static Entry Base() => new()
    {
        Direction = EntryDirection.Expense,
        TxDate = new DateOnly(2026, 3, 28),
        Merchant = "Amazon AU",
        Description = "SanDisk 存储卡",
        Purpose = "研发测试机存储扩展",
        GrossAmount = 227.82m,
        GstAmount = 20.71m,
        NetAmount = 207.11m,
        MerchantAbn = "48 627 185 497",
        IsTaxInvoice = true,
        TaxTreatment = TaxTreatment.Include,
    };

    private static IReadOnlyList<ValidationIssue> Run(Entry e) => Validator.Validate(e);

    private static ValidationIssue? Find(IReadOnlyList<ValidationIssue> issues, string rule) =>
        issues.FirstOrDefault(i => i.RuleCode == rule);

    // ---------------------------------------------------------------- BR-07

    [Fact(DisplayName = "BR-07 Exclude 无原因 → Error（唯一阻止保存的规则）")]
    [Trait("Rule", "BR-07")]
    public void Exclude_WithoutReason_IsError()
    {
        var e = Base();
        e.TaxTreatment = TaxTreatment.Exclude;
        e.ExcludeReasonId = null;

        var issue = Find(Run(e), "BR-07");

        Assert.NotNull(issue);
        Assert.Equal(ValidationSeverity.Error, issue.Severity);
    }

    [Fact(DisplayName = "BR-07 Exclude 有原因 → 通过")]
    [Trait("Rule", "BR-07")]
    public void Exclude_WithReason_Passes()
    {
        var e = Base();
        e.TaxTreatment = TaxTreatment.Exclude;
        e.ExcludeReasonId = Guid.CreateVersion7();

        Assert.Null(Find(Run(e), "BR-07"));
    }

    [Fact(DisplayName = "Error 排在列表最前，方便调用方只看第一条就知道能不能存")]
    public void Issues_AreOrderedBySeverityDescending()
    {
        var e = Base();
        e.TaxTreatment = TaxTreatment.Exclude;   // BR-07 Error
        e.Purpose = null;                        // BR-06 Warning

        var issues = Run(e);

        Assert.True(issues.Count >= 2);
        Assert.Equal(ValidationSeverity.Error, issues[0].Severity);
    }

    // ---------------------------------------------------------------- BR-01

    [Fact(DisplayName = "BR-01 全部 taxable 明细 → 做整票 Gross/11 核对（加油小票实例）")]
    [Trait("Rule", "BR-01")]
    public void AllTaxableLines_WholeInvoiceCheckApplies()
    {
        // 真实票据 加油/2024-07-01.jpg：$64.14 / GST $5.83 / 单行 31.80L @ 2.017
        var e = new Entry
        {
            TxDate = new DateOnly(2024, 7, 1),
            Merchant = "Budget Petrol Petersham",
            Description = "P:2 PREMIUM 98",
            Purpose = "客户拜访行程用油",
            GrossAmount = 64.14m,
            GstAmount = 5.83m,
            NetAmount = 58.31m,
            MerchantAbn = "48627185497",
            IsTaxInvoice = true,
        };
        e.LineItems.Add(new LineItem
        {
            Description = "P:2 PREMIUM 98 31.80L @ 2.017",
            LineTotal = 64.14m,
            GstAmount = 5.83m,
            IsGstFree = false,
        });

        Assert.Empty(Run(e));   // 真实数据应当零问题
    }

    [Fact(DisplayName = "BR-01 全部 taxable 但 GST 偏离 Gross/11 → 告警")]
    [Trait("Rule", "BR-01")]
    public void AllTaxableLines_GstOffBy_Warns()
    {
        var e = Base();
        e.GrossAmount = 110.00m;
        e.GstAmount = 5.00m;      // 应为 10.00
        e.NetAmount = 105.00m;
        e.LineItems.Add(new LineItem { Description = "货品", LineTotal = 110.00m, GstAmount = 5.00m });

        var issue = Find(Run(e), "BR-01");

        Assert.NotNull(issue);
        Assert.Equal(ValidationSeverity.Warning, issue.Severity);
        Assert.Contains("10.00", issue.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "BR-01 含 GST-free 行的混合票据 → 绝不做 Gross/11 核对（超市收据）")]
    [Trait("Rule", "BR-01")]
    public void MixedGstReceipt_DoesNotTriggerWholeInvoiceCheck()
    {
        // 这是 ADR-009 的核心用例。若无条件用 Gross/11，这张票会被误报。
        // 牛奶 GST-free；饼干与卫生纸含 GST。
        var e = new Entry
        {
            TxDate = new DateOnly(2026, 5, 10),
            Merchant = "Woolworths",
            Description = "办公室消耗品与食品",
            Purpose = "办公室补给",
            GrossAmount = 30.00m,
            GstAmount = 1.00m,     // 只有 $11 的含税项产生 GST
            NetAmount = 29.00m,
        };
        e.LineItems.Add(new LineItem
        { Description = "牛奶 2L", LineTotal = 19.00m, GstAmount = 0m, IsGstFree = true });
        e.LineItems.Add(new LineItem
        { Description = "饼干", LineTotal = 5.50m, GstAmount = 0.50m, IsGstFree = false });
        e.LineItems.Add(new LineItem
        { Description = "卫生纸", LineTotal = 5.50m, GstAmount = 0.50m, IsGstFree = false });

        var issues = Run(e);

        // Gross/11 = $2.73，与实际 $1.00 差很多。若规则写错，这里会冒出 BR-01 告警。
        Assert.Null(Find(issues, "BR-01"));
        Assert.Null(Find(issues, "BR-02"));   // 19 + 5.5 + 5.5 = 30 ✓
    }

    [Fact(DisplayName = "BR-01 混合票据仍会核对「明细 GST 合计 == 条目 GST」")]
    [Trait("Rule", "BR-01")]
    public void MixedGstReceipt_StillChecksLineGstSum()
    {
        var e = Base();
        e.GrossAmount = 30.00m;
        e.GstAmount = 9.99m;        // 与明细合计 1.00 严重不符
        e.NetAmount = 20.01m;
        e.LineItems.Add(new LineItem
        { Description = "牛奶", LineTotal = 19.00m, GstAmount = 0m, IsGstFree = true });
        e.LineItems.Add(new LineItem
        { Description = "饼干", LineTotal = 11.00m, GstAmount = 1.00m, IsGstFree = false });

        var issue = Find(Run(e), "BR-01");

        Assert.NotNull(issue);
        Assert.Contains("明细 GST 合计", issue.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "BR-01 无明细行 → Info 而非告警（手工录入本就没有明细）")]
    [Trait("Rule", "BR-01")]
    public void NoLineItems_YieldsInfoNotWarning()
    {
        var issue = Find(Run(Base()), "BR-01");

        Assert.NotNull(issue);
        Assert.Equal(ValidationSeverity.Info, issue.Severity);
    }

    [Theory(DisplayName = "BR-01 容差内的舍入差异不告警")]
    [Trait("Rule", "BR-01")]
    [InlineData(5.83)]   // 恰好
    [InlineData(5.85)]   // +2 分，容差边界
    [InlineData(5.81)]   // -2 分
    public void RoundingWithinTolerance_DoesNotWarn(decimal gst)
    {
        var e = new Entry
        {
            TxDate = new DateOnly(2024, 7, 1),
            Merchant = "Budget Petrol",
            Description = "燃油",
            Purpose = "商务行程",
            GrossAmount = 64.14m,
            GstAmount = gst,
            NetAmount = 64.14m - gst,
            MerchantAbn = "48627185497",
            IsTaxInvoice = true,
        };
        e.LineItems.Add(new LineItem { Description = "燃油", LineTotal = 64.14m, GstAmount = gst });

        Assert.Null(Find(Run(e), "BR-01"));
    }

    [Fact(DisplayName = "BR-01 零 GST 的票据不误报 —— 罚单没有 GST 是正常的（真实数据回归）")]
    [Trait("Rule", "BR-01")]
    public void ZeroGstReceipt_DoesNotWarn()
    {
        // 真实数据：罚款/parking-20260617/fine.jpg，Revenue NSW，$235.00，GST $0。
        // 停车罚单不构成 taxable supply，本来就没有 GST。
        //
        // 早期版本把 IsGstFree == false 当成「确认含 GST」的正面证据，于是断言
        // GST 应为 235/11 = $21.36 并告警。但那个 false 只是模型没去区分时的默认值。
        // 这类误报会命中所有罚款、政府规费和 GST-free 商品 —— 而一个天天误报的
        // 检查，用户很快就学会无视它。
        var e = new Entry
        {
            TxDate = new DateOnly(2026, 6, 17),
            Merchant = "Revenue NSW",
            Description = "停车罚单",
            Purpose = "违停罚款",
            GrossAmount = 235.00m,
            GstAmount = 0m,
            NetAmount = 235.00m,
            IsTaxInvoice = false,
        };
        e.LineItems.Add(new LineItem
        { Description = "Parking penalty", LineTotal = 235.00m, GstAmount = 0m, IsGstFree = false });

        var issue = Find(Run(e), "BR-01");

        // 信号保留（可能确实漏抽了 GST），但不是 Warning
        Assert.NotNull(issue);
        Assert.Equal(ValidationSeverity.Info, issue.Severity);
        Assert.Contains("罚款、政府规费", issue.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "BR-01 有正面 GST 证据时仍然做整票核对（不要因为修误报而失去检查）")]
    [Trait("Rule", "BR-01")]
    public void NonZeroGstButWrong_StillWarns()
    {
        var e = Base();
        e.GrossAmount = 110.00m;
        e.GstAmount = 3.00m;      // 非零但明显不对（应为 10.00）
        e.NetAmount = 107.00m;
        e.LineItems.Add(new LineItem
        { Description = "货品", LineTotal = 110.00m, GstAmount = 3.00m, IsGstFree = false });

        var issue = Find(Run(e), "BR-01");

        Assert.NotNull(issue);
        Assert.Equal(ValidationSeverity.Warning, issue.Severity);
    }

    // ---------------------------------------------------------------- BR-02

    [Fact(DisplayName = "BR-02 明细合计与总额一致（mycar 换胎发票：1188+0+0+89=1277）")]
    [Trait("Rule", "BR-02")]
    public void RealMulitLineInvoice_TotalsReconcile()
    {
        var e = new Entry
        {
            TxDate = new DateOnly(2026, 6, 19),
            Merchant = "mycar Tyre & Auto",
            Description = "轮胎更换与四轮定位",
            Purpose = "公务用车轮胎更换",
            GrossAmount = 1277.00m,
            GstAmount = 116.09m,
            NetAmount = 1160.91m,
            IsTaxInvoice = true,
            MerchantAbn = null,        // 票面确实没有 ABN
        };
        e.LineItems.Add(new LineItem
        { Description = "22560R18 PIRELLI SCORPION", Qty = 4, UnitPrice = 297m, LineTotal = 1188.00m, GstAmount = 108.00m });
        e.LineItems.Add(new LineItem
        { Description = "TYRE SERVICE KIT-STD BALANCE", Qty = 4, LineTotal = 0m, GstAmount = 0m });
        e.LineItems.Add(new LineItem
        { Description = "SAVING 40% OFF PIRELLI", Qty = 4, LineTotal = 0m, GstAmount = 0m });
        e.LineItems.Add(new LineItem
        { Description = "WHEEL ALIGNMENT", Qty = 1, UnitPrice = 89m, LineTotal = 89.00m, GstAmount = 8.09m });

        var issues = Run(e);

        Assert.Null(Find(issues, "BR-02"));   // 明细合计 = 1277 ✓
        Assert.Null(Find(issues, "BR-01"));   // 全 taxable，1277/11 = 116.09 ✓

        // 但金额 $1277 且无 ABN → BR-04 应提示凭证可能不足
        var evidence = Find(issues, "BR-04");
        Assert.NotNull(evidence);
        Assert.Contains("无 ABN", evidence.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "BR-02 漏抽一行 → 告警")]
    [Trait("Rule", "BR-02")]
    public void MissingLineItem_Warns()
    {
        var e = Base();
        e.GrossAmount = 1277.00m;
        e.GstAmount = 116.09m;
        e.NetAmount = 1160.91m;
        e.LineItems.Add(new LineItem { Description = "轮胎", LineTotal = 1188.00m, GstAmount = 108.00m });
        // 漏了 $89 的四轮定位

        var issue = Find(Run(e), "BR-02");

        Assert.NotNull(issue);
        Assert.Contains("1,188.00", issue.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- BR-03

    [Fact(DisplayName = "BR-03 校验位不通过的 ABN → 告警（覆盖模型幻觉）")]
    [Trait("Rule", "BR-03")]
    public void InvalidAbn_Warns()
    {
        var e = Base();
        e.MerchantAbn = "12 345 678 901";   // 模型爱编的整齐数字

        Assert.NotNull(Find(Run(e), "BR-03"));
    }

    [Fact(DisplayName = "BR-03 未填 ABN 不算 BR-03 问题")]
    [Trait("Rule", "BR-03")]
    public void MissingAbn_IsNotAbnIssue()
    {
        var e = Base();
        e.MerchantAbn = null;
        e.GrossAmount = 50m;               // 低于门槛，避免触发 BR-04
        e.GstAmount = 4.55m;
        e.NetAmount = 45.45m;

        Assert.Null(Find(Run(e), "BR-03"));
    }

    // ---------------------------------------------------------------- BR-04

    [Fact(DisplayName = "BR-04 低于 $82.50 门槛不提示凭证问题")]
    [Trait("Rule", "BR-04")]
    public void BelowThreshold_NoEvidenceWarning()
    {
        var e = Base();
        e.GrossAmount = 82.49m;
        e.GstAmount = 7.50m;
        e.NetAmount = 74.99m;
        e.MerchantAbn = null;
        e.IsTaxInvoice = false;

        Assert.Null(Find(Run(e), "BR-04"));
    }

    [Fact(DisplayName = "BR-04 IsTaxInvoice 为 null（不知道）时不报警 —— 与「确认没有」是不同事实")]
    [Trait("Rule", "BR-04")]
    public void UnknownTaxInvoiceStatus_WithValidAbn_DoesNotWarn()
    {
        var e = Base();
        e.GrossAmount = 500m;
        e.GstAmount = 45.45m;
        e.NetAmount = 454.55m;
        e.IsTaxInvoice = null;   // 手工录入，没有票据

        Assert.Null(Find(Run(e), "BR-04"));
    }

    [Fact(DisplayName = "BR-04 措辞只说「请会计师确认」，不下能否抵扣的结论（ADR-005）")]
    [Trait("Rule", "BR-04")]
    public void EvidenceWarning_DoesNotClaimDeductibility()
    {
        var e = Base();
        e.GrossAmount = 500m;
        e.GstAmount = 45.45m;
        e.NetAmount = 454.55m;
        e.MerchantAbn = null;

        var issue = Find(Run(e), "BR-04");

        Assert.NotNull(issue);
        Assert.Contains("请会计师确认", issue.Message, StringComparison.Ordinal);
        // 系统不做税法判断，措辞不得出现结论性表述
        Assert.DoesNotContain("不能抵扣", issue.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("不可抵扣", issue.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "BR-04 只作用于支出，收入不查凭证门槛")]
    [Trait("Rule", "BR-04")]
    public void IncomeDirection_SkipsEvidenceCheck()
    {
        var e = Base();
        e.Direction = EntryDirection.Income;
        e.GrossAmount = 5000m;
        e.GstAmount = 454.55m;
        e.NetAmount = 4545.45m;
        e.MerchantAbn = null;

        Assert.Null(Find(Run(e), "BR-04"));
    }

    // ---------------------------------------------------------------- BR-06

    [Fact(DisplayName = "BR-06 缺 Purpose → 告警，且措辞说明只能由人补")]
    [Trait("Rule", "BR-06")]
    public void MissingPurpose_Warns()
    {
        var e = Base();
        e.Purpose = "   ";

        var issue = Find(Run(e), "BR-06");

        Assert.NotNull(issue);
        Assert.Equal(nameof(Entry.Purpose), issue.Field);
    }

    [Fact(DisplayName = "BR-06 旧记账本导入场景：无金额无描述 → 多条告警")]
    [Trait("Rule", "BR-06")]
    public void LegacyImportWithMissingFields_YieldsMultipleWarnings()
    {
        // 对应 记账本.docx 里 "2025.09.17 Icare worker insurance"（无金额）
        var e = new Entry
        {
            TxDate = new DateOnly(2025, 9, 17),
            Merchant = "icare",
            Description = "Icare worker insurance",
            GrossAmount = 0m,
        };

        var br06 = Run(e).Where(i => i.RuleCode == "BR-06").ToList();

        Assert.Contains(br06, i => i.Field == nameof(Entry.GrossAmount));
        Assert.Contains(br06, i => i.Field == nameof(Entry.Purpose));
    }

    // ---------------------------------------------------------------- BR-10

    [Fact(DisplayName = "BR-10 Net ≠ Gross − GST → 告警（该值直接进报给会计师的数字）")]
    [Trait("Rule", "BR-10")]
    public void NetAmountMismatch_Warns()
    {
        var e = Base();
        e.NetAmount = 200.00m;   // 应为 227.82 − 20.71 = 207.11

        Assert.NotNull(Find(Run(e), "BR-10"));
    }

    // ---------------------------------------------------------------- BR-11

    [Fact(DisplayName = "BR-11 非 AUD 币种 → 告警（真实数据：ARZOPA 显示器 983.59 CNY）")]
    [Trait("Rule", "BR-11")]
    public void ForeignCurrency_Warns()
    {
        // 真实票据 其他/20260512-ext-screen.pdf：ARZOPA Official Store，983.59 CNY。
        // 没有这条检查，它会被当作 983.59 澳元入账 —— 按汇率算是两倍多的虚增
        // 抵扣额，而且没有任何报错。这类错误在汇总时完全看不出来。
        var e = Base();
        e.Merchant = "ARZOPA Official Store";
        e.Currency = "CNY";
        e.GrossAmount = 983.59m;
        e.GstAmount = 89.42m;
        e.NetAmount = 894.17m;

        var issue = Find(Run(e), "BR-11");

        Assert.NotNull(issue);
        Assert.Equal(ValidationSeverity.Warning, issue.Severity);
        Assert.Contains("CNY", issue.Message, StringComparison.Ordinal);
        // 系统不自己换算 —— 汇率选取有税务含义，属会计师判断
        Assert.Contains("与会计师确认", issue.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "BR-11 AUD 与空币种不告警")]
    [Trait("Rule", "BR-11")]
    [InlineData("AUD")]
    [InlineData("aud")]
    [InlineData("")]
    public void AudOrBlank_DoesNotWarn(string currency)
    {
        var e = Base();
        e.Currency = currency;

        Assert.Null(Find(Run(e), "BR-11"));
    }

    [Fact(DisplayName = "干净的真实条目零问题")]
    public void CleanRealEntry_HasNoIssuesBeyondInfo()
    {
        var issues = Run(Base());

        // 唯一允许的是「无明细行，GST 无法交叉校验」这条 Info
        Assert.All(issues, i => Assert.Equal(ValidationSeverity.Info, i.Severity));
    }
}
