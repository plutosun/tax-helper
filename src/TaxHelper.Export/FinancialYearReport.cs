using Microsoft.EntityFrameworkCore;
using TaxHelper.Data;
using TaxHelper.Domain;

namespace TaxHelper.Export;

/// <summary>
/// 按财年汇总。
/// <para>
/// <b>为什么汇总逻辑放在 Export 项目而不是 Api</b>：Excel 导出（<c>04-财年汇总</c>
/// / <c>05-GST汇总</c> 两个 sheet）和 API 的 JSON 汇总必须<b>用同一份聚合</b>。
/// 两处各写一遍的结果是它们迟早给出不同的数字，而那种 bug 只会在报税季被会计师
/// 发现 —— 那时候要靠翻原件去判断哪个对。
/// </para>
/// <para>
/// 口径定义见 docs/00-scope.md §5。
/// </para>
/// </summary>
public sealed class FinancialYearReport(AppDbContext db)
{
    /// <summary>
    /// 未归属财年的桶标签。
    /// <para>
    /// <b>这个桶必须存在。</b>没有 <c>TxDate</c> 的条目 <c>FinancialYear</c> 是 null，
    /// 它不属于任何财年。如果报表只按财年分组，这些条目会<b>静默消失</b> ——
    /// 而这正是 BR-05 警告的那种"汇总时表现为钱不见了"的错误。
    /// </para>
    /// <para>
    /// 实例：识别失败或票面日期读不出的票据。它们的金额可能是几百甚至几千澳元。
    /// </para>
    /// </summary>
    public const string Unassigned = "(未归属财年)";

