using System.Globalization;
using TaxHelper.Ai;
using TaxHelper.Domain;

namespace TaxHelper.Pipeline;

/// <summary>
/// 把模型返回的 <see cref="ExtractionPayload"/> 映射成 <see cref="Entry"/>，
/// 并套用类目默认值与商家规则。
/// <para>
/// 纯函数，不碰数据库 —— 所有需要的引用数据（类目、规则）由调用方查好传进来。
/// 这样整个映射逻辑（包括 Exclude 三层机制）可以完整单测。
/// </para>
/// </summary>
public static class EntryMapper
{
    /// <summary>
    /// 映射结果。除了 <see cref="Entry"/>，还带回"发生了什么"的说明，
    /// 便于写日志和在 UI 上解释这条账为什么长这样。
    /// </summary>
    /// <param name="Entry">映射出的条目，状态为 <see cref="EntryStatus.PendingReview"/>。</param>
    /// <param name="MatchedRule">命中的商家规则；无命中为 null。</param>
    /// <param name="Notes">映射过程中的说明，逐条追加到 <c>Entry.Notes</c>。</param>
    public sealed record Result(Entry Entry, MerchantRule? MatchedRule, IReadOnlyList<string> Notes);

    public static Result Map(
        ExtractionPayload payload,
        IReadOnlyList<Category> categories,
        IReadOnlyList<MerchantRule> merchantRules,
        string? userNote,
        decimal confidenceThreshold)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(merchantRules);

        var notes = new List<string>();

        var entry = new Entry
        {
            Direction = EntryDirection.Expense,
            Merchant = payload.Merchant?.Trim() ?? string.Empty,
            MerchantAbn = NormaliseAbn(payload.MerchantAbn),
            Description = BuildDescription(payload),
            // 用户备注优先于模型从票面推断的 purpose —— 票面上通常查不到商业用途。
            Purpose = FirstNonBlank(userNote, payload.Purpose),
            GrossAmount = payload.GrossAmount ?? 0m,
            Currency = NormaliseCurrency(payload.Currency),
            GstAmount = payload.GstAmount ?? 0m,
            IsTaxInvoice = payload.IsTaxInvoice,
            AiConfidence = payload.Confidence,
            Status = EntryStatus.PendingReview,
        };

        entry.NetAmount = entry.GrossAmount - entry.GstAmount;
        entry.TxDate = ParseDate(payload.TxDate, notes);

        MapLineItems(payload, entry);

        // ---- Exclude 三层机制的第一、二层在此落地 ----
        var category = ResolveCategory(payload.CategoryName, categories, notes);
        ApplyCategoryDefaults(entry, category, notes);
        var rule = ApplyMerchantRule(entry, merchantRules, notes);

        // 收入方向由类目决定，而不是让模型判断"这是收入还是支出" ——
        // 类目的 Scope 是用户配置的事实，比模型推断可靠。
        if (category?.Scope == CategoryScope.Income)
        {
            entry.Direction = EntryDirection.Income;
        }

        FlagLowConfidence(entry, payload, confidenceThreshold, notes);
        RecordQuestions(payload, notes);

