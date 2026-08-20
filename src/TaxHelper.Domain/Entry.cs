namespace TaxHelper.Domain;

/// <summary>
/// 账本条目 —— 系统的核心实体。收入与支出共用此表，靠 <see cref="Direction"/> 区分。
/// <para>字段的业务语义见 docs/01-domain-model.md。</para>
/// </summary>
public class Entry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public EntryDirection Direction { get; set; } = EntryDirection.Expense;

    /// <summary>
    /// 交易发生日期。<b>不是</b>票据文件的创建日期，也不是录入日期。
    /// <para>旧记账本的日期格式混用（<c>2025.07.25</c> 与 <c>20260126</c>），
    /// 导入时需容错解析；无法确定的落 <see cref="NeedsInfo"/>。</para>
    /// </summary>
    public DateOnly? TxDate { get; set; }

    /// <summary>
    /// 财年标签（如 <c>2026-27</c>）。由 <c>AppDbContext.SaveChanges</c> 依据
    /// <see cref="TxDate"/> 自动回填，<b>不要手工赋值</b>。
    /// <para>持久化而非计算属性，是为了能在 SQL 里索引和分组。真相源是
    /// <see cref="AustralianFinancialYear.For"/>。BR-05。</para>
    /// </summary>
    public string? FinancialYear { get; set; }

    /// <summary>商家名（支出）或客户名（收入）。</summary>
    public string Merchant { get; set; } = string.Empty;

    /// <summary>
    /// 商家 ABN。用于 GST 抵扣凭证完整性检查（BR-03 校验位、BR-04 凭证门槛）。
    /// </summary>
    public string? MerchantAbn { get; set; }

    /// <summary>买了什么 / 收入来源。描述交易的<b>客观</b>内容。</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// <b>商业用途说明</b> —— 这个字段是整个系统里最重要的一个。
    /// <para>
    /// 它记录的是"为什么这笔支出与公司业务有关"，而这是报税时会计师会问的第一个问题，
    /// 也是 ATO 审计时的核心关注点。旧记账本的 18 行<b>全部缺失</b>这个信息。
    /// </para>
    /// <para>
    /// 关键：<b>AI 永远无法可靠推断这个字段</b>。一根 HDMI 线是给公司显示器还是给家里
    /// 电视，票面上没有任何信息。所以它的来源是用户在快速记账时打的那句话
    /// （<c>note</c> → <c>Purpose</c>），而不是模型的猜测。
    /// 这也是为什么快速记账页的备注输入框必须显著且默认聚焦。
    /// </para>
    /// </summary>
    public string? Purpose { get; set; }

    /// <summary>
    /// 含税总额，币种见 <see cref="Currency"/>。
    /// </summary>
    public decimal GrossAmount { get; set; }

    /// <summary>
    /// 金额的币种（ISO 代码），默认 <c>AUD</c>。
    /// <para>
    /// <b>为什么必须有这个字段</b>：实测遇到过一张 ARZOPA 的显示器发票，金额是
    /// <c>983.59 CNY</c>。没有币种字段的话，它会被当作 983.59 澳元记账 ——
    /// 按汇率算是两倍多的虚增抵扣额，而且<b>不会有任何报错</b>。
    /// </para>
    /// <para>
    /// 非 AUD 的条目由 BR-11 标记为需人工换算。系统<b>不自动取汇率</b>：
    /// 汇率的选取（交易日汇率 / ATO 年度平均汇率）本身有税务含义，是会计师的判断。
    /// </para>
    /// </summary>
    public string Currency { get; set; } = "AUD";

    /// <summary>
    /// GST 额。
    /// <para><b>不能假设等于 <c>GrossAmount / 11</c>。</b>澳洲基本食品 GST-free
    /// （牛奶、水果、面包）而饼干与日用品含 GST，所以超市收据是混合的，整票反推
    /// 数学上不成立。GST 应逐行从 <see cref="LineItem"/> 汇总。见 ADR-009 / BR-01。</para>
    /// </summary>
    public decimal GstAmount { get; set; }

    /// <summary>不含税额 = <see cref="GrossAmount"/> − <see cref="GstAmount"/>。</summary>
    public decimal NetAmount { get; set; }

    /// <summary>
    /// 票面是否出现 "Tax Invoice" 字样。
    /// <para>
    /// <b>为什么需要这个字段</b>：澳洲 GST 抵扣要求持有 tax invoice，金额较大时
    /// 尤其如此。BR-04 用它做凭证完整性提示。
    /// </para>
    /// <para>
    /// <b>为什么是可空的</b>：手工录入（无票据）时这个信息不存在，而
    /// <c>false</c> 会被误读成"确认不是 tax invoice"。<c>null</c> 表示"不知道"，
    /// 与"确认没有"是不同的事实，导出给会计师时含义不同。
    /// </para>
    /// <para>
    /// <b>系统只提示凭证是否完整，不判断能否抵扣</b>——后者属被排除的税法判断（ADR-005）。
    /// </para>
    /// </summary>
    public bool? IsTaxInvoice { get; set; }

    /// <summary>
    /// 商用比例（0–100），默认 100。
    /// <para><b>纯记录字段</b>：系统不判断这里该填几——那属于税法判断（ADR-005）。
    /// 由用户或会计师填。</para>
    /// </summary>
    public decimal BusinessUsePercent { get; set; } = 100m;

    public Guid? CategoryId { get; set; }
    public Category? Category { get; set; }

    /// <summary>谁付的钱。存在理由见 <see cref="Domain.PaidBy"/> 与 ADR-010。</summary>
    public PaidBy PaidBy { get; set; } = PaidBy.Unknown;

    /// <summary>是否计入报税口径。由用户决定，不由 AI 推断。</summary>
    public TaxTreatment TaxTreatment { get; set; } = TaxTreatment.Include;

    /// <summary>
    /// 排除原因。当 <see cref="TaxTreatment"/> 为 <see cref="TaxTreatment.Exclude"/>
    /// 时<b>必填</b>（BR-07）。
    /// <para>理由：导出的 <c>02-已排除</c> sheet 每行都要能告诉会计师"为什么排除"。
    /// 一个没有原因的排除项，对会计师等于一个新的疑问。</para>
    /// </summary>
    public Guid? ExcludeReasonId { get; set; }
    public ExcludeReason? ExcludeReason { get; set; }

    public EntryStatus Status { get; set; } = EntryStatus.PendingReview;

    /// <summary>AI 自评置信度 0–1。低于配置阈值的条目进复核清单。</summary>
    public decimal? AiConfidence { get; set; }

    /// <summary>
    /// 缺关键信息，需人工补录。命中条件见 BR-06，以及类目
    /// <see cref="CategoryTaxDefault.AskMe"/> 的情形。
    /// </summary>
    public bool NeedsInfo { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewedBy { get; set; }

    public string? Notes { get; set; }

    public ICollection<LineItem> LineItems { get; } = [];

    /// <summary>
    /// 关联票据。多对多——一条账可对多张票（invoice + 付款凭证），
    /// 一张票也可拆多条账（Amazon 一单含公司显示器 + 私人物品）。
    /// <b>旧 docx 做不到后者，这是刚需。</b>
    /// </summary>
    public ICollection<EntryDocument> Documents { get; } = [];

    /// <summary>
    /// 计入报税的可抵扣金额（不含 GST 部分按商用比例折算），<b>已舍入到分</b>。
    /// <para>计算属性，不持久化——避免与源字段漂移。</para>
    /// <para>
    /// <b>为什么必须在这里就舍入</b>：这个值会进交给报税师的 Excel。
    /// 不舍入的话单元格<b>显示</b> 696.55 而底层是 696.546 —— 报税师自己 SUM
    /// 或复制数值时拿到的是几分之一分钱，且合计可能与逐行显示值相加差一分。
    /// 显示舍入 ≠ 数值舍入，对交出去的财务文档这个区别是实质的。
    /// </para>
    /// </summary>
    public decimal DeductibleAmount =>
        TaxTreatment == TaxTreatment.Exclude
            ? 0m
            : Money.ToCents(NetAmount * BusinessUsePercent / 100m);

    /// <summary>可申报的 GST 额（按商用比例折算），<b>已舍入到分</b>。</summary>
    public decimal ClaimableGst =>
        TaxTreatment == TaxTreatment.Exclude
            ? 0m
            : Money.ToCents(GstAmount * BusinessUsePercent / 100m);
}
