using System.Globalization;

namespace StripWolf.Formats.Metadata;

/// <summary>A text of an ACBF document in one language (<c>lang</c> attribute; null when the element has none).</summary>
public sealed record AcbfText(string? Language, string Text);

/// <summary>An <c>author</c> of <c>book-info</c>: the name as written and the <c>activity</c> attribute (null when absent).</summary>
public sealed record AcbfAuthor(string Name, string? Activity);

/// <summary>A <c>sequence</c> of <c>book-info</c>: the series (<c>title</c>), the number in it (the text) and <c>volume</c>.</summary>
public sealed record AcbfSequence(string Title, string? Number, string? Volume);

/// <summary>A point of a frame, in pixels of the page image (origin top left).</summary>
public readonly record struct AcbfPoint(double X, double Y);

/// <summary>
/// A <c>frame</c> (panel) of an ACBF page: a polygon in pixels of the page image, in the document's reading order. Read from the
/// <c>points</c> attribute (<c>"x1,y1 x2,y2 ..."</c>) by <see cref="AcbfFrames.ParsePoints"/>.
/// </summary>
public sealed record AcbfFrame(IReadOnlyList<AcbfPoint> Points)
{
    /// <summary>A rectangle from its edges, in pixels: the four corners clockwise from the top left.</summary>
    public static AcbfFrame Rectangle(double left, double top, double right, double bottom) =>
        new([new(left, top), new(right, top), new(right, bottom), new(left, bottom)]);

    /// <summary>The smallest X of the points (0 without points).</summary>
    public double MinX => Points.Count == 0 ? 0 : Points.Min(point => point.X);

    /// <summary>The smallest Y of the points (0 without points).</summary>
    public double MinY => Points.Count == 0 ? 0 : Points.Min(point => point.Y);

    /// <summary>The largest X of the points (0 without points).</summary>
    public double MaxX => Points.Count == 0 ? 0 : Points.Max(point => point.X);

    /// <summary>The largest Y of the points (0 without points).</summary>
    public double MaxY => Points.Count == 0 ? 0 : Points.Max(point => point.Y);
}

/// <summary>
/// A page of an ACBF document: the cover page (<c>book-info/coverpage</c>) or a <c>body/page</c>. <see cref="ImageHref"/> is its
/// (first) image: <c>#id</c> for an image embedded in the document's <c>data</c>, otherwise a path relative to the document
/// (untrusted text, only matched against entry names). <see cref="FrameCount"/> counts its <c>frame</c> (panel) elements;
/// <see cref="Frames"/> holds those with a usable shape (at least two points), in reading order.
/// </summary>
public sealed record AcbfPage(string ImageHref, IReadOnlyList<AcbfText> Titles, bool IsCover, int FrameCount)
{
    /// <summary>A page to write (<see cref="AcbfWriter"/>): its image and its frames, without titles.</summary>
    public AcbfPage(string imageHref, IReadOnlyList<AcbfFrame> frames, bool isCover = false)
        : this(imageHref, [], isCover, frames.Count)
    {
        Frames = frames;
    }

    /// <summary>The frames (panels) with a usable shape, in reading order; empty for a page without frames.</summary>
    public IReadOnlyList<AcbfFrame> Frames { get; init; } = [];
}

/// <summary>
/// What the server reads from an ACBF (Advanced Comic Book Format) document: the book metadata of <c>meta-data</c> and the pages,
/// cover page first. Read with <see cref="AcbfParser"/>; mapped to ComicInfo with <see cref="ToComicInfo"/> (docs/acbf.md).
/// </summary>
public sealed class AcbfDocument
{
    public List<AcbfAuthor> Authors { get; } = [];
    public List<AcbfText> Titles { get; } = [];
    public List<string> Genres { get; } = [];
    public List<string> Characters { get; } = [];
    public List<AcbfText> Annotations { get; } = [];
    public List<AcbfText> Keywords { get; } = [];
    public List<AcbfSequence> Sequences { get; } = [];

    /// <summary>The <c>languages/text-layer</c> elements: language and whether the layer is drawn over the image (<c>show</c>).</summary>
    public List<(string Language, bool Show)> TextLayers { get; } = [];

    /// <summary>The <c>databaseref</c> elements: database name, type (e.g. URL) and value.</summary>
    public List<(string? DatabaseName, string? Type, string Value)> DatabaseReferences { get; } = [];

    public string? ContentRating { get; set; }

