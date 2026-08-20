using Microsoft.EntityFrameworkCore;
using TaxHelper.Domain;

namespace TaxHelper.Data;

/// <summary>
/// 初始数据播种。
/// <para>
/// <b>为什么用运行时播种而不是 EF Core 的 <c>HasData</c>：</b>
/// 类目和排除原因是<b>用户维护</b>的数据（ADR-008）。<c>HasData</c> 会把它们变成
/// 由 migration 管理的行——用户在 UI 里改了名字或停用了某个类目，下次
/// <c>database update</c> 就会试图把它改回去，甚至因主键冲突失败。
/// </para>
/// <para>
/// 所以这里的规则是：<b>只在表为空时播种</b>。播完之后这些行的主人就是用户。
/// </para>
/// </summary>
public static class DatabaseSeeder
{
    public static async Task SeedAsync(AppDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var reasons = await SeedExcludeReasonsAsync(db, ct).ConfigureAwait(false);
        await SeedCategoriesAsync(db, reasons, ct).ConfigureAwait(false);
        await SeedPromptAsync(db, ct).ConfigureAwait(false);
    }

    private static async Task<Dictionary<string, Guid>> SeedExcludeReasonsAsync(
        AppDbContext db, CancellationToken ct)
    {
        if (!await db.ExcludeReasons.AnyAsync(ct).ConfigureAwait(false))
        {
            db.ExcludeReasons.AddRange(
                New("私人消费", "与公司业务无关的个人支出", 10),
                New("罚款类", "停车罚单等罚款性支出", 20),
                New("税款支付", "PAYG instalment 等——是税款，不是费用，不进损益", 30),
                New("股东往来", "公司与股东之间的资金往来，属 loan account，不进损益", 40),
                New("待会计师确认", "我不确定这笔能否计入，交会计师判断", 50),
                New("重复记录", "同一笔支出已在别处记录", 60));

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return await db.ExcludeReasons
            .ToDictionaryAsync(r => r.Name, r => r.Id, ct)
            .ConfigureAwait(false);

        static ExcludeReason New(string name, string desc, int order) =>
            new() { Name = name, Description = desc, SortOrder = order };
    }

    private static async Task SeedCategoriesAsync(
        AppDbContext db, Dictionary<string, Guid> reasons, CancellationToken ct)
    {
        if (await db.Categories.AnyAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        // Description 字段是喂给模型的归类依据（ADR-008），不是给人看的备注。
        // 这里的初始描述参照了 C:\pluto\报税2026-2027\ES 下的真实票据类型。
        // 用户可以随时在 UI 里改——改了之后模型下一次调用就按新描述归类，
        // 不需要修改 prompt 文本。
        var items = new (string Name, string NameEn, string Desc, string? Keywords,
                         CategoryScope Scope, CategoryTaxDefault Tax, string? Reason, int Order)[]
        {
            ("硬件设备", "Equipment",
             "研发用硬件：电脑、显示器、键盘、鼠标、存储卡、固态硬盘、摄像头、线材、转接头、扩展屏等。",
             "amazon,sandisk,ssd,hdmi,ugreen,monitor,keyboard,camera",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 10),

            ("软件订阅", "Software",
             "SaaS 订阅、开发工具授权、AI/API 用量、代码托管等按期或按量付费的软件服务。",
             "subscription,license,api,codex,saas",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 20),

            ("域名主机", "DomainHosting",
             "域名注册与续费、虚拟主机、服务器、CDN、SSL 证书。",
             "godaddy,domain,hosting,cdn,ssl",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 30),

            ("外包开发", "Contractor",
             "支付给外部开发者或承包商的软件开发费用，通常有开发协议和转账记录对应。",
             "software development agreement,contractor,outsourcing,转账",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 40),

            ("保险", "Insurance",
             "工伤保险（icare）、业务责任险、车辆保险等保费。车险通常需按商用比例分摊。",
             "icare,insurance,nrma,workers compensation",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 50),

            ("政府规费", "GovFees",
             "ASIC 年费、公司注册与变更费、政府机构收取的行政规费。注意：不含税款本身。",
             "asic,annual statement,registration",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 60),

            ("办公家具", "OfficeFurniture",
             "办公桌、椅、显示器支架、灯具等办公家具与固定设施。",
             "desk,chair,stand,furniture",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 70),

            ("办公耗材", "OfficeSupplies",
             "打印纸、墨盒、文具等办公消耗品。",
             "paper,toner,stationery,ink",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 80),

            ("项目支出", "Project",
             "可归集到具体项目的支出。若票据或备注提到明确的项目名称，优先选此类目。",
             "project",
             CategoryScope.Expense, CategoryTaxDefault.Include, null, 90),

            ("车辆", "MotorVehicle",
             "加油、修车、补胎、换胎、轮胎矫正、路桥费、停车费（非罚款）等车辆相关支出。",
             "fuel,petrol,加油,补胎,轮胎,mycar,tyre,service",
             CategoryScope.Expense, CategoryTaxDefault.AskMe, null, 100),

            ("Home Office", "HomeOffice",
             "居家办公相关的电费、燃气、网络、手机费用。",
             "electricity,internet,nbn,mobile,telstra,optus",
             CategoryScope.Expense, CategoryTaxDefault.AskMe, null, 110),

            ("场地装修", "PremisesWorks",
             "办公场地的装修、空调安装、门锁等固定改良支出。",
             "装修,空調,空调,aircon,door lock,renovation",
             CategoryScope.Expense, CategoryTaxDefault.AskMe, null, 120),

            ("罚款", "Fines",
             "停车罚单、交通罚款等一切罚款性支出。",
             "fine,penalty,infringement,parking,罚款",
             CategoryScope.Expense, CategoryTaxDefault.Exclude, "罚款类", 200),

            ("税款支付", "TaxPayments",
             "PAYG instalment、所得税、GST 缴款等税款支付。这是税款而非经营费用，不进损益。",
             "payg,instalment,ato,tax payment",
             CategoryScope.Expense, CategoryTaxDefault.Exclude, "税款支付", 210),

            ("股东往来", "ShareholderLoan",
             "公司与股东/董事之间的资金往来、个人代付的归还、借款清洁相关转账。属 loan account。",
             "loan,transfer,借款,股东",
             CategoryScope.Both, CategoryTaxDefault.Exclude, "股东往来", 220),

            ("食品茶水", "FoodAmenities",
             "食品、饮料、茶水、办公室零食。本期不计入报税口径（见 ADR-011）。",
             "牛奶,饼干,咖啡,food,drink,snack,milk,coffee",
             CategoryScope.Expense, CategoryTaxDefault.Exclude, "私人消费", 230),

            ("私人", "Private",
             "明确的个人消费，与公司业务无关。如个人衣物鞋履、家庭用品。",
             "personal,私人,鞋",
             CategoryScope.Expense, CategoryTaxDefault.Exclude, "私人消费", 240),

            ("收入", "Revenue",
             "软件开发、咨询、外包等业务收入。GST 收取侧（BAS 1A）。",
             "invoice,revenue,payment received",
             CategoryScope.Income, CategoryTaxDefault.Include, null, 300),
        };

        db.Categories.AddRange(items.Select(i => new Category
        {
            Name = i.Name,
            NameEn = i.NameEn,
            Description = i.Desc,
            Keywords = i.Keywords,
            Scope = i.Scope,
            DefaultTaxTreatment = i.Tax,
            DefaultExcludeReasonId = i.Reason is null ? null : reasons[i.Reason],
            SortOrder = i.Order,
        }));

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static async Task SeedPromptAsync(AppDbContext db, CancellationToken ct)
    {
        const string key = "extraction";
        if (await db.PromptTemplates.AnyAsync(p => p.Key == key, ct).ConfigureAwait(false))
        {
            return;
        }

        db.PromptTemplates.Add(new PromptTemplate
        {
            Key = key,
            Version = 1,
            IsActive = true,
            Note = "初始版本",
            Body = InitialExtractionPrompt,
        });

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 初始抽取 prompt。用户可在 UI 编辑并激活新版本（旧版本保留，永不覆盖）。
    /// <para>
    /// 注意 prompt 里<b>不描述输出的 JSON 结构</b>——那由代码里的 strict json_schema
    /// 强制保证（ADR-007）。prompt 只负责"怎么看这张票"和"怎么选类目"。
    /// </para>
    /// </summary>
    private const string InitialExtractionPrompt = """
        你在为一家澳洲小公司做记账凭证的信息抽取。

        # 公司背景
        {{COMPANY_PROFILE}}

        # 今天的日期
        {{TODAY}}

        # 你的任务
        从提供的票据（发票 / 收据 / 账单，可能是 PDF 文本、扫描件或手机照片）中抽取事实，
        并把它归到下面列出的一个类目里。

        # 抽取规则

        1. **只抽票面上真实存在的信息。** 看不清或票面没有的字段留空，不要推测、不要补全。
           留空会进人工复核，而编造的值会静默进入账本 —— 后者危险得多。

        2. **日期**：抽交易实际发生的日期，不是打印日期或到期日。澳洲票据常用
           DD/MM/YYYY，注意不要误读成 MM/DD/YYYY。无法确定用哪个的，留空。

        3. **金额**：抽含税总额（通常标 Total / Amount Due / 合计）。币种若非 AUD 要注明。

        4. **GST（澳洲消费税）**：
           - 若票面明确列出 GST 金额，直接用票面值。
           - **不要用「总额 ÷ 11」去反推整张票的 GST。** 澳洲的基本食品是 GST-free
             （牛奶、水果、面包、肉类），而饼干、日用品含 GST。超市或便利店的收据
             通常是混合的，整票反推在数学上就是错的。
           - 有明细行时，逐行判断该行是否含 GST，把 GST 填在行上。

        5. **明细行**：能读到明细就抽出来。一张票里可能同时有公司用途和私人用途的物品，
           行级数据是后续拆分的前提。

        6. **ABN**：澳洲商业代码，11 位数字，常写成 `12 345 678 901`。有就抽，没有留空。

        7. **是否 tax invoice**：票面是否出现 "Tax Invoice" 字样。这影响 GST 抵扣凭证的
           完整性，如实回答，不要因为票面有 GST 金额就推断它是 tax invoice。

        # 类目选择

        必须从下面这个列表里选一个，**填写类目的中文名**。列表之外的名字一律无效。
        如果没有一个明显合适的，选最接近的并把置信度降低 —— 不要自己造新类目。

        {{CATEGORIES}}

        # 用户备注

        用户在录入时可能写了一句说明。**如果有，它比你从票面推断的更权威**，
        特别是关于"这笔支出的商业用途是什么"—— 这一点票面上通常没有任何线索。
        把它整理进 purpose 字段。

        用户备注：{{USER_NOTE}}

        # 不确定时

        与其猜，不如把问题写进 questions_for_user，并把 confidence 调低。
        这些条目会进人工复核队列，由人来定 —— 这正是系统的设计意图。
        """;
}
