using StripWolf.Formats.Containers;
using StripWolf.Server.Files.Archives;

namespace StripWolf.Server.Tests.Core;

/// <summary>
/// Entries whose bytes are damaged: often only their end tells (a wrong checksum), so an <see cref="ArchiveException"/> comes from
/// reading them, whatever the archive library throws
/// </summary>
public class DamagedEntryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("comic.cbr")]
    [InlineData("comic_solid.cbr")]
    [InlineData("comic.cb7")]
    [InlineData("comic_solid.cb7")]
    [InlineData("rar4.rar")]
    [InlineData("rar4_solid.rar")]
    public async Task Damaged_bytes_give_an_archive_exception_or_the_right_bytes(string fixture)
    {
        using var temp = new TempFolder();
        var original = await File.ReadAllBytesAsync(CoreTestFiles.Fixture(fixture), Ct);
        var expected = ReadWhole(CoreTestFiles.Fixture(fixture));
        var damagedReads = 0;
        // one damaged place at a time, all over the file
        for (var i = 1; i < 40; i++)
        {
            var bytes = original.ToArray();
            var at = (int)((long)original.Length * i / 40);
            bytes.AsSpan(at, Math.Min(8, bytes.Length - at)).Fill(0xA5);
            var path = temp.File($"{i}{Path.GetExtension(fixture)}");
            await File.WriteAllBytesAsync(path, bytes, Ct);
            IComicArchive archive;
            try
            {
                archive = BookArchive.Open(path);
            }
            catch (ArchiveException)
            {
                // the headers are damaged
                continue;
            }
            using (archive)
            {
                foreach (var entry in archive.Entries)
                {
                    try
                    {
                        using var stream = archive.OpenEntry(entry);
                        using var memory = new MemoryStream();
                        if (i % 2 == 0)
                        {
                            stream.CopyTo(memory);
                        }
                        else
                        {
                            await stream.CopyToAsync(memory, Ct);
                        }
                        // SharpCompress checks no checksum of a 7-Zip entry
                        if (archive.Container == ComicContainer.Rar && expected.TryGetValue(entry.Name, out var whole))
                        {
                            Assert.Equal(whole, memory.ToArray());
                        }
                    }
                    catch (ArchiveException)
                    {
                        damagedReads++;
                    }
                }
                // in one pass: a visitor that handles its damaged entry gets no second exception for it when it is not solid
                try
                {
                    archive.ReadEntriesUntil(_ => true, (_, stream) =>
                    {
                        try
                        {
                            stream.CopyTo(Stream.Null);
                        }
                        catch (ArchiveException)
                        {
                        }
                        return true;
                    }, Ct);
                }
                catch (ArchiveException) when (archive.IsSolid)
                {
                }
            }
        }
        Assert.True(damagedReads > 0);
    }

    private static Dictionary<string, byte[]> ReadWhole(string path)
    {
        using var archive = BookArchive.Open(path);
        var read = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        archive.ReadEntriesUntil(_ => true, (entry, stream) =>
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            read[entry.Name] = memory.ToArray();
            return true;
        }, Ct);
        return read;
    }
}
