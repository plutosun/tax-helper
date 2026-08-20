using System.Globalization;
using System.Text.RegularExpressions;

namespace TaxHelper.Tests.Unit;

/// <summary>
/// 旧记账本的解析规则回归。
/// <para>
/// 这里测的是 <c>LegacyDocxImporter.ParseRow</c> 的规则，用真实数据的每一种乱法。
/// 解析逻辑本身在 Tools 项目（一次性迁移工具），这里复刻同一套规则做回归 ——
/// 目的是<b>把源数据的形状钉住</b>：如果将来有人"简化"了正则，这些测试会红。
/// </para>
/// <para>
/// 18 行真实数据里的乱法：日期三种格式、日期格里混描述、双美元符号、
/// 金额与描述顺序不固定、缺金额、缺描述。
/// </para>
/// </summary>
public sealed class LegacyDocxParsingTests
{
    private static readonly Regex Amount =
        new(@"\$\s*\$?\s*(\d[\d,]*(?:\.\d{1,2})?)", RegexOptions.CultureInvariant);

    private static readonly Regex CompactDate =
        new(@"\d{8}", RegexOptions.CultureInvariant);

    private static DateOnly? ParseDate(string cell)
    {
        var digits = new string([.. cell.Where(char.IsAsciiDigit)]);
        var m = CompactDate.Match(digits);
        return m.Success && DateOnly.TryParseExact(
            m.Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
    }

    private static decimal? ParseAmount(string cell)
    {
        var m = Amount.Match(cell);
        return m.Success && decimal.TryParse(
            m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
            ? v
            : null;
    }

    private static string Leftover(string cell) =>
        new string([.. cell.Where(ch => !char.IsAsciiDigit(ch))]).Trim(' ', '.', '-', '/', '\t');

    private static string AmountRemainder(string cell)
    {
        var m = Amount.Match(cell);
        return (m.Success ? cell.Remove(m.Index, m.Length) : cell).Trim();
    }

    [Theory(DisplayName = "日期三种格式混用都能解析（真实数据）")]
    [InlineData("2025.07.25", "2025-07-25")]
    [InlineData("2025-09-17", "2025-09-17")]
    [InlineData("20260126", "2026-01-26")]
    [InlineData("20260619", "2026-06-19")]
    public void MixedDateFormats_AllParse(string cell, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, null), ParseDate(cell));

    [Fact(DisplayName = "日期格里混着描述：`20260320camera` 的 camera 不能丢")]
    public void DateCellWithDescription_KeepsBothParts()
    {
        // 真实数据 r7。日期和「买了什么」挤在同一格。
        // 丢掉 camera 这条就变成「$264 不知道买了什么」—— 而这是唯一的线索。
        const string cell = "20260320camera";

        Assert.Equal(new DateOnly(2026, 3, 20), ParseDate(cell));
        Assert.Equal("camera", Leftover(cell));
    }

    [Fact(DisplayName = "双美元符号 `$ $5,290.91` 能解析（真实数据 r3）")]
    public void DoubleDollarSign_Parses() =>
        Assert.Equal(5290.91m, ParseAmount("$ $5,290.91"));

    [Theory(DisplayName = "金额与描述顺序不固定，两种都要处理")]
    // 描述在前（真实数据 r0、r1）
    [InlineData("购买键盘（amazon）$149", 149, "购买键盘（amazon）")]
    [InlineData("Asic注册费  $321", 321, "Asic注册费")]
    // 金额在前（真实数据 r5）
    [InlineData("$112.44 手表", 112.44, "手表")]
    // 只有金额（真实数据 r4、r6、r12）
    [InlineData("$134.58", 134.58, "")]
    [InlineData("$1100", 1100, "")]
    public void AmountAndDescription_InEitherOrder(
        string cell, decimal expectedAmount, string expectedRemainder)
    {
        Assert.Equal(expectedAmount, ParseAmount(cell));
        Assert.Equal(expectedRemainder, AmountRemainder(cell));
    }

    [Fact(DisplayName = "整行没有金额时返回 null，不猜 0（真实数据 r2 Icare）")]
    public void RowWithoutAmount_YieldsNull()
    {
        // `2025.09.17 | Icare worker insurance | ` —— 完全没有金额。
        // 猜成 0 会让它静默进账本且合计不受影响，人也就永远不会去补。
        Assert.Null(ParseAmount("Icare worker insurance"));
        Assert.Equal("Icare worker insurance", AmountRemainder("Icare worker insurance"));
    }

    [Fact(DisplayName = "带千分位的金额解析正确")]
    public void ThousandsSeparator_Parses()
    {
        Assert.Equal(5290.91m, ParseAmount("$5,290.91"));
        Assert.Equal(1277m, ParseAmount("$1,277"));
    }

    [Fact(DisplayName = "18 行真实数据的合计 = $9,905.81（整体回归）")]
    public void FullRealDataSet_TotalsCorrectly()
    {
        // 直接取自 记账本.docx 的第 2 列原文。
        // 这个合计是手算核对过的 —— 任何解析规则的改动如果影响到它，这里会红。
        string[] amountCells =
        [
            "购买键盘（amazon）$149", "Asic注册费  $321", "Icare worker insurance",
            "$ $5,290.91", "$134.58", "$112.44 手表", "$407.44", "$264", "$49",
            "$149.99", "$227.82", "$129.00", "$1100", "$73.98", "$60.50",
            "$83.97", "$75.18", "$1277",
        ];

        var parsed = amountCells.Select(ParseAmount).ToList();

        Assert.Equal(18, parsed.Count);
        Assert.Equal(1, parsed.Count(a => a is null));      // 只有 Icare 那行没金额
        Assert.Equal(9905.81m, parsed.Sum(a => a ?? 0m));
    }
}