    /// <summary>
    /// 列出所有财年及其条目数。<b>含未归属桶</b>，且未归属桶排在最前 ——
    /// 它是需要用户处理的异常，不该埋在列表末尾。
    /// </summary>
    public async Task<IReadOnlyList<FinancialYearBucket>> ListYearsAsync(CancellationToken ct = default)
    {
        var rows = await db.Entries
            .AsNoTracking()
            .GroupBy(e => e.FinancialYear)
            .Select(g => new
            {
                FinancialYear = g.Key,
                Total = g.Count(),
                Pending = g.Count(e => e.Status == EntryStatus.PendingReview),
                NeedsInfo = g.Count(e => e.NeedsInfo),
                Locked = g.Count(e => e.Status == EntryStatus.Locked),
                GrossSum = g.Sum(e => e.GrossAmount),
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return [.. rows
            .Select(r => new FinancialYearBucket(
                r.FinancialYear ?? Unassigned,
                r.FinancialYear is null,
                r.Total, r.Pending, r.NeedsInfo, r.Locked, r.GrossSum))
            // 未归属排最前（需要处理的异常），其余按财年倒序（最近的在前）
            .OrderByDescending(b => b.IsUnassigned)
            .ThenByDescending(b => b.FinancialYear, StringComparer.Ordinal)];
    }

    /// <summary>
    /// 单个财年的完整汇总。
    /// </summary>
    /// <param name="financialYear">
    /// 财年标签如 <c>2026-27</c>；传 <see cref="Unassigned"/> 查未归属条目。
    /// </param>
    /// <param name="confirmedOnly">
    /// true 表示只统计 <c>Confirmed</c>/<c>Locked</c>（导出给会计师的口径）；
    /// false 表示包含 <c>PendingReview</c>（自己看进度的口径）。
    /// <para>
    /// <b>两个口径都要有，而且必须标清楚是哪个。</b>把待确认条目算进"可报总额"
    /// 会给出一个偏高且随时变动的数字；完全排除则看不出还有多少活没干。
    /// </para>
    /// </param>
    public async Task<FinancialYearSummary> SummariseAsync(
        string financialYear, bool confirmedOnly = true, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(financialYear);

        var isUnassigned = financialYear == Unassigned;

        var q = db.Entries.AsNoTracking()
            .Where(e => isUnassigned
                ? e.FinancialYear == null
                : e.FinancialYear == financialYear);

        if (confirmedOnly)
        {
            q = q.Where(e => e.Status == EntryStatus.Confirmed || e.Status == EntryStatus.Locked);
        }

        var entries = await q
            .Select(e => new
            {
                e.Direction,
                e.TaxTreatment,
                e.Status,
                e.NeedsInfo,
                e.Currency,
                e.GrossAmount,
                e.GstAmount,
                e.NetAmount,
                e.BusinessUsePercent,
                CategoryName = e.Category == null ? null : e.Category.Name,
                ExcludeReasonName = e.ExcludeReason == null ? null : e.ExcludeReason.Name,
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var included = entries.Where(e => e.TaxTreatment == TaxTreatment.Include).ToList();
        var excluded = entries.Where(e => e.TaxTreatment == TaxTreatment.Exclude).ToList();

        var byCategory = included
            .GroupBy(e => e.CategoryName ?? "(未分类)")
            .Select(g => new CategoryTotal(
                g.Key,
                g.Count(),
                g.Sum(e => e.GrossAmount),
                g.Sum(e => e.GstAmount),
                // 逐行舍入到分再求和 —— 见 Money.ToCents 的说明
                g.Sum(e => Money.ToCents(e.NetAmount * e.BusinessUsePercent / 100m)),
                g.Sum(e => Money.ToCents(e.GstAmount * e.BusinessUsePercent / 100m))))
            .OrderByDescending(c => c.DeductibleAmount)
            .ToList();

        var byExcludeReason = excluded
            .GroupBy(e => e.ExcludeReasonName ?? "(未填原因)")
            .Select(g => new ExcludeReasonTotal(g.Key, g.Count(), g.Sum(e => e.GrossAmount)))
            .OrderByDescending(r => r.GrossAmount)
            .ToList();

        // 非 AUD 条目单独点出来：它们的金额尚未换算，混进合计就是错的（BR-11）。
        var foreignCurrency = entries
            .Where(e => !string.Equals(e.Currency, "AUD", StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => e.Currency.ToUpperInvariant())
            .Select(g => new ForeignCurrencyTotal(g.Key, g.Count(), g.Sum(e => e.GrossAmount)))
            .ToList();

        return new FinancialYearSummary(
            FinancialYear: financialYear,
            IsUnassigned: isUnassigned,
            ConfirmedOnly: confirmedOnly,
            EntryCount: entries.Count,
            PendingCount: entries.Count(e => e.Status == EntryStatus.PendingReview),
            NeedsInfoCount: entries.Count(e => e.NeedsInfo),

            ExpenseDeductible: included
                .Where(e => e.Direction == EntryDirection.Expense)
                .Sum(e => Money.ToCents(e.NetAmount * e.BusinessUsePercent / 100m)),
            IncomeNet: included
                .Where(e => e.Direction == EntryDirection.Income)
                .Sum(e => e.NetAmount),

            GstCollected: included
                .Where(e => e.Direction == EntryDirection.Income)
                .Sum(e => Money.ToCents(e.GstAmount * e.BusinessUsePercent / 100m)),
            GstCreditable: included
                .Where(e => e.Direction == EntryDirection.Expense)
                .Sum(e => Money.ToCents(e.GstAmount * e.BusinessUsePercent / 100m)),

            ExcludedCount: excluded.Count,
            ExcludedGross: excluded.Sum(e => e.GrossAmount),

            ByCategory: byCategory,
            ByExcludeReason: byExcludeReason,
            ForeignCurrency: foreignCurrency);
    }
}

/// <param name="FinancialYear">财年标签，或 <see cref="FinancialYearReport.Unassigned"/>。</param>
/// <param name="IsUnassigned">是否为未归属桶 —— 前端应当高亮它，这是待处理的异常。</param>
public sealed record FinancialYearBucket(
    string FinancialYear,
    bool IsUnassigned,
    int EntryCount,
    int PendingCount,
    int NeedsInfoCount,
    int LockedCount,
    decimal GrossSum);

/// <summary>
/// 单财年汇总。
/// <para>
/// <b>关键不变式</b>：<see cref="ByCategory"/> 的 <c>DeductibleAmount</c> 之和
/// 必须等于 <see cref="ExpenseDeductible"/> 加上收入侧的部分。Step 10 的导出
/// 验收点就是核对这个 —— 不相等意味着口径漏了或重了。
/// </para>
/// </summary>
public sealed record FinancialYearSummary(
    string FinancialYear,
    bool IsUnassigned,
    bool ConfirmedOnly,
    int EntryCount,
    int PendingCount,
    int NeedsInfoCount,
    decimal ExpenseDeductible,
    decimal IncomeNet,
    /// <summary>BAS 1A：销售侧收取的 GST。</summary>
    decimal GstCollected,
    /// <summary>BAS 1B：采购侧可抵扣的 GST。</summary>
    decimal GstCreditable,
    int ExcludedCount,
    decimal ExcludedGross,
    IReadOnlyList<CategoryTotal> ByCategory,
    IReadOnlyList<ExcludeReasonTotal> ByExcludeReason,
    IReadOnlyList<ForeignCurrencyTotal> ForeignCurrency)
{
    /// <summary>BAS 净额 = 收取的 GST − 可抵扣的 GST。正数是应缴，负数是应退。</summary>
    public decimal GstNet => GstCollected - GstCreditable;
}

public sealed record CategoryTotal(
    string Category,
    int EntryCount,
    decimal GrossAmount,
    decimal GstAmount,
    decimal DeductibleAmount,
    decimal ClaimableGst);

public sealed record ExcludeReasonTotal(string Reason, int EntryCount, decimal GrossAmount);

/// <summary>
/// 非 AUD 条目。金额<b>尚未换算</b>，混进合计就是错的（BR-11）。
/// 报表把它单列出来，让人看到"这里有一笔没算进去的外币"。
/// </summary>
public sealed record ForeignCurrencyTotal(string Currency, int EntryCount, decimal GrossAmount);
