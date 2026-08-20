using System.Text;
using TaxHelper.Storage;

namespace TaxHelper.Tests.Unit;

/// <summary>
/// 存储层：内容寻址与去重（BR-08）。
/// </summary>
public sealed class LocalFileStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"taxhelper-test-{Guid.CreateVersion7():N}");

    private LocalFileStore NewStore() => new(_root);

    private static Stream Bytes(string s) => new MemoryStream(Encoding.UTF8.GetBytes(s));

    [Fact(DisplayName = "BR-08 同一内容不同文件名 → 同一 StorageKey，且只存一份")]
    [Trait("Rule", "BR-08")]
    public async Task SameContentDifferentNames_DedupesToOneFile()
    {
        var store = NewStore();

        var first = await store.PutAsync(Bytes("receipt-content"), "IMG_2024.jpg");
        var second = await store.PutAsync(Bytes("receipt-content"), "screenshot-of-same.jpg");

        // 关键场景：同一张收据你可能既截图又拍照存了两份
        Assert.Equal(first.Sha256, second.Sha256);
        Assert.Equal(first.StorageKey, second.StorageKey);
        Assert.False(first.AlreadyExisted);
        Assert.True(second.AlreadyExisted);

        Assert.Single(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact(DisplayName = "不同内容 → 不同 StorageKey")]
    public async Task DifferentContent_GetsDifferentKeys()
    {
        var store = NewStore();

        var a = await store.PutAsync(Bytes("receipt-a"), "a.jpg");
        var b = await store.PutAsync(Bytes("receipt-b"), "b.jpg");

        Assert.NotEqual(a.StorageKey, b.StorageKey);
        Assert.Equal(2, Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length);
    }

    [Fact(DisplayName = "扩展名不同 → 视为不同对象（内容寻址保留扩展名的已知代价）")]
    public async Task SameContentDifferentExtension_StoredSeparately()
    {
        var store = NewStore();

        var jpg = await store.PutAsync(Bytes("same"), "x.jpg");
        var png = await store.PutAsync(Bytes("same"), "x.png");

        // 哈希相同但键不同 —— 这是 ContentHasher 保留扩展名的有意代价，
        // 换来 MIME 嗅探、预览和人工翻 store/ 目录的可用性。
        Assert.Equal(jpg.Sha256, png.Sha256);
        Assert.NotEqual(jpg.StorageKey, png.StorageKey);
    }

    [Fact(DisplayName = "StorageKey 形如 {前2位}/{完整哈希}{扩展名}")]
    public async Task StorageKey_UsesTwoCharShardPrefix()
    {
        var store = NewStore();
        var stored = await store.PutAsync(Bytes("shard-me"), "receipt.pdf");

        Assert.Equal($"{stored.Sha256[..2]}/{stored.Sha256}.pdf", stored.StorageKey);
        Assert.Equal(64, stored.Sha256.Length);
        Assert.True(stored.Sha256.All(c => char.IsAsciiDigit(c) || (c is >= 'a' and <= 'f')),
            "哈希必须是小写十六进制");
    }

    [Fact(DisplayName = "存入后可读回，内容逐字节一致")]
    public async Task RoundTrip_PreservesContentExactly()
    {
        var store = NewStore();
        const string content = "TAX INVOICE\nTotal: $64.14\nGST: $5.83\n轮胎矫正";

        var stored = await store.PutAsync(Bytes(content), "r.txt");

        await using var read = await store.OpenReadAsync(stored.StorageKey);
        using var reader = new StreamReader(read, Encoding.UTF8);
        Assert.Equal(content, await reader.ReadToEndAsync());
    }

    [Fact(DisplayName = "不可 Seek 的流（HTTP 上传）也能正确寻址")]
    public async Task NonSeekableStream_IsSpooledAndHashedCorrectly()
    {
        var store = NewStore();

        var viaSeekable = await store.PutAsync(Bytes("upload-body"), "a.jpg");
        var viaStream = await store.PutAsync(
            new NonSeekableStream(Encoding.UTF8.GetBytes("upload-body")), "b.jpg");

        // 同内容 → 同哈希，无论流能不能 Seek
        Assert.Equal(viaSeekable.Sha256, viaStream.Sha256);
    }

    [Theory(DisplayName = "越出根目录的存储键被拒绝")]
    [InlineData("../outside.jpg")]
    [InlineData("ab/../../outside.jpg")]
    [InlineData("..")]
    public async Task PathTraversalKeys_AreRejected(string evilKey)
    {
        var store = NewStore();
        await Assert.ThrowsAsync<ArgumentException>(() => store.ExistsAsync(evilKey));
    }

    [Fact(DisplayName = "读取不存在的键 → FileNotFoundException")]
    public async Task OpenRead_MissingKey_Throws()
    {
        var store = NewStore();
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => store.OpenReadAsync("ab/" + new string('a', 64) + ".jpg"));
    }

    [Fact(DisplayName = "并发存入同一内容不会产生重复文件或半份文件")]
    public async Task ConcurrentPutsOfSameContent_ProduceExactlyOneFile()
    {
        var store = NewStore();
        var payload = Encoding.UTF8.GetBytes(new string('x', 200_000));

        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => store.PutAsync(new MemoryStream(payload), "concurrent.bin")));

        Assert.Single(results.Select(r => r.StorageKey).Distinct());
        var files = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
        Assert.Single(files);
        // 没有遗留的 .part 半份文件
        Assert.DoesNotContain(".part", files[0], StringComparison.Ordinal);
        Assert.Equal(payload.Length, new FileInfo(files[0]).Length);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>模拟 HTTP 请求体：只能顺序读一遍，不能 Seek，也不知道长度。</summary>
    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, count);

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
