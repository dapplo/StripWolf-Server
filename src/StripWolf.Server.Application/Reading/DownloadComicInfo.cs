using System.Globalization;

namespace StripWolf.Server.Application.Reading;

/// <summary>
/// Which ComicInfo.xml elements a CBZ download gets from the server's details of the book and its series (docs/comicinfo.md,
/// "ComicInfo.xml in downloads"). The file's own ComicInfo.xml is the base and stays as it is wherever it already says what the server
/// says, read the way a scan reads it (<see cref="ComicInfoMapping"/>), so a scan of the download gives the same details. A value goes in
/// where the file has none (details a catalogue found, a conversion made before them, a CBZ without ComicInfo.xml) or where a person
/// locked it in an editor; a locked empty value removes the file's. Unlocked values that differ from a value the file has are left alone:
/// they come from a library that does not import ComicInfo, and the file's own value is then kept.
/// </summary>
public static class DownloadComicInfo
{
    /// <summary>The ComicInfo author elements and the roles they hold (<see cref="ComicInfoMapping.ToBookMetadata"/>)</summary>
    private static readonly (string Element, string Role)[] AuthorElements =
    [
        ("Writer", "writer"), ("Penciller", "penciller"), ("Inker", "inker"), ("Colorist", "colorist"), ("Letterer", "letterer"),
        ("CoverArtist", "cover"), ("Editor", "editor"), ("Translator", "translator"),
    ];

    /// <summary>
    /// The elements to set (or remove, value null) in <paramref name="file"/>, the CBZ's own ComicInfo.xml (null when it has none).
    /// Empty when the file already says everything; also when it has no ComicInfo.xml and the server knows no more than what it read
    /// from the file and folder names (number and series title).
    /// </summary>
    /// <param name="file">The CBZ's ComicInfo.xml, null when it has none</param>
    /// <param name="book">The book's details</param>
    /// <param name="series">Its series' details, null when unknown</param>
    /// <param name="fileTitle">The title the scanner made from the file name (and the name itself): such a title is no detail to add</param>
    /// <param name="appendVolume">The library's <c>importComicInfoSeriesAppendVolume</c>, how the file's Series and Volume make a title</param>
    public static IReadOnlyList<ComicInfoElement> Changes(ComicInfo? file, BookMetadata book, SeriesMetadata? series, IReadOnlyCollection<string> fileTitle,
        bool appendVolume)
    {
        var changes = new List<ComicInfoElement>();
        var fileBook = file is null ? new BookMetadataInput() : ComicInfoMapping.ToBookMetadata(file);

        var title = fileTitle.Contains(book.Title) && !book.TitleLock ? "" : book.Title;
        Single(changes, "Title", file?.Title, fileBook.Title, title, book.TitleLock);
        Single(changes, "Summary", file?.Summary, fileBook.Summary, book.Summary, book.SummaryLock);
        Single(changes, "Number", file?.Number, fileBook.Number, book.Number, book.NumberLock);

        if (fileBook.ReleaseDate != book.ReleaseDate && Applies(file?.Year is not null, book.ReleaseDate is not null, book.ReleaseDateLock))
        {
            var date = book.ReleaseDate;
            changes.Add(new ComicInfoElement("Year", date?.Year.ToString(CultureInfo.InvariantCulture)));
            changes.Add(new ComicInfoElement("Month", date?.Month.ToString(CultureInfo.InvariantCulture)));
            changes.Add(new ComicInfoElement("Day", date?.Day.ToString(CultureInfo.InvariantCulture)));
        }

        var fileAuthors = fileBook.Authors ?? [];
        var fileHasAuthors = file is not null && AuthorElements.Any(element => !string.IsNullOrWhiteSpace(AuthorValue(file, element.Element)));
        if (!SameAuthors(fileAuthors, book.Authors) && Applies(fileHasAuthors, book.Authors.Count > 0, book.AuthorsLock))
        {
            foreach (var (element, role) in AuthorElements)
            {
                var names = book.Authors.Where(author => author.Role == role).Select(author => author.Name).ToList();
                changes.Add(new ComicInfoElement(element, names.Count > 0 ? string.Join(", ", names) : null));
            }
        }

        if (!SameSet(fileBook.Tags ?? [], book.Tags) && Applies(!string.IsNullOrWhiteSpace(file?.Tags), book.Tags.Count > 0, book.TagsLock))
        {
            changes.Add(new ComicInfoElement("Tags", book.Tags.Count > 0 ? string.Join(", ", book.Tags) : null));
        }

        var fileLinks = (fileBook.Links ?? []).Select(link => link.Url).ToList();
        var links = book.Links.Select(link => link.Url).ToList();
        if (!fileLinks.SequenceEqual(links) && Applies(!string.IsNullOrWhiteSpace(file?.Web), links.Count > 0, book.LinksLock))
        {
            changes.Add(new ComicInfoElement("Web", links.Count > 0 ? string.Join(' ', links) : null));
        }

        // a GTIN that is no ISBN (an issue UPC, an EAN) is never replaced or removed: the server keeps only ISBNs here
        if (fileBook.Isbn != NullIfEmpty(book.Isbn) && (fileBook.Isbn is not null || string.IsNullOrWhiteSpace(file?.GTIN)) &&
            Applies(fileBook.Isbn is not null, book.Isbn.Length > 0, book.IsbnLock))
        {
            changes.Add(new ComicInfoElement("GTIN", NullIfEmpty(book.Isbn)));
        }

        // the book's own reading direction, else its series'; left to right is what a comic without Manga is read as: only right to
        // left (or a locked direction) is worth saying
        var (direction, directionLock) = book.ReadingDirection.Length > 0
            ? (book.ReadingDirection, book.ReadingDirectionLock)
            : (series?.ReadingDirection ?? "", series?.ReadingDirectionLock ?? false);
        var manga = direction switch
        {
            "RIGHT_TO_LEFT" => nameof(Manga.YesAndRightToLeft),
            "LEFT_TO_RIGHT" when directionLock => nameof(Manga.No),
            _ => null,
        };
        var fileManga = file?.Manga switch
        {
            Manga.YesAndRightToLeft => nameof(Manga.YesAndRightToLeft),
            Manga.No => nameof(Manga.No),
            _ => null,
        };
        if (manga is not null && manga != fileManga && (file?.Manga is null || directionLock))
        {
            changes.Add(new ComicInfoElement("Manga", manga));
        }

        var (publisher, publisherLock) = BookPublisher.Of(book, series);
        Single(changes, "Publisher", file?.Publisher, fileBook.Publisher, publisher, publisherLock);

        if (series is not null)
        {
            var fileSeries = file is null ? null : ComicInfoMapping.ToSeriesPatch(file, appendVolume);
            Single(changes, "Series", file?.Series, fileSeries?.Title, series.Title, series.TitleLock);
            Single(changes, "LanguageISO", file?.LanguageISO, fileSeries?.Language, series.Language, series.LanguageLock);
            if (!SameSet(fileSeries?.Genres ?? [], series.Genres) && Applies(!string.IsNullOrWhiteSpace(file?.Genre), series.Genres.Count > 0, series.GenresLock))
            {
                changes.Add(new ComicInfoElement("Genre", series.Genres.Count > 0 ? string.Join(", ", series.Genres) : null));
            }
            if (file?.Count != series.TotalBookCount && Applies(file?.Count is not null, series.TotalBookCount is not null, series.TotalBookCountLock))
            {
                changes.Add(new ComicInfoElement("Count", series.TotalBookCount?.ToString(CultureInfo.InvariantCulture)));
            }
        }

        // without a ComicInfo.xml, the number and series title the names gave are no reason to add one
        if (file is null && changes.All(change => (change.Name == "Number" && !book.NumberLock) || (change.Name == "Series" && series?.TitleLock != true)))
        {
            return [];
        }
        return changes;
    }

