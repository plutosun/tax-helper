namespace TaxHelper.Domain;

/// <summary>
/// 记账类目。<b>由用户通过 UI 完整维护</b>（增 / 改 / 停用 / 批量改归）。
/// <para>
/// 关键设计（ADR-008）：prompt 里写 <c>{{CATEGORIES}}</c> 占位符，运行时从这张表渲染注入。
/// 所以<b>加类目不需要改 prompt 文本</b>——否则"可维护"不成立，两处不同步是必然的。
/// </para>
/// </summary>
public class Category
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>中文名，UI 显示用。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>英文名。导出给会计师的 Excel 用，也帮助模型理解语义。</summary>
    public string NameEn { get; set; } = string.Empty;

    /// <summary>
    /// <b>喂给模型的归类依据 —— 这是本表真正起作用的字段。</b>
    /// <para>
    /// 它不是给人看的备注，而是告诉模型"什么情况下该选这个类目"。
    /// 渲染进 prompt 的格式是 <c>- 中文名 (EnglishName): 这里的描述</c>。
    /// </para>
    /// <para>
    /// 因此 UI 上必须做成<b>显眼的必填项</b>，而不是可折叠的可选备注。
    /// 描述写得含糊，归类准确率就跟着降——这是用户能直接控制的调优杠杆。
    /// </para>
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>辅助关键词，逗号分隔。用于商家/描述的粗匹配，以及给模型额外线索。</summary>
    public string? Keywords { get; set; }

    /// <summary>适用方向。避免在支出录入界面看到"收入"类目。</summary>
    public CategoryScope Scope { get; set; } = CategoryScope.Expense;

    /// <summary>
    /// 该类目下新条目的默认报税处理。
    /// <para>这是 Exclude 三层机制的第一层：类目级默认 → 条目级可覆盖 → 导出物理隔离。
    /// 承担绝大部分重复决策，用户不必逐条点。</para>
    /// </summary>
    public CategoryTaxDefault DefaultTaxTreatment { get; set; } = CategoryTaxDefault.Include;

    /// <summary>
    /// 当 <see cref="DefaultTaxTreatment"/> 为 Exclude 时，默认套用的排除原因。
    /// </summary>
    public Guid? DefaultExcludeReasonId { get; set; }
    public ExcludeReason? DefaultExcludeReason { get; set; }

    public int SortOrder { get; set; }

    /// <summary>
    /// 软删除标记。
    /// <para><b>不提供硬删除。</b>硬删会让历史条目变孤儿，而历史条目是报过税的记录，
    /// 不能失去类目归属。UI 上"删除"操作实际执行的是：若该类目已有条目则阻止，
    /// 并提供「停用 + 批量改归到另一类目」。</para>
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>可选层级。v1 不做多级 UI，但结构留好。</summary>
    public Guid? ParentId { get; set; }
    public Category? Parent { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
