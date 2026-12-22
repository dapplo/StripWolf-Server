using System.Globalization;
using StripWolf.Formats.Archives;

namespace StripWolf.Helpers;

/// <summary>
/// The pages of a server's book from its archive on this computer, for an <see cref="IHelperProgram"/> without a page reader of its own.
/// The archive is opened at the first page and stays open until the book is done.
/// </summary>
/// <param name="open">Opens the archive (<c>StripWolf.Archives.ComicArchive.Open</c>)</param>
/// <param name="book">The book</param>
/// <param name="converted">The archive is not the book's file but the CBZ the server made from it (<see cref="HelperBook.Converted"/>)</param>
/// <param name="wanted">The pages the searches may ask for: a solid archive is read once for all of them</param>
/// <param name="buffer">Makes an empty, seekable stream for a page, such as one of pooled memory</param>
/// <param name="tools">Runs the reading and unpacking</param>
public sealed class ArchivePages(Func<IComicArchive> open, HelperBook book, bool converted, IReadOnlyCollection<int> wanted, Func<Stream> buffer, ISearchTools tools) : ISearchPages
{
    /// <summary>The most bytes kept of the pages read ahead from a solid archive; the ones after that are read when they are asked for</summary>
    private const long MaxAheadBytes = 64L * 1024 * 1024;

    /// <summary>Of a solid archive: the wanted pages not asked for yet, by the index of their entry</summary>
    private readonly Dictionary<int, Stream> _ahead = [];
    private IComicArchive? _archive;

    /// <summary>The encoded image; a drawn page there is none</summary>
    public Task<SearchPage> ReadAsync(int page, int pdfLongEdge, CancellationToken cancellationToken) => tools.RunAsync(() => Read(page, cancellationToken), cancellationToken);

    private SearchPage Read(int number, CancellationToken cancellationToken)
    {
        if (_archive is null)
        {
            _archive = open();
            if (_archive.IsSolid)
            {
                ReadAhead(_archive, cancellationToken);
            }
        }
        var entry = Find(_archive, number) ?? throw new InvalidDataException($"The archive has no page {number}");
        if (_ahead.Remove(entry.Index, out var ahead))
        {
            return new SearchPage(ahead);
        }
        using var source = _archive.OpenEntry(entry);
        return new SearchPage(Copy(source));
    }

    /// <summary>Unpacks the wanted pages in one pass. Where the archive is damaged it ends: the pages after that fail when they are asked for.</summary>
    private void ReadAhead(IComicArchive archive, CancellationToken cancellationToken)
    {
        var entries = wanted.Select(number => Find(archive, number)?.Index).OfType<int>().ToHashSet();
        if (entries.Count == 0)
        {
            return;
        }
        long bytes = 0;
        try
        {
            archive.ReadEntriesUntil(entry => entries.Contains(entry.Index), (entry, source) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = Copy(source);
                _ahead[entry.Index] = page;
                bytes += page.Length;
                return _ahead.Count < entries.Count && bytes < MaxAheadBytes;
            }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            tools.LogDetail($"The archive of book {book.Id} could not be read to its last wanted page: {exception.Message}");
        }
    }

    private ComicArchiveEntry? Find(IComicArchive archive, int number)
    {
        if (converted)
        {
            // the server names them itself: the page's number in at least four digits, and the ending of the image
            var name = number.ToString("D4", CultureInfo.InvariantCulture) + ".";
            return archive.Entries.FirstOrDefault(entry => entry.Name.StartsWith(name, StringComparison.Ordinal));
        }
        var page = book.Pages[number - 1];
        return PageEntryMatch.Find(archive, page.FileName, page.Crc32, page.FileSize, number, book.Pages.Length);
    }

    private Stream Copy(Stream source)
    {
        var page = buffer();
        try
        {
            source.CopyTo(page);
            page.Position = 0;
            return page;
        }
        catch
        {
            page.Dispose();
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        foreach (var page in _ahead.Values)
        {
            page.Dispose();
        }
        _ahead.Clear();
        _archive?.Dispose();
        return ValueTask.CompletedTask;
    }
}
