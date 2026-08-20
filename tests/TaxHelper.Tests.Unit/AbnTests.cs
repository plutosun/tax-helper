using TaxHelper.Validation;

namespace TaxHelper.Tests.Unit;

/// <summary>BR-03：ABN 校验位（ATO 公布的确定性算法）。</summary>
public sealed class AbnTests
{
    [Theory(DisplayName = "BR-03 合法 ABN 通过校验，含票面常见的空格写法")]
    [Trait("Rule", "BR-03")]
    // 真实票据：Budget Petrol Petersham / Petreleo Pty Ltd
    [InlineData("48 627 185 497")]
    [InlineData("48627185497")]
    [InlineData("ABN: 48 627 185 497")]
    // ATO 文档示例
    [InlineData("51 824 753 556")]
    public void IsValid_AcceptsRealAbns(string abn) => Assert.True(Abn.IsValid(abn));

    [Theory(DisplayName = "BR-03 校验位不通过的被拒绝")]
    [Trait("Rule", "BR-03")]
    // 末位改动 —— 模拟 OCR 把 7 读成 8
    [InlineData("48 627 185 498")]
    // 中间一位改动
    [InlineData("48 627 185 397")]
    // 位数不足 / 过多
    [InlineData("4862718549")]
    [InlineData("486271854970")]
    // 模型凭空编造的整齐数字：这是缺 ABN 票据上的真实风险
    [InlineData("12 345 678 901")]
    [InlineData("11111111111")]
    [InlineData("00000000000")]
    public void IsValid_RejectsInvalidAbns(string abn) => Assert.False(Abn.IsValid(abn));

    [Theory(DisplayName = "BR-03 空值不算合法（但也不该被当作错误，由调用方决定）")]
    [Trait("Rule", "BR-03")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("N/A")]
    public void IsValid_RejectsBlank(string? abn) => Assert.False(Abn.IsValid(abn));

    [Theory(DisplayName = "Normalize 去掉票面的空格与前缀，只留数字")]
    [InlineData("48 627 185 497", "48627185497")]
    [InlineData("ABN: 48-627-185-497", "48627185497")]
    [InlineData("no digits here", null)]
    [InlineData(null, null)]
    public void Normalize_StripsNonDigits(string? raw, string? expected) =>
        Assert.Equal(expected, Abn.Normalize(raw));
}
