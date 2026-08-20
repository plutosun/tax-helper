namespace TaxHelper.Storage;

/// <summary>
/// 从文件的魔术字节判断真实类型。
/// <para>
/// <b>为什么不能信客户端声明的 Content-Type</b>：实测踩到过 —— 一个 PDF 被声明为
/// <c>image/jpeg</c>，于是走了图片分支，解码失败后原样发给视觉模型，
/// 换回一个 HTTP 400 和一条失败条目。而手机浏览器、配置不当的客户端、
/// 以及用户手工改过扩展名的文件，都会产生错的声明。
/// </para>
/// <para>
/// <b>声明是提示，字节是真相。</b>代价是读前 16 个字节，收益是省掉一次
/// 无意义的 API 调用和一条需要人工返工的失败条目。
/// </para>
/// </summary>
public static class ContentTypeSniffer
{
    /// <summary>嗅探所需的最大前缀长度。</summary>
    public const int HeaderBytes = 16;

    /// <summary>
    /// 从内容前缀判断 MIME 类型。无法识别时返回 <paramref name="fallback"/>。
    /// </summary>
    public static string Sniff(ReadOnlySpan<byte> header, string fallback = "application/octet-stream")
    {
        // PDF: "%PDF"
        if (StartsWith(header, "%PDF"u8))
        {
            return "application/pdf";
        }

        // JPEG: FF D8 FF
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return "image/jpeg";
        }

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (StartsWith(header, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return "image/png";
        }

        // GIF: "GIF8"
        if (StartsWith(header, "GIF8"u8))
        {
            return "image/gif";
        }

        // WebP: "RIFF" .... "WEBP"
        if (StartsWith(header, "RIFF"u8) && header.Length >= 12
            && header[8..12].SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }

        // HEIC/HEIF: 前 4 字节是 box 长度，紧接 "ftyp"，再看 brand。
        // iPhone 默认存 HEIC，所以这个分支实际会被命中。
        if (header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = header[8..12];
            if (brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8)
                || brand.SequenceEqual("hevc"u8) || brand.SequenceEqual("mif1"u8)
                || brand.SequenceEqual("msf1"u8) || brand.SequenceEqual("heim"u8))
            {
                return "image/heic";
            }
        }

        // Office 文档（docx/xlsx）本质是 zip："PK\x03\x04"。
        // 不细分：这类文件不是票据，识别管线不该处理它们。
        if (StartsWith(header, [0x50, 0x4B, 0x03, 0x04]))
        {
            return "application/zip";
        }

        return fallback;
    }

    /// <summary>
    /// 读流的前缀做嗅探，并把流位置复原。
    /// <para>流不可 Seek 时无法复原，直接返回 <paramref name="fallback"/> ——
    /// 消耗掉的字节比错判的类型更难补救。</para>
    /// </summary>
    public static async Task<string> SniffAsync(
        Stream content, string fallback = "application/octet-stream",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (!content.CanSeek)
        {
            return fallback;
        }

        var start = content.Position;
        var buffer = new byte[HeaderBytes];
        var read = await content.ReadAtLeastAsync(
            buffer, HeaderBytes, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        content.Position = start;

        return Sniff(buffer.AsSpan(0, read), fallback);
    }

    /// <summary>
    /// 视觉模型是否接受这种格式。
    /// <para>
    /// HEIC 不在其中 —— 需要先转码。这一点必须在发请求<b>之前</b>知道，
    /// 否则就是花一次调用换一个 400。
    /// </para>
    /// </summary>
    public static bool IsVisionSupported(string mimeType) => mimeType switch
    {
        "image/jpeg" or "image/png" or "image/gif" or "image/webp" => true,
        _ => false,
    };

    private static bool StartsWith(ReadOnlySpan<byte> header, ReadOnlySpan<byte> prefix) =>
        header.Length >= prefix.Length && header[..prefix.Length].SequenceEqual(prefix);
}
