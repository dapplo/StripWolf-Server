using StripWolf.Server.Application.Helpers;

namespace StripWolf.Server.Tests.Core;

/// <summary>The server's files on the helper's computer (<see cref="HelperFolderMap"/>)</summary>
public class HelperFolderMapTests
{
    [Fact]
    public void A_file_is_found_only_when_size_and_time_are_the_same()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "Spider", "Spider 1.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[100]);
        var time = File.GetLastWriteTimeUtc(path);
        var map = new HelperFolderMap([new HelperFolderPair("/comics/", folder.Path)]);

        Assert.Equal(path, map.Find(new HelperFile("/comics/Spider/Spider 1.cbz", 100, time))?.FullName);
        Assert.NotNull(map.Find(new HelperFile("/comics/Spider/Spider 1.cbz", 100, time.AddSeconds(1.5))));
        Assert.Null(map.Find(new HelperFile("/comics/Spider/Spider 1.cbz", 101, time)));
        Assert.Null(map.Find(new HelperFile("/comics/Spider/Spider 1.cbz", 100, time.AddSeconds(5))));
        Assert.Null(map.Find(new HelperFile("/comics/Spider/Spider 2.cbz", 100, time)));
    }

    [Theory]
    [InlineData("/comics/../etc/passwd")]
    [InlineData("/comics/a/../../b.cbz")]
    [InlineData("/comics/./b.cbz")]
    [InlineData("/comics")]
    [InlineData("/comics/")]
    [InlineData("/comicsX/b.cbz")]
    [InlineData("/other/b.cbz")]
    public void Nothing_outside_the_folder_is_read(string path) =>
        Assert.Null(new HelperFolderMap([new HelperFolderPair("/comics", "/mnt/comics")]).LocalPath(path));

    [Fact]
    public void The_longest_folder_wins_and_an_empty_one_is_not_here()
    {
        var map = new HelperFolderMap([new HelperFolderPair("/comics", "/mnt/a"), new HelperFolderPair("/comics/Deutsch", "/mnt/b"), new HelperFolderPair("/ebooks", "")]);
        Assert.Equal(Path.GetFullPath("/mnt/a/English/1.cbz"), map.LocalPath("/comics/English/1.cbz"));
        Assert.Equal(Path.GetFullPath("/mnt/b/1.cbz"), map.LocalPath("/comics/Deutsch/1.cbz"));
        Assert.Null(map.LocalPath("/ebooks/1.epub"));
    }

    [Fact]
    public void A_server_on_Windows_names_its_files_with_backslashes()
    {
        var map = new HelperFolderMap([new HelperFolderPair(@"D:\Comics\", "/mnt/comics")]);
        Assert.Equal(Path.GetFullPath("/mnt/comics/Spider/1.cbz"), map.LocalPath(@"d:\comics\Spider\1.cbz"));
        Assert.Null(map.LocalPath(@"D:\Comics\..\1.cbz"));
    }
}
