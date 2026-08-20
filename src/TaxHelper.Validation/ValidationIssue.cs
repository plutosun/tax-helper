namespace TaxHelper.Validation;

/// <summary>
/// 一条校验发现。
/// </summary>
/// <param name="RuleCode">
/// 业务规则编号，如 <c>BR-01</c>。三处对齐机制的一环：文档定义、代码引用、测试断言
/// 都用同一个编号，可以 grep 出孤儿规则。见 docs/README.md。
/// </param>
/// <param name="Severity">严重程度。</param>
/// <param name="Message">给用户看的中文说明。应当说清"发现了什么"和"该怎么办"。</param>
/// <param name="Field">相关字段名，便于前端定位到具体输入框。可空。</param>
public sealed record ValidationIssue(
    string RuleCode,
    ValidationSeverity Severity,
    string Message,
    string? Field = null);

/// <summary>
/// 校验严重程度。
/// <para>
/// <b>只有 <see cref="Error"/> 阻止保存。</b>其余都是提示——因为这个系统的定位是
/// 「整理数据交会计师」，不是「替用户做决定」。一张凭证不全的票据仍然应该能入账，
/// 只是要带着提示进「待确认」，而不是被拒之门外导致付款记录彻底丢失。
/// </para>
/// </summary>
public enum ValidationSeverity
{
    /// <summary>信息。数据不足以校验，非缺陷。</summary>
    Info = 0,

    /// <summary>警告。数据可疑或凭证可能不足，需人工看一眼，但可以保存。</summary>
    Warning = 1,

    /// <summary>错误。违反不变式，阻止保存。目前只有 BR-07。</summary>
    Error = 2,
}
