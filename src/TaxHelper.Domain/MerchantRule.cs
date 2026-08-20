namespace TaxHelper.Domain;

/// <summary>
/// 商家记忆规则：同一商家第二次出现时，套用上次的归类。
/// <para>
/// 两个收益：
/// </para>
/// <list type="bullet">
/// <item><b>归类稳定</b>：Amazon 不会这次归"硬件设备"下次归"其他"。
/// 模型的随机性在重复商家上被消掉。</item>
/// <item><b>省钱</b>：命中后归类部分无需模型推理。Amazon、GoDaddy、加油站
/// 在历史票据里反复出现。</item>
/// </list>
/// <para>
/// 注意：这<b>不是</b>税法判断。它只是"上次你把这家归到 X，这次也归 X"，
/// 决定权始终在用户——用户改过一次，规则就跟着更新。
/// </para>
/// </summary>
public class MerchantRule
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>
    /// 商家名匹配模式（大小写不敏感的包含匹配）。
    /// 与 <see cref="MerchantAbn"/> 至少提供一个。
    /// </summary>
    public string? MerchantPattern { get; set; }

    /// <summary>ABN 精确匹配。比名称可靠——商家名在票面上写法多变，ABN 不变。</summary>
    public string? MerchantAbn { get; set; }

    public Guid? DefaultCategoryId { get; set; }
    public Category? DefaultCategory { get; set; }

    public TaxTreatment? DefaultTaxTreatment { get; set; }

    public Guid? DefaultExcludeReasonId { get; set; }
    public ExcludeReason? DefaultExcludeReason { get; set; }

    public decimal? DefaultBusinessUsePercent { get; set; }

    /// <summary>命中次数。用于 UI 排序和判断哪些规则真正在起作用。</summary>
    public int HitCount { get; set; }

    public DateTimeOffset? LastAppliedAt { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