    /// <summary><c>reading-direction</c> (ACBF 1.2): LTR or RTL.</summary>
    public string? ReadingDirection { get; set; }

    public string? Publisher { get; set; }

    /// <summary>The <c>value</c> attribute of <c>publish-date</c> (ISO date), else null.</summary>
    public string? PublishDateValue { get; set; }

    /// <summary>The text of <c>publish-date</c>.</summary>
    public string? PublishDateText { get; set; }

    public string? Isbn { get; set; }

    /// <summary>The pages, cover page first, then the body's pages in order.</summary>
    public List<AcbfPage> Pages { get; } = [];

    /// <summary>True when at least one page has frames (panels).</summary>
    public bool HasFrames => Pages.Exists(page => page.FrameCount > 0);

    /// <summary>
    /// True for a document that holds only pages and frames: its book metadata is just the placeholders <see cref="AcbfWriter"/> writes
    /// (one author named <c>Unknown</c> without an activity, the genre <c>other</c>) and at most a title. Its metadata says nothing
    /// about the book, so a reader takes the book's metadata from elsewhere (the file name) and only the frames from it.
    /// </summary>
    public bool IsPanelDocument =>
        Authors is [{ Name: AcbfWriter.PlaceholderAuthor, Activity: null }]
        && Genres is [AcbfWriter.PlaceholderGenre]
        && Sequences.Count == 0 && Annotations.Count == 0 && Keywords.Count == 0 && Characters.Count == 0 && DatabaseReferences.Count == 0
        && Publisher is null && Isbn is null && PublishDateValue is null && PublishDateText is null && ContentRating is null && ReadingDirection is null;

    /// <summary>
    /// The language of the book: the first text layer that is not drawn (<c>show="False"</c>: its text is part of the images), else
    /// the first text layer, else the language of the first title.
    /// </summary>
    public string? Language =>
        TextLayers.Find(layer => !layer.Show).Language
        ?? (TextLayers.Count > 0 ? TextLayers[0].Language : null)
        ?? Titles.Find(title => title.Language is not null)?.Language;

    /// <summary>
    /// The book metadata as ComicInfo (docs/acbf.md). <paramref name="pagesInOrder"/> is the ACBF page shown at each page position of
    /// the book (null for a position the document does not describe); the cover gets <c>FrontCover</c>, a page title becomes the
    /// page's bookmark. Without it no <c>Pages</c> are set.
    /// </summary>
    public ComicInfo ToComicInfo(IReadOnlyList<AcbfPage?>? pagesInOrder = null)
    {
        var language = Language;
        var info = new ComicInfo
        {
            Title = Pick(Titles, language),
            Summary = Pick(Annotations, language),
            Tags = Pick(Keywords, language),
            Characters = Join(Characters),
            Genre = Join(Genres.Select(GenreName)),
            LanguageISO = language,
            AgeRating = ContentRating,
            Publisher = Publisher,
            GTIN = Isbn,
            Web = DatabaseReferences.Count == 0 ? null
                : string.Join(' ', DatabaseReferences.Where(reference => IsUrl(reference.Type, reference.Value)).Select(reference => reference.Value)) is { Length: > 0 } web ? web : null,
        };

        if (Sequences.Count > 0)
        {
            info.Series = Sequences[0].Title;
            info.Number = Sequences[0].Number;
            info.Volume = int.TryParse(Sequences[0].Volume, NumberStyles.Integer, CultureInfo.InvariantCulture, out var volume) ? volume : null;
        }
        if (Sequences.Count > 1)
        {
            info.AlternateSeries = Sequences[1].Title;
            info.AlternateNumber = Sequences[1].Number;
        }

        var roles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var author in Authors)
        {
            foreach (var role in Roles(author.Activity))
            {
                if (!roles.TryGetValue(role, out var names))
                {
                    roles[role] = names = [];
                }
                names.Add(author.Name);
            }
        }
        info.Writer = JoinRole(roles, "Writer");
        info.Penciller = JoinRole(roles, "Penciller");
        info.Inker = JoinRole(roles, "Inker");
        info.Colorist = JoinRole(roles, "Colorist");
        info.Letterer = JoinRole(roles, "Letterer");
        info.CoverArtist = JoinRole(roles, "CoverArtist");
        info.Editor = JoinRole(roles, "Editor");
        info.Translator = JoinRole(roles, "Translator");

        if ((ParseDate(PublishDateValue) ?? ParseDate(PublishDateText)) is { } date)
        {
            info.Year = date.Year;
            info.Month = date.Month;
            info.Day = date.Day;
        }

