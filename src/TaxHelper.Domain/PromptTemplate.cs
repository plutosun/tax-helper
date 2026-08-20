namespace TaxHelper.Domain;

/// <summary>
/// Prompt 模板，<b>由用户通过 UI 编辑</b>。
/// <para>
/// 两条铁律（ADR-007）：
/// </para>
/// <list type="number">
/// <item>
/// <b>编辑 = 新增版本行，永不覆盖。</b><see cref="ExtractionResult.PromptTemplateId"/>
/// 指向具体版本。没有版本历史就无法回答"这条账是哪版规则抽的"，无法回滚，
/// 更无法实现「试跑 diff」。
/// </item>
/// <item>
/// <b>输出的 JSON schema 不在这里，锁死在代码。</b>prompt 是"怎么问"，
/// schema 是"答案长什么样"。前者需要频繁调优，后者必须稳定——schema 若可编辑，
/// 一个笔误就让反序列化炸掉，且历史 <c>RawJson</c> 结构不一致、失去可比性。
/// </item>
/// </list>
/// </summary>
public class PromptTemplate
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>模板用途标识，如 <c>extraction</c>。同一 Key 下只能有一条 IsActive。</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>版本号，同 Key 内自增。</summary>
    public int Version { get; set; }

    /// <summary>
    /// 模板正文。支持的占位符由 <c>PromptRenderer</c> 注入，UI 上须列出可用清单：
    /// <c>{{CATEGORIES}}</c> / <c>{{COMPANY_PROFILE}}</c> / <c>{{TODAY}}</c> / <c>{{USER_NOTE}}</c>
    /// </summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>是否为当前生效版本。同 Key 唯一。</summary>
    public bool IsActive { get; set; }

    /// <summary>改动说明。写"为什么改"，不是"改了什么"——后者 diff 能看出来。</summary>
    public string? Note { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
