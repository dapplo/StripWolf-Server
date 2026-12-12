using System.IO.Compression;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Analysis;
using StripWolf.Server.Files.Archives;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Files.Formats;

namespace StripWolf.Server.Tests.Core;

/// <summary>
/// Solid RAR (RAR4, RAR5) and 7z archives: detection by the analyzer and the sequential repack into a CBZ (<see cref="CbzRepacker"/>).
/// Fixtures: <c>comic_solid.cbr</c> (RAR5) and <c>comic_solid.cb7</c> hold the StripWolf sample comic in scrambled physical order;
/// <c>rar4_solid.rar</c> (SharpCompress' <c>Rar.solid.rar</c>) holds one JPEG, a text file and an executable.
/// </summary>
public class SolidArchiveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The sample comic's pages in natural order (the order the analyzer numbers them)</summary>
    private static readonly string[] SamplePages = ["page1.jpg", "page2.png", "page3-4.jpg", "page10.jpg"];

    [Theory]
    [InlineData("comic_solid.cbr", true)]
    [InlineData("comic.cbr", false)]
    [InlineData("comic_solid.cb7", true)]
    [InlineData("comic.cb7", false)]
    [InlineData("rar4_solid.rar", true)]
    [InlineData("rar4.rar", false)]
    public void The_analysis_detects_solid_rar_and_7z_archives(string fixture, bool solid)
    {
        var analysis = BookAnalyzer.Analyze(CoreTestFiles.Fixture(fixture), cancellationToken: Ct);

        Assert.Equal(MediaStatus.Ready, analysis.Status);
        Assert.Equal(solid, analysis.IsSolid);
    }

    [Fact]
    public void Zip_and_tar_files_are_never_solid()
    {
        using var temp = new TempFolder();
        CoreTestFiles.WriteSampleCbz(temp.File("a.cbz"));
        CoreTestFiles.WriteTar(temp.File("a.cbt"), [("1.jpg", CoreTestFiles.Jpeg(5, 5))]);

        Assert.False(BookAnalyzer.Analyze(temp.File("a.cbz"), cancellationToken: Ct).IsSolid);
        Assert.False(BookAnalyzer.Analyze(temp.File("a.cbt"), cancellationToken: Ct).IsSolid);
    }

    [Theory]
    [InlineData("comic_solid.cbr")]
    [InlineData("comic_solid.cb7")]
    public void Repacking_copies_the_pages_unchanged_in_page_order_and_keeps_comicinfo(string fixture)
    {
        using var temp = new TempFolder();
        var path = CoreTestFiles.Fixture(fixture);
        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Ct);
        Assert.Equal(SamplePages, analysis.Pages.Select(page => page.FileName));
        var expected = ReadEntries(path);
        var pages = analysis.Pages.Select(page => new RepackPage(page.FileName, $"{page.Number:D4}{Path.GetExtension(page.FileName)}")).ToList();
        var progress = new List<int>();

        RepackResult result;
        using (var archive = BookArchive.Open(path))
        using (var output = File.Create(temp.File("out.cbz")))
        {
            result = CbzRepacker.Repack(archive, pages, output, Options(temp), progress.Add, Ct);
        }

        Assert.Equal(4, result.Pages);
        Assert.True(result.SpilledPages > 0, "the fixtures store the pages out of order");
        Assert.True(result.ComicInfoFromSource);
        Assert.Equal(["ComicInfo.xml", "notes.txt"], result.MetadataFiles);
        Assert.Equal([1, 2, 3, 4], progress);
        Assert.Empty(Directory.GetFileSystemEntries(temp.File("spill"))); // spilled pages are cleaned up

        using var zip = ZipFile.OpenRead(temp.File("out.cbz"));
        // pages first, in page order, then the metadata; no junk (Thumbs.db, __MACOSX)
        Assert.Equal(["0001.jpg", "0002.png", "0003.jpg", "0004.jpg", "ComicInfo.xml", "notes.txt"], zip.Entries.Select(entry => entry.FullName));
        for (var i = 0; i < SamplePages.Length; i++)
        {
            var entry = zip.Entries[i];
            Assert.Equal(expected[SamplePages[i]], ReadAll(entry));
            Assert.Equal(entry.Length, entry.CompressedLength); // stored, not deflated
        }
        Assert.Equal(expected["ComicInfo.xml"], ReadAll(zip.GetEntry("ComicInfo.xml")!));
        Assert.Equal(expected["notes.txt"], ReadAll(zip.GetEntry("notes.txt")!));

        // the CBZ analyzes to the same pages with the same ComicInfo
        var again = BookAnalyzer.Analyze(temp.File("out.cbz"), cancellationToken: Ct);
        Assert.Equal(MediaStatus.Ready, again.Status);
        Assert.False(again.IsSolid);
        Assert.Equal(analysis.Pages.Select(page => (page.MediaType, page.Width, page.Height, page.Size)), again.Pages.Select(page => (page.MediaType, page.Width, page.Height, page.Size)));
        Assert.Equal(analysis.ComicInfo!.Title, again.ComicInfo!.Title);
    }

    [Fact]
    public void A_solid_rar4_archive_is_repacked_with_a_made_comicinfo_and_without_executables()
    {
        using var temp = new TempFolder();
        var path = CoreTestFiles.Fixture("rar4_solid.rar");
        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Ct);
        Assert.Equal(["jpg/test.jpg"], analysis.Pages.Select(page => page.FileName));
        var fallback = "<ComicInfo><Title>Made</Title></ComicInfo>"u8.ToArray();

        RepackResult result;
        using (var archive = BookArchive.Open(path))
        using (var output = File.Create(temp.File("out.cbz")))
        {
            result = CbzRepacker.Repack(archive, [new RepackPage("jpg/test.jpg", "0001.jpg")], output, Options(temp, fallback), null, Ct);
        }

        Assert.False(result.ComicInfoFromSource);
        using var zip = ZipFile.OpenRead(temp.File("out.cbz"));
        // the text file keeps its (sanitized) name, the executable is no metadata file
        Assert.Equal(["0001.jpg", "ComicInfo.xml", "тест.txt"], zip.Entries.Select(entry => entry.FullName));
        Assert.Equal(ReadEntries(path)["jpg/test.jpg"], ReadAll(zip.GetEntry("0001.jpg")!));
        Assert.Equal(fallback, ReadAll(zip.GetEntry("ComicInfo.xml")!));
    }

    [Fact]
    public void Metadata_names_are_reduced_to_one_sanitized_component()
    {
        using var temp = new TempFolder();
        var path = temp.File("a.cbz");
        CoreTestFiles.WriteZip(path,
        [
            ("1.jpg", CoreTestFiles.Jpeg(5, 5)),
            ("../../etc/evil.txt", "x"u8.ToArray()),
            ("sub/ComicInfo.xml", "<ComicInfo />"u8.ToArray()),
            ("deeper/again/ComicInfo.xml", "<ComicInfo><Title>deep</Title></ComicInfo>"u8.ToArray()),
            ("other/dup.txt", "first"u8.ToArray()),
            ("more/dup.txt", "second"u8.ToArray()),
            ("big.nfo", new byte[2 * 1024 * 1024]),
            ("tool.exe", "MZ"u8.ToArray()),
        ]);

        using var archive = BookArchive.Open(path);
        using var output = new MemoryStream();
        var result = CbzRepacker.Repack(archive, [new RepackPage("1.jpg", "0001.jpg")], output, Options(temp), null, Ct);

        // the shallowest ComicInfo.xml first, names without folders, the first of two equal names, nothing too large, no executables
        Assert.Equal("ComicInfo.xml", result.MetadataFiles[0]);
        Assert.Contains("dup.txt", result.MetadataFiles);
        Assert.DoesNotContain("big.nfo", result.MetadataFiles);
        Assert.DoesNotContain("tool.exe", result.MetadataFiles);
        Assert.All(result.MetadataFiles, name => Assert.True(name.IndexOfAny(['/', '\\']) < 0 && !name.StartsWith('.'), name));
        output.Position = 0;
        using var zip = new ZipArchive(output);
        Assert.All(zip.Entries, entry => Assert.True(entry.FullName.IndexOfAny(['/', '\\']) < 0, entry.FullName));
        Assert.Equal("<ComicInfo />"u8.ToArray(), ReadAll(zip.GetEntry("ComicInfo.xml")!));
        Assert.Equal("first"u8.ToArray(), ReadAll(zip.GetEntry("dup.txt")!));
    }

    [Fact]
    public void The_total_size_limit_stops_a_decompression_bomb()
    {
        using var temp = new TempFolder();
        var path = CoreTestFiles.Fixture("comic_solid.cb7");
        using var archive = BookArchive.Open(path);
        using var output = new MemoryStream();
        var options = new RepackOptions { MaxTotalBytes = 10_000, SpillDirectory = temp.File("spill") };

        Assert.Throws<ArchiveLimitExceededException>(() => CbzRepacker.Repack(archive, SamplePages.Select((name, i) => new RepackPage(name, $"{i + 1:D4}.jpg")).ToList(),
            output, options, null, Ct));
        Assert.Empty(Directory.Exists(temp.File("spill")) ? Directory.GetFileSystemEntries(temp.File("spill")) : []);
    }

    [Fact]
    public void The_entry_size_limit_applies_to_every_page()
    {
        using var temp = new TempFolder();
        var limits = new ArchiveLimits { MaxEntrySize = 6000 };
        using var archive = BookArchive.Open(CoreTestFiles.Fixture("comic_solid.cbr"), limits);
        using var output = new MemoryStream();
        var options = new RepackOptions { Limits = limits, MaxTotalBytes = long.MaxValue, SpillDirectory = temp.File("spill") };

        // page10.jpg declares 6 623 bytes
        Assert.Throws<ArchiveLimitExceededException>(() => CbzRepacker.Repack(archive, SamplePages.Select((name, i) => new RepackPage(name, $"{i + 1:D4}.jpg")).ToList(),
            output, options, null, Ct));
    }

    [Fact]
    public void A_missing_page_or_a_damaged_archive_fails_with_an_archive_exception()
    {
        using var temp = new TempFolder();
        using (var archive = BookArchive.Open(CoreTestFiles.Fixture("comic_solid.cb7")))
        {
            var exception = Assert.Throws<ArchiveException>(() => CbzRepacker.Repack(archive, [new RepackPage("gone.jpg", "0001.jpg")], new MemoryStream(), Options(temp), null, Ct));
            Assert.Contains("missing", exception.Message, StringComparison.Ordinal);
        }

        // damage the compressed data of a solid RAR: the listing still opens, the sequential pass fails
        var damaged = temp.File("damaged.cbr");
        var bytes = File.ReadAllBytes(CoreTestFiles.Fixture("comic_solid.cbr"));
        for (var i = bytes.Length / 2; i < bytes.Length / 2 + 2000; i++)
        {
            bytes[i] ^= 0x5A;
        }
        File.WriteAllBytes(damaged, bytes);
        var failure = Record.Exception(() =>
        {
            using var archive = BookArchive.Open(damaged);
            using var output = new MemoryStream();
            CbzRepacker.Repack(archive, SamplePages.Select((name, i) => new RepackPage(name, $"{i + 1:D4}.jpg")).ToList(), output, Options(temp), null, Ct);
        });
        Assert.NotNull(failure);
        Assert.True(failure is IOException or InvalidDataException, failure.GetType().FullName + ": " + failure.Message);
        Assert.Empty(Directory.Exists(temp.File("spill")) ? Directory.GetFileSystemEntries(temp.File("spill")) : []);
    }

    [Fact]
    public void Cancellation_stops_the_pass()
    {
        using var temp = new TempFolder();
        using var archive = BookArchive.Open(CoreTestFiles.Fixture("comic_solid.cb7"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => CbzRepacker.Repack(archive, SamplePages.Select((name, i) => new RepackPage(name, $"{i + 1:D4}.jpg")).ToList(),
            new MemoryStream(), Options(temp), null, cancelled.Token));
    }

    private static RepackOptions Options(TempFolder temp, byte[]? fallback = null) =>
        new() { MaxTotalBytes = 100L * 1024 * 1024, SpillDirectory = Directory.CreateDirectory(temp.File("spill")).FullName, FallbackComicInfo = fallback };

    /// <summary>Every file entry's bytes, read with the archive reader alone (no repacking)</summary>
    private static Dictionary<string, byte[]> ReadEntries(string path)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var archive = BookArchive.Open(path);
        archive.ReadEntries(_ => true, (entry, stream) => result[entry.Name] = ReadAll(stream));
        return result;
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return ReadAll(stream);
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
