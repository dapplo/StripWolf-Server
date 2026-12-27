using StripWolf.Formats.Naming;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

public enum ReaderMode
{
    Single,
    Double,
    Continuous,
}

public enum ReaderDirection
{
    LeftToRight,
    RightToLeft,
    Vertical,
}

public enum ReaderFit
{
    Screen,
    Width,
    Height,
    Original,
}

public enum ReaderBackground
{
    Black,
    Gray,
    White,
}

/// <summary>What the reader remembers per series (localStorage)</summary>
public sealed record ReaderSettings
{
    public ReaderMode Mode { get; init; } = ReaderMode.Single;
    public ReaderDirection Direction { get; init; } = ReaderDirection.LeftToRight;
    public ReaderFit Fit { get; init; } = ReaderFit.Screen;
    public ReaderBackground Background { get; init; } = ReaderBackground.Black;
    /// <summary>Double page: show the first page alone (as printed books do)</summary>
    public bool CoverAlone { get; init; } = true;
    /// <summary>Single and double page: the empty light border around a page is not shown (borders.js); the file stays as it is</summary>
    public bool HideWhiteBorders { get; init; }
    /// <summary>
    /// Panel by panel (docs/panels.md): books with panels show one panel at a time, single pages only; books without panels are
    /// read as before
    /// </summary>
    public bool PanelView { get; init; }

    /// <summary>
    /// Defaults applied to a series without own settings: the direction comes from <c>metadata.readingDirection</c>. A user who
    /// turned off <paramref name="followRightToLeft"/> reads right-to-left (manga) series left to right.
    /// </summary>
    public static ReaderSettings ForSeries(ReaderSettings defaults, string? komgaReadingDirection, bool followRightToLeft = true) => komgaReadingDirection switch
    {
        "RIGHT_TO_LEFT" when followRightToLeft => defaults with { Direction = ReaderDirection.RightToLeft, Mode = defaults.Mode == ReaderMode.Continuous ? ReaderMode.Single : defaults.Mode },
        "VERTICAL" => defaults with { Direction = ReaderDirection.Vertical, Mode = defaults.Mode == ReaderMode.Continuous ? ReaderMode.Single : defaults.Mode },
        "WEBTOON" => defaults with { Direction = ReaderDirection.Vertical, Mode = ReaderMode.Continuous, Fit = ReaderFit.Width },
        _ => defaults with { Direction = ReaderDirection.LeftToRight, Mode = defaults.Mode == ReaderMode.Continuous ? ReaderMode.Single : defaults.Mode },
    };

    /// <summary>
    /// The settings a book opens with. A book without its own direction (<paramref name="bookDirection"/> "") uses the series' own
    /// settings, else the defaults with the series' direction. A book with its own direction keeps the series' other settings and
    /// reads in the direction picked for it in the reader (<paramref name="bookChosen"/>), else in its own direction. Right to left
    /// becomes left to right unless <paramref name="followRightToLeft"/>.
    /// </summary>
    public static ReaderSettings ForBook(ReaderSettings? seriesOwn, ReaderSettings defaults, string? seriesDirection, string? bookDirection,
        ReaderDirection? bookChosen, bool followRightToLeft)
    {
        if (string.IsNullOrEmpty(bookDirection))
        {
            return seriesOwn ?? ForSeries(defaults, seriesDirection, followRightToLeft);
        }
        var basis = seriesOwn ?? defaults;
        return bookChosen is { } chosen ? basis with { Direction = chosen } : ForSeries(basis, bookDirection, followRightToLeft);
    }

    /// <summary>Invalid enum numbers from old/edited storage fall back to the defaults</summary>
    public ReaderSettings Normalized() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : ReaderMode.Single,
        Direction = Enum.IsDefined(Direction) ? Direction : ReaderDirection.LeftToRight,
        Fit = Enum.IsDefined(Fit) ? Fit : ReaderFit.Screen,
        Background = Enum.IsDefined(Background) ? Background : ReaderBackground.Black,
    };
}

