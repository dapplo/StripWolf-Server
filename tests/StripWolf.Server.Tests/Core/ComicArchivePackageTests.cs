using StripWolf.Archives;
using StripWolf.Formats.Containers;

namespace StripWolf.Server.Tests.Core;

/// <summary>
/// The archive readers as the StripWolf app uses them, through the package Dapplo.StripWolf.Archives (<see cref="ComicArchive"/>)
/// instead of the server's <c>BookArchive</c>.
/// </summary>
public class ComicArchivePackageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("comic.cbr", ComicContainer.Rar, false)]
    [InlineData("comic_solid.cbr", ComicContainer.Rar, true)]
    [InlineData("comic.cb7", ComicContainer.SevenZip, false)]
    [InlineData("comic_solid.cb7", ComicContainer.SevenZip, true)]
    [InlineData("rar4_solid.rar", ComicContainer.Rar, true)]
    public void Opens_archives_by_their_content(string fixture, ComicContainer container, bool solid)
    {
        using var archive = ComicArchive.Open(CoreTestFiles.Fixture(fixture));

        Assert.Equal(container, archive.Container);
        Assert.Equal(solid, archive.IsSolid);
        Assert.NotEmpty(archive.Entries);
    }

    [Fact]
    public void A_cbr_that_is_a_zip_is_read_as_a_zip()
    {
        using var temp = new TempFolder();
        CoreTestFiles.WriteSampleCbz(temp.File("really-a-zip.cbr"));

        using var archive = ComicArchive.Open(temp.File("really-a-zip.cbr"));

        Assert.Equal(ComicContainer.Zip, archive.Container);
    }

    [Theory]
    [InlineData("comic_solid.cbr")]
    [InlineData("comic.cb7")]
    public void Opens_an_archive_from_a_stream_and_leaves_it_open_when_asked(string fixture)
    {
        using var file = File.OpenRead(CoreTestFiles.Fixture(fixture));
        using var fromPath = ComicArchive.Open(CoreTestFiles.Fixture(fixture));

        using (var archive = ComicArchive.Open(file, leaveOpen: true))
        {
            Assert.Equal(fromPath.Entries, archive.Entries);
            var sizes = new List<long>();
            archive.ReadEntries(_ => true, (_, stream) => sizes.Add(ReadLength(stream)), Ct);
            Assert.Equal(archive.Entries.Select(entry => entry.Size), sizes);
        }

        Assert.True(file.CanRead);
        using var memory = new MemoryStream(File.ReadAllBytes(CoreTestFiles.Fixture(fixture)));
        using (ComicArchive.Open(memory))
        {
        }
        Assert.False(memory.CanRead);
    }

    [Fact]
    public void A_stream_that_cannot_seek_is_refused() =>
        Assert.Throws<ArgumentException>(() => ComicArchive.Open(new System.IO.Compression.GZipStream(Stream.Null, System.IO.Compression.CompressionMode.Decompress)));

    private static long ReadLength(Stream stream)
    {
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            total += read;
        }
        return total;
    }

    [Fact]
    public void Pdf_and_acbf_are_not_archives()
    {
        Assert.False(ComicArchive.CanOpen(ComicContainer.Pdf));
        Assert.False(ComicArchive.CanOpen(ComicContainer.Acbf));
        using var temp = new TempFolder();
        File.WriteAllText(temp.File("a.pdf"), "%PDF-1.7\n");
        Assert.Throws<NotSupportedException>(() => ComicArchive.Open(temp.File("a.pdf")));
    }

    [Theory]
    [InlineData("comic_solid.cbr")]
    [InlineData("comic_solid.cb7")]
    [InlineData("comic.cbr")]
    [InlineData("comic.cb7")]
    public void Reading_stops_when_the_visitor_says_so(string fixture)
    {
        using var archive = ComicArchive.Open(CoreTestFiles.Fixture(fixture));
        Assert.True(archive.Entries.Count > 2);
        var visited = new List<string>();

        archive.ReadEntriesUntil(_ => true, (entry, stream) =>
        {
            stream.CopyTo(Stream.Null);
            visited.Add(entry.Name);
            return visited.Count < 2;
        }, Ct);

        Assert.Equal(archive.Entries.Take(2).Select(entry => entry.Name), visited);
    }

    [Fact]
    public void Read_entries_visits_every_selected_entry()
    {
        using var archive = ComicArchive.Open(CoreTestFiles.Fixture("comic_solid.cbr"));
        var visited = new List<string>();

        archive.ReadEntries(_ => true, (entry, _) => visited.Add(entry.Name), Ct);

        Assert.Equal(archive.Entries.Select(entry => entry.Name), visited);
    }
}
