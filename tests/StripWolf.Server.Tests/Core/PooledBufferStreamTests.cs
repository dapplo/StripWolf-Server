using StripWolf.Server.Application.IO;

namespace StripWolf.Server.Tests.Core;

public class PooledBufferStreamTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Writes_reads_and_seeks_across_blocks_like_a_memory_stream()
    {
        var data = new byte[(PooledBufferStream.BlockSize * 3) + 123];
        new Random(1).NextBytes(data);
        using var stream = new PooledBufferStream();
        stream.Write(data, 0, 1000);
        stream.Write(data.AsSpan(1000));
        Assert.Equal(data.Length, stream.Length);

        stream.Position = PooledBufferStream.BlockSize - 10;
        var middle = new byte[20];
        Assert.Equal(20, stream.Read(middle));
        Assert.Equal(data.AsSpan(PooledBufferStream.BlockSize - 10, 20).ToArray(), middle);

        stream.Seek(0, SeekOrigin.Begin);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        Assert.Equal(data, copy.ToArray());
        Assert.Equal(-1, stream.ReadByte());

        // overwrite in the middle, then past the end with a gap of zeros
        stream.Position = 5;
        stream.WriteByte(42);
        stream.Seek(10, SeekOrigin.End);
        stream.WriteByte(7);
        stream.Position = 0;
        var all = new byte[stream.Length];
        stream.ReadExactly(all);
        Assert.Equal(42, all[5]);
        Assert.Equal(new byte[10], all.AsSpan(data.Length, 10).ToArray());
        Assert.Equal(7, all[^1]);

        stream.SetLength(10);
        Assert.Equal(10, stream.Length);
    }

    [Fact]
    public async Task Copies_a_stream_up_to_a_limit()
    {
        var data = new byte[200_000];
        new Random(2).NextBytes(data);
        await using var copy = await PooledBufferStream.CopyFromAsync(new MemoryStream(data), data.Length, () => new IOException("too large"), Token);
        Assert.Equal(0, copy.Position);
        using var target = new MemoryStream();
        await copy.CopyToAsync(target, Token);
        Assert.Equal(data, target.ToArray());

        await Assert.ThrowsAsync<IOException>(() => PooledBufferStream.CopyFromAsync(new MemoryStream(data), data.Length - 1, () => new IOException("too large"), Token));
    }

    [Fact]
    public void Throws_after_disposal()
    {
        var stream = new PooledBufferStream();
        stream.Write([1, 2, 3]);
        stream.Dispose();
        stream.Dispose();
        Assert.False(stream.CanRead);
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
    }
}
