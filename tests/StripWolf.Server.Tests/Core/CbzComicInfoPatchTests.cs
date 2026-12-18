using System.IO.Compression;
using System.Text;
using StripWolf.Formats.Metadata;
using StripWolf.Server.Files.Archives;

namespace StripWolf.Server.Tests.Core;

/// <summary>Sending a CBZ with another ComicInfo.xml without touching the file (<see cref="CbzComicInfoPatch"/>)</summary>
public sealed class CbzComicInfoPatchTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cbz-patch-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly byte[] NewComicInfo = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><ComicInfo><Title>New</Title></ComicInfo>");

    /// <summary>
    /// A ZIP written to a stream that cannot seek, as streaming tools write them: every entry with a data descriptor. Pages stored,
    /// text deflated, a comment at the end.
    /// </summary>
    private string WriteZip(string name, IReadOnlyList<(string Name, byte[] Content, CompressionLevel Level)> entries, string? comment = null)
    {
        var path = Path.Combine(_folder, name);
        using (var file = File.Create(path))
        using (var unseekable = new WriteOnlyStream(file))
        using (var zip = new ZipArchive(unseekable, ZipArchiveMode.Create))
        {
            foreach (var (entryName, content, level) in entries)
            {
                using var stream = zip.CreateEntry(entryName, level).Open();
                stream.Write(content);
            }
            if (comment is not null)
            {
                zip.Comment = comment;
            }
        }
        return path;
    }

    private static byte[] Read(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static Dictionary<string, byte[]> Entries(byte[] zipBytes)
    {
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(entry => entry.FullName, entry => Read(entry.Open()));
    }

    [Fact]
    public void Replaces_the_ComicInfo_in_its_place_and_keeps_every_other_entry_byte_for_byte()
    {
        var page1 = CoreTestFiles.Jpeg(40, 60);
        var page2 = CoreTestFiles.Png(40, 60);
        var path = WriteZip("book.cbz",
        [
            ("001.jpg", page1, CompressionLevel.NoCompression),
            ("ComicInfo.xml", Encoding.UTF8.GetBytes(CoreTestFiles.ComicInfoXml), CompressionLevel.Optimal),
            ("002.png", page2, CompressionLevel.NoCompression),
            ("notes.txt", Encoding.UTF8.GetBytes(new string('n', 5000)), CompressionLevel.Optimal),
        ], comment: "made by a test");
        var before = File.ReadAllBytes(path);

        var patch = CbzComicInfoPatch.Prepare(path);
        Assert.NotNull(patch);
        Assert.Equal(CoreTestFiles.ComicInfoXml, Encoding.UTF8.GetString(patch.ComicInfo!));
        byte[] sent;
        using (var stream = patch.Open(NewComicInfo))
        {
            Assert.True(stream.CanSeek);
            sent = Read(stream);
            Assert.Equal(sent.Length, stream.Length);
        }

        var entries = Entries(sent);
        Assert.Equal(["001.jpg", "002.png", "notes.txt", "ComicInfo.xml"], entries.Keys);
        Assert.Equal(page1, entries["001.jpg"]);
        Assert.Equal(page2, entries["002.png"]);
        Assert.Equal(new string('n', 5000), Encoding.UTF8.GetString(entries["notes.txt"]));
        Assert.Equal(NewComicInfo, entries["ComicInfo.xml"]);
        using (var zip = new ZipArchive(new MemoryStream(sent), ZipArchiveMode.Read))
        {
            Assert.Equal("made by a test", zip.Comment);
        }
        // the file itself is untouched
        Assert.Equal(before, File.ReadAllBytes(path));

        // read the way streaming readers do, header after header from the start: the old ComicInfo.xml is gone, not only unlisted
        var streamed = new List<string>();
        using (var reader = SharpCompress.Readers.ReaderFactory.OpenReader(new MemoryStream(sent)))
        {
            while (reader.MoveToNextEntry())
            {
                streamed.Add(reader.Entry.Key!);
            }
        }
        Assert.Equal(["001.jpg", "002.png", "notes.txt", "ComicInfo.xml"], streamed);
    }

    [Fact]
    public void Adds_a_ComicInfo_to_a_CBZ_without_one_and_serves_ranges()
    {
        var page = CoreTestFiles.Jpeg(50, 70);
        var path = WriteZip("plain.cbz", [("a/001.jpg", page, CompressionLevel.NoCompression), ("a/002.jpg", page, CompressionLevel.Optimal)]);

        var patch = CbzComicInfoPatch.Prepare(path);
        Assert.NotNull(patch);
        Assert.Null(patch.ComicInfo);
        var whole = Read(patch.Open(NewComicInfo));
        Assert.Equal(new FileInfo(path).Length + 30 + 46 + (2 * "ComicInfo.xml".Length) + NewComicInfo.Length, whole.Length);
        var entries = Entries(whole);
        Assert.Equal(["a/001.jpg", "a/002.jpg", "ComicInfo.xml"], entries.Keys);
        Assert.Equal(NewComicInfo, entries["ComicInfo.xml"]);

        // any range reads the same bytes as the whole
        using var stream = patch.Open(NewComicInfo);
        foreach (var start in new[] { 0, 17, whole.Length / 2, whole.Length - 100, whole.Length - 1 })
        {
            stream.Seek(start, SeekOrigin.Begin);
            var part = new byte[Math.Min(333, whole.Length - start)];
            stream.ReadExactly(part);
            Assert.Equal(whole.AsSpan(start, part.Length).ToArray(), part);
        }
        stream.Seek(0, SeekOrigin.End);
        Assert.Equal(0, stream.Read(new byte[10]));
    }

    [Fact]
    public void Patches_the_ComicInfo_the_analysis_reads_and_leaves_junk_alone()
    {
        var path = Path.Combine(_folder, "sample.cbz");
        CoreTestFiles.WriteSampleCbz(path);
        var patch = CbzComicInfoPatch.Prepare(path);
        Assert.NotNull(patch);
        var entries = Entries(Read(patch.Open(NewComicInfo)));
        Assert.Equal(NewComicInfo, entries["meta/ComicInfo.xml"]);
        Assert.Single(entries.Keys, name => name.EndsWith("ComicInfo.xml", StringComparison.Ordinal));
        Assert.Contains("__MACOSX/._page1.jpg", entries.Keys);
    }

    [Fact]
    public void Leaves_files_it_cannot_patch_safely()
    {
        var garbage = Path.Combine(_folder, "garbage.cbz");
        File.WriteAllBytes(garbage, Encoding.UTF8.GetBytes(new string('x', 1000)));
        Assert.Null(CbzComicInfoPatch.Prepare(garbage));

        // a central directory that does not end where the end record starts (data was put in front of the ZIP)
        var path = WriteZip("prefixed.cbz", [("001.jpg", CoreTestFiles.Jpeg(10, 10), CompressionLevel.NoCompression)]);
        var prefixed = Path.Combine(_folder, "prefixed2.cbz");
        File.WriteAllBytes(prefixed, [.. "PREFIX"u8.ToArray(), .. File.ReadAllBytes(path)]);
        Assert.Null(CbzComicInfoPatch.Prepare(prefixed));

        // an encrypted-flagged ComicInfo.xml is not read
        var encrypted = WriteZip("encrypted.cbz", [("ComicInfo.xml", "<ComicInfo/>"u8.ToArray(), CompressionLevel.NoCompression)]);
        var bytes = File.ReadAllBytes(encrypted);
        var central = bytes.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        bytes[central + 8] |= 1;
        File.WriteAllBytes(encrypted, bytes);
        Assert.Null(CbzComicInfoPatch.Prepare(encrypted));

        Assert.Null(CbzComicInfoPatch.Prepare(Path.Combine(_folder, "missing.cbz")));
    }

    [Fact]
    public void Refuses_to_open_when_the_file_changed()
    {
        var path = WriteZip("changing.cbz", [("001.jpg", CoreTestFiles.Jpeg(10, 10), CompressionLevel.NoCompression)]);
        var patch = CbzComicInfoPatch.Prepare(path);
        Assert.NotNull(patch);
        File.AppendAllText(path, "more");
        Assert.Throws<IOException>(() => patch.Open(NewComicInfo));
    }

    private sealed class WriteOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
