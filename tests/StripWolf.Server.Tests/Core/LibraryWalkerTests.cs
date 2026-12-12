using StripWolf.Server.Domain.Naming;
using StripWolf.Server.Domain.Artwork;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Library;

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
    public void A_folder_is_walked_alone_with_the_rules_of_the_whole_library()
    {
        using var temp = new TempFolder();
        var root = PathSafety.GetCanonicalPath(Directory.CreateDirectory(temp.File("lib")).FullName);
        Touch(Path.Combine(root, "One Shot.cbz"));
        Touch(Path.Combine(root, "Asterix", "Asterix 1.cbz"));
        Touch(Path.Combine(root, "Asterix", "Specials", "Special 1.cbz"));
        Touch(Path.Combine(root, "Asterix", "@eaDir", "Special 2.cbz"));
        Touch(Path.Combine(root, "Other", "Other 1.cbz"));

        var folder = LibraryWalker.ScanFolder(root, Path.Combine(root, "Asterix"), recursive: false, LibraryWalkerOptions.Default, Token);
        Assert.Empty(folder.OneShots);
        var series = Assert.Single(folder.Series);
        Assert.Equal((Path.Combine(root, "Asterix"), "Asterix"), (series.Path, series.Name));
        Assert.Equal(["Asterix 1.cbz"], series.Books.Select(book => book.FileName));

        var tree = LibraryWalker.ScanFolder(root, Path.Combine(root, "Asterix"), recursive: true, LibraryWalkerOptions.Default, Token);
        Assert.Equal(["Asterix", "Specials"], tree.Series.Select(s => s.Name));

        // the root's own files are one-shots, its folders are not entered
        var top = LibraryWalker.ScanFolder(root, root, recursive: false, LibraryWalkerOptions.Default, Token);
        Assert.Equal(["One Shot.cbz"], top.OneShots.Select(book => book.FileName));
        Assert.Empty(top.Series);

        Assert.Throws<DirectoryNotFoundException>(() => LibraryWalker.ScanFolder(root, Path.Combine(root, "Gone"), recursive: true, LibraryWalkerOptions.Default, Token));
        Assert.Throws<DirectoryNotFoundException>(() => LibraryWalker.ScanFolder(root, temp.Path, recursive: true, LibraryWalkerOptions.Default, Token));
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

    [Fact]
    public void Artwork_candidates_are_listed_only_when_asked_and_never_outside_the_root()
    {
        using var temp = new TempFolder();
        var root = Directory.CreateDirectory(temp.File("lib")).FullName;
        var outside = Directory.CreateDirectory(temp.File("outside")).FullName;
        Touch(Path.Combine(root, "Saga", "Saga 1.cbz"));
        Touch(Path.Combine(root, "Saga", "cover.JPG"), 5);
        Touch(Path.Combine(root, "Saga", "Saga 1.webp"));
        Touch(Path.Combine(root, "Saga", "notes.txt"));
        Touch(Path.Combine(root, "Saga", ".cover.jpg"));
        Touch(Path.Combine(root, "Lonely.cbz"));
        Touch(Path.Combine(root, "Lonely.png"));
        Touch(Path.Combine(root, "NoBooks", "cover.jpg"));
        Touch(Path.Combine(outside, "secret.jpg"));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(root, "Saga", "folder.jpg"), Path.Combine(outside, "secret.jpg"));
            File.CreateSymbolicLink(Path.Combine(root, "Saga", "poster.jpg"), Path.Combine(root, "Saga", "cover.JPG"));
        }

        Assert.Empty(LibraryWalker.Scan(root, Token).Series[0].Artwork ?? []);

        var scan = LibraryWalker.Scan(root, new LibraryWalkerOptions { CollectArtwork = true }, Token);
        Assert.Empty(scan.Errors);
        var saga = Assert.Single(scan.Series);
        var names = saga.Artwork!.Select(a => a.FileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(OperatingSystem.IsWindows() ? ["Saga 1.webp", "cover.JPG"] : ["Saga 1.webp", "cover.JPG", "poster.jpg"], names);
        Assert.Equal(5, saga.Artwork!.Single(a => a.FileName == "cover.JPG").Size);
        Assert.Equal("Lonely.png", Assert.Single(scan.RootArtwork).FileName);
        Assert.Equal(["cover.JPG"], LibraryWalker.ListArtwork(saga.Path, root)!.Where(a => a.FileName.StartsWith('c')).Select(a => a.FileName));
        Assert.Null(LibraryWalker.ListArtwork(outside, root));
    }

    [Theory]
    [InlineData("cover.jpg", true)]
    [InlineData("Folder.PNG", true)]
    [InlineData("poster.tbn", true)]
    [InlineData("series.webp", true)]
    [InlineData("default.gif", true)]
    [InlineData("cover.bmp", false)]
    [InlineData("cover-2.jpg", false)]
    [InlineData("covers.jpg", false)]
    public void Series_artwork_names_follow_Komga(string fileName, bool expected) => Assert.Equal(expected, LocalArtworkFiles.IsSeriesArtwork(fileName));

    [Theory]
    [InlineData("Saga 01.cbz", "Saga 01.jpg", true)]
    [InlineData("Saga 01.cbz", "saga 01.JPEG", true)]
    [InlineData("Saga 01.cbz", "Saga 01-2.png", true)]
    [InlineData("Saga 01.cbz", "Saga 01-12.webp", true)]
    [InlineData("Saga 01.cbz", "Saga 010.jpg", false)]
    [InlineData("Saga 01.cbz", "Saga 01-.jpg", false)]
    [InlineData("Saga 01.cbz", "Saga 01-a.jpg", false)]
    [InlineData("Saga 01.cbz", "Saga 01.txt", false)]
    [InlineData("Saga 01.cbz", "Saga 0.jpg", false)]
    [InlineData("Saga 1-2.cbz", "Saga 1-2-3.jpg", true)]
    public void Book_artwork_names_follow_Komga(string book, string fileName, bool expected)
    {
        Assert.Equal(expected, LocalArtworkFiles.IsBookArtwork(book, fileName));
        var candidate = new ScannedArtwork("/x/" + fileName, fileName, 1, DateTime.UnixEpoch);
        Assert.Equal(expected, LocalArtworkFiles.ForBook(book, LocalArtworkFiles.IndexForBooks([candidate])).Count == 1);
    }

    [Fact]
    public void Artwork_matches_come_in_natural_order()
    {
        ScannedArtwork File(string name) => new("/x/" + name, name, 1, DateTime.UnixEpoch);
        var candidates = new[] { File("Saga 1-10.jpg"), File("poster.jpg"), File("Saga 1-2.jpg"), File("Saga 1.jpg"), File("cover.jpg") };
        Assert.Equal(["Saga 1.jpg", "Saga 1-2.jpg", "Saga 1-10.jpg"], LocalArtworkFiles.ForBook("Saga 1.cbz", LocalArtworkFiles.IndexForBooks(candidates)).Select(a => a.FileName));
        Assert.Equal(["cover.jpg", "poster.jpg"], LocalArtworkFiles.ForSeries(candidates).Select(a => a.FileName));
    }

    [Fact]
    public void An_artwork_file_belongs_to_one_book_the_one_named_exactly_like_it()
    {
        ScannedArtwork File(string name) => new("/x/" + name, name, 1, DateTime.UnixEpoch);
        var index = LocalArtworkFiles.IndexForBooks([File("Saga 1.jpg"), File("Saga 1-2.jpg"), File("Saga 1-3.jpg")]);
        var names = LocalArtworkFiles.BookNames(["Saga 1.cbz", "saga 1-2.cbr"]);
        Assert.Equal(["Saga 1.jpg", "Saga 1-3.jpg"], LocalArtworkFiles.ForBook("Saga 1.cbz", index, names).Select(a => a.FileName));
        Assert.Equal(["Saga 1-2.jpg"], LocalArtworkFiles.ForBook("saga 1-2.cbr", index, names).Select(a => a.FileName));
    }
}
