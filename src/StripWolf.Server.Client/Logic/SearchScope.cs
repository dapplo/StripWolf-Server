namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Where the search in the app bar looks: everywhere (the default), in one library or on one shelf. Kept in the results page's URL
/// (<c>library=</c> or <c>shelf=</c>); the server limits every search to what the user may see anyway, so a scope only narrows.
/// </summary>
public sealed record SearchScope(string? LibraryId, string? ShelfId)
{
    public static SearchScope Everywhere { get; } = new(null, null);

    public static SearchScope Library(string id) => new(id, null);

    public static SearchScope Shelf(string id) => new(null, id);

    public bool IsEverywhere => LibraryId is null && ShelfId is null;

    /// <summary>The value of the scope picker: "" for everywhere, <c>library:id</c> or <c>shelf:id</c></summary>
    public string Value => LibraryId is { } library ? "library:" + library : ShelfId is { } shelf ? "shelf:" + shelf : "";

    /// <summary>Reads <see cref="Value"/> back; anything else is everywhere</summary>
    public static SearchScope Parse(string? value)
    {
        const string library = "library:", shelf = "shelf:";
        if (value is { Length: > 8 } && value.StartsWith(library, StringComparison.Ordinal))
        {
            return Library(value[library.Length..]);
        }
        return value is { Length: > 6 } && value.StartsWith(shelf, StringComparison.Ordinal) ? Shelf(value[shelf.Length..]) : Everywhere;
    }

    /// <summary>From the results page's query (<c>library</c> wins when both are there)</summary>
    public static SearchScope FromQuery(string? library, string? shelf) =>
        !string.IsNullOrWhiteSpace(library) ? Library(library.Trim()) : !string.IsNullOrWhiteSpace(shelf) ? Shelf(shelf.Trim()) : Everywhere;

    /// <summary>The query parameters of the results page, starting with '&amp;' ("" for everywhere)</summary>
    public string Query => LibraryId is { } library ? "&library=" + Uri.EscapeDataString(library)
        : ShelfId is { } shelf ? "&shelf=" + Uri.EscapeDataString(shelf) : "";

    /// <summary>Adds the scope to a series or book search (<c>libraryId</c>, or the StripWolf <c>shelfId</c> condition)</summary>
    public Services.SearchBody ApplyTo(Services.SearchBody body) => body.Is("libraryId", LibraryId).Is("shelfId", ShelfId);
}
