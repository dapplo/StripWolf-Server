using StripWolf.Archives;

namespace StripWolf.Server.Tests.Core;

/// <summary>The file under the archive readers: the same bytes as the file, with few reads</summary>
public class ReadAheadFileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (string Path, byte[] Content) Write(TempFolder folder, int length)
    {
        var content = new byte[length];
        new Random(length).NextBytes(content);
        var path = folder.File("file.bin");
        File.WriteAllBytes(path, content);
        return (path, content);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16 * 1024)]
    [InlineData(5_000_017)]
    public async Task Any_mix_of_jumps_and_reads_gives_the_bytes_of_the_file(int length)
    {
        using var folder = new TempFolder();
        var (path, content) = Write(folder, length);
        await using var file = new ReadAheadFile(path);
        Assert.Equal(length, file.Length);
        var random = new Random(7);
        var buffer = new byte[2_000_000];
        for (var step = 0; step < 3000; step++)
        {
            if (random.Next(4) == 0)
            {
                var target = random.NextInt64(length + 10);
                Assert.Equal(target, random.Next(3) switch
                {
                    0 => file.Seek(target, SeekOrigin.Begin),
                    1 => file.Seek(target - file.Position, SeekOrigin.Current),
                    _ => file.Seek(target - length, SeekOrigin.End),
                });
            }
            var from = file.Position;
            var wanted = random.Next(20) == 0 ? random.Next(buffer.Length) : random.Next(1, 40_000);
            var read = random.Next(2) == 0 ? file.Read(buffer, 0, wanted) : await file.ReadAsync(buffer.AsMemory(0, wanted), Ct);
            Assert.Equal(from + read, file.Position);
            Assert.True(read > 0 || wanted == 0 || from >= length);
            Assert.True(buffer.AsSpan(0, read).SequenceEqual(content.AsSpan((int)Math.Min(from, length), read)));
        }
        Assert.Throws<IOException>(() => file.Seek(-1, SeekOrigin.Begin));
    }

    [Fact]
    public void A_page_is_fetched_in_large_pieces_and_a_header_in_a_small_one()
    {
        using var folder = new TempFolder();
        var (path, _) = Write(folder, 8_000_000);
        using var file = new ReadAheadFile(path);
        var buffer = new byte[32 * 1024];
        for (var header = 0; header < 5; header++)
        {
            file.Position = header * 1_000_000;
            file.ReadExactly(buffer, 0, 30);
        }
        Assert.Equal((5, 5 * ReadAheadFile.SmallestRead), (file.Reads, file.BytesRead));

        file.Position = 4_500_000;
        for (var left = 3_000_000; left > 0; left -= buffer.Length)
        {
            file.ReadExactly(buffer, 0, Math.Min(left, buffer.Length));
        }
        // instead of 92
        Assert.InRange(file.Reads - 5, 1, 7);
        // at most one piece too much
        Assert.InRange(file.BytesRead - 5 * ReadAheadFile.SmallestRead, 3_000_000, 3_000_000 + ReadAheadFile.LargestRead);
    }
}