        entry.Notes = notes.Count > 0 ? string.Join("\n", notes) : null;
        return new Result(entry, rule, notes);
    }

    /// <summary>
    /// 类目解析。<b>模型不许造类目</b>（ADR-008）。
    /// <para>
    /// 不命中就落 <see cref="Entry.NeedsInfo"/> 并留空类目，而不是"找个最像的"。
    /// 理由：容忍近似匹配会让类目表被污染成一堆同义词，按类目分组的汇总就失去意义。
    /// </para>
    /// </summary>
    private static Category? ResolveCategory(
        string? name, IReadOnlyList<Category> categories, List<string> notes)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            notes.Add("模型未返回类目，需人工指定。");
            return null;
        }

        var match = categories.FirstOrDefault(c =>
            c.IsActive && string.Equals(c.Name, name.Trim(), StringComparison.Ordinal));

        if (match is null)
        {
            notes.Add($"模型返回的类目「{name}」不在现有类目列表中，需人工指定。"
                + "（不做近似匹配：容忍同义词会污染类目表，让按类目汇总失去意义。）");
        }

        return match;
    }

    /// <summary>
    /// Exclude 三层机制第一层：类目级默认值。
    /// <para>
    /// <b>这是配置驱动，不是 AI 判税法。</b>停车罚单被自动排除，是因为用户把
    /// 「罚款」类目配成了 <see cref="CategoryTaxDefault.Exclude"/>，
    /// 而不是因为模型知道 ATO 不允许抵扣罚款。
    /// </para>
    /// <para>
    /// <see cref="CategoryTaxDefault.AskMe"/> 表达的是"这类我每次要自己看一眼"，
    /// 落成 <see cref="Entry.NeedsInfo"/> 进「待确认」。
    /// </para>
    /// </summary>
    private static void ApplyCategoryDefaults(Entry entry, Category? category, List<string> notes)
    {
        if (category is null)
        {
            entry.NeedsInfo = true;
            return;
        }

        entry.CategoryId = category.Id;

        switch (category.DefaultTaxTreatment)
        {
            case CategoryTaxDefault.Exclude:
                entry.TaxTreatment = TaxTreatment.Exclude;
                entry.ExcludeReasonId = category.DefaultExcludeReasonId;
                notes.Add($"类目「{category.Name}」默认不计入报税，已自动标记排除。"
                    + (category.DefaultExcludeReasonId is null
                        ? "该类目未配置默认排除原因，需人工选择（BR-07）。"
                        : ""));
                if (category.DefaultExcludeReasonId is null)
                {
                    entry.NeedsInfo = true;
                }

                break;

            case CategoryTaxDefault.AskMe:
                entry.TaxTreatment = TaxTreatment.Include;
                entry.NeedsInfo = true;
                notes.Add($"类目「{category.Name}」标记为需逐笔确认，请自行判断是否计入报税。");
                break;

            case CategoryTaxDefault.Include:
            default:
                entry.TaxTreatment = TaxTreatment.Include;
                break;
        }
    }

    /// <summary>
    /// Exclude 三层机制第二层的一部分：商家规则覆盖类目默认值。
    /// <para>
    /// 规则比类目默认值<b>更具体</b>，所以优先。例如类目「车辆」是 AskMe，
    /// 但用户可以为某个固定加油站建规则「商用 100%、直接 Include」，
    /// 免得每次都点。
    /// </para>
    /// </summary>
    private static MerchantRule? ApplyMerchantRule(
        Entry entry, IReadOnlyList<MerchantRule> rules, List<string> notes)
    {
        var rule = MerchantRuleMatcher.FindBest(rules, entry.Merchant, entry.MerchantAbn);
        if (rule is null)
        {
            return null;
        }

        var applied = new List<string>();

        if (rule.DefaultCategoryId is { } catId && catId != entry.CategoryId)
        {
            entry.CategoryId = catId;
            applied.Add("类目");
        }

        if (rule.DefaultTaxTreatment is { } tt)
        {
            entry.TaxTreatment = tt;
            entry.ExcludeReasonId = tt == TaxTreatment.Exclude
                ? rule.DefaultExcludeReasonId ?? entry.ExcludeReasonId
                : null;
            applied.Add("报税处理");

            // 规则是用户明确表达过的决定，不再需要逐笔确认。
            // 这正是商家记忆要解决的问题 —— 减少重复决策。
            entry.NeedsInfo = false;
        }

        if (rule.DefaultBusinessUsePercent is { } pct)
        {
            entry.BusinessUsePercent = pct;
            applied.Add($"商用比例 {pct:0.##}%");
        }

        if (applied.Count > 0)
        {
            notes.Add($"命中商家规则（{DescribeRule(rule)}），已套用：{string.Join("、", applied)}。");
        }

        return rule;
    }

    private static void FlagLowConfidence(
        Entry entry, ExtractionPayload payload, decimal threshold, List<string> notes)
    {
        if (payload.Confidence >= threshold)
        {
            return;
        }

        entry.NeedsInfo = true;
        notes.Add($"模型置信度 {payload.Confidence:0.00} 低于阈值 {threshold:0.00}，请核对票面。");
    }

    /// <summary>
    /// 把模型的疑问搬进 Notes。
    /// <para>
    /// 模型说"我不确定"比它默默填一个错值有价值得多，所以这些问题必须让用户看到，
    /// 而不是只留在 <c>ExtractionResult.RawJson</c> 里没人读。
    /// </para>
    /// </summary>
    private static void RecordQuestions(ExtractionPayload payload, List<string> notes)
    {
        if (payload.QuestionsForUser.Count == 0)
        {
            return;
        }

        foreach (var q in payload.QuestionsForUser)
        {
            notes.Add($"模型提问：{q}");
        }
    }

    private static void MapLineItems(ExtractionPayload payload, Entry entry)
    {
        var order = 0;
        foreach (var line in payload.LineItems)
        {
            entry.LineItems.Add(new LineItem
            {
                Description = line.Description,
                Qty = line.Qty ?? 1m,
                UnitPrice = line.UnitPrice,
                LineTotal = line.LineTotal ?? 0m,
                GstAmount = line.GstAmount ?? 0m,
                IsGstFree = line.IsGstFree,
                // 行级报税处理默认跟随条目，用户可在 UI 上逐行改
                TaxTreatment = entry.TaxTreatment,
                SortOrder = order++,
            });
        }
    }

    /// <summary>
    /// 解析日期。
    /// <para>
    /// 只接受 schema 要求的 ISO 格式（<c>yyyy-MM-dd</c>），且用
    /// <see cref="CultureInfo.InvariantCulture"/> —— 澳洲/美国日期格式的歧义
    /// 必须在 prompt 层面解决（告诉模型票面是 DD/MM），不能靠这里的解析器猜。
    /// 猜错的后果是财年归错，而这类错误在汇总时表现为"钱不见了"（BR-05）。
    /// </para>
    /// </summary>
    private static DateOnly? ParseDate(string? raw, List<string> notes)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            notes.Add("模型未能读出交易日期，需人工补录（日期决定财年归属）。");
            return null;
        }

        if (DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            return d;
        }

        notes.Add($"模型返回的日期「{raw}」不是 yyyy-MM-dd 格式，未采用，需人工补录。");
        return null;
    }

    private static string BuildDescription(ExtractionPayload payload)
    {
        if (payload.LineItems.Count > 0)
        {
            var first = payload.LineItems[0].Description;
            return payload.LineItems.Count == 1
                ? first
                : $"{first} 等 {payload.LineItems.Count} 项";
        }

        return payload.DocKind switch
        {
            "invoice" => "发票",
            "receipt" => "收据",
            "statement" => "对账单",
            "notice" => "通知单",
            _ => "票据",
        };
    }

    private static string DescribeRule(MerchantRule rule) =>
        !string.IsNullOrWhiteSpace(rule.MerchantAbn)
            ? $"ABN {rule.MerchantAbn}"
            : $"名称含「{rule.MerchantPattern}」";

    /// <summary>
    /// 币种规范化。空值按 AUD 处理 —— 澳洲票据通常不写币种。
    /// <para>非 AUD 的后续处理由 BR-11 负责（标记需人工换算）。</para>
    /// </summary>
    private static string NormaliseCurrency(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "AUD";
        }

        var code = new string([.. raw.Where(char.IsAsciiLetter)]).ToUpperInvariant();
        return code.Length == 3 ? code : "AUD";
    }

    private static string? NormaliseAbn(string? abn)
    {
        if (string.IsNullOrWhiteSpace(abn))
        {
            return null;
        }

        var digits = new string([.. abn.Where(char.IsAsciiDigit)]);
        return digits.Length == 0 ? null : digits;
    }

    private static string? FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
