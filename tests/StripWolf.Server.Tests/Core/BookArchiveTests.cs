using StripWolf.Formats.Containers;
using System.IO.Compression;
using StripWolf.Server.Files.Analysis;
using StripWolf.Server.Files.Archives;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Files.Formats;

namespace StripWolf.Server.Tests.Core;

public class BookArchiveTests
{
    private static readonly string[] FixturePages = ["page10.jpg", "page2.png", "page1.jpg", "page3-4.jpg"];

    [Theory]
    [InlineData("comic.cbr", ComicContainer.Rar, false)]
    [InlineData("comic_solid.cbr", ComicContainer.Rar, true)]
    [InlineData("comic.cb7", ComicContainer.SevenZip, false)]
    [InlineData("comic_solid.cb7", ComicContainer.SevenZip, true)]
    public void Reads_rar_and_7z_fixtures(string fixture, ComicContainer format, bool solid)
    {
        using var archive = BookArchive.Open(CoreTestFiles.Fixture(fixture));

        Assert.Equal(format, archive.Container);
        Assert.Equal(solid, archive.IsSolid);
        foreach (var name in FixturePages)
        {
            Assert.Contains(archive.Entries, e => e.Name == name);
        }

        // Random access (sequential under the hood for solid archives), last entry first
        var page = archive.FindEntry("page3-4.jpg")!;
        using (var stream = archive.OpenEntry(page))
        {
            var bytes = ReadAll(stream);
            Assert.Equal(page.Size, bytes.Length);
            Assert.Equal("image/jpeg", PageMediaTypes.Sniff(bytes));
        }

        var seen = new List<string>();
        archive.ReadEntries(e => FixturePages.Contains(e.Name), (entry, stream) =>
        {
            Assert.Equal(entry.Size, ReadAll(stream).Length);
            seen.Add(entry.Name);
        }, TestContext.Current.CancellationToken);
        Assert.Equal(FixturePages.Order(), seen.Order());
    }

    [Theory]
    [InlineData("rar4-encrypted.rar")]
    [InlineData("7zip-encrypted.7z")]
    public void Encrypted_archives_are_refused(string fixture)
    {
        var exception = Record.Exception(() =>
        {
            using var archive = BookArchive.Open(CoreTestFiles.Fixture(fixture));
            foreach (var entry in archive.Entries)
            {
                using var stream = archive.OpenEntry(entry);
                ReadAll(stream);
            }
        });

        Assert.IsType<ArchiveEncryptedException>(exception);
    }

    [Fact]
    public void Reads_zip_and_tar()
    {
        using var temp = new TempFolder();
        var zip = temp.File("a.cbz");
        var tar = temp.File("a.cbt");
        (string, byte[])[] entries = [("b/2.jpg", CoreTestFiles.Jpeg(5, 5)), ("dir/", []), ("1.png", CoreTestFiles.Png(3, 3))];
        CoreTestFiles.WriteZip(zip, entries);
        CoreTestFiles.WriteTar(tar, entries.Where(e => !e.Item1.EndsWith('/')));

        foreach (var path in new[] { zip, tar })
        {
            using var archive = BookArchive.Open(path);
            Assert.Equal(["b/2.jpg", "1.png"], archive.Entries.Select(e => e.Name));
            Assert.Equal([0, 1], archive.Entries.Select(e => e.Index));
            using var stream = archive.OpenEntry(archive.Entries[1]);
            Assert.Equal(entries[2].Item2, ReadAll(stream));
        }
    }

