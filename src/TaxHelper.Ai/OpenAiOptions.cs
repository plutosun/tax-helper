namespace TaxHelper.Ai;

/// <summary>
/// OpenAI 调用配置。绑定 <c>appsettings.json</c> 的 <c>OpenAI</c> 节。
/// <para><see cref="ApiKey"/> 来自 <c>dotnet user-secrets</c>，不在 appsettings 里。</para>
/// </summary>
public sealed class OpenAiOptions
{
    public const string SectionName = "OpenAI";

    /// <summary>
    /// Model id。
    /// <para>
    /// <b>不要凭记忆写死。</b>选型依据见 docs/04-adr.md ADR-019 —— 用
    /// <c>tax-helper models</c> 列出账号真实可用的 id，再用
    /// <c>tax-helper bakeoff</c> 在自己的票据上实测。
    /// </para>
    /// </summary>
    public string Model { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// 图片长边上限（px）。默认 1568。
    /// <para>
    /// <b>不要为省 token 往下调。</b>实测把票据降到长边 640 / JPEG q35 时，
    /// 抽取准确率从 7/7 掉到 4/7 —— 图片质量比模型选择重要得多（ADR-019）。
    /// </para>
    /// </summary>
    public int MaxImageEdgePx { get; set; } = 1568;

    /// <summary>JPEG 编码质量。默认 80。</summary>
    public int JpegQuality { get; set; } = 80;

    /// <summary>低于此置信度的抽取结果进人工复核队列。</summary>
    public decimal ConfidenceThreshold { get; set; } = 0.75m;

    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// 每百万 token 单价（USD），按 model id 索引。
    /// <para>
    /// <b>表里没有当前 model 时，<c>ExtractionResult.CostUsd</c> 留空而不是猜。</b>
    /// 一个错的成本数字比没有数字更糟——它会被当真。
    /// </para>
    /// <para>单价从 OpenAI 定价页取，填进 appsettings 的 <c>OpenAI:Pricing</c> 节。</para>
    /// </summary>
    public Dictionary<string, ModelPricing> Pricing { get; } = [];
}

/// <summary>每百万 token 的单价（USD）。</summary>
public sealed class ModelPricing
{
    public decimal InputPerMillion { get; set; }

    /// <summary>
    /// 缓存命中的 input 单价，通常是普通 input 的十分之一。
    /// <para>
    /// 单独计价而不是并入 <see cref="InputPerMillion"/>：本系统的 prompt 有一大段
    /// 稳定前缀（公司画像 + 抽取规则 + 类目列表），会被自动缓存命中。
    /// 若按普通单价算，成本会被系统性高估。
    /// </para>
    /// <para>为 0 时按 <see cref="InputPerMillion"/> 计。</para>
    /// </summary>
    public decimal CachedInputPerMillion { get; set; }

    public decimal OutputPerMillion { get; set; }
}
