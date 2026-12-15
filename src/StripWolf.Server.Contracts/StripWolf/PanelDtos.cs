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

/// <summary>The values of <see cref="PanelFileDto.State"/></summary>
public static class PanelFileStates
{
    /// <summary>A CBZ the server may change (in a writable library or its write folder): the panels can be saved into it</summary>
    public const string Writable = "WRITABLE";

    /// <summary>Not a CBZ (or not analyzed yet): only a CBZ gets panels written into it</summary>
    public const string Format = "FORMAT";

    /// <summary>The library is read-only: the server never changes its files</summary>
    public const string ReadOnly = "READ_ONLY";

    /// <summary>The file is not there (or its library is unavailable)</summary>
    public const string Missing = "MISSING";

    /// <summary>Not a CBZ, but its library keeps a CBZ of it in the write folder: the panels go into that CBZ, the original stays</summary>
    public const string Converted = "CONVERTED";

    /// <summary>Like <see cref="Converted"/>, but that CBZ is not made yet: saving converts the book first, then writes the panels</summary>
    public const string Convert = "CONVERT";

    /// <summary>The book is being converted to that CBZ; the panels go into it when it is done</summary>
    public const string Converting = "CONVERTING";

    /// <summary>No page is checked yet, so there is nothing to save</summary>
    public const string NothingReviewed = "NOTHING_REVIEWED";
}

/// <summary>
/// <c>GET /api/stripwolf/v1/books/{id}/panels/file</c>: whether the panels can be saved into the book's file; and the answer of
/// <c>POST</c> on the same path, which saves the checked pages' panels into the CBZ's ACBF document (for another format: into the CBZ
/// its library keeps in the write folder, after converting the book when there is none yet: then <c>CONVERTING</c>)
/// </summary>
/// <param name="State">One of <see cref="PanelFileStates"/></param>
/// <param name="Document">After a save: the entry name of the ACBF document in the CBZ</param>
/// <param name="Created">After a save: true when the CBZ got a new ACBF document (<c>book.acbf</c>)</param>
/// <param name="Pages">After a save: the pages whose panels were written</param>
/// <param name="PageTypes">After a save: the pages whose type was written into the CBZ's ComicInfo.xml (0 when it has none)</param>
public sealed record PanelFileDto(string State, string? Document = null, bool Created = false, int Pages = 0, int PageTypes = 0);

/// <summary>
/// <c>PUT /api/stripwolf/v1/books/{id}/pages/{number}/type</c>: a page's type and double-page flag, as a person sets them in the panel
/// editor. They win over the ComicInfo.xml's, also after a new analysis, and go into the file with "Save panels into the file".
/// </summary>
/// <param name="Type">One ComicInfo page type (FrontCover, InnerCover, Roundup, Story, Advertisement, Editorial, Letters, Preview,
/// BackCover, Other, Deleted), null for none</param>
/// <param name="DoublePage">A double page spread</param>
public sealed record PageTypeUpdateDto(string? Type, bool DoublePage);
