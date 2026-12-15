namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>Where the panels of a page come from (<see cref="PagePanelsDto.Source"/>)</summary>
public static class PanelSources
{
    /// <summary>The frames of the comic's own ACBF document (always reviewed)</summary>
    public const string Acbf = "ACBF";

    /// <summary>Found by the panel detection and not checked by anybody</summary>
    public const string Detected = "DETECTED";

    /// <summary>Drawn or corrected by a person</summary>
    public const string Edited = "EDITED";
}

/// <summary>A point of a panel outline, normalized to 0..1 of the page (x to the right, y down)</summary>
public sealed record PanelPointDto(double X, double Y);

/// <summary>
/// One panel, normalized to 0..1 of the page image: the bounding box, and <see cref="Points"/> when the panel is no axis-aligned
/// rectangle (an ACBF frame with a slanted outline); null for a rectangle
/// </summary>
public sealed record PanelDto(double X, double Y, double Width, double Height, IReadOnlyList<PanelPointDto>? Points);

/// <summary>The panels of one page in reading order</summary>
/// <param name="Number">1-based page number, as in <c>GET books/{id}/pages</c></param>
/// <param name="Source">One of <see cref="PanelSources"/></param>
/// <param name="Reviewed">A person checked them, or they came from the comic's ACBF document</param>
/// <param name="Panels">In reading order</param>
public sealed record PagePanelsDto(int Number, string Source, bool Reviewed, IReadOnlyList<PanelDto> Panels);

/// <summary>
/// <c>PUT /api/stripwolf/v1/books/{id}/panels/{number}</c>: a person's panels for one page, in reading order. They replace whatever
/// the page had (also panels from the comic's ACBF) and are stored as <see cref="PanelSources.Edited"/>; an empty list with
/// <paramref name="Reviewed"/> true says the page has no panels (a text page), an empty list with false removes the page's panels.
/// </summary>
/// <param name="Reviewed">The person checked the page</param>
/// <param name="Panels">At most 200, coordinates 0..1, at least 1% of the page wide and high</param>
public sealed record PagePanelsUpdateDto(bool Reviewed, IReadOnlyList<PanelDto>? Panels);

/// <summary>
/// <c>GET /api/stripwolf/v1/books/{id}/panels</c>: the pages of a book that have panels (pages without panels are left out; an empty
/// list when the book has none)
/// </summary>
public sealed record BookPanelsDto(string BookId, IReadOnlyList<PagePanelsDto> Pages);
