namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Which pages of a paged list (one that loads more as it scrolls) were loaded when the user last left it, per list (a page's path
/// and query): coming back to the list, the page loads the same pages again, so that the place the user left exists again and the
/// window can scroll back to it (app.js restoreScroll). The newest <see cref="MaxEntries"/> lists are kept.
/// </summary>
public sealed class LoadedPages
{
    /// <summary>Most lists remembered; older ones are forgotten (coming back to them starts at the top)</summary>
    public const int MaxEntries = 50;

    /// <summary>Lists, oldest first</summary>
    private readonly List<(string Key, Range Pages)> _lists = [];

    /// <summary>
    /// A run of loaded pages: <see cref="Start"/> is the first page number, <see cref="Count"/> how many follow from it,
    /// <see cref="Hidden"/> how many of its first items the list did not show (they come before the letter it starts at)
    /// </summary>
    public readonly record struct Range(int Start, int Count, int Hidden = 0);

    /// <summary>Notes that the list <paramref name="key"/> now shows <paramref name="count"/> pages from page <paramref name="start"/> on, without the first <paramref name="hidden"/> items</summary>
    public void Remember(string key, int start, int count, int hidden = 0)
    {
        var index = _lists.FindIndex(list => list.Key == key);
        if (index >= 0)
        {
            _lists.RemoveAt(index);
        }
        if (start < 0 || count < 1)
        {
            return;
        }
        _lists.Add((key, new Range(start, count, hidden)));
        if (_lists.Count > MaxEntries)
        {
            _lists.RemoveAt(0);
        }
    }

    /// <summary>The pages the list <paramref name="key"/> showed when it was left, or null when it is not remembered</summary>
    public Range? Recall(string key)
    {
        var index = _lists.FindIndex(list => list.Key == key);
        return index < 0 ? null : _lists[index].Pages;
    }

    /// <summary>How many pages of <paramref name="pageSize"/> items <paramref name="items"/> loaded items fill (the last one may be partial)</summary>
    public static int PagesFor(int items, int pageSize) => (items + pageSize - 1) / pageSize;
}
