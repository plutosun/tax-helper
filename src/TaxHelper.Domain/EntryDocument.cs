namespace TaxHelper.Domain;

/// <summary>
/// 条目 ↔ 票据 的多对多关联。
/// <para>
/// 两个方向都是真实需求：
/// </para>
/// <list type="bullet">
/// <item><b>一条账多张票</b>：invoice + 付款凭证 + 银行记录。</item>
/// <item><b>一张票多条账</b>：Amazon 一单同时买了公司显示器和私人物品，
/// 需要拆成一条 Include 和一条 Exclude。<b>旧 docx 结构上做不到这个。</b></item>
/// </list>
/// </summary>
public class EntryDocument
{
    public Guid EntryId { get; set; }
    public Entry? Entry { get; set; }

    public Guid DocumentId { get; set; }
    public Document? Document { get; set; }

    /// <summary>该票据在此条目中的角色，如"发票"、"付款凭证"。可空。</summary>
    public string? Role { get; set; }

    public DateTimeOffset LinkedAt { get; set; } = DateTimeOffset.UtcNow;
}
