using System.Globalization;

namespace StripWolf.Server.Domain.Metadata;

/// <summary>The <c>Manga</c> values of ComicInfo.xml.</summary>
public enum Manga
{
    /// <summary>Unknown.</summary>
    Unknown,

    /// <summary>Not a manga.</summary>
    No,

    /// <summary>A manga (reading direction not stated).</summary>
    Yes,

    /// <summary>A manga read right to left.</summary>
    YesAndRightToLeft,
}

/// <summary>The Yes/No values of ComicInfo.xml (e.g. <c>BlackAndWhite</c>).</summary>
public enum YesNo
{
    /// <summary>Unknown.</summary>
    Unknown,

    /// <summary>No.</summary>
    No,

    /// <summary>Yes.</summary>
    Yes,
}

/// <summary>Komga's reading direction names, as returned by <see cref="ComicInfo.GetReadingDirection"/>.</summary>
public static class ReadingDirections
{
    /// <summary>Left to right.</summary>
    public const string LeftToRight = "LEFT_TO_RIGHT";

    /// <summary>Right to left.</summary>
    public const string RightToLeft = "RIGHT_TO_LEFT";
}

/// <summary>A <c>Page</c> element of ComicInfo.xml.</summary>
public sealed class ComicInfoPage
{
    /// <summary>
    /// Zero-based index into the archive's naturally sorted image list; null when the attribute is missing or not a number
    /// (such a Page is ignored when pages are mapped, see <see cref="ComicInfoPages"/>).
    /// </summary>
    public int? Image { get; set; }

    /// <summary>Page type (FrontCover, Story, ...), as written (at most <see cref="ComicInfoParser.MaxAttributeLength"/> characters); see <see cref="ComicPageTypes"/>.</summary>
    public string? Type { get; set; }

    /// <summary>A double page spread.</summary>
    public bool DoublePage { get; set; }

    /// <summary>Width in pixels.</summary>
    public int? ImageWidth { get; set; }

    /// <summary>Height in pixels.</summary>
    public int? ImageHeight { get; set; }

    /// <summary>Size in bytes.</summary>
    public long? ImageSize { get; set; }

    /// <summary>Bookmark text (at most <see cref="ComicInfoParser.MaxAttributeLength"/> characters).</summary>
    public string? Bookmark { get; set; }

    /// <summary>The page key.</summary>
    public string? Key { get; set; }
}

/// <summary>
/// Metadata from a ComicInfo.xml file: every element of the Anansi ComicInfo schema v2.1 (plus the non-standard
/// <c>PageProgressionDirection</c>). docs/comicinfo.md says where each one is stored and used.
/// Text values are trimmed; empty values are null. Read with <see cref="ComicInfoParser"/>.
/// </summary>
public sealed class ComicInfo
{
    public string? Title { get; set; }
    public string? Series { get; set; }
    public string? Number { get; set; }
    public int? Count { get; set; }
    public int? Volume { get; set; }
    public string? AlternateSeries { get; set; }
    public string? AlternateNumber { get; set; }
    public int? AlternateCount { get; set; }
    public string? Summary { get; set; }
    public string? Notes { get; set; }
    public int? Year { get; set; }
    public int? Month { get; set; }
    public int? Day { get; set; }
    public string? Writer { get; set; }
    public string? Penciller { get; set; }
    public string? Inker { get; set; }
    public string? Colorist { get; set; }
    public string? Letterer { get; set; }
    public string? CoverArtist { get; set; }
    public string? Editor { get; set; }
    public string? Translator { get; set; }
    public string? Publisher { get; set; }
    public string? Imprint { get; set; }
    public string? Genre { get; set; }
    public string? Tags { get; set; }

    /// <summary>One or more URLs, separated by spaces (as Komga reads it).</summary>
    public string? Web { get; set; }

    public int? PageCount { get; set; }
    public string? LanguageISO { get; set; }
    public string? Format { get; set; }
    public YesNo? BlackAndWhite { get; set; }
    public Manga? Manga { get; set; }
    public string? PageProgressionDirection { get; set; }
    public string? Characters { get; set; }
    public string? Teams { get; set; }
    public string? Locations { get; set; }
    public string? ScanInformation { get; set; }
    public string? StoryArc { get; set; }
    public string? StoryArcNumber { get; set; }
    public string? SeriesGroup { get; set; }

