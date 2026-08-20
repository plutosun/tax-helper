namespace TaxHelper.Domain;

/// <summary>
/// 一次 AI 抽取调用的完整记录。
/// <para>
/// 这张表看起来像日志，实际上支撑三个功能，缺一不可：
/// </para>
/// <list type="number">
/// <item>
/// <b>「试跑 diff」</b>（Step 8）：改 prompt 后，用草稿版本对已入库票据重跑，
/// 与历史 <see cref="RawJson"/> 并排对比。没有它，编辑 prompt 就是闭眼开车——
/// 你永远不知道改动是变好还是变差。
/// </item>
/// <item>
/// <b>成本可见</b>：按月统计 <see cref="CostUsd"/>，避免 AI 花费失控而不自知。
/// </item>
/// <item>
/// <b>验证双路策略真的生效</b>：<see cref="UsedVision"/> 让你能确认文字型 PDF
/// 走的是便宜的文本路，而不是被悄悄降级到 vision。
/// </item>
/// </list>
/// </summary>
public class ExtractionResult
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>对应票据。纯文本录入（无票据）时为空。</summary>
    public Guid? DocumentId { get; set; }
    public Document? Document { get; set; }

    /// <summary>用的哪一版 prompt。这是版本永不覆盖的原因（ADR-007）。</summary>
    public Guid? PromptTemplateId { get; set; }
    public PromptTemplate? PromptTemplate { get; set; }

    /// <summary>实际调用的 model id。配置可改，所以要记下当时用的是哪个。</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>
    /// 模型返回的原始 JSON，存 PostgreSQL <c>jsonb</c>。
    /// <para>存 jsonb 而非 text 的理由：可以直接用 SQL 查询历史抽取结果的某个字段，
    /// 做离线对比时不必反序列化几百条记录。这是选 Postgres 的主要动机之一（ADR-002）。</para>
    /// </summary>
    public string RawJson { get; set; } = "{}";

    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }

    /// <summary>本次调用成本（USD）。按当时的单价算出后落库，不依赖后续价格表。</summary>
    public decimal? CostUsd { get; set; }

    public int LatencyMs { get; set; }

    /// <summary>
    /// 是否走了 vision 路。
    /// <para>false = 走 PdfPig 文本抽取（便宜）；true = 图片喂给视觉模型（约贵 10 倍）。
    /// 判据见 docs/03-ai-pipeline.md。</para>
    /// </summary>
    public bool UsedVision { get; set; }

    /// <summary>调用失败时的错误信息。成功为空。</summary>
    public string? Error { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
