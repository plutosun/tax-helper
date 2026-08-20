using TaxHelper.Domain;

namespace TaxHelper.Tests.Unit;

/// <summary>
/// BR-05：澳洲财年推导。
/// <para>
/// 边界值是重点。财年归属错了，整条账会出现在错误的报税年度，而汇总时的表现
/// 是"钱不见了"——极难排查。
/// </para>
/// </summary>
public sealed class AustralianFinancialYearTests
{
    [Theory(DisplayName = "BR-05 财年边界：7/1 是新财年第一天，6/30 是上一财年最后一天")]
    [Trait("Rule", "BR-05")]
    // 边界：财年首尾各一天
    [InlineData("2026-07-01", "2026-27")]
    [InlineData("2026-06-30", "2025-26")]
    [InlineData("2025-07-01", "2025-26")]
    [InlineData("2025-06-30", "2024-25")]
    // 真实票据：加油小票 DATE/TIME 01/07/24 → FY2024-25 第一天
    [InlineData("2024-07-01", "2024-25")]
    // 真实票据：mycar 换胎 19/06/26 → FY2025-26 最后一个月
    [InlineData("2026-06-19", "2025-26")]
    // 若日期被误读成美式（1月7日），财年会落到 2023-24 —— 差一整年
    [InlineData("2024-01-07", "2023-24")]
    // 世纪末的两位年份格式
    [InlineData("2099-07-01", "2099-00")]
    [InlineData("2100-07-01", "2100-01")]
    public void For_ReturnsExpectedFinancialYear(string date, string expected) =>
        Assert.Equal(expected, AustralianFinancialYear.For(DateOnly.Parse(date, null)));

    [Fact(DisplayName = "BR-05 财年内每一天都归属同一财年")]
    [Trait("Rule", "BR-05")]
    public void For_IsStableAcrossEntireFinancialYear()
    {
        var start = new DateOnly(2026, 7, 1);
        var end = new DateOnly(2027, 6, 30);

        for (var d = start; d <= end; d = d.AddDays(1))
        {
            Assert.Equal("2026-27", AustralianFinancialYear.For(d));
        }

        // 紧邻的前后一天必须落到相邻财年
        Assert.Equal("2025-26", AustralianFinancialYear.For(start.AddDays(-1)));
        Assert.Equal("2027-28", AustralianFinancialYear.For(end.AddDays(1)));
    }

    [Theory(DisplayName = "BR-05 RangeOf 与 For 互为逆运算")]
    [Trait("Rule", "BR-05")]
    [InlineData("2024-25")]
    [InlineData("2025-26")]
    [InlineData("2026-27")]
    public void RangeOf_RoundTripsWithFor(string fy)
    {
        var (start, end) = AustralianFinancialYear.RangeOf(fy);

        Assert.Equal(fy, AustralianFinancialYear.For(start));
        Assert.Equal(fy, AustralianFinancialYear.For(end));
        Assert.Equal(7, start.Month);
        Assert.Equal(1, start.Day);
        Assert.Equal(6, end.Month);
        Assert.Equal(30, end.Day);
    }

    [Theory(DisplayName = "BR-05 格式非法的财年标签被拒绝")]
    [Trait("Rule", "BR-05")]
    [InlineData("2026")]
    [InlineData("26-27")]
    [InlineData("2026/27")]
    [InlineData("abcd-ef")]
    public void RangeOf_RejectsMalformedLabels(string bad) =>
        Assert.Throws<ArgumentException>(() => AustralianFinancialYear.RangeOf(bad));
}
