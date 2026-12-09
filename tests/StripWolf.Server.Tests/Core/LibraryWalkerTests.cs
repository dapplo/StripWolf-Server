using StripWolf.Server.Core.Library;

namespace StripWolf.Server.Tests.Core;

public class LibraryWalkerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void Touch(string path, int size = 3)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
    }

    [Fact]
    public void Finds_series_folders_and_one_shots()
    {
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(temp.File("lib")).FullName;
        Touch(Path.Combine(root, "One Shot.cbz"), 7);
        Touch(Path.Combine(root, "cover.jpg"));
        Touch(Path.Combine(root, "Asterix", "Asterix 10.cbr"));
        Touch(Path.Combine(root, "Asterix", "Asterix 9.CBZ"));
        Touch(Path.Combine(root, "Asterix", "notes.txt"));
        Touch(Path.Combine(root, "Asterix", "Specials", "Special 1.pdf"));
        Touch(Path.Combine(root, "Publisher", "Batman", "Batman 1.epub"));
        Touch(Path.Combine(root, "Empty", "readme.md"));
        Touch(Path.Combine(root, ".hidden", "secret.cbz"));
        Touch(Path.Combine(root, "Asterix", ".partial.cbz"));
        Touch(Path.Combine(root, "@eaDir", "thumb.cbz"));
        File.SetLastWriteTimeUtc(Path.Combine(root, "One Shot.cbz"), new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        var scan = LibraryWalker.Scan(root, Token);

        Assert.Empty(scan.Errors);
        Assert.Equal(PathSafety.GetCanonicalPath(root), scan.Root);
        var oneShot = Assert.Single(scan.OneShots);
        Assert.Equal(("One Shot.cbz", 7L, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc)), (oneShot.FileName, oneShot.Size, oneShot.LastWriteUtc));
        Assert.Equal(["Asterix", "Specials", "Batman"], scan.Series.Select(s => s.Name));
        Assert.Equal(["Asterix 9.CBZ", "Asterix 10.cbr"], scan.Series[0].Books.Select(b => b.FileName));
        Assert.Equal(Path.Combine(scan.Root, "Asterix", "Asterix 9.CBZ"), scan.Series[0].Books[0].Path);
        Assert.Equal(Path.Combine(scan.Root, "Publisher", "Batman"), scan.Series[2].Path);
    }

    [Fact]
    public void Symbolic_links_may_not_escape_the_root_and_loops_end()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // creating symbolic links needs privileges there
        }

        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(temp.File("lib")).FullName;
        var outside = Directory.CreateDirectory(temp.File("outside")).FullName;
        Touch(Path.Combine(outside, "Stolen.cbz"));
        Touch(Path.Combine(outside, "single.cbz"));
        Touch(Path.Combine(root, "Series", "Book 1.cbz"));

        Directory.CreateSymbolicLink(Path.Combine(root, "Escape"), outside);
        Directory.CreateSymbolicLink(Path.Combine(root, "Escape2"), "../outside");
        File.CreateSymbolicLink(Path.Combine(root, "Series", "Linked.cbz"), Path.Combine(outside, "single.cbz"));
        Directory.CreateSymbolicLink(Path.Combine(root, "Series", "Loop"), root);
        Directory.CreateSymbolicLink(Path.Combine(root, "Alias"), Path.Combine(root, "Series"));
        File.CreateSymbolicLink(Path.Combine(root, "Inside.cbz"), Path.Combine(root, "Series", "Book 1.cbz"));
        File.CreateSymbolicLink(Path.Combine(root, "Broken.cbz"), Path.Combine(root, "nothing.cbz"));

        var scan = LibraryWalker.Scan(root, Token);

        var all = scan.Series.SelectMany(s => s.Books).Concat(scan.OneShots).ToList();
        Assert.DoesNotContain(all, b => b.FileName is "Stolen.cbz" or "single.cbz" or "Linked.cbz");
        Assert.All(all, b => Assert.True(PathSafety.IsUnder(PathSafety.GetCanonicalPath(b.Path), scan.Root), b.Path));

        // The series folder is visited once (either as itself or through the alias), the loop back to the root is cut
        Assert.Single(scan.Series);
        Assert.Contains(scan.OneShots, b => b.FileName == "Inside.cbz");
        Assert.Contains(scan.Errors, e => e.Path.EndsWith("Escape", StringComparison.Ordinal));
        Assert.Contains(scan.Errors, e => e.Path.EndsWith("Escape2", StringComparison.Ordinal));
        Assert.Contains(scan.Errors, e => e.Path.EndsWith("Linked.cbz", StringComparison.Ordinal));
    }

    [Fact]
    public void A_root_given_through_a_link_is_canonicalized()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempFolder();
        var real = Directory.CreateDirectory(temp.File("real")).FullName;
        Touch(Path.Combine(real, "S", "a.cbz"));
        var link = temp.File("link");
        Directory.CreateSymbolicLink(link, real);

        var scan = LibraryWalker.Scan(link + "/./S/..", Token);

        Assert.Equal(PathSafety.GetCanonicalPath(real), scan.Root);
        Assert.StartsWith(scan.Root, Assert.Single(scan.Series).Path, StringComparison.Ordinal);
    }

    [Fact]
    public void Unreadable_folders_are_recorded_and_skipped()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return; // root reads everything regardless of permissions
        }

        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(temp.File("lib")).FullName;
        Touch(Path.Combine(root, "Open", "a.cbz"));
        var locked = Path.Combine(root, "Locked");
        Touch(Path.Combine(locked, "b.cbz"));
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            var scan = LibraryWalker.Scan(root, Token);

            Assert.Equal(["Open"], scan.Series.Select(s => s.Name));
            Assert.Contains(scan.Errors, e => e.Path == locked);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void A_missing_root_throws_instead_of_returning_an_empty_library()
    {
        using var temp = new TempFolder();

        Assert.Throws<DirectoryNotFoundException>(() => LibraryWalker.Scan(temp.File("not-mounted"), Token));
    }

    [Fact]
    public void Path_containment()
    {
        Assert.True(PathSafety.IsUnder("/comics/a/b.cbz", "/comics"));
        Assert.True(PathSafety.IsUnder("/comics", "/comics/"));
        Assert.False(PathSafety.IsUnder("/comics-other/b.cbz", "/comics"));
        Assert.False(PathSafety.IsUnder("/etc/passwd", "/comics"));
    }
}
