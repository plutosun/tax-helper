namespace TaxHelper.Domain;

/// <summary>
/// 票据文件（PDF / 图片）。
/// <para>
/// <b>内容寻址</b>（ADR-006）：文件在存储层的名字是内容的 SHA-256，不是原文件名。
/// 两个后果都是想要的——
/// </para>
/// <list type="bullet">
/// <item>天然去重：同一张收据你可能既截图又拍照存了两份，哈希相同就只存一份（BR-08）。</item>
/// <item>迁 Azure Blob 时 blob name 直接就是这个哈希，<see cref="StorageKey"/> 的值不用改。</item>
/// </list>
/// </summary>
public class Document
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>内容的 SHA-256（小写十六进制）。唯一索引，去重靠它。</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>
    /// 存储层的键。
    /// <para>本地实现是相对路径 <c>{sha[0..2]}/{sha}.{ext}</c>；
    /// 迁 Blob 后是 blob name。<b>两者是同一个值</b>，这是 ADR-006 的核心。</para>
    /// </summary>
    public string StorageKey { get; set; } = string.Empty;

    /// <summary>原始文件名。仅用于显示和溯源，不参与寻址。</summary>
    public string OriginalFileName { get; set; } = string.Empty;

    public string MimeType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    /// <summary>PDF 页数；图片为 1。</summary>
    public int? PageCount { get; set; }

    public DocumentSourceKind SourceKind { get; set; } = DocumentSourceKind.Unknown;

    public DateTimeOffset IngestedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<EntryDocument> Entries { get; } = [];
    public ICollection<ExtractionResult> ExtractionResults { get; } = [];
}
