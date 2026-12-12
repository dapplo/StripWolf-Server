using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Uploads;

namespace StripWolf.Server.Tests.Server;

/// <summary>The write guard every file write under a library root goes through</summary>
public sealed class LibraryFilesTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _root;
    private readonly string _outside;
    private readonly LibraryDto _writable;
    private readonly LibraryDto _readOnly;

    public LibraryFilesTests()
    {
        _root = _folder.File("library");
        _outside = _folder.File("outside");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        _writable = new LibraryDto { Id = "W", Root = _root, Writable = true };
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
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.EnsureSeriesFolder(_readOnly, "New"));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(_readOnly, _root, "x.cbz"));
        var source = Source();
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.MoveInto(_readOnly, source, Path.Combine(_root, "x.cbz"), overwrite: false));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.MoveInto(_readOnly, source, existing, overwrite: true));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.Delete(_readOnly, existing));
        Assert.False(LibraryFiles.DeleteFolderIfEmpty(_readOnly, Path.Combine(_root, "Series")));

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
            Assert.Throws<LibraryWriteException>(() => LibraryFiles.EnsureSeriesFolder(_writable, name));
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
        var folder = LibraryFiles.EnsureSeriesFolder(library, "Publisher/Series");
        Assert.Equal(Path.Combine(write, "Publisher", "Series"), folder);
        var target = LibraryFiles.ResolveFile(library, folder, "new.cbz");
        LibraryFiles.MoveInto(library, Source("new"), target, overwrite: false);
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.EnsureSeriesFolder(library, "a/../../outside"));

        // the root is never written or deleted from
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(library, Path.Combine(_root, "Series"), "x.cbz"));
        Assert.False(LibraryFiles.CanDelete(library, original));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.Delete(library, original));
        Assert.Equal("original", File.ReadAllText(original));
        Assert.True(LibraryFiles.CanDelete(library, target));
        LibraryFiles.Delete(library, target);
        Assert.True(LibraryFiles.DeleteFolderIfEmpty(library, folder));
        Assert.False(LibraryFiles.DeleteFolderIfEmpty(library, write)); // never the write folder itself

        // converted CBZs go to the hidden folder, laid out like the library
        Assert.Equal(Path.Combine(write, ".stripwolf-converted", "Series"), LibraryFiles.EnsureConvertedFolder(library, "Series"));
        Assert.Equal(Path.Combine(write, ".stripwolf-converted"), LibraryFiles.EnsureConvertedFolder(library, ""));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.EnsureConvertedFolder(library, "../x"));

        // a writable library with a write folder stores there and may delete in both
        var both = _writable with { WritePath = write };
        Assert.Equal(write, LibraryFiles.WritableRoot(both));
        Assert.True(LibraryFiles.CanDelete(both, original));
    }

    [Fact]
    public void Paths_outside_the_root_are_refused()
    {
        var escape = Path.Combine(_root, "..", "outside", "x.cbz");
        File.WriteAllText(Path.Combine(_outside, "x.cbz"), "keep");
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.MoveInto(_writable, Source(), escape, overwrite: true));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.Delete(_writable, escape));
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.ResolveFile(_writable, _outside, "y.cbz"));
        Assert.False(LibraryFiles.DeleteFolderIfEmpty(_writable, _outside));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(_outside, "x.cbz")));
        Assert.True(Directory.Exists(_outside));
        // The root itself is never removed
        Assert.False(LibraryFiles.DeleteFolderIfEmpty(_writable, _root));
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void Linked_series_folders_and_files_are_refused()
    {
        Directory.CreateSymbolicLink(Path.Combine(_root, "Escape"), _outside);
        Directory.CreateDirectory(Path.Combine(_root, "Real"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "Alias"), Path.Combine(_root, "Real"));
        File.WriteAllText(Path.Combine(_outside, "target.cbz"), "outside");
        File.CreateSymbolicLink(Path.Combine(_root, "Real", "link.cbz"), Path.Combine(_outside, "target.cbz"));

        Assert.Throws<LibraryWriteException>(() => LibraryFiles.EnsureSeriesFolder(_writable, "Escape"));
        // Even a link that stays inside the root: the scanner would see another path than the one written
        Assert.Throws<LibraryWriteException>(() => LibraryFiles.EnsureSeriesFolder(_writable, "Alias"));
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
        var folder = LibraryFiles.EnsureSeriesFolder(_writable, "Series");
        Assert.Equal(Path.Combine(_root, "Series"), folder);
        Assert.Equal(folder, LibraryFiles.EnsureSeriesFolder(_writable, "Series"));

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

        LibraryFiles.Delete(_writable, target);
        Assert.False(File.Exists(target));
        Assert.True(LibraryFiles.DeleteFolderIfEmpty(_writable, folder));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_file_in_the_way_of_a_series_folder_is_a_conflict()
    {
        File.WriteAllText(Path.Combine(_root, "Taken"), "file");
        Assert.True(Assert.Throws<LibraryWriteException>(() => LibraryFiles.EnsureSeriesFolder(_writable, "Taken")).Conflict);
    }
}