    /// <summary>One text element: set where the file has none or the value is locked, removed when locked empty</summary>
    private static void Single(List<ComicInfoElement> changes, string name, string? fileRaw, string? fileMapped, string value, bool locked)
    {
        if (!string.Equals(fileMapped ?? "", value, StringComparison.Ordinal) && Applies(!string.IsNullOrWhiteSpace(fileRaw), value.Length > 0, locked))
        {
            changes.Add(new ComicInfoElement(name, NullIfEmpty(value)));
        }
    }

    /// <summary>Whether a value that differs from the file's goes into the download (see the class)</summary>
    private static bool Applies(bool fileHasValue, bool hasValue, bool locked) =>
        hasValue ? !fileHasValue || locked : locked && fileHasValue;

    private static string? NullIfEmpty(string value) => value.Length > 0 ? value : null;

    private static bool SameSet(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.Count == right.Count && left.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(right);

    private static bool SameAuthors(IReadOnlyList<Author> left, IReadOnlyList<Author> right) =>
        left.Count == right.Count && left.OrderBy(author => author.Role, StringComparer.Ordinal).ThenBy(author => author.Name, StringComparer.Ordinal)
            .SequenceEqual(right.OrderBy(author => author.Role, StringComparer.Ordinal).ThenBy(author => author.Name, StringComparer.Ordinal));

    private static string? AuthorValue(ComicInfo file, string element) => element switch
    {
        "Writer" => file.Writer,
        "Penciller" => file.Penciller,
        "Inker" => file.Inker,
        "Colorist" => file.Colorist,
        "Letterer" => file.Letterer,
        "CoverArtist" => file.CoverArtist,
        "Editor" => file.Editor,
        _ => file.Translator,
    };
}
