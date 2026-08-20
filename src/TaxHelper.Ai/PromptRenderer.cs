using System.Globalization;
using System.Text;
using TaxHelper.Domain;

namespace TaxHelper.Ai;

/// <summary>
/// 把 <see cref="PromptTemplate.Body"/> 里的占位符替换成运行时数据。
/// <para>
/// <b>这个类是「类目可维护」能否成立的关键</b>（ADR-008）。用户在 UI 里加一个
/// 「摄影器材」类目，模型下一次调用就认识它 —— 因为类目列表是<b>运行时</b>从
/// <c>Category</c> 表渲染注入的，而不是写死在 prompt 文本里。
/// </para>
/// <para>
/// 如果加类目还要手工去 prompt 里补一行，两处不同步是必然的。
/// </para>
/// </summary>
public static class PromptRenderer
{
    /// <summary>
    /// 支持的占位符。UI 的 prompt 编辑页必须把这个清单展示给用户 ——
    /// 否则他们只能靠猜，或者复制粘贴旧版本。
    /// </summary>
    public static readonly IReadOnlyList<string> SupportedPlaceholders =
    [
        "{{CATEGORIES}}",
        "{{COMPANY_PROFILE}}",
        "{{TODAY}}",
        "{{USER_NOTE}}",
    ];

    /// <param name="template">prompt 正文，含占位符。</param>
    /// <param name="categories">当前生效（<c>IsActive</c>）的类目，已按 SortOrder 排序。</param>
    /// <param name="companyProfile">公司画像，来自 <c>appsettings.json</c> 的 Company 节。</param>
    /// <param name="today">今天的日期。显式传入而非读系统时钟，便于测试与可重现。</param>
    /// <param name="userNote">
    /// 用户在快速记账时打的那句话。<b>这是 Purpose 字段的唯一可靠来源</b> ——
    /// 票面上没有任何线索说明一笔支出的商业用途。
    /// </param>
    public static string Render(
        string template,
        IEnumerable<Category> categories,
        string companyProfile,
        DateOnly today,
        string? userNote)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(categories);

        return template
            .Replace("{{CATEGORIES}}", FormatCategories(categories), StringComparison.Ordinal)
            .Replace("{{COMPANY_PROFILE}}", companyProfile ?? string.Empty, StringComparison.Ordinal)
            .Replace("{{TODAY}}", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                StringComparison.Ordinal)
            .Replace("{{USER_NOTE}}",
                string.IsNullOrWhiteSpace(userNote) ? "（用户未填备注）" : userNote.Trim(),
                StringComparison.Ordinal);
    }

    /// <summary>
    /// 渲染类目列表。
    /// <para>
    /// 格式 <c>- 中文名 (EnglishName): 描述</c>。<c>Description</c> 是真正起作用的部分 ——
    /// 它就是告诉模型"什么情况下该选这个类目"的依据。<c>Keywords</c> 附在后面作为补充线索。
    /// </para>
    /// <para>
    /// 只渲染 <c>IsActive</c> 的类目：停用的类目不该再被模型选中，但历史条目仍指向它
    /// （软删除的意义所在）。
    /// </para>
    /// </summary>
    public static string FormatCategories(IEnumerable<Category> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);

        var sb = new StringBuilder();
        foreach (var c in categories.Where(c => c.IsActive).OrderBy(c => c.SortOrder))
        {
            sb.Append("- ").Append(c.Name).Append(" (").Append(c.NameEn).Append("): ")
              .Append(c.Description);

            if (!string.IsNullOrWhiteSpace(c.Keywords))
            {
                sb.Append(" [关键词: ").Append(c.Keywords).Append(']');
            }

            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// 找出模板里用到的、但系统不认识的占位符。
    /// <para>
    /// UI 保存 prompt 时用它给出警告。理由很实际：用户手打
    /// <c>{{CATEGORY}}</c>（少个 S）不会报错，只会让那段文字原样进 prompt，
    /// 模型收到一个字面量 <c>{{CATEGORY}}</c> 然后归类质量莫名下降 ——
    /// 这种问题极难排查，早点告警便宜得多。
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> FindUnknownPlaceholders(string template)
    {
        ArgumentNullException.ThrowIfNull(template);

        var found = new List<string>();
        var i = 0;
        while ((i = template.IndexOf("{{", i, StringComparison.Ordinal)) >= 0)
        {
            var end = template.IndexOf("}}", i, StringComparison.Ordinal);
            if (end < 0)
            {
                break;
            }

            var token = template[i..(end + 2)];
            if (!SupportedPlaceholders.Contains(token, StringComparer.Ordinal)
                && !found.Contains(token, StringComparer.Ordinal))
            {
                found.Add(token);
            }

            i = end + 2;
        }

        return found;
    }
}
