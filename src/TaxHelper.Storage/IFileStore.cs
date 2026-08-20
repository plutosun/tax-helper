namespace TaxHelper.Storage;

/// <summary>
/// 票据文件存储。<b>这是 Azure 迁移时唯一需要替换的接口</b>（ADR-006）。
/// <para>
/// 设计约束：所有方法只认<b>内容哈希</b>，不认路径。本地实现把哈希映射成
/// <c>{sha[0..2]}/{sha}.{ext}</c>，Blob 实现把它当 blob name —— 两者的
/// <see cref="StoredFile.StorageKey"/> 是同一个值，所以数据库里已有的记录
/// 迁移后不用改。
/// </para>
/// <para>
/// 接口里没有 "列出目录"、"重命名"、"移动" 这类操作，是刻意的：
/// 内容寻址下这些概念不存在，加进来只会诱使调用方依赖本地文件系统的语义。
/// </para>
/// </summary>
public interface IFileStore
{
    /// <summary>
    /// 存入一份内容。
    /// <para>
    /// <b>幂等</b>：同一内容重复存入不会产生第二份，返回的
    /// <see cref="StoredFile.AlreadyExisted"/> 为 true。这是 BR-08 去重的基础
    /// —— 同一张收据你可能既截图又拍照存了两份。
    /// </para>
    /// </summary>
    /// <param name="content">文件内容。方法内部会读到末尾以计算哈希。</param>
    /// <param name="originalFileName">原始文件名，仅用于推断扩展名与溯源，不参与寻址。</param>
    Task<StoredFile> PutAsync(
        Stream content, string originalFileName, CancellationToken ct = default);

    /// <summary>打开一份已存内容用于读取。不存在时抛 <see cref="FileNotFoundException"/>。</summary>
    Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default);

    Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default);

    /// <summary>
    /// 删除。
    /// <para>
    /// <b>正常业务流程不应调用它。</b>票据是税务凭证，需长期留存。
    /// 存在这个方法只为两个场景：清理失败的半份写入，以及测试。
    /// </para>
    /// </summary>
    Task DeleteAsync(string storageKey, CancellationToken ct = default);
}

/// <summary>一份已存入的文件。</summary>
/// <param name="Sha256">内容的 SHA-256，小写十六进制 64 字符。</param>
/// <param name="StorageKey">
/// 存储键。本地是相对路径，Blob 是 blob name —— <b>同一个值</b>，见 ADR-006。
/// </param>
/// <param name="SizeBytes">内容字节数。</param>
/// <param name="AlreadyExisted">
/// true 表示这份内容此前已存在，本次没有写入新数据。调用方据此走 BR-08 去重分支。
/// </param>
public sealed record StoredFile(
    string Sha256,
    string StorageKey,
    long SizeBytes,
    bool AlreadyExisted);