    /// <summary>The age rating as written (e.g. "Teen", "MA15+"); see <see cref="GetAgeRating"/>.</summary>
    public string? AgeRating { get; set; }

    /// <summary>Community rating (0-5).</summary>
    public decimal? CommunityRating { get; set; }

    /// <summary>Global Trade Item Number (ISBN, EAN, UPC).</summary>
    public string? GTIN { get; set; }

    /// <summary>The main character or team (v2.1).</summary>
    public string? MainCharacterOrTeam { get; set; }

    /// <summary>A review of the book (v2.1).</summary>
    public string? Review { get; set; }

    /// <summary>The <c>Pages</c> list (empty when absent).</summary>
    public List<ComicInfoPage> Pages { get; set; } = [];

    /// <summary>
    /// The release date from Year, Month (default 1) and Day (default 1), as Komga computes it; null without a year or
    /// for an invalid date.
    /// </summary>
    public DateOnly? GetReleaseDate()
    {
        if (Year is not { } year)
        {
            return null;
        }

        var month = Month ?? 1;
        var day = Day ?? 1;
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return null;
        }

        return new DateOnly(year, month, day);
    }

    /// <summary>
    /// The age rating as a minimum age, mapped exactly like Komga's ComicInfo <c>AgeRating</c> (comparison ignores case and
    /// spaces). "Unknown", "Rating Pending" and unknown values give null.
    /// </summary>
    public int? GetAgeRating() => MapAgeRating(AgeRating);

    /// <summary>The Komga reading direction from <see cref="Manga"/>: No gives LEFT_TO_RIGHT, YesAndRightToLeft gives RIGHT_TO_LEFT, otherwise null.</summary>
    public string? GetReadingDirection() => Manga switch
    {
        Metadata.Manga.No => ReadingDirections.LeftToRight,
        Metadata.Manga.YesAndRightToLeft => ReadingDirections.RightToLeft,
        _ => null,
    };

    /// <summary>
    /// The issue number as a sort key (Komga's <c>numberSort</c>: the number parsed as a float), null when not numeric.
    /// </summary>
    public float? GetNumberSort() =>
        float.TryParse(Number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : null;

    /// <summary>
    /// Splits a comma separated ComicInfo list (Writer, Genre, Tags, Characters, ...): entries are trimmed, empty ones dropped and
    /// duplicates (ignoring case) removed, keeping the first spelling and the original order.
    /// </summary>
    public static IReadOnlyList<string> SplitList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (seen.Add(part))
            {
                result.Add(part);
            }
        }

        return result;
    }

    /// <summary>Komga's ComicInfo AgeRating table: (value with spaces removed, minimum age).</summary>
    private static readonly Dictionary<string, int?> AgeRatings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Unknown"] = null,
        ["AdultsOnly18+"] = 18,
        ["EarlyChildhood"] = 3,
        ["Everyone"] = 0,
        ["Everyone10+"] = 10,
        ["G"] = 0,
        ["KidstoAdults"] = 6,
        ["M"] = 17,
        ["MA15+"] = 15,
        ["Mature17+"] = 17,
        ["PG"] = 8,
        ["R18+"] = 18,
        ["RatingPending"] = null,
        ["Teen"] = 13,
        ["X18+"] = 18,
    };

    /// <summary>Maps an AgeRating value to a minimum age like Komga (see <see cref="GetAgeRating"/>).</summary>
    public static int? MapAgeRating(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return AgeRatings.GetValueOrDefault(value.Replace(" ", string.Empty, StringComparison.Ordinal));
    }
}

/// <summary>The bounds ComicInfo.xml is read within</summary>
public static class ComicInfoLimits
{
    /// <summary>Default maximum size of a ComicInfo.xml in bytes (a Pages list of a thousand pages is ~100 KB).</summary>
    public const int DefaultMaxBytes = 2 * 1024 * 1024;

    /// <summary>Upper bound of the number of Page elements kept.</summary>
    public const int MaxPages = 20_000;

    /// <summary>Longer <c>Page</c> attribute values (Type, Bookmark, Key) are cut to this many characters.</summary>
    public const int MaxAttributeLength = 256;

    /// <summary>The file name of ComicInfo, compared ignoring case.</summary>
    public const string FileName = "ComicInfo.xml";

    /// <summary>Largest ACBF document inside an archive that is read (text layers of many languages make them bigger than ComicInfo).</summary>
    public const int AcbfDefaultMaxBytes = 16 * 1024 * 1024;
}
