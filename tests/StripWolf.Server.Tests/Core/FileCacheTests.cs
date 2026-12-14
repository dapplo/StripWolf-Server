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
}
