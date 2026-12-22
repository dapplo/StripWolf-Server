using System.Collections.Concurrent;

namespace StripWolf.Server.Application.Helpers;

/// <summary>
/// Which helpers have books at the moment, and whether the server's own searches rest meanwhile
/// (<see cref="StripWolfOptions.HelpersReplaceServer"/>, docs/helpers.md): a search that rests is kept here and queued again when no
/// helper has books any more.
/// </summary>
public sealed class HelperPresence(StripWolfOptions options)
{
    private readonly ConcurrentDictionary<string, int> _books = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ServerTask> _resting = new(StringComparer.Ordinal);

    /// <summary>The helper has this many books now</summary>
    public void Set(string helperId, int books)
    {
        if (books > 0)
        {
            _books[helperId] = books;
        }
        else
        {
            _books.TryRemove(helperId, out _);
        }
    }

    /// <summary>A helper has books: codes may still be found</summary>
    public bool Working => !_books.IsEmpty;

    /// <summary>The server's barcode and text searches leave the work to the helpers</summary>
    public bool ServerRests => options.HelpersReplaceServer && Working;

    /// <summary>Keeps a search that rests until <see cref="TakeResting"/></summary>
    public void Rest(ServerTask search) => _resting[search.Key] = search;

    /// <summary>The searches that may go on now (none while the server rests); each is given out once</summary>
    public IReadOnlyList<ServerTask> TakeResting()
    {
        if (ServerRests || _resting.IsEmpty)
        {
            return [];
        }
        var searches = new List<ServerTask>();
        foreach (var key in _resting.Keys)
        {
            if (_resting.TryRemove(key, out var search))
            {
                searches.Add(search);
            }
        }
        return searches;
    }
}
