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

    /// <summary>True when there is a page of this app to go back to</summary>
    public bool CanGoBack => _pages.Pages.Count > 1;

    public void Dispose() => _nav.LocationChanged -= OnLocationChanged;
}
