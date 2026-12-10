using System.Text.RegularExpressions;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Core.Metadata;
using StripWolf.Server.Data.Repositories;

namespace StripWolf.Server.Scanning;

/// <summary>What one book's ComicInfo.xml says about its series (Komga's <c>SeriesMetadataPatch</c> from ComicInfoProvider)</summary>
public sealed record SeriesPatch(
    string? Title,
    ReadingDirection? ReadingDirection,
    string? Publisher,
    int? AgeRating,
    string? Language,
    IReadOnlyList<string>? Genres,
    int? TotalBookCount,
    IReadOnlyList<string> Collections);

/// <summary>A read list membership from ComicInfo (StoryArc/StoryArcNumber, AlternateSeries/AlternateNumber)</summary>
public sealed record ReadListEntry(string Name, int? Number);

/// <summary>Maps ComicInfo.xml exactly like Komga's <c>ComicInfoProvider</c> and aggregates series values like <c>SeriesMetadataLifecycle</c></summary>
public static partial class ComicInfoMapping
{
    /// <summary>Book metadata: title, summary, number, numberSort, release date, authors by role, tags (lower case), links from Web, ISBN from GTIN</summary>
    public static BookMetadataInput ToBookMetadata(ComicInfo info)
    {
        var authors = new List<AuthorDto>();
        AddAuthors(authors, info.Writer, "writer");
        AddAuthors(authors, info.Penciller, "penciller");
        AddAuthors(authors, info.Inker, "inker");
        AddAuthors(authors, info.Colorist, "colorist");
        AddAuthors(authors, info.Letterer, "letterer");
        AddAuthors(authors, info.CoverArtist, "cover");
        AddAuthors(authors, info.Editor, "editor");
        AddAuthors(authors, info.Translator, "translator");

        var links = new List<WebLinkDto>();
        if (!string.IsNullOrWhiteSpace(info.Web))
        {
            foreach (var part in info.Web.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // Only http(s): a javascript: or data: link would end up as a clickable link in a client
                if (Uri.TryCreate(part, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && links.Count < 50)
                {
                    links.Add(new WebLinkDto(uri.Host, uri.ToString()));
                }
            }
        }

        var tags = info.Tags?.Split(',').Select(tag => tag.Trim().ToLowerInvariant()).Where(tag => tag.Length > 0).Distinct().ToList();

        return new BookMetadataInput
        {
            Title = Blank(info.Title),
            Summary = Blank(info.Summary),
            Number = Blank(info.Number),
            NumberSort = info.GetNumberSort(),
            ReleaseDate = info.GetReleaseDate(),
            Authors = authors.Count > 0 ? authors : null,
            Tags = tags is { Count: > 0 } ? tags : null,
            Isbn = ValidateIsbn(info.GTIN),
            Links = links.Count > 0 ? links : null,
        };
    }

    /// <summary>Longest stored short text value (names, numbers, formats); longer values are cut</summary>
    public const int MaxShortText = 500;

    /// <summary>Longest stored long text value (Notes, Review, ScanInformation); longer values are cut</summary>
    public const int MaxLongText = 10_000;

    /// <summary>Most entries kept of a Characters, Teams or Locations list</summary>
    public const int MaxListEntries = 200;

    /// <summary>
    /// The ComicInfo values Komga's book metadata does not hold, as written (trimmed, bounded): see docs/comicinfo.md.
    /// A community rating outside 0..5 is dropped; BlackAndWhite and Manga use the schema's spelling.
    /// </summary>
    public static ComicInfoInput ToComicInfoInput(ComicInfo info) => new()
    {
        Series = Short(info.Series),
        Volume = info.Volume,
        Count = info.Count,
        AlternateSeries = Short(info.AlternateSeries),
        AlternateNumber = Short(info.AlternateNumber),
        AlternateCount = info.AlternateCount,
        StoryArc = Short(info.StoryArc),
        StoryArcNumber = Short(info.StoryArcNumber),
        SeriesGroup = Short(info.SeriesGroup),
        Imprint = Short(info.Imprint),
        Format = Short(info.Format),
        Notes = Bound(info.Notes, MaxLongText),
        ScanInformation = Bound(info.ScanInformation, MaxLongText),
        Review = Bound(info.Review, MaxLongText),
        CommunityRating = info.CommunityRating is >= 0 and <= 5 ? Math.Round(info.CommunityRating.Value, 2) : null,
        BlackAndWhite = info.BlackAndWhite?.ToString(),
        Manga = info.Manga?.ToString(),
        AgeRating = Short(info.AgeRating),
        LanguageIso = Short(info.LanguageISO),
        Gtin = Short(info.GTIN),
        MainCharacterOrTeam = Short(info.MainCharacterOrTeam),
        PageCount = info.PageCount is >= 0 ? info.PageCount : null,
        Characters = BoundList(info.Characters),
        Teams = BoundList(info.Teams),
        Locations = BoundList(info.Locations),
    };

    /// <summary>
    /// ComicInfo's page information for the stored pages of a book (see <see cref="ComicInfoPages.Map"/>); only pages ComicInfo says
    /// something about are listed.
    /// </summary>
    public static IReadOnlyList<PageMetadataInput> ToPageMetadata(int pageCount, ComicInfo info)
    {
        var mapped = ComicInfoPages.Map(pageCount, info);
        var list = new List<PageMetadataInput>();
        for (var i = 0; i < mapped.Length; i++)
        {
            if (!mapped[i].IsEmpty)
            {
                list.Add(new PageMetadataInput(i + 1, mapped[i].Type, mapped[i].DoublePage, mapped[i].Bookmark, mapped[i].Width, mapped[i].Height));
            }
        }
        return list;
    }

    private static string? Short(string? value) => Bound(value, MaxShortText);

    private static string? Bound(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var trimmed = value.Trim();
        if (trimmed.Length <= max)
        {
            return trimmed;
        }
        var length = char.IsHighSurrogate(trimmed[max - 1]) ? max - 1 : max;
        return trimmed[..length].TrimEnd();
    }

    private static IReadOnlyList<string> BoundList(string? value) =>
        ComicInfo.SplitList(value).Select(Short).OfType<string>().Take(MaxListEntries).ToList();

    /// <summary>Read lists of a book: AlternateSeries (+AlternateNumber) and each StoryArc, numbered by StoryArcNumber when given</summary>
    public static IReadOnlyList<ReadListEntry> ToReadLists(ComicInfo info)
    {
        var entries = new List<ReadListEntry>();
        if (!string.IsNullOrWhiteSpace(info.AlternateSeries))
        {
            entries.Add(new ReadListEntry(info.AlternateSeries.Trim(), ParseInt(info.AlternateNumber)));
        }
        if (info.StoryArc is { } storyArc)
        {
            var arcs = storyArc.Split(',').Select(arc => Blank(arc.Trim())).ToList();
            var numbers = info.StoryArcNumber?.Split(',').Select(number => ParseInt(number.Trim())).ToList();
            if (numbers is { Count: > 0 })
            {
                for (var i = 0; i < Math.Min(arcs.Count, numbers.Count); i++)
                {
                    if (arcs[i] is { } arc && numbers[i] is { } number)
                    {
                        entries.Add(new ReadListEntry(arc, number));
                    }
                }
            }
            else
            {
                entries.AddRange(arcs.OfType<string>().Select(arc => new ReadListEntry(arc, null)));
            }
        }
        return entries;
    }

    /// <summary>The series values of one book (title with Komga's volume rule when <paramref name="appendVolume"/>)</summary>
    public static SeriesPatch ToSeriesPatch(ComicInfo info, bool appendVolume)
    {
        var genres = info.Genre?.Split(',').Select(genre => genre.Trim().ToLowerInvariant()).Where(genre => genre.Length > 0).Distinct().ToList();
        var collections = info.SeriesGroup?.Split(',').Select(group => group.Trim()).Where(group => group.Length > 0).Distinct().ToList() ?? [];
        return new SeriesPatch(
            appendVolume ? SeriesWithVolume(info.Series, info.Volume) : Blank(info.Series),
            info.Manga switch
            {
                Manga.No => ReadingDirection.LeftToRight,
                Manga.YesAndRightToLeft => ReadingDirection.RightToLeft,
                _ => null,
            },
            Blank(info.Publisher),
            info.GetAgeRating(),
            NormalizeLanguage(info.LanguageISO),
            genres is { Count: > 0 } ? genres : null,
            info.Count,
            collections);
    }

    /// <summary>Komga's <c>computeSeriesFromSeriesAndVolume</c>: "Series (2)" for volume 2, the plain series for volume 1 or none</summary>
    public static string? SeriesWithVolume(string? series, int? volume)
    {
        if (string.IsNullOrWhiteSpace(series))
        {
            return null;
        }
        return volume is { } v && v != 1 ? $"{series} ({v})" : series;
    }

    /// <summary>
    /// Combines the books' values like Komga: the most frequent title, language, reading direction and publisher (ties: first seen),
    /// the union of genres, the highest age rating and total book count. Title sort follows the title.
    /// </summary>
    public static SeriesMetadataInput Aggregate(IReadOnlyList<SeriesPatch> patches)
    {
        var title = MostFrequent(patches.Select(patch => patch.Title));
        var genres = patches.Where(patch => patch.Genres is not null).SelectMany(patch => patch.Genres!).Distinct().ToList();
        return new SeriesMetadataInput
        {
            Title = title,
            TitleSort = title,
            Language = MostFrequent(patches.Select(patch => patch.Language)),
            ReadingDirection = MostFrequent(patches.Select(patch => patch.ReadingDirection)),
            Publisher = MostFrequent(patches.Select(patch => patch.Publisher)),
            AgeRating = patches.Max(patch => patch.AgeRating),
            TotalBookCount = patches.Max(patch => patch.TotalBookCount),
            Genres = genres.Count > 0 ? genres : null,
        };
    }

    private static T? MostFrequent<T>(IEnumerable<T?> values)
    {
        var counts = new List<(T Value, int Count)>();
        foreach (var value in values)
        {
            if (value is null)
            {
                continue;
            }
            var index = counts.FindIndex(entry => EqualityComparer<T>.Default.Equals(entry.Value, value));
            if (index < 0)
            {
                counts.Add((value, 1));
            }
            else
            {
                counts[index] = (value, counts[index].Count + 1);
            }
        }
        if (counts.Count == 0)
        {
            return default;
        }
        var best = counts[0];
        foreach (var entry in counts)
        {
            if (entry.Count > best.Count)
            {
                best = entry;
            }
        }
        return best.Value;
    }

    /// <summary>A BCP 47 tag normalized like Komga (language lower case, script title case, region upper case), null when invalid</summary>
    public static string? NormalizeLanguage(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || !Bcp47().IsMatch(tag.Trim()))
        {
            return null;
        }
        var parts = tag.Trim().Replace('_', '-').Split('-');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            parts[i] = i == 0 ? part.ToLowerInvariant()
                : part.Length == 2 && char.IsLetter(part[0]) ? part.ToUpperInvariant()
                : part.Length == 4 && char.IsLetter(part[0]) ? char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant()
                : part.ToLowerInvariant();
        }
        return string.Join('-', parts);
    }

    /// <summary>Validates an ISBN-10 or ISBN-13 (hyphens and spaces allowed) and returns it as ISBN-13 digits, like Apache's ISBNValidator</summary>
    public static string? ValidateIsbn(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }
        var clean = code.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        if (clean.Length == 10 && clean[..9].All(char.IsAsciiDigit) && (char.IsAsciiDigit(clean[9]) || clean[9] == 'X'))
        {
            var sum = 0;
            for (var i = 0; i < 10; i++)
            {
                var digit = clean[i] == 'X' ? 10 : clean[i] - '0';
                sum += digit * (10 - i);
            }
            if (sum % 11 != 0)
            {
                return null;
            }
            var body = "978" + clean[..9];
            return body + Ean13CheckDigit(body);
        }
        if (clean.Length == 13 && clean.All(char.IsAsciiDigit) && (clean.StartsWith("978", StringComparison.Ordinal) || clean.StartsWith("979", StringComparison.Ordinal)))
        {
            return Ean13CheckDigit(clean[..12]) == clean[12] ? clean : null;
        }
        return null;
    }

    private static char Ean13CheckDigit(string twelve)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (twelve[i] - '0') * (i % 2 == 0 ? 1 : 3);
        }
        return (char)('0' + (10 - sum % 10) % 10);
    }

    private static void AddAuthors(List<AuthorDto> authors, string? value, string role)
    {
        foreach (var name in ComicInfo.SplitList(value))
        {
            authors.Add(new AuthorDto(name, role));
        }
    }

    private static int? ParseInt(string? value) => int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    [GeneratedRegex("^[A-Za-z]{2,3}([-_][A-Za-z0-9]{2,8})*$")]
    private static partial Regex Bcp47();
}
