using System.Text.RegularExpressions;
using SkiaSharp;
using UglyToad.PdfPig;

namespace TaxHelper.Ai;

/// <summary>
/// 抽取前的输入准备：决定走<b>文本路</b>还是<b>vision 路</b>，并把内容整成模型能吃的形状。
/// <para>
/// 这个类是成本控制的关键。实测依据：<c>C:\pluto\报税2026-2027\ES</c> 下的 PDF 都是
/// iText 生成的<b>文字型</b>（带字体表），直接抽文本比走视觉模型准确且便宜约一个数量级；
/// 而 <c>日常\加油</c> 下是手机拍的热敏纸小票，只能走 vision。
/// </para>
/// </summary>
public sealed partial class DocumentPreparer(OpenAiOptions options)
{
    private readonly OpenAiOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// 文本路的最低字符数。低于此值认为 PDF 是扫描件（只有图片没有文字层），
    /// 转走 vision 路。
    /// </summary>
    private const int MinUsefulTextLength = 200;

    /// <summary>金额样式：<c>$1,277.00</c> / <c>64.14</c> 之类。</summary>
    [GeneratedRegex(@"\$?\s?\d{1,3}(,\d{3})*\.\d{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyPattern { get; }

    public async Task<PreparedInput> PrepareAsync(
        Stream content, string mimeType, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (IsPdf(mimeType))
        {
            var pdf = await ReadFullyAsync(content, ct).ConfigureAwait(false);
            var text = TryExtractPdfText(pdf, out var pageCount);

            if (IsUsefulText(text))
            {
                // 文本路。成本约为 vision 的十分之一，且对数字的保真度更高
                // —— 它读的是 PDF 里的字符，不是像素。
                return PreparedInput.FromText(text!, pageCount);
            }

            // 扫描件 PDF：没有文字层，光栅化后走 vision。
            var rasterised = TryRasterisePdfFirstPage(pdf);
            return rasterised is not null
                ? PreparedInput.FromImage(rasterised, pageCount,
                    "PDF 无可用文字层（疑似扫描件），已光栅化第一页")
                // 既抽不出文字、也栅格化不了：加密、损坏，或根本不是 PDF。
                // 不抛异常 —— 队列里一份坏文件不该让整批停下。原件已在 store 里，
                // 条目进人工复核由人去看。
                : PreparedInput.Unreadable(
                    "PDF 既无文字层也无法光栅化（可能加密或已损坏），需人工打开原件");
        }

        if (IsImage(mimeType))
        {
            var bytes = await ReadFullyAsync(content, ct).ConfigureAwait(false);
            return PreparedInput.FromImage(Downscale(bytes), pageCount: 1, note: null);
        }

        // 纯文本（少见，但历史导入和手工粘贴会走到）
        using var reader = new StreamReader(content);
        var raw = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        return PreparedInput.FromText(raw, pageCount: null);
    }

    /// <summary>
    /// 判据：文本存在、长度够、且<b>含金额样式</b>。
    /// <para>
    /// 第三个条件是必要的：有些 PDF 的文字层只有页眉页脚或水印，字符数够但没有
    /// 任何票据内容。这种情况下走文本路会得到一个自信但空洞的抽取结果 ——
    /// 比走 vision 慢一步失败要糟糕，因为它不报错。
    /// </para>
    /// </summary>
    private static bool IsUsefulText(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && text.Length >= MinUsefulTextLength
        && CurrencyPattern.IsMatch(text);

    private static string? TryExtractPdfText(byte[] pdf, out int? pageCount)
    {
        pageCount = null;
        try
        {
            using var doc = PdfDocument.Open(pdf);
            pageCount = doc.NumberOfPages;
            return string.Join("\n\n", doc.GetPages().Select(p => p.Text));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // PdfPig 对加密或损坏的 PDF 会抛。不让它中断管线 —— 转 vision 路兜底。
            return null;
        }
    }

    /// <summary>
    /// 光栅化 PDF 第一页。
    /// <para>
    /// 只取第一页是有意的：票据的关键信息（商家、日期、总额、GST）几乎总在第一页。
    /// 多页 PDF 通常是附了条款或历史流水。全部光栅化会让成本随页数线性增长，
    /// 换来的信息极少。<see cref="PreparedInput.PageCount"/> 会记录真实页数，
    /// 需要时可人工去看原件。
    /// </para>
    /// </summary>
    private byte[]? TryRasterisePdfFirstPage(byte[] pdf)
    {
        try
        {
            using var bitmap = PDFtoImage.Conversion.ToImage(pdf, page: 0, options: new()
            {
                // 300 DPI 对小票文字够用；再高只是放大噪点
                Dpi = 300,
            });
            return EncodeDownscaled(bitmap);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // PDFium 对加密/损坏/伪装成 PDF 的文件会抛。调用方负责兜底。
            return null;
        }
    }

    /// <summary>
    /// 缩到长边上限并重编码为 JPEG。
    /// <para>
    /// <b>不要为省 token 把上限往下调。</b>实测：票据降到长边 640 / q35 时，
    /// 抽取准确率从 7/7 掉到 4/7（ADR-019）。而在 1568 / q80 下，
    /// 429KB 的手机原图压到 155KB —— 已经省了 64%，再省的边际收益远小于风险。
    /// </para>
    /// </summary>
    private byte[] Downscale(byte[] imageBytes)
    {
        // 注意：SKBitmap.Decode 对无法识别的字节**会抛** ArgumentNullException
        // （Skia 内部找不到 codec），而不是返回 null。所以必须 try/catch，
        // 只判 null 是不够的 —— 这一点由单测钉住。
        SKBitmap? original = null;
        try
        {
            original = SKBitmap.Decode(imageBytes);
            if (original is null)
            {
                return imageBytes;
            }

            return EncodeDownscaled(original);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 损坏或不支持的格式（HEIC 在某些平台缺 codec 就会走到这里）。
            // 原样交给模型，让它报告读不出来，而不是中断整条管线。
            return imageBytes;
        }
        finally
        {
            original?.Dispose();
        }
    }

    private byte[] EncodeDownscaled(SKBitmap source)
    {
        var maxEdge = _options.MaxImageEdgePx;
        var longest = Math.Max(source.Width, source.Height);
        var scale = longest <= maxEdge ? 1.0 : (double)maxEdge / longest;

        var w = (int)Math.Round(source.Width * scale);
        var h = (int)Math.Round(source.Height * scale);

        using var resized = scale < 1.0
            ? source.Resize(new SKImageInfo(w, h),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            : source.Copy();

        using var image = SKImage.FromBitmap(resized ?? source);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, _options.JpegQuality);
        return data.ToArray();
    }

    private static bool IsPdf(string? mimeType) =>
        mimeType?.Contains("pdf", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsImage(string? mimeType) =>
        mimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;

    private static async Task<byte[]> ReadFullyAsync(Stream s, CancellationToken ct)
    {
        if (s is MemoryStream ms && ms.TryGetBuffer(out var buf))
        {
            return buf.AsSpan().ToArray();
        }

        using var copy = new MemoryStream();
        await s.CopyToAsync(copy, ct).ConfigureAwait(false);
        return copy.ToArray();
    }
}

/// <summary>
/// 准备好的模型输入。要么是文本，要么是一张 JPEG —— 不会同时是两者。
/// </summary>
/// <param name="Text">文本路的内容。走 vision 路时为 null。</param>
/// <param name="ImageJpeg">vision 路的 JPEG 字节。走文本路时为 null。</param>
/// <param name="PageCount">PDF 真实页数（即使只光栅化了第一页）。</param>
/// <param name="Note">
/// 路径选择的说明，落进日志和 <c>ExtractionResult</c>，便于事后解释
/// "为什么这张票走了 vision"。
/// </param>
public sealed record PreparedInput(
    string? Text,
    byte[]? ImageJpeg,
    int? PageCount,
    string? Note)
{
    /// <summary>是否走了 vision 路。对应 <c>ExtractionResult.UsedVision</c>。</summary>
    public bool UsedVision => ImageJpeg is not null;

    /// <summary>
    /// 文本和图片都拿不到 —— 文件加密、损坏，或格式不受支持。
    /// <para>抽取服务应当<b>直接返回失败而不调用模型</b>：没有内容可看，
    /// 调用只会浪费一次 token 换回一句"我读不出来"。</para>
    /// </summary>
    public bool IsUnreadable => Text is null && ImageJpeg is null;

    public static PreparedInput FromText(string text, int? pageCount) =>
        new(text, null, pageCount, null);

    public static PreparedInput FromImage(byte[] jpeg, int? pageCount, string? note) =>
        new(null, jpeg, pageCount, note);

    public static PreparedInput Unreadable(string note) =>
        new(null, null, null, note);
}
