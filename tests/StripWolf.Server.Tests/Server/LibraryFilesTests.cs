using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The write guard every file write under a library root goes through</summary>
public sealed class LibraryFilesTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _root;
    private readonly string _outside;
    private readonly Library _writable;
    private readonly Library _readOnly;

    public LibraryFilesTests()
    {
        _root = _folder.File("library");
        _outside = _folder.File("outside");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        _writable = new Library { Id = "W", Root = _root, Writable = true };
        _readOnly = _writable with { Writable = false };
    }

    public void Dispose() => _folder.Dispose();

    private string Source(string content = "data")
    {
        var path = _folder.File(Guid.NewGuid().ToString("N") + ".part");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Read_only_libraries_are_never_written()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Series"));
        var existing = Path.Combine(_root, "Series", "book.cbz");
        File.WriteAllText(existing, "original");

        Assert.Throws<LibraryWriteException>(() => LibraryFiles.WritableRoot(_readOnly));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.OpenSeriesFolder(_readOnly, "New"));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(_readOnly, _root, "x.cbz"));
        var source = Source();
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.MoveInto(_readOnly, source, Path.Combine(_root, "x.cbz"), overwrite: false));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.MoveInto(_readOnly, source, existing, overwrite: true));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.Delete(_readOnly, existing));

        Assert.False(Directory.Exists(Path.Combine(_root, "New")));
        Assert.Equal("original", File.ReadAllText(existing));
        Assert.True(File.Exists(source));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData("..\\x")]
    [InlineData("")]
    [InlineData("nul\0")]
    public void Names_must_be_one_component(string name)
    {
        if (name.Length > 0 && name != "a/b") // a series path may have several components (a series in a sub-folder)
        {
            Assert.Throws<LibraryWriteException>(() => LibraryFiles.OpenSeriesFolder(_writable, name));
        }
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(_writable, _root, name));
    }

    [Fact]
    public void A_read_only_library_with_a_write_folder_writes_only_there()
    {
        var write = _folder.File("write");
        Directory.CreateDirectory(write);
        var library = _readOnly with { WritePath = write };
        Directory.CreateDirectory(Path.Combine(_root, "Series"));
        var original = Path.Combine(_root, "Series", "book.cbz");
        File.WriteAllText(original, "original");

        Assert.Equal(write, LibraryFiles.WritableRoot(library));
        using var lease = LibraryFiles.OpenSeriesFolder(library, "Publisher/Series");
        var folder = lease.Path;
        Assert.Equal(Path.Combine(write, "Publisher", "Series"), folder);
        var target = LibraryFiles.ResolveFile(library, folder, "new.cbz");
        LibraryFiles.MoveInto(library, Source("new"), target, overwrite: false);
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.OpenSeriesFolder(library, "a/../../outside"));

        // the root is never written or deleted from
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(library, Path.Combine(_root, "Series"), "x.cbz"));
        Assert.False(LibraryFiles.CanDelete(library, original));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.Delete(library, original));
        Assert.Equal("original", File.ReadAllText(original));
        Assert.True(LibraryFiles.CanDelete(library, target));
        lease.Dispose();
        Assert.True(File.Exists(target));
        LibraryFiles.Delete(library, target);
        // with the folders this left empty, never the write folder itself
        Assert.Empty(Directory.GetFileSystemEntries(write));
        Assert.True(Directory.Exists(write));

        // converted CBZs go to the hidden folder, laid out like the library
        using (var converted = LibraryFiles.OpenConvertedFolder(library, "Series"))
        {
            Assert.Equal(Path.Combine(write, ".stripwolf-converted", "Series"), converted.Path);
        }
        using (var converted = LibraryFiles.OpenConvertedFolder(library, ""))
        {
            Assert.Equal(Path.Combine(write, ".stripwolf-converted"), converted.Path);
        }
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.OpenConvertedFolder(library, "../x"));

        Assert.Equal(write, LibraryFiles.BooksRoot(library));

        // a writable library with a write folder: books go into its root, converted CBZs still wait in the write folder, and it may delete in both
        var both = _writable with { WritePath = write };
        Assert.Equal(_root, LibraryFiles.BooksRoot(both));
        Assert.Equal(write, LibraryFiles.WritableRoot(both));
        using (var series = LibraryFiles.OpenSeriesFolder(both, "Publisher/Series"))
        {
            Assert.Equal(Path.Combine(_root, "Publisher", "Series"), series.Path);
        }
        using (var converted = LibraryFiles.OpenConvertedFolder(both, "Series"))
        {
            Assert.Equal(Path.Combine(write, ".stripwolf-converted", "Series"), converted.Path);
        }
        Assert.True(LibraryFiles.CanDelete(both, original));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1024 * 1024)]
    [InlineData((3 * 1024 * 1024) + 17)]
    public async Task A_copy_returns_the_checksum_of_the_file_it_wrote(int size)
    {
        var data = new byte[size];
        new Random(1).NextBytes(data);
        var source = Path.Combine(_outside, "copy.cbz");
        File.WriteAllBytes(source, data);
        var target = Path.Combine(_root, "copy.cbz");
        var hash = await LibraryFiles.CopyIntoAsync(_writable, source, target, TestContext.Current.CancellationToken);
        Assert.Equal(new StripWolf.Server.Files.ComicFiles().ComputeHash(target, TestContext.Current.CancellationToken), hash);
        Assert.Equal(data, File.ReadAllBytes(target));
        Assert.True(File.Exists(source));
        Assert.Equal(["copy.cbz"], Directory.GetFiles(_root).Select(Path.GetFileName));
    }

    [Fact]
    public void Paths_outside_the_root_are_refused()
    {
        var escape = Path.Combine(_root, "..", "outside", "x.cbz");
        File.WriteAllText(Path.Combine(_outside, "x.cbz"), "keep");
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.MoveInto(_writable, Source(), escape, overwrite: true));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.Delete(_writable, escape));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(_writable, _outside, "y.cbz"));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(_outside, "x.cbz")));
        Assert.True(Directory.Exists(_outside));
    }

    [Fact]
    public void Linked_series_folders_and_files_are_refused()
    {
        Directory.CreateSymbolicLink(Path.Combine(_root, "Escape"), _outside);
        Directory.CreateDirectory(Path.Combine(_root, "Real"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "Alias"), Path.Combine(_root, "Real"));
        File.WriteAllText(Path.Combine(_outside, "target.cbz"), "outside");
        File.CreateSymbolicLink(Path.Combine(_root, "Real", "link.cbz"), Path.Combine(_outside, "target.cbz"));

        Assert.Throws<LibraryWriteException>(() => LibraryFiles.OpenSeriesFolder(_writable, "Escape"));
        // Even a link that stays inside the root: the scanner would see another path than the one written
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.OpenSeriesFolder(_writable, "Alias"));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(_writable, Path.Combine(_root, "Escape"), "x.cbz"));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(_writable, Path.Combine(_root, "Real"), "link.cbz"));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.MoveInto(_writable, Source(), Path.Combine(_root, "Real", "link.cbz"), overwrite: true));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.Delete(_writable, Path.Combine(_root, "Real", "link.cbz")));
        Assert.Equal("outside", File.ReadAllText(Path.Combine(_outside, "target.cbz")));
        Assert.Equal(["target.cbz"], Directory.GetFiles(_outside, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    [Fact]
    public void Files_are_moved_in_without_accidental_overwrite()
    {
        using var lease = LibraryFiles.OpenSeriesFolder(_writable, "Series");
        var folder = lease.Path;
        Assert.Equal(Path.Combine(_root, "Series"), folder);
        using (var again = LibraryFiles.OpenSeriesFolder(_writable, "Series"))
        {
            Assert.Equal(folder, again.Path);
        }

        var target = LibraryFiles.ResolveFile(_writable, folder, "book.cbz");
        LibraryFiles.MoveInto(_writable, Source("first"), target, overwrite: false);
        Assert.Equal("first", File.ReadAllText(target));

        var second = Source("second");
        var conflict = Assert.Throws<LibraryWriteException>(() => LibraryFiles.MoveInto(_writable, second, target, overwrite: false));
        Assert.True(conflict.Conflict);
        Assert.Equal("first", File.ReadAllText(target));

        LibraryFiles.MoveInto(_writable, second, target, overwrite: true);
        Assert.Equal("second", File.ReadAllText(target));
        Assert.False(File.Exists(second));
        // No temp file is left behind
        Assert.Equal(["book.cbz"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
        if (!OperatingSystem.IsWindows())
        {
            Assert.False(File.GetUnixFileMode(target).HasFlag(UnixFileMode.OtherWrite));
        }

        lease.Dispose();
        LibraryFiles.Delete(_writable, target);
        Assert.False(File.Exists(target));
        Assert.False(Directory.Exists(folder));
        // The root itself is never removed
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void A_folder_nothing_was_stored_in_is_removed_again()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Mine"));
        using (LibraryFiles.OpenSeriesFolder(_writable, "Mine/New/Deep"))
        {
            Assert.True(Directory.Exists(Path.Combine(_root, "Mine", "New", "Deep")));
        }
        // only what was created for it: the folder that was there stays
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_root, "Mine")));
        Assert.True(Directory.Exists(Path.Combine(_root, "Mine")));

        // refused: what is in the way stays
        Directory.CreateDirectory(Path.Combine(_root, "Half"));
        File.WriteAllText(Path.Combine(_root, "Half", "Taken"), "x");
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.OpenSeriesFolder(_writable, "Half/Taken/Deep"));
        Assert.True(File.Exists(Path.Combine(_root, "Half", "Taken")));

        // two at once in one folder: it stays until the last one is done with it
        var first = LibraryFiles.OpenSeriesFolder(_writable, "Shared");
        using (var second = LibraryFiles.OpenSeriesFolder(_writable, "Shared"))
        {
            first.Dispose();
            first.Dispose();
            Assert.True(Directory.Exists(second.Path));
            FolderLease.DeleteEmpty(_root, second.Path);
            Assert.True(Directory.Exists(second.Path));
        }
    }

    [Fact]
    public void Empty_folders_of_the_write_folder_are_swept()
    {
        var write = _folder.File("write");
        var library = _readOnly with { WritePath = write };
        foreach (var folder in new[] { "Empty/Deep/Deeper", "Series", ".stripwolf-converted/Old (c)/Sub", ".stripwolf-converted/Saga", ".hidden/Empty", "@eaDir/Empty", "Busy" })
        {
            Directory.CreateDirectory(Path.Combine(write, folder));
        }
        File.WriteAllText(Path.Combine(write, "Series", "book.cbz"), "x");
        File.WriteAllText(Path.Combine(write, ".stripwolf-converted", "Saga", "book.cbz"), "x");
        Directory.CreateDirectory(Path.Combine(_outside, "Empty"));
        Directory.CreateSymbolicLink(Path.Combine(write, "Link"), _outside);
        Directory.CreateDirectory(Path.Combine(_root, "Empty"));

        // changed a moment ago: left alone
        Assert.Equal(0, LibraryFiles.DeleteEmptyFolders(library, DateTime.UtcNow.AddHours(-1), TestContext.Current.CancellationToken));
        using (LibraryFiles.OpenSeriesFolder(library, "Busy"))
        {
            Assert.Equal(5, LibraryFiles.DeleteEmptyFolders(library, DateTime.UtcNow.AddMinutes(1), TestContext.Current.CancellationToken));
            Assert.True(Directory.Exists(Path.Combine(write, "Busy")));
        }

        Assert.Equal([".hidden", ".stripwolf-converted", "@eaDir", "Busy", "Link", "Series"],
            Directory.GetFileSystemEntries(write).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["Saga"], Directory.GetFileSystemEntries(Path.Combine(write, ".stripwolf-converted")).Select(Path.GetFileName));
        Assert.True(Directory.Exists(Path.Combine(write, ".hidden", "Empty")));
        Assert.True(Directory.Exists(Path.Combine(_outside, "Empty")));
        // a root is never swept, also not a writable one: its folders are the admin's own
        Assert.True(Directory.Exists(Path.Combine(_root, "Empty")));
        Directory.CreateDirectory(Path.Combine(_root, ".stripwolf-converted", "Old"));
        Assert.Equal(1, LibraryFiles.DeleteEmptyFolders(_writable, DateTime.UtcNow.AddMinutes(1), TestContext.Current.CancellationToken));
        Assert.True(Directory.Exists(Path.Combine(_root, "Empty")));
    }

    [Fact]
    public void A_file_in_the_way_of_a_series_folder_is_a_conflict()
    {
        File.WriteAllText(Path.Combine(_root, "Taken"), "file");
        Assert.True(Assert.Throws<LibraryWriteException>(() => LibraryFiles.OpenSeriesFolder(_writable, "Taken")).Conflict);
    }
}
