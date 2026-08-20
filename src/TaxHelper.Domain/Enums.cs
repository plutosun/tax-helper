namespace TaxHelper.Domain;

/// <summary>收入还是支出。收入与支出共用 <see cref="Entry"/> 一张表，靠这个字段区分。</summary>
public enum EntryDirection
{
    Expense = 0,
    Income = 1,
}

/// <summary>
/// 这笔钱是谁付的。
/// <para>
/// 存在理由见 docs/04-adr.md ADR-010：历史上公私资金混用导致过一次人工清理返工
/// （<c>借款清洁\personal_company_transfer_review_detailed.csv</c>）。
/// 系统只<b>记录</b>付款主体，<b>不做</b> Div 7A 判断——那属于被排除的税法判断范畴。
/// </para>
/// </summary>
public enum PaidBy
{
    Unknown = 0,
    CompanyCard = 1,
    PersonalCard = 2,
    Cash = 3,
    DirectDebit = 4,
}

/// <summary>
/// 这条记录是否计入报税口径。<b>由用户决定，不由 AI 推断。</b>
/// <para>注意此枚举<b>没有</b> AskMe——AskMe 只是类目的默认值，
/// 表示"这类我每次要自己看一眼"，落到具体条目时必须二选一。
/// 对应的类目级枚举是 <see cref="CategoryTaxDefault"/>。</para>
/// </summary>
public enum TaxTreatment
{
    Include = 0,
    Exclude = 1,
}

/// <summary>
/// 类目级的默认报税处理。比 <see cref="TaxTreatment"/> 多一个 <see cref="AskMe"/>。
/// </summary>
public enum CategoryTaxDefault
{
    /// <summary>默认计入。如硬件设备、软件订阅。</summary>
    Include = 0,

    /// <summary>默认排除。如罚款、私人消费、税款支付、股东往来。</summary>
    Exclude = 1,

    /// <summary>
    /// 每次都要用户自己定。如车辆、Home Office、场地装修。
    /// <para>这<b>不是</b>系统在判断税法，而是用户告诉系统"这类我要亲自过一遍"。
    /// 命中时置 <c>Entry.NeedsInfo = true</c>，进导出的 <c>03-待确认</c> sheet。</para>
    /// </summary>
    AskMe = 2,
}

/// <summary>
/// 条目状态机：PendingReview →(确认/修改)→ Confirmed →(锁定财年)→ Locked
/// <para><b>排除项也是 Confirmed</b>——它入账、可查、可导出，只是不计入可报口径。
/// "已排除"是 <see cref="TaxTreatment"/> 的事，不是状态的事。这两个概念不能混。</para>
/// </summary>
public enum EntryStatus
{
    /// <summary>AI 抽取完成，等用户确认。<b>AI 永远不直接写入已确认账目。</b></summary>
    PendingReview = 0,

    /// <summary>用户已确认。进汇总与导出。</summary>
    Confirmed = 1,

    /// <summary>所属财年已锁定，不可编辑。防止报税后被误改。</summary>
    Locked = 2,
}

/// <summary>票据文件是怎么进系统的。用于排查问题和统计各入口使用情况。</summary>
public enum DocumentSourceKind
{
    Unknown = 0,

    /// <summary>快速记账页上传（主入口）。</summary>
    QuickEntry = 1,

    /// <summary><c>_inbox</c> 文件夹监听。</summary>
    Watcher = 2,

    /// <summary>Web 拖拽批量上传。</summary>
    WebUpload = 3,

    /// <summary>历史目录一次性扫描。</summary>
    HistoricalScan = 4,

    /// <summary>
    /// 从旧 <c>记账本.docx</c> 内嵌图片提取。
    /// <para>这 9 张图可能是对应支出的唯一凭证副本，导入时必须提取保存。</para>
    /// </summary>
    LegacyEmbedded = 5,
}

/// <summary>类目适用于哪个方向。避免在支出录入界面看到"收入"类目。</summary>
public enum CategoryScope
{
    Expense = 0,
    Income = 1,
    Both = 2,
}
