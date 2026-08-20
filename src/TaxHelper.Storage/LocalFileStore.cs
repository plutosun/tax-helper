namespace TaxHelper.Storage;

/// <summary>
/// 本地文件系统实现。布局 <c>{root}/{sha[0..2]}/{sha}{ext}</c>。
/// <para>
/// Azure 迁移时整个类被 <c>BlobFileStore</c> 替换，<b>调用方与数据库都不用改</b>
/// —— 因为 <see cref="StoredFile.StorageKey"/> 的值在两种实现下是同一个（ADR-006）。
/// </para>
/// </summary>
public sealed class LocalFileStore : IFileStore
{
    private readonly string _root;

    /// <param name="rootPath">存储根目录。相对路径按当前工作目录解析。</param>
    public LocalFileStore(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _root = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(_root);
    }

    public async Task<StoredFile> PutAsync(
        Stream content, string originalFileName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        // 不可 Seek 的流（HTTP 上传、网络流）先落到临时文件：
        // 内容寻址必须先算完整个内容的哈希才知道最终位置，做不到单遍流式写入。
        if (!content.CanSeek)
        {
            return await PutViaSpoolAsync(content, originalFileName, ct).ConfigureAwait(false);
        }

        var sha = await ContentHasher.ComputeSha256Async(content, ct).ConfigureAwait(false);
        var key = ContentHasher.BuildStorageKey(sha, originalFileName);
        var target = ResolvePath(key);

        if (File.Exists(target))
        {
            // BR-08：同一内容已存在，不写第二份。
            // 用磁盘上已有文件的长度而非流长度 —— 磁盘是真相源。
            return new StoredFile(sha, key, new FileInfo(target).Length, AlreadyExisted: true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var written = await WriteAtomicAsync(content, target, ct).ConfigureAwait(false);
        return new StoredFile(sha, key, written, AlreadyExisted: false);
    }

    private async Task<StoredFile> PutViaSpoolAsync(
        Stream content, string originalFileName, CancellationToken ct)
    {
        var spool = Path.Combine(Path.GetTempPath(), $"taxhelper-spool-{Guid.CreateVersion7():N}.tmp");
        try
        {
            await using (var fs = new FileStream(
                spool, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            await using var reread = new FileStream(
                spool, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            return await PutAsync(reread, originalFileName, ct).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(spool);
        }
    }

    /// <summary>
    /// 先写临时文件再原子改名。
    /// <para>
    /// 直接写目标路径的风险很具体：进程在写一半时被杀（关电脑、Ctrl-C），
    /// 留下的是一个<b>内容不完整但文件名是正确哈希</b>的文件。之后
    /// <c>File.Exists</c> 会认为它已存在并跳过，这份票据就永久损坏了 ——
    /// 而它是税务凭证。原子改名让这种半份文件不可能出现在目标位置。
    /// </para>
    /// </summary>
    private static async Task<long> WriteAtomicAsync(Stream content, string target, CancellationToken ct)
    {
        var temp = target + $".{Guid.CreateVersion7():N}.part";
        try
        {
            long written;
            await using (var fs = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(fs, ct).ConfigureAwait(false);
                written = fs.Length;
            }

            try
            {
                File.Move(temp, target);
            }
            catch (IOException) when (File.Exists(target))
            {
                // 并发写同一内容：另一个调用已经放好了。内容相同，无所谓谁赢。
                TryDelete(temp);
                return new FileInfo(target).Length;
            }

            return written;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default)
    {
        var path = ResolvePath(storageKey);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"存储中不存在该键：{storageKey}", storageKey);
        }

        Stream stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Task.FromResult(stream);
    }

    public Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default) =>
        Task.FromResult(File.Exists(ResolvePath(storageKey)));

    public Task DeleteAsync(string storageKey, CancellationToken ct = default)
    {
        TryDelete(ResolvePath(storageKey));
        return Task.CompletedTask;
    }

    /// <summary>
    /// 把存储键解析成绝对路径，并**拒绝逃出根目录**。
    /// <para>
    /// 键理论上都由 <see cref="ContentHasher.BuildStorageKey"/> 生成因而是安全的，
    /// 但它也会从数据库读出来、从 HTTP 参数传进来。一个含 <c>../</c> 的键
    /// 就能读到 <c>store/</c> 之外的任意文件。这类检查便宜，漏掉的代价不便宜。
    /// </para>
    /// </summary>
    private string ResolvePath(string storageKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageKey);

        var full = Path.GetFullPath(Path.Combine(_root, storageKey));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException($"存储键越出根目录：{storageKey}", nameof(storageKey));
        }

        return full;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // 清理失败不该掩盖真正的错误
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
