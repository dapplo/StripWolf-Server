using Microsoft.AspNetCore.Components;

namespace StripWolf.Server.Client.Components.LibraryViews;

/// <summary>
/// Base for the views on the tabs of a library's page (<c>Pages/Admin/LibraryAdmin.razor</c>) and of the Libraries page
/// (<c>Pages/Admin/Libraries.razor</c>). The page owns the title and the admin check, and makes a new view for another library; a view
/// shows its subject and reports what changes the numbers on the tabs.
/// </summary>
public abstract class LibraryView : AppComponent
{
    /// <summary>The library to show; "" on the Libraries page, whose views belong to no single one</summary>
    [Parameter] public string LibraryId { get; set; } = "";

    /// <summary>Called after something was decided or done that may change how much waits for an admin</summary>
    [Parameter] public EventCallback OnChanged { get; set; }
}
