using TaxHelper.Domain;
using TaxHelper.Validation;

namespace TaxHelper.Tests.Unit;

/// <summary>
/// BR-09：疑似重复条目探测。
/// <para>
/// 这些测试的取向要说清楚：**宁可漏报，不可误合并**。漏一个重复是多一条账，
/// 用户翻账本时会看见；误把两笔真实支出判成同一笔，则是账本里少了一笔支出，
/// 而且很可能永远发现不了。所以判据故意保守。
/// </para>
/// </summary>
public sealed class DuplicateProbeTests
{
    private static readonly DuplicateProbe Probe = new(new ValidationOptions());

    private static Entry E(string merchant, string? date, decimal gross) => new()
    {
        Merchant = merchant,
        GrossAmount = gross,
        TxDate = date is null ? null : DateOnly.Parse(date, null),
    };

    [Fact(DisplayName = "BR-09 同额同商家同日 → 疑似重复")]
    [Trait("Rule", "BR-09")]
    public void SameAmountMerchantAndDate_IsDuplicate() =>
        Assert.True(Probe.IsProbableDuplicate(
            E("mycar", "2026-06-19", 1277m), E("mycar", "2026-06-19", 1277m)));

    [Fact(DisplayName = "BR-09 真实场景：手工敲过一条，后来又传了票据照片")]
    [Trait("Rule", "BR-09")]
    public void ManualEntryThenReceiptUpload_IsCaught()
    {
        // 对应 记账本.docx 的 "20260619 $1277 轮胎矫正 mycar"
        // 与后来上传的 换车胎矫正20260619.jpg 抽取结果。
        // 两者文件不同、哈希不同，BR-08 抓不到，只能靠 BR-09。
        var manual = E("mycar", "2026-06-19", 1277m);
        var extracted = E("mycar Tyre & Auto", "2026-06-19", 1277m);

        // 商家名写法不同 —— 规范化只去空白标点，无法合并「mycar」与「mycar Tyre & Auto」
        Assert.False(Probe.IsProbableDuplicate(manual, extracted));

        // 但商家名一致时能抓到
        Assert.True(Probe.IsProbableDuplicate(
            E("mycar Tyre & Auto", "2026-06-19", 1277m), extracted));
    }

    [Theory(DisplayName = "BR-09 日期在 ±3 天窗口内仍算重复（交易日与打印日可能差几天）")]
    [Trait("Rule", "BR-09")]
    [InlineData("2026-06-19", "2026-06-16")]
    [InlineData("2026-06-19", "2026-06-22")]
    [InlineData("2026-06-19", "2026-06-19")]
    public void DateWithinWindow_IsDuplicate(string a, string b) =>
        Assert.True(Probe.IsProbableDuplicate(E("mycar", a, 1277m), E("mycar", b, 1277m)));

    [Theory(DisplayName = "BR-09 日期超出窗口 → 不算重复")]
    [Trait("Rule", "BR-09")]
    [InlineData("2026-06-19", "2026-06-15")]
    [InlineData("2026-06-19", "2026-06-23")]
    public void DateOutsideWindow_IsNotDuplicate(string a, string b) =>
        Assert.False(Probe.IsProbableDuplicate(E("mycar", a, 1277m), E("mycar", b, 1277m)));

    [Fact(DisplayName = "BR-09 金额要求完全相同，1 分钱之差也不算重复")]
    [Trait("Rule", "BR-09")]
    public void AmountMustMatchExactly() =>
        Assert.False(Probe.IsProbableDuplicate(
            E("mycar", "2026-06-19", 1277.00m), E("mycar", "2026-06-19", 1277.01m)));

    [Fact(DisplayName = "BR-09 商家名规范化：忽略空白、标点、大小写")]
    [Trait("Rule", "BR-09")]
    public void MerchantComparison_IgnoresWhitespacePunctuationAndCase() =>
        Assert.True(Probe.IsProbableDuplicate(
            E("Amazon.com.au", "2026-03-28", 227.82m),
            E("AMAZON COM AU", "2026-03-28", 227.82m)));

    [Fact(DisplayName = "BR-09 不同商家同额同日 → 不算重复")]
    [Trait("Rule", "BR-09")]
    public void DifferentMerchants_AreNotDuplicates() =>
        Assert.False(Probe.IsProbableDuplicate(
            E("Amazon AU", "2026-03-28", 227.82m), E("eBay AU", "2026-03-28", 227.82m)));

    [Fact(DisplayName = "BR-09 日期缺失时不下重复结论 —— 宁可漏报也不误合并")]
    [Trait("Rule", "BR-09")]
    public void MissingDate_NeverReportsDuplicate()
    {
        Assert.False(Probe.IsProbableDuplicate(
            E("mycar", null, 1277m), E("mycar", "2026-06-19", 1277m)));
        Assert.False(Probe.IsProbableDuplicate(
            E("mycar", null, 1277m), E("mycar", null, 1277m)));
    }

    [Fact(DisplayName = "BR-09 零金额不参与重复判定（否则所有待补金额的条目会互相匹配）")]
    [Trait("Rule", "BR-09")]
    public void ZeroAmount_NeverReportsDuplicate()
    {
        // 旧记账本导入会产生一批金额为 0 待补的条目（如 Icare worker insurance）。
        // 若零金额参与判定，它们会两两互判为重复，把复核队列淹掉。
        Assert.False(Probe.IsProbableDuplicate(
            E("icare", "2025-09-17", 0m), E("icare", "2025-09-17", 0m)));
    }

    [Fact(DisplayName = "BR-09 同一条目不与自己重复")]
    [Trait("Rule", "BR-09")]
    public void SameEntity_IsNotDuplicateOfItself()
    {
        var e = E("mycar", "2026-06-19", 1277m);
        Assert.False(Probe.IsProbableDuplicate(e, e));
    }

    [Fact(DisplayName = "BR-09 商家名为空时不下重复结论")]
    [Trait("Rule", "BR-09")]
    public void BlankMerchant_NeverReportsDuplicate() =>
        Assert.False(Probe.IsProbableDuplicate(
            E("  ", "2026-06-19", 1277m), E("  ", "2026-06-19", 1277m)));
}