    [Fact]
    public void Too_many_entries_are_refused_before_listing()
    {
        using var temp = new TempFolder();
        var zip = temp.File("many.cbz");
        var tar = temp.File("many.cbt");
        var entries = Enumerable.Range(0, 30).Select(i => ($"{i}.jpg", new byte[] { 1 })).ToList();
        CoreTestFiles.WriteZip(zip, entries);
        CoreTestFiles.WriteTar(tar, entries);
        var limits = new ArchiveLimits { MaxEntries = 20 };

        Assert.Throws<ArchiveLimitExceededException>(() => BookArchive.Open(zip, limits));
        Assert.Throws<ArchiveLimitExceededException>(() => BookArchive.Open(tar, limits));
        using var ok = BookArchive.Open(zip, new ArchiveLimits { MaxEntries = 30 });
        Assert.Equal(30, ok.Entries.Count);
    }

    [Theory]
    [InlineData("comic.cbr")]
    [InlineData("comic_solid.cbr")]
    [InlineData("comic.cb7")]
    [InlineData("comic_solid.cb7")]
    [InlineData("comic.cbz")]
    public void Entries_carry_the_crc32_the_archive_declares(string fixture)
    {
        using var temp = new TempFolder();
        var path = fixture.EndsWith(".cbz", StringComparison.Ordinal) ? temp.File(fixture) : CoreTestFiles.Fixture(fixture);
        if (fixture.EndsWith(".cbz", StringComparison.Ordinal))
        {
            CoreTestFiles.WriteZip(path, [("page1.jpg", CoreTestFiles.Jpeg(20, 30)), ("page2.png", CoreTestFiles.Png(20, 30))]);
        }
        using var archive = BookArchive.Open(path);

        // the repeated-pages search relies on it: the declared CRC is the CRC-32 of the entry's bytes (nothing read to get it)
        foreach (var entry in archive.Entries.Where(e => e.Size > 0))
        {
            Assert.NotNull(entry.Crc32);
            using var stream = archive.OpenEntry(entry);
            Assert.Equal(System.IO.Hashing.Crc32.HashToUInt32(ReadAll(stream)), entry.Crc32);
        }
    }

    [Fact]
    public void Oversized_entries_are_refused_up_front()
    {
        using var temp = new TempFolder();
        var zip = temp.File("big.cbz");
        CoreTestFiles.WriteZip(zip, [("big.jpg", new byte[5000])]);
        using var archive = BookArchive.Open(zip, new ArchiveLimits { MaxEntrySize = 4096 });

        Assert.Throws<ArchiveLimitExceededException>(() => archive.OpenEntry(archive.Entries[0]));
    }

    [Fact]
    public void A_lying_size_header_cannot_get_past_the_limit()
    {
        using var temp = new TempFolder();
        var zip = temp.File("liar.cbz");
        var payload = new byte[100_000];
        CoreTestFiles.WriteZip(zip, [("bomb.jpg", payload)], CompressionLevel.SmallestSize);
        PatchDeclaredSize(zip, 10);

        using var archive = BookArchive.Open(zip, new ArchiveLimits { MaxEntrySize = 1000 });
        Assert.Equal(10, archive.Entries[0].Size);
        var exception = Record.Exception(() =>
        {
            using var stream = archive.OpenEntry(archive.Entries[0]);
            ReadAll(stream);
        });

        // ZipArchive's own size check stops it first (our limit is the second line of defense, tested below)
        Assert.True(exception is ArchiveLimitExceededException or InvalidDataException, exception?.ToString());
    }

    [Fact]
    public async Task Limited_stream_throws_once_more_than_the_limit_is_read()
    {
        var buffer = new byte[4096];
        using var tooLong = new LimitedReadStream(new MemoryStream(new byte[2048]), maxBytes: 1024, declaredLength: 10);
        Assert.Throws<ArchiveLimitExceededException>(() => tooLong.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));

