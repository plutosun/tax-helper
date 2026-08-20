using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxHelper.Pipeline;

/// <summary>
/// 后台消费队列，逐份处理票据。
/// <para>
/// <b>串行处理</b>是有意的：并发调用 OpenAI 对几百张票的规模没有意义，
/// 而串行让日志可读、失败可定位、且不会撞 rate limit。
/// 真需要并行时，正确的做法是在 Azure 上多开 worker 实例，而不是在这里加并发。
/// </para>
/// </summary>
public sealed class ProcessingWorker(
    IIngestQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<ProcessingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("票据处理 worker 已启动。");

        await foreach (var job in queue.DequeueAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                // 每份票据一个独立 scope：DbContext 不能跨任务复用，
                // 而且一份失败不该污染下一份的 ChangeTracker。
                await using var scope = scopeFactory.CreateAsyncScope();
                var pipeline = scope.ServiceProvider.GetRequiredService<DocumentPipeline>();
                await pipeline.ProcessAsync(job, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // 一份票据处理崩了不能让 worker 退出 —— 否则后面排队的全部卡死，
                // 而用户看到的现象是"上传后什么都没发生"。
                logger.LogError(ex,
                    "处理票据 {DocumentId} 时发生未预期异常，已跳过该份继续处理后续。",
                    job.DocumentId);
            }
        }

        logger.LogInformation("票据处理 worker 已停止。");
    }
}
