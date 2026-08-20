using System.Text;
using SkiaSharp;
using TaxHelper.Ai;

namespace TaxHelper.Tests.Unit;

/// <summary>
/// 输入准备：文本路 vs vision 路的选择，以及图片降采样。
/// <para>
/// 这个类是成本控制的关键点：文本路成本约为 vision 的十分之一。
/// 走错路不会报错，只会静静多花十倍钱——所以路径选择必须有测试。
/// </para>
/// <para>
/// PDF 的两条分支（文字型 / 扫描件）无法用合成数据可靠构造，由 CLI 端到端
/// 验证覆盖，结果记录在 docs/03-ai-pipeline.md。
/// </para>
/// </summary>
public sealed class DocumentPreparerTests
{
    private static readonly OpenAiOptions Options = new()
    {
        Model = "test-model",
        ApiKey = "test",
        MaxImageEdgePx = 1568,
        JpegQuality = 80,
    };

    private static DocumentPreparer New(int maxEdge = 1568) =>
        new(new OpenAiOptions { MaxImageEdgePx = maxEdge, JpegQuality = 80 });

    /// <summary>生成一张指定尺寸的测试图（渐变，避免被 JPEG 压成几个字节）。</summary>
    private static byte[] MakeJpeg(int width, int height)
    {
        using var bmp = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bmp);
        using var paint = new SKPaint();
        for (var y = 0; y < height; y += 4)
        {
            paint.Color = new SKColor((byte)(y % 256), (byte)((y * 3) % 256), 128);
            canvas.DrawRect(0, y, width, 4, paint);
        }

        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    [Fact(DisplayName = "图片走 vision 路")]
    public async Task ImageMime_UsesVisionPath()
    {
        var result = await New().PrepareAsync(
            new MemoryStream(MakeJpeg(800, 600)), "image/jpeg");

        Assert.True(result.UsedVision);
        Assert.NotNull(result.ImageJpeg);
        Assert.Null(result.Text);
        Assert.Equal(1, result.PageCount);
    }

    [Fact(DisplayName = "纯文本走文本路，vision token 为零")]
    public async Task PlainText_UsesTextPath()
    {
        var text = "TAX INVOICE\nBudget Petrol\nSale Total: $64.14\nTAX total in sale: $5.83";
        var result = await New().PrepareAsync(
            new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain");

        Assert.False(result.UsedVision);
        Assert.Null(result.ImageJpeg);
        Assert.Contains("64.14", result.Text, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "超过长边上限的图片被缩到上限内")]
    [InlineData(3000, 4000, 1568)]   // 竖图，手机拍照的典型形状
    [InlineData(4000, 3000, 1568)]   // 横图
    [InlineData(1080, 1920, 1568)]   // 加油小票的真实尺寸
    public async Task OversizedImage_IsDownscaledToLimit(int w, int h, int maxEdge)
    {
        var result = await New(maxEdge).PrepareAsync(
            new MemoryStream(MakeJpeg(w, h)), "image/jpeg");

        using var decoded = SKBitmap.Decode(result.ImageJpeg);
        Assert.True(Math.Max(decoded.Width, decoded.Height) <= maxEdge,
            $"长边 {Math.Max(decoded.Width, decoded.Height)} 超过上限 {maxEdge}");

        // 长宽比必须保持 —— 拉伸变形会直接损害数字识别
        var ratioBefore = (double)w / h;
        var ratioAfter = (double)decoded.Width / decoded.Height;
        Assert.True(Math.Abs(ratioBefore - ratioAfter) < 0.01,
            $"长宽比从 {ratioBefore:F3} 变成 {ratioAfter:F3}");
    }

    [Fact(DisplayName = "小于上限的图片不放大（放大只是插值，不增加信息）")]
    public async Task SmallImage_IsNotUpscaled()
    {
        var result = await New().PrepareAsync(
            new MemoryStream(MakeJpeg(600, 400)), "image/jpeg");

        using var decoded = SKBitmap.Decode(result.ImageJpeg);
        Assert.Equal(600, decoded.Width);
        Assert.Equal(400, decoded.Height);
    }

    [Fact(DisplayName = "降采样显著减小体积 —— 这是省 vision token 的实际来源")]
    public async Task Downscaling_ReducesPayloadSize()
    {
        var original = MakeJpeg(3000, 4000);
        var result = await New().PrepareAsync(new MemoryStream(original), "image/jpeg");

        Assert.True(result.ImageJpeg!.Length < original.Length / 2,
            $"原图 {original.Length / 1024}KB → 处理后 {result.ImageJpeg.Length / 1024}KB，"
            + "压缩比不足一半，降采样可能没生效");
    }

    [Fact(DisplayName = "无法解码的图片不抛异常中断管线，原样交给模型")]
    public async Task UndecodableImage_DoesNotThrow()
    {
        var garbage = new byte[] { 0xFF, 0xD8, 0x00, 0x01, 0x02, 0x03 };

        // 队列里一张坏图不该让整批停下。让模型自己报告读不出来，
        // 条目进人工复核 —— 比抛异常丢掉这张票据好。
        var result = await New().PrepareAsync(new MemoryStream(garbage), "image/jpeg");

        Assert.True(result.UsedVision);
        Assert.NotNull(result.ImageJpeg);
    }

    [Fact(DisplayName = "损坏的 PDF 回退到 vision 路而不是崩溃")]
    public async Task CorruptPdf_FallsBackWithoutThrowing()
    {
        // PdfPig 对损坏/加密的 PDF 会抛。管线必须扛住。
        var notReallyPdf = Encoding.UTF8.GetBytes("%PDF-1.4\n这不是一个有效的 PDF");

        var ex = await Record.ExceptionAsync(() =>
            New().PrepareAsync(new MemoryStream(notReallyPdf), "application/pdf"));

        Assert.Null(ex);
    }

    [Fact(DisplayName = "PreparedInput.UsedVision 与 ExtractionResult.UsedVision 语义一致")]
    public void PreparedInput_UsedVisionReflectsImagePresence()
    {
        Assert.False(PreparedInput.FromText("x", 1).UsedVision);
        Assert.True(PreparedInput.FromImage([1, 2, 3], 1, null).UsedVision);
    }

    [Fact(DisplayName = "Options 默认值与 appsettings 保持一致（1568 / q80）")]
    public void DefaultOptions_MatchDocumentedValues()
    {
        var o = new OpenAiOptions();

        // 这两个数字有实测依据：降到 640/q35 时抽取准确率从 7/7 掉到 4/7（ADR-019）。
        // 如果有人改了默认值，这个测试会提醒他去看 ADR。
        Assert.Equal(1568, o.MaxImageEdgePx);
        Assert.Equal(80, o.JpegQuality);
        Assert.Equal(Options.MaxImageEdgePx, o.MaxImageEdgePx);
    }
}