        using var tooLongAsync = new LimitedReadStream(new MemoryStream(new byte[2048]), maxBytes: 1024, declaredLength: 10);
        await Assert.ThrowsAsync<ArchiveLimitExceededException>(() => tooLongAsync.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken));

        using var exact = new LimitedReadStream(new MemoryStream(new byte[1024]), maxBytes: 1024, declaredLength: 1024);
        Assert.Equal(1024, exact.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false));
        Assert.Equal(0, exact.Read(buffer));
    }

    [Fact]
    public void An_entry_of_exactly_the_limit_is_read()
    {
        using var temp = new TempFolder();
        var zip = temp.File("exact.cbz");
        CoreTestFiles.WriteZip(zip, [("exact.bin", new byte[4096])]);
        using var archive = BookArchive.Open(zip, new ArchiveLimits { MaxEntrySize = 4096 });
        using var stream = archive.OpenEntry(archive.Entries[0]);

        Assert.Equal(4096, ReadAll(stream).Length);
    }

    [Fact]
    public void Path_traversal_names_are_only_names()
    {
        using var temp = new TempFolder();
        var inner = Directory.CreateDirectory(temp.File("inner")).FullName;
        var zip = Path.Combine(inner, "evil.cbz");
        string[] names = ["../../escaped.jpg", "/etc/absolute.jpg", "..\\..\\windows.jpg", "C:/drive.jpg"];
        CoreTestFiles.WriteZip(zip, names.Select(n => (n, CoreTestFiles.Jpeg(2, 2))));

        using (var archive = BookArchive.Open(zip))
        {
            Assert.Equal(names, archive.Entries.Select(e => e.Name));
            archive.ReadEntries(_ => true, (_, stream) => ReadAll(stream), TestContext.Current.CancellationToken);
            foreach (var name in names)
            {
                using var stream = archive.OpenEntry(archive.FindEntry(name)!);
                Assert.Equal("image/jpeg", PageMediaTypes.Sniff(ReadAll(stream)));
            }
        }

        // Nothing was written anywhere
        Assert.Equal([zip], Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories));
        Assert.False(File.Exists("/etc/absolute.jpg"));
    }

    [Fact]
    public void Pdf_is_not_an_archive()
    {
        using var temp = new TempFolder();
        var pdf = temp.File("a.pdf");
        File.WriteAllText(pdf, "%PDF-1.4\n%%EOF\n");

        Assert.Throws<NotSupportedException>(() => BookArchive.Open(pdf));
    }

    internal static byte[] ReadAll(Stream stream)
    {
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    [Theory]
    [InlineData("rar4.rar", 8000, false)]
    [InlineData("comic.cbr", 2000, false)]
    [InlineData("comic_solid.cbr", 2000, true)]
    public void A_rar_cut_off_at_the_end_keeps_its_whole_entries(string fixture, int cut, bool solid)
    {
        // a file cut off during a download (seen: a CBR missing its last 17 KB, the tail of a Thumbs.db): before, the whole book
        // was unreadable ("Cannot seek to position ... End of stream reached")
        using var temp = new TempFolder();
        var whole = File.ReadAllBytes(CoreTestFiles.Fixture(fixture));
        var path = temp.File("cut" + Path.GetExtension(fixture));
        File.WriteAllBytes(path, whole[..(fixture == "rar4.rar" ? cut : whole.Length - cut)]);

        using var archive = BookArchive.Open(path);

        Assert.Equal(solid, archive.IsSolid);
        Assert.NotEmpty(archive.Entries);
        Assert.Contains("ends early", archive.Incomplete, StringComparison.Ordinal);
        using var complete = BookArchive.Open(CoreTestFiles.Fixture(fixture));
        Assert.Null(complete.Incomplete);
        Assert.True(archive.Entries.Count < complete.Entries.Count);

        var read = new Dictionary<string, int>(StringComparer.Ordinal);
        archive.ReadEntries(_ => true, (entry, stream) => read[entry.Name] = ReadAll(stream).Length, TestContext.Current.CancellationToken);
        Assert.Equal(archive.Entries.ToDictionary(e => e.Name, e => (int)e.Size), read);

        var last = archive.Entries[^1];
        using var lastStream = archive.OpenEntry(last);
        Assert.Equal(last.Size, ReadAll(lastStream).Length);
    }

    [Fact]
    public void A_cut_off_cbr_is_still_a_readable_book()
    {
        using var temp = new TempFolder();
        var whole = File.ReadAllBytes(CoreTestFiles.Fixture("comic.cbr"));
        var path = temp.File("cut.cbr");
        File.WriteAllBytes(path, whole[..^2000]);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(MediaStatus.Ready, analysis.Status);
        Assert.NotEmpty(analysis.Pages);
        Assert.Contains("ends early", analysis.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rar_2_archive_with_a_comment_in_its_main_header_is_read()
    {
        // RAR 2.x kept the archive comment inside the main header (MHD_COMMENT) and checksums only its first 13 bytes, as unrar
        // checks it; SharpCompress checks the whole header ("rar header crc mismatch"). Seen: Robin's "Aliens - Special.cbr"
        using var temp = new TempFolder();
        var original = File.ReadAllBytes(CoreTestFiles.Fixture("rar4.rar"));
        var path = temp.File("commented.cbr");
        File.WriteAllBytes(path, WithMainHeaderComment(original, "Scanned for testing"u8.ToArray()));

        using var archive = BookArchive.Open(path);
        using var unchanged = BookArchive.Open(CoreTestFiles.Fixture("rar4.rar"));

        Assert.Null(archive.Incomplete);
        Assert.Equal(unchanged.Entries.Select(e => (e.Name, e.Size)), archive.Entries.Select(e => (e.Name, e.Size)));
        var read = new List<int>();
        archive.ReadEntries(_ => true, (_, stream) => read.Add(ReadAll(stream).Length), TestContext.Current.CancellationToken);
        Assert.Equal(archive.Entries.Select(e => (int)e.Size), read);
    }

    /// <summary>
    /// A RAR 4 archive with <paramref name="comment"/> stored in its main header the RAR 2.x way: a stored COMM_HEAD subblock after
    /// the 13 header bytes, flag 0x0002, the header CRC over the first 13 bytes only
    /// </summary>
    private static byte[] WithMainHeaderComment(byte[] rar, byte[] comment)
    {
        var block = new List<byte>();
        var blockSize = 13 + comment.Length;
        block.AddRange([0, 0, 0x75, 0, 0]);
        block.AddRange(BitConverter.GetBytes((ushort)blockSize));
        block.AddRange(BitConverter.GetBytes((ushort)comment.Length));
        block.Add(0x14);
        block.Add(0x30);
        block.AddRange(BitConverter.GetBytes((ushort)System.IO.Hashing.Crc32.HashToUInt32(comment)));
        block.AddRange(comment);
        var blockBytes = block.ToArray();
        BitConverter.GetBytes((ushort)System.IO.Hashing.Crc32.HashToUInt32(blockBytes.AsSpan(2))).CopyTo(blockBytes, 0);

        var main = rar.AsSpan(7, 13).ToArray();
        main[3] |= 0x02;
        BitConverter.GetBytes((ushort)(13 + blockBytes.Length)).CopyTo(main, 5);
        BitConverter.GetBytes((ushort)System.IO.Hashing.Crc32.HashToUInt32(main.AsSpan(2, 11))).CopyTo(main, 0);
        return [.. rar.AsSpan(0, 7), .. main, .. blockBytes, .. rar.AsSpan(20)];
    }

    /// <summary>Rewrites the uncompressed size in the local and central headers of a single-entry ZIP.</summary>
    private static void PatchDeclaredSize(string zip, uint size)
    {
        var bytes = File.ReadAllBytes(zip);
        for (var i = 0; i + 4 <= bytes.Length; i++)
        {
            var signature = BitConverter.ToUInt32(bytes, i);
            if (signature == 0x04034B50)
            {
                BitConverter.GetBytes(size).CopyTo(bytes, i + 22);
            }
            else if (signature == 0x02014B50)
            {
                BitConverter.GetBytes(size).CopyTo(bytes, i + 24);
            }
        }

        File.WriteAllBytes(zip, bytes);
    }
}
