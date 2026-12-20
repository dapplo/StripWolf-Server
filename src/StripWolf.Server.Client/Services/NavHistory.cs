using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Remembers the pages visited in this tab (<see cref="VisitedPages"/>) so that a page's back link points to where the user came
/// from. Scoped lives as long as the app in WebAssembly; the layout asks for it first, so the first page is recorded too.
/// </summary>
public sealed class NavHistory : IDisposable
{
    private readonly NavigationManager _nav;
    private readonly VisitedPages _pages = new();

    public NavHistory(NavigationManager nav)
    {
        _nav = nav;
        _pages.Arrive(nav.ToBaseRelativePath(nav.Uri));
        nav.LocationChanged += OnLocationChanged;
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e) => _pages.Arrive(_nav.ToBaseRelativePath(e.Location));

    /// <summary>The newest earlier page (base-relative) that <paramref name="skip"/> does not reject, or null when there is none</summary>
    public string? Previous(Func<string, bool> skip) => _pages.Previous(skip);

    /// <summary>True when the current page was reached by going back to it (<see cref="VisitedPages.CameBack"/>)</summary>
    public bool CameBack => _pages.CameBack;

    /// <summary>The pages each paged list had loaded when it was left, so that coming back to it can load them again</summary>
    public LoadedPages Loaded { get; } = new();

    /// <summary>True when there is a page of this app to go back to</summary>
    public bool CanGoBack => _pages.Pages.Count > 1;

    private string? _parentOf;
    private string? _parent;

    /// <summary>
    /// The page that the current page belongs to (a series' library, a book's series), set by the page itself: where back goes when
    /// this tab has no earlier page of the app (opened from a link, a bookmark or a reload). Null on pages that set none.
    /// </summary>
    public string? Parent => _parentOf is not null && _parentOf == VisitedPages.PathOf(Current) ? _parent : null;

    /// <summary>The current page, base-relative</summary>
    public string Current => _pages.Pages.Count > 0 ? _pages.Pages[^1] : "";

    /// <summary>Raised when <see cref="Parent"/> may have changed</summary>
    public event Action? ParentChanged;

    /// <summary>
    /// Sets <see cref="Parent"/> for the page at <paramref name="path"/> (base-relative); it holds only while that page is the current
    /// one, so a page that is left does not need to clear it.
    /// </summary>
    public void SetParent(string path, string parent)
    {
        _parentOf = VisitedPages.PathOf(VisitedPages.Normalize(path));
        _parent = parent;
        ParentChanged?.Invoke();
    }

    public void Dispose() => _nav.LocationChanged -= OnLocationChanged;
}
