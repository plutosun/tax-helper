namespace TaxHelper.Validation;

/// <summary>
/// 校验阈值。从 <c>appsettings.json</c> 的 <c>Validation</c> 节绑定。
/// <para>做成配置而非常量，是因为这些数字有可能随规则变化（尤其是
/// <see cref="TaxInvoiceThresholdAud"/>），不该要求改代码重新部署。</para>
/// </summary>
public sealed class ValidationOptions
{
    public const string SectionName = "Validation";

    /// <summary>
    /// 金额比对容差（AUD）。默认 2 分。
    /// <para>存在理由：票面 GST 是逐项四舍五入后相加，与"总额 ÷ 11"可能差几分钱。
    /// 这是正常的舍入，不是错误。</para>
    /// </summary>
    public decimal GstRoundingToleranceAud { get; set; } = 0.02m;

    /// <summary>
    /// 需要 tax invoice 的金额门槛（AUD）。默认 82.50。
    /// </summary>
    public decimal TaxInvoiceThresholdAud { get; set; } = 82.50m;

    /// <summary>疑似重复的日期窗口（天）。默认 3。</summary>
    public int DuplicateDateWindowDays { get; set; } = 3;
}
