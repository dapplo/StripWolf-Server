using Microsoft.AspNetCore.Components;

namespace StripWolf.Server.Client.Components.LibraryViews;

/// <summary>
/// Base for the views on the tabs of the Libraries page (<c>Pages/Admin/Libraries.razor</c>). The page owns the title, the library
/// filter and the admin check; a view shows its subject for the chosen library and reports what changes the numbers on the tabs.
/// </summary>
public abstract class LibraryView : AppComponent
{
    private string? _shown;

    /// <summary>The library to show; "" for all of them</summary>
    [Parameter] public string LibraryId { get; set; } = "";

    /// <summary>Called after something was decided or done that may change how much waits for an admin</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    /// <summary>Another library was chosen while the view is open: load what depends on it again</summary>
    protected virtual Task LibraryChangedAsync() => Task.CompletedTask;

    protected override Task OnParametersSetAsync()
    {
        var before = _shown;
        _shown = LibraryId;
        // the first time OnInitializedAsync has loaded it
        return before is null || before == LibraryId ? Task.CompletedTask : LibraryChangedAsync();
    }
}
