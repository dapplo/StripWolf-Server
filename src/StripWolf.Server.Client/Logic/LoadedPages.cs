namespace StripWolf.Server.Client.Logic;

/// <summary>
/// How many pages of a paged list (one that loads more as it scrolls) were loaded when the user last left it, per list (a page's path
/// and query): coming back to the list, the page loads the same pages again, so that the place the user left exists again and the
/// window can scroll back to it (app.js restoreScroll). The newest <see cref="MaxEntries"/> lists are kept.
/// </summary>
public sealed class LoadedPages
{
    /// <summary>Most lists remembered; older ones are forgotten (coming back to them starts at the top)</summary>
    public const int MaxEntries = 50;

    /// <summary>Lists, oldest first</summary>
    private readonly List<(string Key, int Pages)> _lists = [];

    /// <summary>Notes that the list <paramref name="key"/> now shows <paramref name="count"/> pages</summary>
    public void Remember(string key, int count)
    {
        var index = _lists.FindIndex(list => list.Key == key);
        if (index >= 0)
        {
            _lists.RemoveAt(index);
        }
        if (count < 1)
        {
            return;
        }
        _lists.Add((key, count));
        if (_lists.Count > MaxEntries)
        {
            _lists.RemoveAt(0);
        }
    }

    /// <summary>How many pages the list <paramref name="key"/> showed when it was left, or null when it is not remembered</summary>
    public int? Recall(string key)
    {
        var index = _lists.FindIndex(list => list.Key == key);
        return index < 0 ? null : _lists[index].Pages;
    }

    /// <summary>How many pages of <paramref name="pageSize"/> items <paramref name="items"/> loaded items fill (the last one may be partial)</summary>
    public static int PagesFor(int items, int pageSize) => (items + pageSize - 1) / pageSize;
}
