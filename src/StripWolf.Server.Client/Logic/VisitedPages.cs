namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The pages visited in this app tab, newest last, so that a "back" button can go to where the user really came from instead of a
/// fixed parent page. The browser does not tell an app whether a location change was a new page, a replaced one or the back button,
/// so the list guesses: a page counts by its path (a new query on the same path, such as the reader's page number or a changed
/// filter, updates the entry), and arriving at the page before the current one is taken as going back (the current one is dropped).
/// The result is only used to choose where a back link points, never to step through the browser's history. Paths are base-relative
/// (as <c>NavigationManager.ToBaseRelativePath</c> gives them); the list is bounded.
/// </summary>
public sealed class VisitedPages
{
    /// <summary>Most pages kept; older ones are forgotten (the back button then falls back to its fixed parent page)</summary>
    public const int MaxEntries = 50;

    private readonly List<string> _pages = [];

    /// <summary>The pages, oldest first; the last one is the current page</summary>
    public IReadOnlyList<string> Pages => _pages;

    /// <summary>
    /// True when the last arrival was a return to the page before (the back button, or a back link): the page may then put the
    /// user back where they were (app.js restoreScroll) instead of at the top
    /// </summary>
    public bool CameBack { get; private set; }

    /// <summary>Records arriving at <paramref name="path"/></summary>
    public void Arrive(string path)
    {
        path = Normalize(path);
        var pathOnly = PathOf(path);
        if (_pages.Count > 0 && PathOf(_pages[^1]) == pathOnly)
        {
            if (_pages[^1] != path)
            {
                CameBack = false; // another filter or order on the same page: a new list, not the one the user came back to
            }
            _pages[^1] = path; // the same page with another query
            return;
        }
        if (_pages.Count > 1 && PathOf(_pages[^2]) == pathOnly)
        {
            _pages.RemoveAt(_pages.Count - 1); // back
            _pages[^1] = path;
            CameBack = true;
            return;
        }
        CameBack = false;
        _pages.Add(path);
        if (_pages.Count > MaxEntries)
        {
            _pages.RemoveAt(0);
        }
    }

    /// <summary>The newest earlier page that <paramref name="skip"/> does not reject (e.g. the current book and its reader), or null</summary>
    public string? Previous(Func<string, bool> skip)
    {
        for (var i = _pages.Count - 2; i >= 0; i--)
        {
            if (!skip(_pages[i]))
            {
                return _pages[i];
            }
        }
        return null;
    }

    /// <summary>The path without a fragment (a jump inside a page is not another page)</summary>
    public static string Normalize(string path)
    {
        var hash = path.IndexOf('#');
        return hash < 0 ? path : path[..hash];
    }

    /// <summary>The path part of a base-relative URL (no query), e.g. <c>book/12</c> for <c>book/12?readlist=3</c></summary>
    public static string PathOf(string path)
    {
        var end = path.IndexOfAny(['?', '#']);
        return end < 0 ? path : path[..end];
    }
}
