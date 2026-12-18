using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// The scope of the search in the app bar and the choices for it: the libraries of <see cref="Session"/> and the shelves the server
/// lists for the user (a user limited to shelves gets only theirs), so there is never a choice the user may not see.
/// </summary>
public sealed class SearchScopes(ApiClient api, Session session)
{
    private Task? _loading;
    private string? _loadedFor;

    public SearchScope Current { get; private set; } = SearchScope.Everywhere;

    public IReadOnlyList<ShelfDto> Shelves { get; private set; } = [];

    /// <summary>Raised when <see cref="Current"/> or <see cref="Shelves"/> change</summary>
    public event Action? Changed;

    public void Set(SearchScope scope)
    {
        if (scope == Current)
        {
            return;
        }
        Current = scope;
        Changed?.Invoke();
    }

    /// <summary>Loads the shelves once per signed-in user (<paramref name="reload"/>: again, e.g. when the picker gets the focus)</summary>
    public Task LoadAsync(bool reload = false)
    {
        var user = session.User?.Id;
        if (user != _loadedFor)
        {
            // another user signed in: nothing of the last one's choices stays
            _loadedFor = user;
            Shelves = [];
            Current = SearchScope.Everywhere;
            _loading = null;
        }
        if (reload || _loading is null)
        {
            _loading = LoadShelvesAsync();
        }
        return _loading;
    }

    /// <summary>The scope when the user can still pick it (a deleted shelf or a library no longer shared falls back to everywhere)</summary>
    public SearchScope Effective(SearchScope scope) =>
        scope.LibraryId is { } library && session.Libraries.All(l => l.Id != library) ? SearchScope.Everywhere
        : scope.ShelfId is { } shelf && Shelves.All(s => s.Id != shelf) ? SearchScope.Everywhere
        : scope;

    private async Task LoadShelvesAsync()
    {
        try
        {
            Shelves = [.. (await api.ShelvesAsync()).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or TaskCanceledException)
        {
            // the search works without the shelves to pick from
        }
        Changed?.Invoke();
    }
}
