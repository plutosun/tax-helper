using System.Security.Cryptography;

namespace TaxHelper.Storage;

/// <summary>
/// 内容寻址的哈希与键计算。
/// <para>
/// 用 SHA-256 而非 MD5/SHA-1：这些哈希会成为文件的<b>永久身份</b>，
/// 一旦写进数据库和 blob name 就很难换。选一个不会在系统生命周期内被弃用的。
/// </para>
/// </summary>
public static class ContentHasher
{
    /// <summary>
    /// 计算流的 SHA-256（小写十六进制）。会把流读到末尾。
    /// <para>若流可 Seek，读完后回到原位置，方便调用方接着用同一个流写入。</para>
    /// </summary>
    public static async Task<string> ComputeSha256Async(
        Stream content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var start = content.CanSeek ? content.Position : 0L;
        var hash = await SHA256.HashDataAsync(content, ct).ConfigureAwait(false);

        if (content.CanSeek)
        {
            content.Position = start;
        }

        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// 由哈希和原文件名算出存储键：<c>{sha[0..2]}/{sha}{ext}</c>
    /// </summary>
    /// <remarks>
    /// <b>为什么要分两级目录</b>：单目录放几千个文件时，Windows 资源管理器和
    /// 某些备份工具会变慢。用哈希前两位分 256 个桶，是内容寻址存储的标准做法
    /// （git 的 objects 目录同理）。
    /// <para>
    /// <b>为什么保留扩展名</b>：内容寻址本不需要它，但 MIME 嗅探、图片预览、
    /// 以及人工去 <c>store/</c> 目录里翻文件时都要靠它。代价是同一内容用不同
    /// 扩展名上传会存两份 —— 实际不会发生，因为扩展名由内容决定而非用户随意填。
    /// </para>
    /// </remarks>
    public static string BuildStorageKey(string sha256, string originalFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);

        if (sha256.Length != 64)
        {
            throw new ArgumentException(
                $"SHA-256 应为 64 个十六进制字符，收到 {sha256.Length} 个。", nameof(sha256));
        }

        var ext = NormalizeExtension(originalFileName);
        return $"{sha256[..2]}/{sha256}{ext}";
    }

    /// <summary>
    /// 取出并规范化扩展名：小写、只保留字母数字、长度上限 10。
    /// <para>
    /// 收紧到字母数字是安全考虑：扩展名会拼进文件路径，而文件名来自用户上传
    /// 和手机相册，可能含路径分隔符或其他有害字符。
    /// </para>
    /// </summary>
    private static string NormalizeExtension(string? originalFileName)
    {
        if (string.IsNullOrWhiteSpace(originalFileName))
        {
            return string.Empty;
        }

        var ext = Path.GetExtension(originalFileName);
        if (string.IsNullOrEmpty(ext) || ext.Length < 2)
        {
            return string.Empty;
        }

        var cleaned = new string([.. ext[1..].Where(char.IsLetterOrDigit)]).ToLowerInvariant();
        return cleaned.Length is 0 or > 10 ? string.Empty : $".{cleaned}";
    }
}