        if (string.Equals(ReadingDirection, "RTL", StringComparison.OrdinalIgnoreCase))
        {
            info.Manga = Manga.YesAndRightToLeft;
        }
        else if (Genres.Exists(genre => genre.Equals("manga", StringComparison.OrdinalIgnoreCase)))
        {
            info.Manga = Manga.Yes;
        }
        else if (string.Equals(ReadingDirection, "LTR", StringComparison.OrdinalIgnoreCase))
        {
            info.Manga = Manga.No;
        }

        if (pagesInOrder is not null)
        {
            info.PageCount = pagesInOrder.Count;
            for (var i = 0; i < pagesInOrder.Count; i++)
            {
                if (pagesInOrder[i] is not { } page)
                {
                    continue;
                }
                var bookmark = Pick(page.Titles, language);
                if (page.IsCover || bookmark is not null)
                {
                    info.Pages.Add(new ComicInfoPage
                    {
                        Image = i,
                        Type = page.IsCover ? ComicPageTypes.FrontCover : null,
                        Bookmark = bookmark is { Length: > ComicInfoLimits.MaxAttributeLength } ? bookmark[..ComicInfoLimits.MaxAttributeLength] : bookmark,
                    });
                }
            }
        }

        return info;
    }

    /// <summary>The text in the book's language, else one without a language, else the first one.</summary>
    private static string? Pick(IReadOnlyList<AcbfText> texts, string? language)
    {
        if (texts.Count == 0)
        {
            return null;
        }
        return (language is null ? null : texts.FirstOrDefault(text => string.Equals(text.Language, language, StringComparison.OrdinalIgnoreCase)))?.Text
            ?? texts.FirstOrDefault(text => text.Language is null)?.Text
            ?? texts[0].Text;
    }

    private static string? Join(IEnumerable<string> values) => string.Join(", ", values) is { Length: > 0 } joined ? joined : null;

    private static string? JoinRole(Dictionary<string, List<string>> roles, string role) => roles.TryGetValue(role, out var names) ? Join(names) : null;

    /// <summary>ACBF genre names (science_fiction, real_life, ...) with spaces instead of underscores.</summary>
    private static string GenreName(string genre) => genre.Replace('_', ' ');

    private static bool IsUrl(string? type, string value) =>
        string.Equals(type, "URL", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The ComicInfo roles of an ACBF author <c>activity</c> (compared ignoring case and spaces): Writer and Adapter write, an Artist
    /// pencils and inks, Assistant Editor edits; Photographer, Designer, Other and unknown activities are not mapped. Without an
    /// activity the author is the writer.
    /// </summary>
    internal static IEnumerable<string> Roles(string? activity)
    {
        var key = activity?.Replace(" ", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
        return key switch
        {
            null or "" or "writer" or "adapter" => ["Writer"],
            "artist" => ["Penciller", "Inker"],
            "penciller" or "penciler" => ["Penciller"],
            "inker" => ["Inker"],
            "colorist" or "colourist" => ["Colorist"],
            "letterer" => ["Letterer"],
            "coverartist" => ["CoverArtist"],
            "editor" or "assistanteditor" => ["Editor"],
            "translator" => ["Translator"],
            _ => [],
        };
    }

    /// <summary>
    /// A date from <c>yyyy-mm-dd</c> or <c>yyyy-mm</c>, or only the year from a text with a four-digit year ("2012", "Spring 2012").
    /// </summary>
    internal static (int Year, int? Month, int? Day)? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        value = value.Trim();
        if (DateOnly.TryParseExact(value, ["yyyy-MM-dd", "yyyy-M-d"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return (date.Year, date.Month, date.Day);
        }
        if (DateOnly.TryParseExact(value, ["yyyy-MM", "yyyy-M"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
        {
            return (month.Year, month.Month, null);
        }
        for (var i = 0; i + 4 <= value.Length; i++)
        {
            if ((i == 0 || !char.IsAsciiDigit(value[i - 1])) && !value.AsSpan(i, 4).ContainsAnyExceptInRange('0', '9')
                && (i + 4 == value.Length || !char.IsAsciiDigit(value[i + 4])))
            {
                var year = int.Parse(value.AsSpan(i, 4), CultureInfo.InvariantCulture);
                if (year >= 1000)
                {
                    return (year, null, null);
                }
            }
        }
        return null;
    }
}