/// <summary>
/// What the reader needs to lay out one page: its size (0 when the server does not know it), whether ComicInfo declares it a
/// double page, and whether it is skipped (see <see cref="ReaderPages.IsHidden"/>)
/// </summary>
public readonly record struct PageSize(int Width, int Height, bool DoublePage = false, bool Hidden = false)
{
    /// <summary>A landscape page (width and height known)</summary>
    public bool IsWide => Width > 0 && Height > 0 && Width > Height;

    /// <summary>Shown alone in double-page mode: declared a double page by ComicInfo, else guessed from a landscape size</summary>
    public bool IsSpread => DoublePage || IsWide;
}

/// <summary>A bookmark from ComicInfo: the page (1-based) and its text</summary>
public sealed record ReaderBookmark(int Page, string Title);

/// <summary>ComicInfo page types in the reader: which pages are skipped, labels, bookmarks</summary>
public static class ReaderPages
{
    public const string Story = "Story";
    public const string Advertisement = "Advertisement";
    public const string Deleted = "Deleted";

    /// <summary>True when the space separated <paramref name="types"/> contain <paramref name="type"/> (ignoring case)</summary>
    public static bool HasType(string? types, string type)
    {
        if (string.IsNullOrEmpty(types))
        {
            return false;
        }
        foreach (var part in types.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(part, type, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Deleted pages are always skipped, advertisements when <paramref name="skipAds"/>, and pages the server says to skip (a repeated
    /// page an admin marked, <c>PageDto.Skip</c>)
    /// </summary>
    public static bool IsHidden(string? types, bool skipAds, bool skip = false) =>
        skip || HasType(types, Deleted) || (skipAds && HasType(types, Advertisement));

    /// <summary>
    /// The layout input of every page. When every page would be hidden, none is: a book must stay readable whatever its ComicInfo says.
    /// </summary>
    public static List<PageSize> Layout(IReadOnlyList<(int Width, int Height, bool DoublePage, string? Type)> pages, bool skipAds) =>
        Layout(pages.Select(p => (p.Width, p.Height, p.DoublePage, p.Type, false)).ToList(), skipAds);

    /// <summary>
    /// The layout input of every page, with the server's skip flag (repeated pages). When every page would be hidden, none is.
    /// </summary>
    public static List<PageSize> Layout(IReadOnlyList<(int Width, int Height, bool DoublePage, string? Type, bool Skip)> pages, bool skipAds)
    {
        var list = pages.Select(p => new PageSize(p.Width, p.Height, p.DoublePage, IsHidden(p.Type, skipAds, p.Skip))).ToList();
        return list.All(p => p.Hidden) ? list.Select(p => p with { Hidden = false }).ToList() : list;
    }

    /// <summary>The type to label a thumbnail with: the first type that is not Story, null for story pages and untyped ones</summary>
    public static string? LabelType(string? types)
    {
        if (string.IsNullOrEmpty(types))
        {
            return null;
        }
        foreach (var part in types.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!string.Equals(part, Story, StringComparison.OrdinalIgnoreCase))
            {
                return part;
            }
        }
        return null;
    }

    /// <summary>The bookmarks in page order (blank ones dropped)</summary>
    public static IReadOnlyList<ReaderBookmark> Bookmarks(IReadOnlyList<(int Number, string? Bookmark)> pages) =>
        pages.Where(p => !string.IsNullOrWhiteSpace(p.Bookmark)).OrderBy(p => p.Number).Select(p => new ReaderBookmark(p.Number, p.Bookmark!.Trim())).ToList();

    /// <summary>Position of a page on the slider, 0 (first page) to 1 (last page)</summary>
    public static double SliderPosition(int page, int pageCount) => pageCount <= 1 ? 0 : Math.Clamp((page - 1) / (double)(pageCount - 1), 0, 1);
}

/// <summary>Groups pages into what is shown at once</summary>
public static class Spreads
{
    /// <summary>
    /// The spreads of a book (1-based page numbers, in reading order). Hidden pages are left out. Single mode: one page each.
    /// Double mode: pairs, the first shown page alone when <paramref name="coverAlone"/>, spreads (declared double pages, else
    /// landscape pages) always alone (and the pairing restarts after them).
    /// </summary>
    public static IReadOnlyList<int[]> Build(IReadOnlyList<PageSize> pages, bool doublePage, bool coverAlone)
    {
        var shown = new List<int>(pages.Count);
        for (var p = 0; p < pages.Count; p++)
        {
            if (!pages[p].Hidden)
            {
                shown.Add(p);
            }
        }
        var result = new List<int[]>(shown.Count);
        var i = 0;
        if (doublePage && coverAlone && shown.Count > 0)
        {
            result.Add([shown[0] + 1]);
            i = 1;
        }
        while (i < shown.Count)
        {
            var index = shown[i];
            if (!doublePage || pages[index].IsSpread || i + 1 >= shown.Count || pages[shown[i + 1]].IsSpread)
            {
                result.Add([index + 1]);
                i++;
                continue;
            }
            result.Add([index + 1, shown[i + 1] + 1]);
            i += 2;
        }
        return result;
    }

    /// <summary>
    /// Index of the spread showing <paramref name="page"/>; a hidden page maps to the next shown one (the last spread after the
    /// end, the first before the start)
    /// </summary>
    public static int IndexOf(IReadOnlyList<int[]> spreads, int page)
    {
        if (spreads.Count == 0)
        {
            return 0;
        }
        for (var s = 0; s < spreads.Count; s++)
        {
            if (Array.IndexOf(spreads[s], page) >= 0 || spreads[s][0] > page)
            {
                return s;
            }
        }
        return spreads.Count - 1;
    }

    /// <summary>Pages in screen order (left to right): reversed for right-to-left reading</summary>
    public static int[] ScreenOrder(int[] spread, ReaderDirection direction) =>
        direction == ReaderDirection.RightToLeft && spread.Length > 1 ? [.. spread.Reverse()] : spread;

    /// <summary>Pages to preload around a spread: the next three shown pages and the previous shown one</summary>
    public static IReadOnlyList<int> PreloadPages(IReadOnlyList<int[]> spreads, int spreadIndex, int pageCount)
    {
        if (spreads.Count == 0)
        {
            return [];
        }
        var index = Math.Clamp(spreadIndex, 0, spreads.Count - 1);
        var list = new List<int>(4);
        for (var s = index + 1; s < spreads.Count && list.Count < 3; s++)
        {
            foreach (var page in spreads[s])
            {
                if (list.Count < 3 && page <= pageCount)
                {
                    list.Add(page);
                }
            }
        }
        if (index > 0)
        {
            list.Add(spreads[index - 1][^1]);
        }
        return list;
    }
}

/// <summary>What a key, tap zone or swipe does</summary>
public enum ReaderAction
{
    None,
    Next,
    Previous,
    First,
    Last,
    ToggleToolbar,
    Fullscreen,
    Exit,
    ToggleDouble,
    ToggleContinuous,
    CycleDirection,
    CycleFit,
    ToggleWhiteBorders,
    GoTo,
    Help,
    Bookmarks,
    ToggleBookmark,
    TogglePanels,
    EditPage,
}

/// <summary>Maps input to actions, depending on the reading direction</summary>
public static class ReaderInput
{
    /// <summary>A tap zone: "left", "right", "top", "bottom" or "center" (thirds of the screen)</summary>
    public static ReaderAction Zone(string zone, ReaderDirection direction) => (zone, direction) switch
    {
        ("center", _) => ReaderAction.ToggleToolbar,
        ("left", ReaderDirection.RightToLeft) => ReaderAction.Next,
        ("left", _) => ReaderAction.Previous,
        ("right", ReaderDirection.RightToLeft) => ReaderAction.Previous,
        ("right", _) => ReaderAction.Next,
        ("top", ReaderDirection.Vertical) => ReaderAction.Previous,
        ("bottom", ReaderDirection.Vertical) => ReaderAction.Next,
        _ => ReaderAction.ToggleToolbar,
    };

    /// <summary>A swipe: the direction the finger moved ("left", "right", "up", "down")</summary>
    public static ReaderAction Swipe(string movement, ReaderDirection direction) => (movement, direction) switch
    {
        ("left", ReaderDirection.RightToLeft) => ReaderAction.Previous,
        ("left", _) => ReaderAction.Next,
        ("right", ReaderDirection.RightToLeft) => ReaderAction.Next,
        ("right", _) => ReaderAction.Previous,
        ("up", ReaderDirection.Vertical) => ReaderAction.Next,
        ("down", ReaderDirection.Vertical) => ReaderAction.Previous,
        _ => ReaderAction.None,
    };

    /// <summary>A key (<c>KeyboardEvent.key</c>)</summary>
    public static ReaderAction Key(string key, bool shift, ReaderDirection direction) => key switch
    {
        "ArrowRight" => direction == ReaderDirection.RightToLeft ? ReaderAction.Previous : ReaderAction.Next,
        "ArrowLeft" => direction == ReaderDirection.RightToLeft ? ReaderAction.Next : ReaderAction.Previous,
        "ArrowDown" => ReaderAction.Next,
        "ArrowUp" => ReaderAction.Previous,
        " " => shift ? ReaderAction.Previous : ReaderAction.Next,
        "PageDown" => ReaderAction.Next,
        "PageUp" => ReaderAction.Previous,
        "Home" => ReaderAction.First,
        "End" => ReaderAction.Last,
        "f" or "F" => ReaderAction.Fullscreen,
        "m" or "M" => ReaderAction.ToggleToolbar,
        "Escape" => ReaderAction.Exit,
        "d" or "D" => ReaderAction.ToggleDouble,
        "c" or "C" => ReaderAction.ToggleContinuous,
        "r" or "R" => ReaderAction.CycleDirection,
        "w" or "W" => ReaderAction.CycleFit,
        "t" or "T" => ReaderAction.ToggleWhiteBorders,
        "g" or "G" => ReaderAction.GoTo,
        "b" or "B" => shift ? ReaderAction.ToggleBookmark : ReaderAction.Bookmarks,
        "p" or "P" => ReaderAction.TogglePanels,
        "e" or "E" => ReaderAction.EditPage,
        "?" or "h" or "H" => ReaderAction.Help,
        _ => ReaderAction.None,
    };
}

/// <summary>
/// Panel by panel (docs/panels.md): which pages the reader frames panel by panel. Only reviewed panels count (the comic's own ACBF
/// frames, or panels a person checked); unreviewed detections are left out, those pages are shown whole.
/// </summary>
public static class ReaderPanels
{
    /// <summary>The panels per page number, of the pages with reviewed panels</summary>
    public static Dictionary<int, IReadOnlyList<PanelDto>> Usable(BookPanelsDto? panels)
    {
        var result = new Dictionary<int, IReadOnlyList<PanelDto>>();
        foreach (var page in panels?.Pages ?? [])
        {
            var list = page.Panels.Where(panel => panel.Width > 0 && panel.Height > 0).ToList();
            if (page.Reviewed && list.Count > 0)
            {
                result[page.Number] = list;
            }
        }
        return result;
    }

    /// <summary>The panel to show after <paramref name="index"/> on a page with <paramref name="count"/> panels; null: the next page</summary>
    public static int? Next(int index, int count) => index + 1 < count ? index + 1 : null;

    /// <summary>The panel to show before <paramref name="index"/>; null: the previous page</summary>
    public static int? Previous(int index, int count) => index > 0 && count > 0 ? Math.Min(index, count) - 1 : null;
}

/// <summary>The addresses of the reader and of the panel editor, which leads back to the page that was being read</summary>
public static class ReaderLinks
{
    /// <summary>The reader on <paramref name="page"/>, within a read list or not</summary>
    public static string Read(string bookId, int page, string? readListId) =>
        $"book/{Uri.EscapeDataString(bookId)}/read?page={Number(page)}{ReadList(readListId)}";

    /// <summary>
    /// The panel editor on <paramref name="page"/>. Opened from the reader, <paramref name="readingPage"/> is the page to go back to
    /// (null: opened from the book page).
    /// </summary>
    public static string Edit(string bookId, int page, int? readingPage, string? readListId) =>
        $"book/{Uri.EscapeDataString(bookId)}/panels?page={Number(page)}{(readingPage is { } reading ? "&reading=" + Number(reading) : "")}{ReadList(readListId)}";

    private static string Number(int page) => page.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string ReadList(string? id) => string.IsNullOrEmpty(id) ? "" : "&readlist=" + Uri.EscapeDataString(id);
}

/// <summary>Page image URLs</summary>
public static class PageImages
{
    private static readonly string[] BrowserTypes =
        ["image/jpeg", "image/png", "image/gif", "image/webp", "image/avif", "image/bmp", "image/svg+xml"];

    /// <summary>True when the browser can show the media type without conversion (unknown counts as displayable)</summary>
    public static bool IsDisplayable(string? mediaType) =>
        string.IsNullOrEmpty(mediaType) || Array.IndexOf(BrowserTypes, mediaType.ToLowerInvariant()) >= 0;

    /// <summary>
    /// The version of a book's pages for <c>?v=</c> (the server's <c>PageService.PageVersion</c>): its lastModified in Unix seconds and
    /// its file size, in hex. A page URL with it is cached by the browser for a year; a changed or re-analyzed book has a new one.
    /// </summary>
    public static string Version(StripWolf.Server.Contracts.Komga.BookDto book) =>
        new DateTimeOffset(DateTime.SpecifyKind(book.LastModified, DateTimeKind.Utc)).ToUnixTimeSeconds().ToString("x", System.Globalization.CultureInfo.InvariantCulture)
        + "-" + book.SizeBytes.ToString("x", System.Globalization.CultureInfo.InvariantCulture);

    /// <param name="original">The page of the book's own file, also when the book has a smaller copy ("Make smaller")</param>
    public static string Url(string bookId, int page, string? mediaType, int retry = 0, string? version = null, bool original = false)
    {
        var url = $"api/stripwolf/v1/books/{Uri.EscapeDataString(bookId)}/pages/{page}";
        var query = version is null ? "" : "v=" + Uri.EscapeDataString(version);
        if (!IsDisplayable(mediaType))
        {
            query += (query.Length > 0 ? "&" : "") + "convert=jpeg";
        }
        if (original)
        {
            query += (query.Length > 0 ? "&" : "") + "rendition=original";
        }
        if (retry > 0)
        {
            query += (query.Length > 0 ? "&" : "") + "retry=" + retry;
        }
        return query.Length > 0 ? url + "?" + query : url;
    }

    public static string ThumbnailUrl(string bookId, int page, string? version = null) =>
        $"api/stripwolf/v1/books/{Uri.EscapeDataString(bookId)}/pages/{page}/thumbnail" + (version is null ? "" : "?v=" + Uri.EscapeDataString(version));
}

/// <summary>Validates links from metadata: only absolute http/https URLs become clickable</summary>
public static class SafeLinks
{
    public static bool TryGet(string? url, out string safe)
    {
        safe = "";
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }
        safe = uri.AbsoluteUri;
        return true;
    }
}

/// <summary>Addresses of sync remotes</summary>
public static class SyncAddress
{
    /// <summary>
    /// True for a plain <c>http://</c> address: the remote's API key travels in a header of every request, readable by anyone on
    /// the way. Addresses of this machine (localhost, loopback) are not warned about.
    /// </summary>
    public static bool IsUnencrypted(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback;
}

/// <summary>The letters above a series list</summary>
public static class Alphabet
{
    public const string Letters = "#ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>The bar letter of a Komga group ("a", "B", "1", "é" ...): A-Z or '#'; a letter with a diacritic counts as the plain one, as in the list's order</summary>
    public static char LetterOf(string group)
    {
        var key = TextKey.Fold(group);
        return key.Length > 0 && key[0] is >= 'a' and <= 'z' ? char.ToUpperInvariant(key[0]) : '#';
    }
}
