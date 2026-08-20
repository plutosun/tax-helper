namespace TaxHelper.Domain;

/// <summary>
/// 澳洲财年推导。财年为 7 月 1 日 – 次年 6 月 30 日。
/// <para>
/// BR-05：财年是所有汇总和导出的分组键，必须由单一实现推导，且不得依赖机器 locale。
/// 因此这里只做纯整数运算，不碰 <c>DateTime.Parse</c> 或任何 culture 相关 API。
/// 解决方案层面另有 <c>InvariantGlobalization=true</c> 兜底。
/// </para>
/// <para>
/// 这个值持久化到 <see cref="Entry.FinancialYear"/> 以便索引和 SQL 分组，
/// 但真相源是这里的 C# 实现——由 <c>AppDbContext.SaveChanges</c> 统一回填，
/// 避免任何调用方忘记设置导致漂移。
/// </para>
/// </summary>
public static class AustralianFinancialYear
{
    /// <summary>财年起始月份（澳洲 7 月）。</summary>
    public const int StartMonth = 7;

    /// <summary>
    /// 返回形如 <c>2026-27</c> 的财年标签。
    /// </summary>
    /// <example>
    /// 2026-06-30 → "2025-26"（财年最后一天）<br/>
    /// 2026-07-01 → "2026-27"（新财年第一天）
    /// </example>
    public static string For(DateOnly date)
    {
        var startYear = date.Month >= StartMonth ? date.Year : date.Year - 1;
        var endYearShort = (startYear + 1) % 100;
        return $"{startYear}-{endYearShort:D2}";
    }

    /// <summary>返回指定财年标签对应的起止日期（含首含尾）。</summary>
    public static (DateOnly Start, DateOnly End) RangeOf(string financialYear)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(financialYear);

        var dash = financialYear.IndexOf('-', StringComparison.Ordinal);
        if (dash != 4 || !int.TryParse(financialYear.AsSpan(0, 4), out var startYear))
        {
            throw new ArgumentException(
                $"财年标签格式应为 'YYYY-YY'（如 2026-27），收到 '{financialYear}'。",
                nameof(financialYear));
        }

        return (new DateOnly(startYear, StartMonth, 1),
                new DateOnly(startYear + 1, StartMonth, 1).AddDays(-1));
    }
}
