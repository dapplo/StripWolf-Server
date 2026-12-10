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

    /// <summary>Defaults applied to a series without own settings: the direction comes from <c>metadata.readingDirection</c></summary>
    public static ReaderSettings ForSeries(ReaderSettings defaults, string? komgaReadingDirection) => komgaReadingDirection switch
    {
        "RIGHT_TO_LEFT" => defaults with { Direction = ReaderDirection.RightToLeft, Mode = defaults.Mode == ReaderMode.Continuous ? ReaderMode.Single : defaults.Mode },
        "VERTICAL" => defaults with { Direction = ReaderDirection.Vertical, Mode = defaults.Mode == ReaderMode.Continuous ? ReaderMode.Single : defaults.Mode },
        "WEBTOON" => defaults with { Direction = ReaderDirection.Vertical, Mode = ReaderMode.Continuous, Fit = ReaderFit.Width },
        _ => defaults with { Direction = ReaderDirection.LeftToRight, Mode = defaults.Mode == ReaderMode.Continuous ? ReaderMode.Single : defaults.Mode },
    };

    /// <summary>Invalid enum numbers from old/edited storage fall back to the defaults</summary>
    public ReaderSettings Normalized() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : ReaderMode.Single,
        Direction = Enum.IsDefined(Direction) ? Direction : ReaderDirection.LeftToRight,
        Fit = Enum.IsDefined(Fit) ? Fit : ReaderFit.Screen,
        Background = Enum.IsDefined(Background) ? Background : ReaderBackground.Black,
    };
}

/// <summary>Size of one page (0 when the server does not know it)</summary>
public readonly record struct PageSize(int Width, int Height)
{
    /// <summary>A landscape page is a double-page spread on its own</summary>
    public bool IsWide => Width > 0 && Height > 0 && Width > Height;
}

/// <summary>Groups pages into what is shown at once</summary>
public static class Spreads
{
    /// <summary>
    /// The spreads of a book (1-based page numbers, in reading order). Single mode: one page each. Double mode: pairs,
    /// the cover alone when <paramref name="coverAlone"/>, wide pages always alone (and the pairing restarts after them).
    /// </summary>
    public static IReadOnlyList<int[]> Build(IReadOnlyList<PageSize> pages, bool doublePage, bool coverAlone)
    {
        var result = new List<int[]>(pages.Count);
        var i = 0;
        if (doublePage && coverAlone && pages.Count > 0)
        {
            result.Add([1]);
            i = 1;
        }
        while (i < pages.Count)
        {
            var number = i + 1;
            if (!doublePage || pages[i].IsWide || i + 1 >= pages.Count || pages[i + 1].IsWide)
            {
                result.Add([number]);
                i++;
                continue;
            }
            result.Add([number, number + 1]);
            i += 2;
        }
        return result;
    }

    /// <summary>Index of the spread showing <paramref name="page"/> (clamped)</summary>
    public static int IndexOf(IReadOnlyList<int[]> spreads, int page)
    {
        if (spreads.Count == 0)
        {
            return 0;
        }
        for (var s = 0; s < spreads.Count; s++)
        {
            if (Array.IndexOf(spreads[s], page) >= 0)
            {
                return s;
            }
        }
        return page < 1 ? 0 : spreads.Count - 1;
    }

    /// <summary>Pages in screen order (left to right): reversed for right-to-left reading</summary>
    public static int[] ScreenOrder(int[] spread, ReaderDirection direction) =>
        direction == ReaderDirection.RightToLeft && spread.Length > 1 ? [.. spread.Reverse()] : spread;

    /// <summary>Pages to preload around a spread: the next three pages and the previous one</summary>
    public static IReadOnlyList<int> PreloadPages(IReadOnlyList<int[]> spreads, int spreadIndex, int pageCount)
    {
        if (spreads.Count == 0)
        {
            return [];
        }
        var current = spreads[Math.Clamp(spreadIndex, 0, spreads.Count - 1)];
        var last = current[^1];
        var list = new List<int>(4);
        for (var p = last + 1; p <= Math.Min(pageCount, last + 3); p++)
        {
            list.Add(p);
        }
        if (current[0] > 1)
        {
            list.Add(current[0] - 1);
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
    GoTo,
    Help,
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
        "g" or "G" => ReaderAction.GoTo,
        "?" or "h" or "H" => ReaderAction.Help,
        _ => ReaderAction.None,
    };
}

/// <summary>Page image URLs</summary>
public static class PageImages
{
    private static readonly string[] BrowserTypes =
        ["image/jpeg", "image/png", "image/gif", "image/webp", "image/avif", "image/bmp", "image/svg+xml"];

    /// <summary>True when the browser can show the media type without conversion (unknown counts as displayable)</summary>
    public static bool IsDisplayable(string? mediaType) =>
        string.IsNullOrEmpty(mediaType) || Array.IndexOf(BrowserTypes, mediaType.ToLowerInvariant()) >= 0;

    public static string Url(string bookId, int page, string? mediaType, int retry = 0)
    {
        var url = $"api/v1/books/{Uri.EscapeDataString(bookId)}/pages/{page}";
        var query = IsDisplayable(mediaType) ? "" : "convert=jpeg";
        if (retry > 0)
        {
            query += (query.Length > 0 ? "&" : "") + "retry=" + retry;
        }
        return query.Length > 0 ? url + "?" + query : url;
    }

    public static string ThumbnailUrl(string bookId, int page) => $"api/v1/books/{Uri.EscapeDataString(bookId)}/pages/{page}/thumbnail";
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

/// <summary>Alphabet jump bar helpers</summary>
public static class Alphabet
{
    public const string Letters = "#ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>The bar letter of a Komga group ("a", "B", "1", "é" ...): A-Z or '#'</summary>
    public static char LetterOf(string group)
    {
        if (string.IsNullOrEmpty(group))
        {
            return '#';
        }
        var c = char.ToUpperInvariant(group[0]);
        return c is >= 'A' and <= 'Z' ? c : '#';
    }

    /// <summary>Number of series before <paramref name="letter"/> when sorted by title, from the server's groups (in its order)</summary>
    public static int OffsetOf(IReadOnlyList<(string Group, int Count)> groups, char letter)
    {
        var offset = 0;
        foreach (var (group, count) in groups)
        {
            if (LetterOf(group) == letter)
            {
                return offset;
            }
            offset += count;
        }
        return offset;
    }
}
