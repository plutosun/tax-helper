using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaxHelper.Ai;

/// <summary>
/// 抽取结果的输出契约。
/// <para>
/// <b>这个 schema 锁死在代码里，不可由 UI 编辑</b>（ADR-007）。切口是刻意的：
/// prompt 是"怎么问"，可以频繁调优；schema 是"答案长什么样"，必须稳定。
/// </para>
/// <para>
/// 若 schema 可编辑，一个笔误就让反序列化炸掉、整条管线停摆；更糟的是历史
/// <c>ExtractionResult.RawJson</c> 结构不一致，「试跑 diff」失去可比性。
/// </para>
/// </summary>
public static class ExtractionSchema
{
    public const string Name = "receipt_extraction";

    /// <summary>
    /// OpenAI strict json_schema 的要求：每个 object 都要 <c>additionalProperties: false</c>，
    /// 且所有属性都必须列进 <c>required</c>（可选字段用 nullable 类型表达，不是省略）。
    /// </summary>
    public static string Json { get; } = """
    {
      "type": "object",
      "additionalProperties": false,
      "required": ["merchant", "merchant_abn", "tx_date", "gross_amount", "gst_amount",
                   "currency", "is_tax_invoice", "doc_kind", "line_items",
                   "category_name", "purpose", "confidence", "questions_for_user"],
      "properties": {
        "merchant":     { "type": ["string", "null"], "description": "商家名（支出）或客户名（收入），照票面写" },
        "merchant_abn": { "type": ["string", "null"], "description": "11 位 ABN。票面没有就填 null，不要推测" },
        "tx_date":      { "type": ["string", "null"], "description": "交易日期 YYYY-MM-DD。澳洲票据多为 DD/MM/YYYY，注意不要按美式解读" },
        "gross_amount": { "type": ["number", "null"], "description": "含税总额" },
        "gst_amount":   { "type": ["number", "null"], "description": "GST 额。票面列出就用票面值；不要用总额除以 11 反推整票" },
        "currency":     { "type": ["string", "null"], "description": "ISO 币种代码，澳洲票据通常 AUD" },
        "is_tax_invoice": { "type": "boolean", "description": "票面是否出现 Tax Invoice 字样。不要因为有 GST 金额就推断为 true" },
        "doc_kind":     { "type": "string", "enum": ["invoice", "receipt", "statement", "notice", "other"] },
        "line_items": {
          "type": "array",
          "description": "能读到的明细行。混合 GST 票据必须逐行给出 gst_amount 与 is_gst_free",
          "items": {
            "type": "object",
            "additionalProperties": false,
            "required": ["description", "qty", "unit_price", "line_total", "gst_amount", "is_gst_free"],
            "properties": {
              "description": { "type": "string" },
              "qty":         { "type": ["number", "null"] },
              "unit_price":  { "type": ["number", "null"] },
              "line_total":  { "type": ["number", "null"] },
              "gst_amount":  { "type": ["number", "null"] },
              "is_gst_free": { "type": "boolean", "description": "本行是否为 GST-free 项（如牛奶、水果、面包）" }
            }
          }
        },
        "category_name": { "type": "string", "description": "必须取自 prompt 提供的类目列表中的中文名，不得自创" },
        "purpose":       { "type": ["string", "null"], "description": "商业用途说明。主要来自用户备注，票面通常没有这个信息" },
        "confidence":    { "type": "number", "description": "0 到 1。不确定时调低，不要为了显得肯定而虚高" },
        "questions_for_user": {
          "type": "array",
          "description": "不确定的地方写成问题，而不是猜一个值填进字段",
          "items": { "type": "string" }
        }
      }
    }
    """;
}

/// <summary>模型返回的抽取结果。字段与 <see cref="ExtractionSchema.Json"/> 一一对应。</summary>
public sealed record ExtractionPayload
{
    [JsonPropertyName("merchant")] public string? Merchant { get; init; }
    [JsonPropertyName("merchant_abn")] public string? MerchantAbn { get; init; }
    [JsonPropertyName("tx_date")] public string? TxDate { get; init; }
    [JsonPropertyName("gross_amount")] public decimal? GrossAmount { get; init; }
    [JsonPropertyName("gst_amount")] public decimal? GstAmount { get; init; }
    [JsonPropertyName("currency")] public string? Currency { get; init; }
    [JsonPropertyName("is_tax_invoice")] public bool IsTaxInvoice { get; init; }
    [JsonPropertyName("doc_kind")] public string DocKind { get; init; } = "other";
    [JsonPropertyName("line_items")] public IReadOnlyList<ExtractionLine> LineItems { get; init; } = [];
    [JsonPropertyName("category_name")] public string CategoryName { get; init; } = string.Empty;
    [JsonPropertyName("purpose")] public string? Purpose { get; init; }
    [JsonPropertyName("confidence")] public decimal Confidence { get; init; }
    [JsonPropertyName("questions_for_user")] public IReadOnlyList<string> QuestionsForUser { get; init; } = [];

    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };
}

public sealed record ExtractionLine
{
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("qty")] public decimal? Qty { get; init; }
    [JsonPropertyName("unit_price")] public decimal? UnitPrice { get; init; }
    [JsonPropertyName("line_total")] public decimal? LineTotal { get; init; }
    [JsonPropertyName("gst_amount")] public decimal? GstAmount { get; init; }
    [JsonPropertyName("is_gst_free")] public bool IsGstFree { get; init; }
}
