using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaxHelper.Data;
using TaxHelper.Domain;
using TaxHelper.Storage;

namespace TaxHelper.Pipeline;

/// <summary>
/// 入库：存文件 → 建 <see cref="Document"/> 记录 → 入队。
/// <para>
/// 被三处共用：快速记账端点、web 拖拽上传、inbox watcher。共用一份的理由是
/// <b>去重（BR-08）必须在所有入口一致</b> —— 任一入口漏掉去重，
/// 同一张收据就会以两条账的形式进账本。
/// </para>
/// </summary>
public sealed class DocumentIntake(
    AppDbContext db,
    IFileStore fileStore,
    IIngestQueue queue,
    ILogger<DocumentIntake> logger)
{
    /// <summary>
    /// 收下一个文件。
    /// <para>
    /// <b>重复内容不会入队第二次</b>：SHA-256 命中已有 <see cref="Document"/> 时直接返回，
    /// 不重复花钱做抽取。这是 BR-08 在入库层的体现 —— 同一张收据你可能既截图又拍照。
    /// </para>
    /// </summary>
    public async Task<IntakeResult> IngestAsync(
        Stream content, string fileName, string mimeType,
        DocumentSourceKind source, string? userNote, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        // 客户端声明的 Content-Type 只是提示，字节才是真相。
        // 实测踩过：一个 PDF 被声明为 image/jpeg，于是走图片分支、解码失败、
        // 把 PDF 字节当 JPEG 发给视觉模型，换回一个 400 和一条失败条目。
        var sniffed = await ContentTypeSniffer
            .SniffAsync(content, fallback: mimeType, ct)
            .ConfigureAwait(false);

        if (!string.Equals(sniffed, mimeType, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogInformation(
                "{File} 声明为 {Declared}，实际内容是 {Sniffed}，按实际类型处理。",
                fileName, mimeType, sniffed);
        }

        var stored = await fileStore.PutAsync(content, fileName, ct).ConfigureAwait(false);

        var existing = await db.Documents
            .FirstOrDefaultAsync(d => d.Sha256 == stored.Sha256, ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            logger.LogInformation(
                "内容重复，跳过：{New} 与已有 {Existing} 哈希相同（BR-08）",
                fileName, existing.OriginalFileName);

            return new IntakeResult(existing.Id, IsDuplicate: true, Enqueued: false,
                $"内容与已有票据「{existing.OriginalFileName}」相同，未重复处理。");
        }

        var document = new Document
        {
            Sha256 = stored.Sha256,
            StorageKey = stored.StorageKey,
            OriginalFileName = fileName,
            MimeType = sniffed,
            SizeBytes = stored.SizeBytes,
            SourceKind = source,
        };

        db.Documents.Add(document);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // 先落库再入队，顺序很重要：反过来的话 worker 可能拿到一个
        // 数据库里还不存在的 DocumentId。
        await queue.EnqueueAsync(new IngestJob(document.Id, userNote), ct).ConfigureAwait(false);

        return new IntakeResult(document.Id, IsDuplicate: false, Enqueued: true, null);
    }
}

/// <param name="DocumentId">已入库票据的 id（重复时是已存在那一份的 id）。</param>
/// <param name="IsDuplicate">是否命中已有内容。</param>
/// <param name="Enqueued">是否入队等待抽取。重复内容不会入队。</param>
/// <param name="Message">给用户看的说明；正常情况为 null。</param>
public sealed record IntakeResult(
    Guid DocumentId, bool IsDuplicate, bool Enqueued, string? Message);
