namespace TaxHelper.Domain;

/// <summary>
/// 金额舍入。
/// <para>
/// <b>规则：逐行舍入到分，再求和</b> —— 不是求和后再舍入。
/// </para>
/// <para>
/// 两种做法可能差几分钱，选前者的理由是<b>可核对性</b>：报税师看到的每一行
/// 都是一个真实的分币金额，且合计恰好等于各行相加。求和后舍入会出现
/// "逐行加起来不等于合计" 的情况，而那会让人怀疑整张表。
/// </para>
/// <para>
/// 用 <see cref="MidpointRounding.AwayFromZero"/> 而非 .NET 默认的银行家舍入：
/// 财务场景的惯例是 0.005 进位，且这也是人手算时的预期。
/// </para>
/// </summary>
public static class Money
{
    public static decimal ToCents(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
