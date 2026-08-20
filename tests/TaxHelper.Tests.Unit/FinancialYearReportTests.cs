using Microsoft.EntityFrameworkCore;
using TaxHelper.Data;
using TaxHelper.Domain;
using TaxHelper.Export;

namespace TaxHelper.Tests.Unit;

/// <summary>
/// 财年汇总。
/// <para>
/// 这些测试守两件事：<b>不变式</b>（按类目之和 == 顶层合计，Step 10 的核心验收点）
/// 和<b>未归属桶</b>（没有日期的条目不能从报表里消失）。
/// </para>
/// <para>
/// 用 EF Core 的 in-memory 替代真实 Postgres：这里测的是聚合逻辑，不是 SQL 方言。
/// 真实数据库上的验证由端到端跑真实数据完成（见 CHANGELOG）。
/// </para>
/// </summary>
public sealed class FinancialYearReportTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly FinancialYearReport _report;
    private readonly Guid _catEquipment = Guid.CreateVersion7();
    private readonly Guid _catVehicle = Guid.CreateVersion7();
    private readonly Guid _catRevenue = Guid.CreateVersion7();
    private readonly Guid _catFines = Guid.CreateVersion7();
    private readonly Guid _reasonFine = Guid.CreateVersion7();

    public FinancialYearReportTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"fy-{Guid.CreateVersion7()}")
            .Options;
        _db = new AppDbContext(options);
        _report = new FinancialYearReport(_db);

        _db.ExcludeReasons.Add(new ExcludeReason { Id = _reasonFine, Name = "罚款类" });
        _db.Categories.AddRange(
            new Category { Id = _catEquipment, Name = "硬件设备", NameEn = "Equipment", Description = "x" },
            new Category { Id = _catVehicle, Name = "车辆", NameEn = "MotorVehicle", Description = "x" },
            new Category { Id = _catRevenue, Name = "收入", NameEn = "Revenue", Description = "x", Scope = CategoryScope.Income },
            new Category { Id = _catFines, Name = "罚款", NameEn = "Fines", Description = "x" });
        _db.SaveChanges();
    }

    private Entry Add(
        EntryDirection dir, string? date, string merchant, decimal gross, decimal gst,
        Guid? categoryId, EntryStatus status = EntryStatus.Confirmed,
        decimal businessUse = 100m, TaxTreatment treatment = TaxTreatment.Include,
        Guid? excludeReason = null, string currency = "AUD")
    {
        var e = new Entry
        {
            Direction = dir,
            TxDate = date is null ? null : DateOnly.Parse(date, null),
            Merchant = merchant,
            Description = merchant,
            Purpose = "测试",
            GrossAmount = gross,
            GstAmount = gst,
            NetAmount = gross - gst,
            Currency = currency,
            BusinessUsePercent = businessUse,
            CategoryId = categoryId,
            Status = status,
            TaxTreatment = treatment,
            ExcludeReasonId = excludeReason,
        };
        _db.Entries.Add(e);
        _db.SaveChanges();   // 触发 FinancialYear 回填（BR-05）
        return e;
    }

    [Fact(DisplayName = "BR-05 SaveChanges 自动回填财年，无日期则为 null")]
    [Trait("Rule", "BR-05")]
    public void SaveChanges_BackfillsFinancialYear()
    {
        var withDate = Add(EntryDirection.Expense, "2026-06-19", "mycar", 1277m, 116.09m, _catVehicle);
        var noDate = Add(EntryDirection.Expense, null, "ARZOPA", 983.59m, 89.42m, _catEquipment);

        Assert.Equal("2025-26", withDate.FinancialYear);
        Assert.Null(noDate.FinancialYear);
    }

    [Fact(DisplayName = "无日期的条目进「未归属财年」桶，不会从报表里消失")]
    public async Task EntriesWithoutDate_LandInUnassignedBucket()
    {
        // 这是 BR-05 警告的那种「汇总时钱不见了」的具体防线。
        // 识别失败或票面日期读不出的票据，金额可能是几百上千澳元。
        Add(EntryDirection.Expense, "2026-06-19", "mycar", 1277m, 116.09m, _catVehicle);
        Add(EntryDirection.Expense, null, "ARZOPA", 983.59m, 89.42m, _catEquipment);

        var buckets = await _report.ListYearsAsync();

        var unassigned = buckets.Single(b => b.IsUnassigned);
        Assert.Equal(FinancialYearReport.Unassigned, unassigned.FinancialYear);
        Assert.Equal(1, unassigned.EntryCount);
        Assert.Equal(983.59m, unassigned.GrossSum);

        // 未归属桶必须排最前 —— 它是待处理的异常，不该埋在列表末尾
        Assert.True(buckets[0].IsUnassigned);
    }

    [Fact(DisplayName = "关键不变式：按类目之和 == 顶层合计（Step 10 导出的核心验收点）")]
    public async Task CategoryTotals_ReconcileWithTopLevelTotals()
    {
        // 不相等意味着口径漏了或重了，而这类错误在报税后才会被会计师发现。
        Add(EntryDirection.Expense, "2026-03-28", "Amazon", 227.82m, 20.70m, _catEquipment);
        Add(EntryDirection.Expense, "2026-06-19", "mycar", 1277m, 116.09m, _catVehicle, businessUse: 60m);
        Add(EntryDirection.Income, "2026-05-30", "客户A", 11000m, 1000m, _catRevenue);
        Add(EntryDirection.Expense, "2026-06-17", "Revenue NSW", 235m, 0m, _catFines,
            treatment: TaxTreatment.Exclude, excludeReason: _reasonFine);

        var s = await _report.SummariseAsync("2025-26");

        var categoryDeductible = s.ByCategory.Sum(c => c.DeductibleAmount);
        var categoryGst = s.ByCategory.Sum(c => c.ClaimableGst);

        Assert.Equal(s.ExpenseDeductible + s.IncomeNet, categoryDeductible, precision: 2);
        Assert.Equal(s.GstCollected + s.GstCreditable, categoryGst, precision: 2);
    }

    [Fact(DisplayName = "商用比例穿透到可抵扣额与可申报 GST")]
    public async Task BusinessUsePercent_FlowsIntoDeductibleAndGst()
    {
        // mycar：$1277 含税，GST $116.09，商用 60%
        Add(EntryDirection.Expense, "2026-06-19", "mycar", 1277m, 116.09m, _catVehicle, businessUse: 60m);

        var s = await _report.SummariseAsync("2025-26");

        Assert.Equal(696.55m, s.ExpenseDeductible, precision: 2);   // 1160.91 × 0.6
        Assert.Equal(69.65m, s.GstCreditable, precision: 2);        // 116.09 × 0.6
    }

    [Fact(DisplayName = "排除项不进可抵扣合计，但按原因单独汇总（会计师要看到它们）")]
    public async Task ExcludedEntries_AreSeparatedNotDropped()
    {
        Add(EntryDirection.Expense, "2026-03-28", "Amazon", 227.82m, 20.70m, _catEquipment);
        Add(EntryDirection.Expense, "2026-06-17", "Revenue NSW", 235m, 0m, _catFines,
            treatment: TaxTreatment.Exclude, excludeReason: _reasonFine);

        var s = await _report.SummariseAsync("2025-26");

        // 罚款不进可抵扣额
        Assert.Equal(207.12m, s.ExpenseDeductible, precision: 2);
        Assert.DoesNotContain(s.ByCategory, c => c.Category == "罚款");

        // 但必须能被看到，且带原因
        Assert.Equal(1, s.ExcludedCount);
        Assert.Equal(235m, s.ExcludedGross);
        Assert.Equal("罚款类", s.ByExcludeReason.Single().Reason);
    }

    [Fact(DisplayName = "BR-11 外币条目在报表里被单列出来 —— 金额未换算，混进合计就是错的")]
    [Trait("Rule", "BR-11")]
    public async Task ForeignCurrencyEntries_AreCalledOutSeparately()
    {
        Add(EntryDirection.Expense, "2026-05-12", "ARZOPA", 983.59m, 89.42m, _catEquipment,
            currency: "CNY");

        var s = await _report.SummariseAsync("2025-26");

        var fx = s.ForeignCurrency.Single();
        Assert.Equal("CNY", fx.Currency);
        Assert.Equal(983.59m, fx.GrossAmount);
    }

    [Fact(DisplayName = "confirmedOnly 两个口径必须给出不同的数字，且都可查")]
    public async Task ConfirmedOnlyFlag_ChangesScope()
    {
        Add(EntryDirection.Expense, "2026-03-28", "已确认", 110m, 10m, _catEquipment);
        Add(EntryDirection.Expense, "2026-03-29", "待确认", 220m, 20m, _catEquipment,
            status: EntryStatus.PendingReview);

        var forAccountant = await _report.SummariseAsync("2025-26", confirmedOnly: true);
        var forProgress = await _report.SummariseAsync("2025-26", confirmedOnly: false);

        // 把待确认算进「可报总额」会给出一个偏高且随时变动的数字
        Assert.Equal(1, forAccountant.EntryCount);
        Assert.Equal(100m, forAccountant.ExpenseDeductible, precision: 2);

        Assert.Equal(2, forProgress.EntryCount);
        Assert.Equal(300m, forProgress.ExpenseDeductible, precision: 2);
        Assert.Equal(1, forProgress.PendingCount);
    }

    [Fact(DisplayName = "Locked 财年的条目仍计入交会计师的口径")]
    public async Task LockedEntries_CountTowardConfirmedScope()
    {
        // Locked 表示「已报税、不可改」，它当然算进那一年的数字
        Add(EntryDirection.Expense, "2024-07-01", "Budget Petrol", 64.14m, 5.83m, _catVehicle,
            status: EntryStatus.Locked);

        var s = await _report.SummariseAsync("2024-25");

        Assert.Equal(1, s.EntryCount);
        Assert.Equal(58.31m, s.ExpenseDeductible, precision: 2);
    }

    [Fact(DisplayName = "财年列表按财年倒序（最近的在前）")]
    public async Task Years_AreOrderedMostRecentFirst()
    {
        Add(EntryDirection.Expense, "2024-07-01", "a", 10m, 0m, _catEquipment);
        Add(EntryDirection.Expense, "2026-08-19", "b", 10m, 0m, _catEquipment);
        Add(EntryDirection.Expense, "2026-03-28", "c", 10m, 0m, _catEquipment);

        var years = (await _report.ListYearsAsync()).Select(b => b.FinancialYear).ToList();

        Assert.Equal(["2026-27", "2025-26", "2024-25"], years);
    }

    [Fact(DisplayName = "所有金额舍入到分 —— 交出去的财务文档里不能有几分之一分钱")]
    public async Task AllAmounts_AreRoundedToCents()
    {
        // mycar：1160.91 × 0.6 = 696.546 —— 不舍入的话单元格显示 696.55 而底层是
        // 696.546。报税师自己 SUM 或复制数值时拿到的是非法的分币金额，
        // 且合计可能与逐行显示值相加差一分。显示舍入 ≠ 数值舍入。
        Add(EntryDirection.Expense, "2026-06-19", "mycar", 1277m, 116.09m, _catVehicle, businessUse: 60m);
        Add(EntryDirection.Expense, "2026-03-28", "Amazon", 227.82m, 20.70m, _catEquipment, businessUse: 33m);

        var s = await _report.SummariseAsync("2025-26");

        static void AssertCents(decimal v, string what) =>
            Assert.True(decimal.Round(v, 2) == v, $"{what} = {v}，不是合法的分币金额");

        AssertCents(s.ExpenseDeductible, nameof(s.ExpenseDeductible));
        AssertCents(s.GstCreditable, nameof(s.GstCreditable));
        AssertCents(s.GstCollected, nameof(s.GstCollected));
        AssertCents(s.GstNet, nameof(s.GstNet));

        foreach (var c in s.ByCategory)
        {
            AssertCents(c.DeductibleAmount, $"{c.Category}.DeductibleAmount");
            AssertCents(c.ClaimableGst, $"{c.Category}.ClaimableGst");
        }
    }

    [Fact(DisplayName = "逐行舍入后求和：合计恰好等于各行相加（报税师能逐行核对）")]
    public async Task Totals_EqualSumOfRoundedRows()
    {
        // 求和后舍入会出现「逐行加起来不等于合计」，那会让人怀疑整张表。
        Add(EntryDirection.Expense, "2026-06-19", "mycar", 1277m, 116.09m, _catVehicle, businessUse: 60m);
        Add(EntryDirection.Expense, "2026-03-28", "Amazon", 227.82m, 20.70m, _catEquipment, businessUse: 33m);
        Add(EntryDirection.Expense, "2026-04-01", "GoDaddy", 33m, 3m, _catEquipment, businessUse: 77m);

        var s = await _report.SummariseAsync("2025-26");

        Assert.Equal(s.ByCategory.Sum(c => c.DeductibleAmount), s.ExpenseDeductible);
        Assert.Equal(s.ByCategory.Sum(c => c.ClaimableGst), s.GstCreditable);
    }

    public void Dispose() => _db.Dispose();
}
