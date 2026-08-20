using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace TaxHelper.Ai;

/// <summary>抽取服务。实现分离出接口，便于测试时替换掉真实 API 调用。</summary>
public interface IExtractionService
{
    Task<ExtractionOutcome> ExtractAsync(
        PreparedInput input, string renderedPrompt, string? modelOverride = null,
        CancellationToken ct = default);
}

/// <summary>
/// 单次 OpenAI 调用完成抽取 + 归类（ADR-004）。
/// <para>
/// 为什么是单次而非两阶段：砍掉税法判断后（ADR-005），剩下的"抽事实"和"选类目"
/// 都是照票面办事的低风险任务。分两次调用要花两次 token 却不再解决任何问题。
/// </para>
/// <para>
/// ⚠️ 如果将来加回税务判断层，<b>两阶段的理由会重新成立</b> —— 届时判断应当是
/// 独立的第二次调用，不要塞回这个 prompt。见 docs/05-extension-seams.md §6.2。
/// </para>
/// </summary>
public sealed class OpenAiExtractionService(
    OpenAiOptions options,
    ILogger<OpenAiExtractionService> logger) : IExtractionService
{
    private readonly OpenAiOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly ILogger<OpenAiExtractionService> _logger = logger;

    public async Task<ExtractionOutcome> ExtractAsync(
        PreparedInput input, string renderedPrompt, string? modelOverride = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(renderedPrompt);

        var model = modelOverride ?? _options.Model;

        if (input.IsUnreadable)
        {
            // 没有内容可看，调用模型只会浪费一次 token 换回"我读不出来"。
            _logger.LogWarning("输入不可读，跳过模型调用：{Note}", input.Note);
            return ExtractionOutcome.Failed(
                model, Stopwatch.StartNew(), input.Note ?? "输入不可读");
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException(
                "未配置 OpenAI:Model。用 `tax-helper models` 列出可用 id，"
                + "再用 `tax-helper bakeoff` 在自己的票据上实测后再定（ADR-019）。");
        }

        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new InvalidOperationException(
                "未配置 OpenAI:ApiKey。用 dotnet user-secrets set 录入，不要写进 appsettings。");
        }

        var client = new ChatClient(model, _options.ApiKey);
        var message = BuildMessage(input, renderedPrompt);

        var chatOptions = new ChatCompletionOptions
        {
            ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                ExtractionSchema.Name,
                BinaryData.FromString(ExtractionSchema.Json),
                jsonSchemaIsStrict: true),
        };

        var sw = Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

            var completion = await client
                .CompleteChatAsync([message], chatOptions, timeout.Token)
                .ConfigureAwait(false);

            sw.Stop();

            var rawJson = completion.Value.Content[0].Text;
            var payload = JsonSerializer.Deserialize<ExtractionPayload>(
                rawJson, ExtractionPayload.SerializerOptions);

            if (payload is null)
            {
                return ExtractionOutcome.Failed(model, sw, "模型返回的 JSON 反序列化为 null");
            }

            var usage = completion.Value.Usage;
            var inTok = usage?.InputTokenCount ?? 0;
            var outTok = usage?.OutputTokenCount ?? 0;
            var cachedTok = usage?.InputTokenDetails?.CachedTokenCount ?? 0;

            return new ExtractionOutcome(
                Payload: payload,
                RawJson: rawJson,
                Model: model,
                InputTokens: inTok,
                OutputTokens: outTok,
                CostUsd: EstimateCost(model, inTok, cachedTok, outTok),
                LatencyMs: (int)sw.ElapsedMilliseconds,
                UsedVision: input.UsedVision,
                Error: null);
        }
        catch (JsonException ex)
        {
            // strict schema 理论上保证结构正确，走到这里说明 schema 与
            // ExtractionPayload 不同步了 —— 这是代码 bug，不是模型问题。
            sw.Stop();
            _logger.LogError(ex, "抽取结果反序列化失败。ExtractionSchema 与 ExtractionPayload 可能不同步。");
            return ExtractionOutcome.Failed(model, sw, $"JSON 反序列化失败：{ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            _logger.LogWarning(ex, "抽取调用失败：model={Model}", model);
            return ExtractionOutcome.Failed(model, sw, ex.Message);
        }
    }

    private static UserChatMessage BuildMessage(PreparedInput input, string prompt)
    {
        if (input.ImageJpeg is { } jpeg)
        {
            return new UserChatMessage(
                ChatMessageContentPart.CreateTextPart(prompt),
                ChatMessageContentPart.CreateImagePart(
                    BinaryData.FromBytes(jpeg), "image/jpeg",
                    // high detail：票据上的小数点和数字必须看清。
                    // low 会省 token，但读错一个数字直接进你的报税数字里。
                    ChatImageDetailLevel.High));
        }

        var sb = new StringBuilder(prompt)
            .AppendLine()
            .AppendLine()
            .AppendLine("# 票据文本内容")
            .AppendLine()
            .AppendLine(input.Text);

        return new UserChatMessage(ChatMessageContentPart.CreateTextPart(sb.ToString()));
    }

    /// <summary>
    /// 按配置的单价表估算成本。
    /// <para>
    /// <b>表里没有这个 model 时返回 null，而不是猜一个数。</b>
    /// 一个错的成本数字比没有数字更糟 —— 它会被当真，然后基于它做容量决策。
    /// </para>
    /// </summary>
    private decimal? EstimateCost(string model, int inputTokens, int cachedTokens, int outputTokens)
    {
        if (!_options.Pricing.TryGetValue(model, out var price))
        {
            return null;
        }

        // 缓存命中的 input 单独计价（通常是普通 input 的十分之一）。
        // 本系统的 prompt 有一大段稳定前缀会被命中，按普通单价算会系统性高估成本。
        var cachedRate = price.CachedInputPerMillion > 0m
            ? price.CachedInputPerMillion
            : price.InputPerMillion;
        var freshTokens = Math.Max(0, inputTokens - cachedTokens);

        return (freshTokens * price.InputPerMillion / 1_000_000m)
             + (cachedTokens * cachedRate / 1_000_000m)
             + (outputTokens * price.OutputPerMillion / 1_000_000m);
    }
}

/// <summary>一次抽取调用的结果。失败不抛异常，而是带着 <see cref="Error"/> 返回。</summary>
/// <remarks>
/// 为什么失败不抛：这个调用在后台队列里跑，一张票失败不该让整批停下。
/// 失败信息落进 <c>ExtractionResult.Error</c>，条目进人工复核。
/// </remarks>
public sealed record ExtractionOutcome(
    ExtractionPayload? Payload,
    string RawJson,
    string Model,
    int InputTokens,
    int OutputTokens,
    decimal? CostUsd,
    int LatencyMs,
    bool UsedVision,
    string? Error)
{
    public bool Succeeded => Error is null && Payload is not null;

    internal static ExtractionOutcome Failed(string model, Stopwatch sw, string error) =>
        new(null, "{}", model, 0, 0, null, (int)sw.ElapsedMilliseconds, false, error);
}
