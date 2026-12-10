using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Reading;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The bounded on-disk caches of rendered pages and converted CBZs</summary>
public class DiskCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_least_recently_used_files_are_evicted_down_to_90_percent()
    {
        using var temp = new TempFolder();
        var cache = new DiskCache(temp.Path, 1000, NullLogger.Instance);

        for (var i = 0; i < 5; i++)
        {
            Assert.True(await cache.WriteAsync($"f{i}.jpg", new byte[200], Ct));
            await Task.Delay(5, Ct);
        }
        Assert.Equal(1000, cache.TotalBytes);
        Assert.NotNull(cache.TryGet("f0.jpg")); // f0 is now the most recent
        Assert.True(await cache.WriteAsync("f5.jpg", new byte[200], Ct));

        Assert.True(cache.TotalBytes <= 900);
        Assert.NotNull(cache.TryGet("f0.jpg"));
        Assert.NotNull(cache.TryGet("f5.jpg"));
        Assert.Null(cache.TryGet("f1.jpg"));
        Assert.Null(cache.TryGet("f2.jpg"));
        Assert.Equal(cache.Count, Directory.GetFiles(temp.Path).Length);
    }

    [Fact]
    public async Task A_file_larger_than_the_cache_is_not_stored()
    {
        using var temp = new TempFolder();
        var cache = new DiskCache(temp.Path, 100, NullLogger.Instance);

        Assert.False(await cache.WriteAsync("big.cbz", new byte[101], Ct));
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Theory]
    [InlineData("../evil.jpg")]
    [InlineData("a/b.jpg")]
    [InlineData(".hidden")]
    [InlineData("")]
    [InlineData("a b.jpg")]
    public async Task Names_that_could_leave_the_folder_are_refused(string name)
    {
        using var temp = new TempFolder();
        var cache = new DiskCache(temp.Path, 1000, NullLogger.Instance);

        Assert.False(DiskCache.IsValidName(name));
        Assert.Null(cache.TryGet(name));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.WriteAsync(name, new byte[1], Ct));
    }

    [Fact]
    public async Task A_restart_sweeps_temp_files_and_keeps_and_trims_the_rest()
    {
        using var temp = new TempFolder();
        var cache = new DiskCache(temp.Path, 1000, NullLogger.Instance);
        await cache.WriteAsync("a-1.jpg", new byte[400], Ct);
        await cache.WriteAsync("a-2.jpg", new byte[400], Ct);
        await cache.WriteAsync("b-1.jpg", new byte[100], Ct);
        File.WriteAllBytes(cache.NewTempPath(), new byte[10]);

        var restarted = new DiskCache(temp.Path, 1000, NullLogger.Instance);
        Assert.Equal((3, 900L), (restarted.Count, restarted.TotalBytes));
        Assert.DoesNotContain(Directory.GetFiles(temp.Path), file => Path.GetFileName(file).StartsWith('.'));

        Assert.Equal(2, restarted.RemoveByPrefix("a-"));
        Assert.Equal((1, 100L), (restarted.Count, restarted.TotalBytes));

        var smaller = new DiskCache(temp.Path, 50, NullLogger.Instance);
        Assert.Equal(0, smaller.Count);
        Assert.Empty(Directory.GetFiles(temp.Path));
    }
}
