using System.Threading.Channels;

namespace TaxHelper.Pipeline;

/// <summary>
/// 待处理票据队列。
/// <para>
/// <b>抽象成接口是为了 Azure 迁移</b>（ADR-006）：本地用
/// <see cref="ChannelIngestQueue"/>，Azure 上换成 Storage Queue + Event Grid
/// （blob 写入即触发）。<c>DocumentPipeline</c> 内部逻辑一行不改 ——
/// 它接收的是"一个待处理的 DocumentId"，不关心这个消息从哪来。
/// </para>
/// </summary>
public interface IIngestQueue
{
    ValueTask EnqueueAsync(IngestJob job, CancellationToken ct = default);

    IAsyncEnumerable<IngestJob> DequeueAllAsync(CancellationToken ct);

    /// <summary>当前排队数量。仅用于 <c>/health</c> 展示，不做流控决策。</summary>
    int PendingCount { get; }
}

/// <summary>
/// 一个待处理任务。
/// <para>
/// 刻意只带 <see cref="DocumentId"/> 和 <see cref="UserNote"/> ——
/// <b>不带文件内容</b>。内容在 <c>IFileStore</c> 里，凭 <c>StorageKey</c> 取。
/// 这样队列消息足够小，换成 Azure Storage Queue（单条消息 64KB 上限）时不会撞墙。
/// </para>
/// </summary>
/// <param name="DocumentId">已入库的 <c>Document</c> 主键。</param>
/// <param name="UserNote">
/// 用户录入时打的那句话。<b>会成为 <c>Entry.Purpose</c></b> ——
/// 这是票面上查不到的信息，必须随任务一起传递，不能丢。
/// </param>
public sealed record IngestJob(Guid DocumentId, string? UserNote);

/// <summary>
/// 本地实现：进程内 <see cref="Channel{T}"/>。
/// <para>
/// <b>无界队列</b>是有意的。有界队列在满时要么阻塞上传请求、要么丢任务，
/// 两者都不可接受 —— 票据是税务凭证。而实际排队量的上限是"用户一次拖进来多少张"，
/// 内存里放几百个 Guid 不构成问题。
/// </para>
/// <para>
/// ⚠️ 进程重启会丢掉未处理的任务。但<b>文件和 Document 记录已经落库</b>，
/// 所以不会丢数据 —— 重启后可以重新入队（Step 9 的扫描命令能做这件事）。
/// 这是选无界内存队列可接受的前提。
/// </para>
/// </summary>
public sealed class ChannelIngestQueue : IIngestQueue
{
    private readonly Channel<IngestJob> _channel =
        Channel.CreateUnbounded<IngestJob>(new UnboundedChannelOptions
        {
            SingleReader = true,   // 只有一个 ProcessingWorker 在读
            SingleWriter = false,  // 上传端点、watcher、CLI 都可能写
        });

    private int _pending;

    public int PendingCount => Volatile.Read(ref _pending);

    public async ValueTask EnqueueAsync(IngestJob job, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _pending);
        await _channel.Writer.WriteAsync(job, ct).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<IngestJob> DequeueAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var job in _channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            Interlocked.Decrement(ref _pending);
            yield return job;
        }
    }
}
