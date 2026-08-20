using TaxHelper.Domain;

namespace TaxHelper.Validation;

/// <summary>
/// BR-09：疑似重复条目探测。
/// <para>
/// 与 BR-08（内容哈希去重）分工不同，两者都需要：
/// </para>
/// <list type="bullet">
/// <item><b>BR-08</b> 抓的是<b>同一个文件</b>被传两次。存储层用 SHA-256 唯一索引硬保证。</item>
/// <item><b>BR-09</b> 抓的是<b>同一笔支出</b>被记两次 —— 比如先手工敲了一条，
///       后来又把票据照片传了一遍。文件不同，哈希不同，BR-08 抓不到。</item>
/// </list>
/// <para>
/// 这里只提供<b>纯判定逻辑</b>，候选集由调用方从数据库查（走
/// <c>ix_entry_duplicate_probe</c> 索引）。这样保持 Validation 项目零数据库依赖，
/// 逻辑可以完整单测。
/// </para>
/// </summary>
public sealed class DuplicateProbe(ValidationOptions options)
{
    private readonly ValidationOptions _options = options
        ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// 判断 <paramref name="candidate"/> 是否与 <paramref name="existing"/> 疑似同一笔。
    /// <para>
    /// 判据：金额完全相同 + 商家名规范化后相同 + 日期在配置窗口内（默认 ±3 天）。
    /// </para>
    /// <para>
    /// <b>为什么日期给窗口而不要求相同</b>：交易日与票据打印日、银行入账日可能差
    /// 一两天，同一笔支出在两个来源里的日期未必一致。窗口太窄会漏，太宽会把
    /// 加油这类高频同额支出误判成重复（每月固定加满一箱金额可能接近）。
    /// </para>
    /// <para>
    /// <b>为什么金额要求完全相同</b>：金额是这三项里最可靠的，给容差会大幅提高误判。
    /// </para>
    /// </summary>
    public bool IsProbableDuplicate(Entry candidate, Entry existing)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(existing);

        if (candidate.Id == existing.Id)
        {
            return false;
        }

        if (candidate.GrossAmount != existing.GrossAmount || candidate.GrossAmount == 0m)
        {
            return false;
        }

        if (!MerchantMatches(candidate.Merchant, existing.Merchant))
        {
            return false;
        }

        if (candidate.TxDate is not { } a || existing.TxDate is not { } b)
        {
            // 日期缺失时不下重复结论 —— 宁可漏报，也不要把两笔不同支出合并掉。
            return false;
        }

        return Math.Abs(a.DayNumber - b.DayNumber) <= _options.DuplicateDateWindowDays;
    }

    /// <summary>
    /// 商家名规范化比对：去空白、去标点、大小写不敏感。
    /// <para>
    /// 同一商家在不同票据上写法多变，实际见过的例子：
    /// <c>AMAZON AU</c> / <c>Amazon.com.au</c> / <c>AMZN Mktp AU</c>。
    /// 这个规范化能合并前两个，第三个合并不了 —— 那种情况靠 ABN 或人工判断。
    /// 这里不做模糊匹配（编辑距离之类），因为误合并两笔真实支出的代价
    /// 高于漏报一个重复。
    /// </para>
    /// </summary>
    private static bool MerchantMatches(string? a, string? b)
    {
        var na = Canonical(a);
        var nb = Canonical(b);
        return na.Length > 0 && na == nb;
    }

    private static string Canonical(string? s) =>
        string.IsNullOrWhiteSpace(s)
            ? string.Empty
            : new string([.. s.Where(char.IsLetterOrDigit)]).ToUpperInvariant();
}
