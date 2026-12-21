using StripWolf.Server.Files;

namespace StripWolf.Server.Tests.Core;

public class FileCacheTests
{
    [Fact]
    public async Task Forgetting_a_file_works_on_linux_only_and_leaves_it_readable()
    {
        using var temp = new TempFolder();
        var path = temp.File("book.cbz");
        var data = new byte[256 * 1024];
        new Random(7).NextBytes(data);
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);
        _ = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(OperatingSystem.IsLinux(), new ComicFiles().ForgetCachedFile(path));
        Assert.Equal(data, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_missing_file_is_no_error()
    {
        using var temp = new TempFolder();
        Assert.False(new ComicFiles().ForgetCachedFile(temp.File("gone.cbz")));
    }

    [Fact]
    public async Task Forgetting_a_folder_drops_every_file_in_it_and_its_subfolders()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(Path.Join(temp.Path, "a", "b"));
        foreach (var name in new[] { "one.jpg", Path.Join("a", "two.jpg"), Path.Join("a", "b", "three.jpg") })
        {
            await File.WriteAllBytesAsync(Path.Join(temp.Path, name), [1, 2, 3], TestContext.Current.CancellationToken);
        }

        Assert.Equal(OperatingSystem.IsLinux() ? 3 : 0, new ComicFiles().ForgetCachedFiles(temp.Path));
        Assert.Equal(0, new ComicFiles().ForgetCachedFiles(Path.Join(temp.Path, "gone")));
    }

    [Fact]
    public async Task The_cached_part_of_a_file_is_measured_on_linux_only()
    {
        using var temp = new TempFolder();
        var path = temp.File("database.db");
        var data = new byte[1024 * 1024];
        new Random(3).NextBytes(data);
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);
        _ = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var files = new ComicFiles();

        var cached = files.CachedBytes(path);

        if (!OperatingSystem.IsLinux())
        {
            Assert.Null(cached);
            return;
        }
        Assert.NotNull(cached);
        Assert.InRange(cached.Value, 0, data.Length);
        var empty = temp.File("empty.db");
        await File.WriteAllBytesAsync(empty, [], TestContext.Current.CancellationToken);
        Assert.Equal(0, files.CachedBytes(empty));
        Assert.Null(files.CachedBytes(temp.File("gone.db")));
    }
}
