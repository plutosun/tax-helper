namespace TaxHelper.Domain;

/// <summary>
/// 排除原因查找表。<b>由用户通过 UI 维护</b>（可增删改）。
/// <para>
/// 存在理由：导出的 <c>02-已排除</c> sheet 每一行都必须能告诉会计师"为什么排除"。
/// 一个没有原因的排除项，对会计师来说等于一个新的疑问，反而增加工作量。
/// </para>
/// <para>
/// 预置项里最重要的是「待会计师确认」——它表达的是<b>"我不知道"</b>，
/// 而不是"我判定不能报"。这两类必须能被区分开，旧记账本把它们混在一起是隐性缺陷。
/// </para>
/// </summary>
public class ExcludeReason
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
