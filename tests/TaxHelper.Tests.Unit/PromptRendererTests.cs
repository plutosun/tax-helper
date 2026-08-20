using TaxHelper.Ai;
using TaxHelper.Domain;

namespace TaxHelper.Tests.Unit;

/// <summary>
/// Prompt 渲染。这是「类目可维护」能否成立的关键（ADR-008）——
/// 用户在 UI 加一个类目，模型下一次调用就该认识它，不需要改 prompt 文本。
/// </summary>
public sealed class PromptRendererTests
{
    private static Category Cat(
        string name, string nameEn, string desc,
        int order = 0, bool active = true, string? keywords = null) => new()
        {
            Name = name,
            NameEn = nameEn,
            Description = desc,
            SortOrder = order,
            IsActive = active,
            Keywords = keywords,
        };

    private static readonly Category[] Sample =
    [
        Cat("硬件设备", "Equipment", "电脑、显示器、存储卡等研发用硬件", order: 10,
            keywords: "amazon,sandisk"),
        Cat("车辆", "MotorVehicle", "加油、修车、换胎", order: 20),
        Cat("已停用类目", "Retired", "不该出现在 prompt 里", order: 30, active: false),
    ];

    [Fact(DisplayName = "四个占位符全部被替换，模板里不残留 {{ }}")]
    public void Render_ReplacesAllPlaceholders()
    {
        const string template = """
            公司：{{COMPANY_PROFILE}}
            日期：{{TODAY}}
            类目：
            {{CATEGORIES}}
            备注：{{USER_NOTE}}
            """;

        var result = PromptRenderer.Render(
            template, Sample, "ES Software Pty Ltd", new DateOnly(2026, 8, 20), "给客户演示买的");

        Assert.DoesNotContain("{{", result, StringComparison.Ordinal);
        Assert.Contains("ES Software Pty Ltd", result, StringComparison.Ordinal);
        Assert.Contains("2026-08-20", result, StringComparison.Ordinal);
        Assert.Contains("给客户演示买的", result, StringComparison.Ordinal);
        Assert.Contains("硬件设备 (Equipment)", result, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "ADR-008 新增类目无需改 prompt 文本即可被模型看到")]
    public void Render_PicksUpNewCategoryWithoutTemplateChange()
    {
        const string template = "类目：\n{{CATEGORIES}}";

        var before = PromptRenderer.Render(
            template, Sample, "", new DateOnly(2026, 8, 20), null);
        Assert.DoesNotContain("摄影器材", before, StringComparison.Ordinal);

        // 模拟用户在 UI 里新增一个类目 —— 模板一个字都没改
        var withNew = Sample.Append(
            Cat("摄影器材", "Photography", "相机、镜头、稳定器", order: 15)).ToArray();

        var after = PromptRenderer.Render(
            template, withNew, "", new DateOnly(2026, 8, 20), null);

        Assert.Contains("摄影器材 (Photography): 相机、镜头、稳定器", after, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "停用的类目不渲染进 prompt（但历史条目仍指向它 —— 软删除的意义）")]
    public void FormatCategories_ExcludesInactive()
    {
        var result = PromptRenderer.FormatCategories(Sample);

        Assert.DoesNotContain("已停用类目", result, StringComparison.Ordinal);
        Assert.Contains("硬件设备", result, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "类目按 SortOrder 排序，输出可预测")]
    public void FormatCategories_OrdersBySortOrder()
    {
        var result = PromptRenderer.FormatCategories(Sample);

        Assert.True(result.IndexOf("硬件设备", StringComparison.Ordinal)
                  < result.IndexOf("车辆", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Keywords 作为补充线索附在描述之后")]
    public void FormatCategories_AppendsKeywords()
    {
        var result = PromptRenderer.FormatCategories(Sample);

        Assert.Contains("[关键词: amazon,sandisk]", result, StringComparison.Ordinal);
        // 没有 keywords 的类目不该出现空的方括号
        Assert.DoesNotContain("[关键词: ]", result, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "备注为空时给出明确文字，而不是留一个空洞让模型自己揣测")]
    public void Render_BlankNote_GetsExplicitPlaceholderText()
    {
        var result = PromptRenderer.Render(
            "备注：{{USER_NOTE}}", Sample, "", new DateOnly(2026, 8, 20), "   ");

        Assert.Contains("（用户未填备注）", result, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "拼错的占位符能被检出 —— 否则字面量进 prompt，归类质量莫名下降")]
    public void FindUnknownPlaceholders_CatchesTypos()
    {
        // {{CATEGORY}} 少个 S，{{DATE}} 根本不存在
        const string typo = "类目 {{CATEGORY}} 日期 {{DATE}} 公司 {{COMPANY_PROFILE}}";

        var unknown = PromptRenderer.FindUnknownPlaceholders(typo);

        Assert.Equal(2, unknown.Count);
        Assert.Contains("{{CATEGORY}}", unknown);
        Assert.Contains("{{DATE}}", unknown);
        Assert.DoesNotContain("{{COMPANY_PROFILE}}", unknown);
    }

    [Fact(DisplayName = "合法模板不产生误报")]
    public void FindUnknownPlaceholders_NoFalsePositives()
    {
        var all = string.Join(" ", PromptRenderer.SupportedPlaceholders);
        Assert.Empty(PromptRenderer.FindUnknownPlaceholders(all));
    }

    [Fact(DisplayName = "未闭合的 {{ 不会让检查器崩溃或死循环")]
    public void FindUnknownPlaceholders_HandlesUnclosedBraces()
    {
        Assert.Empty(PromptRenderer.FindUnknownPlaceholders("开头 {{CATEGORIES 没闭合"));
    }

    [Fact(DisplayName = "日期渲染不受机器 locale 影响（BR-05 的同一考虑）")]
    [Trait("Rule", "BR-05")]
    public void Render_DateIsAlwaysIsoFormat()
    {
        var result = PromptRenderer.Render(
            "{{TODAY}}", [], "", new DateOnly(2026, 6, 19), null);

        // 6 月 19 日在美式格式下会写成 06/19/2026，在澳式下 19/06/2026。
        // 都不要 —— prompt 里只用 ISO，消除模型的解读歧义。
        Assert.Equal("2026-06-19", result);
    }
}
