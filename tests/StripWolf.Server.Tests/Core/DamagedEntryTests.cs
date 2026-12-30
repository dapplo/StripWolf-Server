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

    /// <summary>
    /// One damaged page of a solid archive does not end the pass: every entry is visited, those before it are whole, and in a RAR also
    /// those after it that do not repeat its data
    /// </summary>
    [Theory]
    [InlineData("comic_solid.cbr", true)]
    [InlineData("rar4_solid.rar", true)]
    [InlineData("comic_solid.cb7", false)]
    public async Task A_damaged_entry_of_a_solid_archive_does_not_end_the_pass(string fixture, bool readsOn)
    {
        using var temp = new TempFolder();
        var original = await File.ReadAllBytesAsync(CoreTestFiles.Fixture(fixture), Ct);
        var expected = ReadWhole(CoreTestFiles.Fixture(fixture));
        var damagedBeforeTheEnd = 0;
        var wholeAfterDamage = 0;
        for (var i = 1; i < 60; i++)
        {
            var bytes = original.ToArray();
            bytes[(int)((long)original.Length * i / 60)] ^= 0x10;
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
                if (archive.Entries.Count != expected.Count)
                {
                    continue;
                }
                var visited = new List<int>();
                var failed = new List<int>();
                archive.ReadEntriesUntil(_ => true, (entry, stream) =>
                {
                    visited.Add(entry.Index);
                    try
                    {
                        using var memory = new MemoryStream();
                        stream.CopyTo(memory);
                        // SharpCompress checks no checksum of a 7-Zip entry
                        if (archive.Container == ComicContainer.Rar)
                        {
                            Assert.Equal(expected[entry.Name], memory.ToArray());
                        }
                        wholeAfterDamage += failed.Count > 0 ? 1 : 0;
                    }
                    catch (ArchiveException)
                    {
                        failed.Add(entry.Index);
                    }
                    return true;
                }, Ct);
                Assert.Equal(Enumerable.Range(0, expected.Count), visited);
                damagedBeforeTheEnd += failed.Count > 0 && failed[0] < expected.Count - 1 ? 1 : 0;
            }
        }
        Assert.True(damagedBeforeTheEnd > 0);
        Assert.Equal(readsOn, wholeAfterDamage > 0);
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
