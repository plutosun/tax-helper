using TaxHelper.Domain;

namespace TaxHelper.Pipeline;

/// <summary>
/// 商家记忆规则匹配。纯逻辑，候选集由调用方查库 —— 保持可完整单测。
/// <para>
/// 两个收益：<b>归类稳定</b>（Amazon 不会这次归"硬件设备"下次归"其他"，
/// 模型的随机性在重复商家上被消掉）和<b>省一次推理</b>。
/// </para>
/// <para>
/// <b>这不是税法判断。</b>它只是"上次你把这家归到 X，这次也归 X"，
/// 决定权始终在用户 —— 用户改过一次，规则跟着更新。
/// </para>
/// </summary>
public static class MerchantRuleMatcher
{
    /// <summary>
    /// 在候选规则里找最匹配的一条。
    /// <para>
    /// <b>优先级：ABN 精确匹配 &gt; 名称包含匹配。</b>
    /// 理由：商家名在票面上写法多变（<c>AMAZON AU</c> / <c>Amazon.com.au</c> /
    /// <c>AMZN Mktp AU</c>），ABN 不变。ABN 是身份，名称只是标签。
    /// </para>
    /// <para>
    /// 名称匹配时选<b>模式最长</b>的一条：模式越长越具体。这样
    /// 「mycar Tyre &amp; Auto」会赢过「mycar」，避免宽泛规则盖住精确规则。
    /// </para>
    /// </summary>
    public static MerchantRule? FindBest(
        IEnumerable<MerchantRule> rules, string? merchant, string? abn)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var active = rules.Where(r => r.IsActive).ToList();
        var normalisedAbn = NormaliseAbn(abn);

        if (normalisedAbn is not null)
        {
            var byAbn = active.FirstOrDefault(r =>
                NormaliseAbn(r.MerchantAbn) == normalisedAbn);
            if (byAbn is not null)
            {
                return byAbn;
            }
        }

        if (string.IsNullOrWhiteSpace(merchant))
        {
            return null;
        }

        var haystack = Canonical(merchant);
        if (haystack.Length == 0)
        {
            return null;
        }

        return active
            .Where(r => !string.IsNullOrWhiteSpace(r.MerchantPattern))
            .Select(r => (Rule: r, Needle: Canonical(r.MerchantPattern!)))
            .Where(x => x.Needle.Length > 0
                     && haystack.Contains(x.Needle, StringComparison.Ordinal))
            // 模式越长越具体，优先
            .OrderByDescending(x => x.Needle.Length)
            .Select(x => x.Rule)
            .FirstOrDefault();
    }

    /// <summary>
    /// 规范化：只留字母数字并转大写。
    /// <para>
    /// 能合并 <c>Amazon.com.au</c> ↔ <c>AMAZON COM AU</c>。
    /// <b>不能</b>合并 <c>AMZN Mktp AU</c> —— 那种情况靠 ABN 或人工建规则。
    /// 这里不做模糊匹配（编辑距离之类）：错误套用一条规则会让归类默默变错，
    /// 而漏一次只是多点一下。
    /// </para>
    /// </summary>
    private static string Canonical(string s) =>
        new string([.. s.Where(char.IsLetterOrDigit)]).ToUpperInvariant();

    private static string? NormaliseAbn(string? abn)
    {
        if (string.IsNullOrWhiteSpace(abn))
        {
            return null;
        }

        var digits = new string([.. abn.Where(char.IsAsciiDigit)]);
        return digits.Length == 11 ? digits : null;
    }
}
