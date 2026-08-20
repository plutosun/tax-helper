using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaxHelper.Ai;
using TaxHelper.Data;
using TaxHelper.Domain;
using TaxHelper.Storage;
using TaxHelper.Validation;

namespace TaxHelper.Pipeline;

/// <summary>
/// 单份票据的完整处理流程：取文件 → 准备输入 → 抽取 → 映射 → 校验 → 落 PendingReview。
/// <para>
/// <b>被三处共用</b>：API 上传端点、inbox watcher、以及 Tools 的历史扫描 CLI。
/// 所以它住在独立的 <c>TaxHelper.Pipeline</c> 项目里 —— 放在 Api 或 Tools 任一边
/// 都会导致另一边复制一份，而复制必然漂移。
/// </para>
/// <para>
/// <b>AI 永远不直接写入已确认账目</b>：产出的 <see cref="Entry"/> 一律是
/// <see cref="EntryStatus.PendingReview"/>，等人确认。
/// </para>
/// </summary>
public sealed class DocumentPipeline(
    AppDbContext db,
    IFileStore fileStore,
    DocumentPreparer preparer,
    IExtractionService extraction,
    EntryValidator validator,
    DuplicateProbe duplicateProbe,
    OpenAiOptions aiOptions,
    ILogger<DocumentPipeline> logger)
{
    public async Task<PipelineResult> ProcessAsync(IngestJob job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        var document = await db.Documents
            .FirstOrDefaultAsync(d => d.Id == job.DocumentId, ct)
            .ConfigureAwait(false);

        if (document is null)
        {
            return PipelineResult.Skipped($"Document {job.DocumentId} 不存在");
        }

        // ---- 幂等保护 ----
        // Azure Storage Queue 是 at-least-once 投递，同一消息可能被处理两次
        // （见 docs/05-extension-seams.md §2）。本地 Channel 不会暴露这个问题，
        // 但逻辑必须从一开始就扛得住 —— 否则迁移时会静默产生重复条目。
        var alreadyLinked = await db.EntryDocuments
            .AnyAsync(ed => ed.DocumentId == document.Id, ct)
            .ConfigureAwait(false);

        if (alreadyLinked)
        {
            logger.LogInformation(
                "票据 {File} 已有关联条目，跳过重复处理（幂等保护）。", document.OriginalFileName);
            return PipelineResult.Skipped("该票据已处理过");
        }

        var prompt = await RenderPromptAsync(job.UserNote, ct).ConfigureAwait(false);
        var input = await PrepareAsync(document, ct).ConfigureAwait(false);

        var outcome = await extraction
            .ExtractAsync(input, prompt.Text, modelOverride: null, ct)
            .ConfigureAwait(false);

        // 无论成败都记录一次调用 —— 成本统计和「试跑 diff」都依赖这张表的完整性
        db.ExtractionResults.Add(new ExtractionResult
        {
            DocumentId = document.Id,
            PromptTemplateId = prompt.TemplateId,
            Model = outcome.Model,
            RawJson = outcome.RawJson,
            InputTokens = outcome.InputTokens,
            OutputTokens = outcome.OutputTokens,
            CostUsd = outcome.CostUsd,
            LatencyMs = outcome.LatencyMs,
            UsedVision = outcome.UsedVision,
            Error = outcome.Error,
        });

        if (input.PageCount is { } pages && document.PageCount != pages)
        {
            document.PageCount = pages;
        }

        var entry = outcome.Succeeded
            ? await BuildFromPayloadAsync(outcome.Payload!, job.UserNote, ct).ConfigureAwait(false)
            : BuildStubForFailure(document, job.UserNote, outcome, input);

        entry.Documents.Add(new EntryDocument
        {
            DocumentId = document.Id,
            Role = outcome.Succeeded ? "票据" : "待人工识别",
        });

        await AppendDuplicateWarningAsync(entry, ct).ConfigureAwait(false);
        ApplyValidation(entry);

        db.Entries.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        logger.LogInformation(
            "已处理 {File}：{Path}，{Result}，条目 {EntryId}",
            document.OriginalFileName,
            outcome.UsedVision ? "vision" : "文本",
            outcome.Succeeded ? "成功" : $"失败（{outcome.Error}）",
            entry.Id);

        return new PipelineResult(entry.Id, outcome.Succeeded, outcome.UsedVision,
            outcome.CostUsd, entry.NeedsInfo, null);
    }

    private async Task<(string Text, Guid? TemplateId)> RenderPromptAsync(
        string? userNote, CancellationToken ct)
    {
        var template = await db.PromptTemplates
            .Where(p => p.Key == "extraction" && p.IsActive)
            .Select(p => new { p.Id, p.Body })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (template is null)
        {
            throw new InvalidOperationException(
                "数据库里没有生效的 extraction prompt。检查 DatabaseSeeder 是否执行过。");
        }

        var categories = await ActiveCategoriesAsync(ct).ConfigureAwait(false);

        var rendered = PromptRenderer.Render(
            template.Body, categories, CompanyProfile,
            DateOnly.FromDateTime(DateTime.Now), userNote);

        return (rendered, template.Id);
    }

    private async Task<PreparedInput> PrepareAsync(Document document, CancellationToken ct)
    {
        await using var content = await fileStore
            .OpenReadAsync(document.StorageKey, ct)
            .ConfigureAwait(false);

        return await preparer
            .PrepareAsync(content, document.MimeType, ct)
            .ConfigureAwait(false);
    }

    private async Task<Entry> BuildFromPayloadAsync(
        ExtractionPayload payload, string? userNote, CancellationToken ct)
    {
        var categories = await ActiveCategoriesAsync(ct).ConfigureAwait(false);
        var rules = await db.MerchantRules
            .Where(r => r.IsActive)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var mapped = EntryMapper.Map(
            payload, categories, rules, userNote, aiOptions.ConfidenceThreshold);

        // 命中规则就累加计数。放在这里而不是 EntryMapper 里，
        // 是为了让 EntryMapper 保持纯函数可测。
        if (mapped.MatchedRule is { } rule)
        {
            rule.HitCount++;
            rule.LastAppliedAt = DateTimeOffset.UtcNow;
        }

        return mapped.Entry;
    }

    /// <summary>
    /// 抽取失败时仍然创建一个占位条目。
    /// <para>
    /// <b>为什么不是"什么都不做"</b>：一份没有任何条目关联的票据在 UI 上是<b>不可见</b>的。
    /// 用户传了一张票，界面上什么都没出现，他只会以为上传失败又传一次。
    /// 占位条目让它出现在「待确认」里，附带失败原因。
    /// </para>
    /// </summary>
    private static Entry BuildStubForFailure(
        Document document, string? userNote, ExtractionOutcome outcome, PreparedInput input)
    {
        var notes = new List<string>
        {
            $"自动识别失败：{outcome.Error}",
            "票据原件已保存，请打开原件人工填写。",
        };

        if (input.Note is not null)
        {
            notes.Add($"输入准备说明：{input.Note}");
        }

        return new Entry
        {
            Direction = EntryDirection.Expense,
            Merchant = string.Empty,
            Description = $"识别失败：{document.OriginalFileName}",
            Purpose = userNote,
            Status = EntryStatus.PendingReview,
            NeedsInfo = true,
            Notes = string.Join("\n", notes),
        };
    }

    /// <summary>
    /// BR-09：疑似重复提示。
    /// <para>
    /// 候选集用「商家 + 金额」先在数据库里粗筛（走 <c>ix_entry_duplicate_probe</c> 索引），
    /// 再交 <see cref="DuplicateProbe"/> 做精确判定 —— 判定逻辑保持纯函数可测。
    /// </para>
    /// <para>只提示，不阻止保存。误合并两笔真实支出的代价高于多一条重复。</para>
    /// </summary>
    private async Task AppendDuplicateWarningAsync(Entry entry, CancellationToken ct)
    {
        if (entry.GrossAmount == 0m || entry.TxDate is null
            || string.IsNullOrWhiteSpace(entry.Merchant))
        {
            return;
        }

        var candidates = await db.Entries
            .Where(e => e.GrossAmount == entry.GrossAmount
                     && e.Merchant == entry.Merchant
                     && e.Status != EntryStatus.Locked)
            .Take(20)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var dup = candidates.FirstOrDefault(c => duplicateProbe.IsProbableDuplicate(entry, c));
        if (dup is null)
        {
            return;
        }

        entry.NeedsInfo = true;
        entry.Notes = Append(entry.Notes,
            $"疑似与已有条目重复（{dup.TxDate:yyyy-MM-dd} {dup.Merchant} "
            + $"${dup.GrossAmount:N2}），请确认是否同一笔（BR-09）。");
    }

    /// <summary>
    /// 跑校验器，把结果反映到 <see cref="Entry.NeedsInfo"/> 和 <see cref="Entry.Notes"/>。
    /// <para>
    /// <b>不持久化 issue 列表</b>：它可以随时从条目重算，存下来只会在用户编辑后变成
    /// 陈旧数据。UI 读取时重算即可。
    /// </para>
    /// <para>
    /// Error 级问题（目前只有 BR-07）在这里也只是标记 —— 管线产出的条目是
    /// PendingReview，本来就要人确认。硬性保证由数据库 check 约束负责（ADR-018）。
    /// </para>
    /// </summary>
    private void ApplyValidation(Entry entry)
    {
        var issues = validator.Validate(entry);
        if (issues.Count == 0)
        {
            return;
        }

        if (issues.Any(i => i.Severity >= ValidationSeverity.Warning))
        {
            entry.NeedsInfo = true;
        }

        var lines = issues
            .Where(i => i.Severity >= ValidationSeverity.Warning)
            .Select(i => $"[{i.RuleCode}] {i.Message}");

        entry.Notes = Append(entry.Notes, string.Join("\n", lines));

        // Exclude 缺原因会被数据库 check 约束拒绝，导致整个 SaveChanges 失败 ——
        // 那会让这份票据连占位条目都留不下。所以在这里兜住：回退成 Include
        // 并明确说明，把决定权交回用户。
        if (entry.TaxTreatment == TaxTreatment.Exclude && entry.ExcludeReasonId is null)
        {
            entry.TaxTreatment = TaxTreatment.Include;
            entry.NeedsInfo = true;
            entry.Notes = Append(entry.Notes,
                "原本应标记为不计入报税，但缺少排除原因（BR-07），已暂时按计入处理。"
                + "请人工选择排除原因后再确认。");
        }
    }

    private Task<List<Category>> ActiveCategoriesAsync(CancellationToken ct) =>
        db.Categories
            .Where(c => c.IsActive)
            .OrderBy(c => c.SortOrder)
            .ToListAsync(ct);

    /// <summary>
    /// 注入 prompt 的公司画像。
    /// <para>
    /// 这里写成常量而不是读配置，是因为 <c>DocumentPipeline</c> 被 Api 和 Tools
    /// 共用，而两者的配置加载方式不同。真正的配置在 <c>appsettings.json</c> 的
    /// <c>Company</c> 节，两处调用方各自渲染时会用它 —— 这个常量只是兜底默认值。
    /// </para>
    /// </summary>
    private const string CompanyProfile =
        "ES Software Pty Ltd —— 澳洲公司，业务是软件研发 / 手机研发，已注册 GST，"
        + "记账币种 AUD，财年 7月1日–6月30日。";

    private static string Append(string? existing, string addition) =>
        string.IsNullOrWhiteSpace(existing) ? addition : $"{existing}\n{addition}";
}

/// <summary>处理结果。</summary>
/// <param name="EntryId">产出的条目 id；跳过时为 null。</param>
/// <param name="Succeeded">抽取是否成功。</param>
/// <param name="UsedVision">是否走了 vision 路（用于验证双路策略生效）。</param>
/// <param name="CostUsd">本次调用成本；单价表未配置时为 null。</param>
/// <param name="NeedsInfo">条目是否进「待确认」。</param>
/// <param name="SkipReason">跳过的原因；未跳过时为 null。</param>
public sealed record PipelineResult(
    Guid? EntryId,
    bool Succeeded,
    bool UsedVision,
    decimal? CostUsd,
    bool NeedsInfo,
    string? SkipReason)
{
    public bool WasSkipped => SkipReason is not null;

    internal static PipelineResult Skipped(string reason) =>
        new(null, false, false, null, false, reason);
}
