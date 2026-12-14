using System.Text;
using StripWolf.Server.Files.Hashing;

namespace StripWolf.Server.Tests.Core;

public class FileHasherTests
{
    [Fact]
    public async Task Hashes_like_komga_xxh3_128()
    {
        using var temp = new TempFolder();
        var empty = temp.File("empty.bin");
        await File.WriteAllBytesAsync(empty, [], TestContext.Current.CancellationToken);

        // Reference value of XXH3-128 (seed 0) for empty input, canonical big-endian hex
        Assert.Equal("99aa06d3014798d86001c324468d497f", await FileHasher.ComputeXxh128Async(empty, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Streaming_matches_one_shot_hashing()
    {
        using var temp = new TempFolder();
        var path = temp.File("data.bin");
        var data = new byte[1_000_003];
        new Random(42).NextBytes(data);
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);

        var hash = await FileHasher.ComputeXxh128Async(path, TestContext.Current.CancellationToken);

        Assert.Equal(FileHasher.ComputeXxh128(data), hash);
        Assert.Equal(32, hash.Length);
        Assert.Equal(hash.ToLowerInvariant(), hash);
        Assert.NotEqual(FileHasher.ComputeXxh128(Encoding.ASCII.GetBytes("komga")), hash);
    }

    [Fact]
    public async Task Hashing_can_be_cancelled()
    {
        using var temp = new TempFolder();
        var path = temp.File("data.bin");
        await File.WriteAllBytesAsync(path, new byte[1024], TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileHasher.ComputeXxh128Async(path, new CancellationToken(true)));
    }

    [Fact]
    public async Task Sync_hashing_over_several_reads_matches_one_shot_hashing()
    {
        using var temp = new TempFolder();
        var path = temp.File("data.bin");
        // more than two reads of FileHasher.ReadSize, the last one partial
        var data = new byte[FileHasher.ReadSize * 2 + 12_345];
        new Random(7).NextBytes(data);
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);

        Assert.Equal(FileHasher.ComputeXxh128(data), FileHasher.ComputeXxh128(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Reading_through_reads_the_whole_file()
    {
        using var temp = new TempFolder();
        var path = temp.File("data.bin");
        await File.WriteAllBytesAsync(path, new byte[FileHasher.ReadSize + 17], TestContext.Current.CancellationToken);
        var empty = temp.File("empty.bin");
        await File.WriteAllBytesAsync(empty, [], TestContext.Current.CancellationToken);

        Assert.Equal(FileHasher.ReadSize + 17, FileHasher.ReadThrough(path, TestContext.Current.CancellationToken));
        Assert.Equal(0, FileHasher.ReadThrough(empty, TestContext.Current.CancellationToken));
        Assert.ThrowsAny<OperationCanceledException>(() => FileHasher.ReadThrough(path, new CancellationToken(true)));
    }
}
