namespace TaxHelper.Validation;

/// <summary>
/// 澳洲商业代码（ABN）校验。
/// <para>
/// BR-03。这是<b>确定性算法</b>，由 ATO 公布，不涉及任何判断——正是不该交给 AI 的那类逻辑。
/// </para>
/// </summary>
public static class Abn
{
    // ATO 公布的加权系数
    private static readonly int[] Weights = [10, 1, 3, 5, 7, 9, 11, 13, 15, 17, 19];

    /// <summary>去掉空格和分隔符，只留数字。票面常写成 <c>48 627 185 497</c>。</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var digits = new string([.. raw.Where(char.IsAsciiDigit)]);
        return digits.Length is 0 ? null : digits;
    }

    /// <summary>
    /// BR-03：校验 ABN 是否合法。
    /// <para>
    /// 算法：首位减 1 → 各位乘以对应权重 → 求和 → 能被 89 整除即合法。
    /// </para>
    /// <para>
    /// <b>它能抓住什么</b>：OCR 把 8 读成 3、漏一位、多一位，以及模型凭空编一个
    /// 11 位数字。后者在缺 ABN 的票据上是真实风险。
    /// </para>
    /// <para>
    /// <b>它不能保证什么</b>：校验位通过不代表这个 ABN 真实存在或属于该商家。
    /// 那需要查 ABR 在线接口，v1 不做。
    /// </para>
    /// </summary>
    public static bool IsValid(string? raw)
    {
        var digits = Normalize(raw);
        if (digits is null || digits.Length != 11)
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < 11; i++)
        {
            var d = digits[i] - '0';
            if (i == 0)
            {
                d -= 1;
            }

            sum += d * Weights[i];
        }

        return sum % 89 == 0;
    }
}
