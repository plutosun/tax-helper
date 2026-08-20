namespace TaxHelper.Domain;

/// <summary>
/// 明细行。<b>核心表，不是可选优化</b>（ADR-009）。
/// <para>
/// 两个场景使它成为必需：
/// </para>
/// <list type="number">
/// <item>
/// <b>混合 GST 收据</b>：澳洲基本食品 GST-free（牛奶、水果、面包），但饼干含 GST
/// （confectionery/biscuit goods 被排除在 GST-free 之外），日用品也含 GST。
/// 所以一张超市收据是混合的，<c>Gross / 11</c> 反推整票在数学上不成立。
/// GST 必须逐行取。
/// </item>
/// <item>
/// <b>一票多用途</b>：同一单里公司物品与私人物品分开归类。
/// </item>
/// </list>
/// </summary>
public class LineItem
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid EntryId { get; set; }
    public Entry? Entry { get; set; }

    public string Description { get; set; } = string.Empty;

    public decimal Qty { get; set; } = 1m;

    public decimal? UnitPrice { get; set; }

    public decimal LineTotal { get; set; }

    /// <summary>本行的 GST 额。GST-free 行为 0。</summary>
    public decimal GstAmount { get; set; }

    /// <summary>
    /// 本行是否 GST-free。
    /// <para>与 <c>GstAmount == 0</c> <b>不等价</b>：GST-free（如牛奶）和
    /// "含 GST 但金额恰好为 0"是不同状态，且 BR-01 的整票校验需要知道
    /// "是否全部明细均为 taxable"才能决定要不要做 <c>Gross/11</c> 核对。</para>
    /// </summary>
    public bool IsGstFree { get; set; }

    /// <summary>本行是否计入报税。允许一张票内部拆分。</summary>
    public TaxTreatment TaxTreatment { get; set; } = TaxTreatment.Include;

    /// <summary>行级类目覆盖。为空则沿用所属 <see cref="Entry"/> 的类目。</summary>
    public Guid? CategoryId { get; set; }
    public Category? Category { get; set; }

    public int SortOrder { get; set; }
}
