using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.Application.ComicFiles;

/// <summary>A page of a book whose panels are written into its CBZ (<see cref="IComicFiles.WritePanels"/>), in page order.</summary>
/// <param name="EntryName">The page's entry name in the archive, as the analysis stored it (untrusted; only compared).</param>
/// <param name="Panels">The panels to write for the page, normalized, in reading order (empty: none); null keeps what the book's ACBF
/// document has for it. They are written in pixels of the image as its header gives its size (else <paramref name="Width"/> and
/// <paramref name="Height"/>); a page whose size is unknown keeps what the document has.</param>
/// <param name="Width">The page width the analysis stored, used when the image header cannot be read.</param>
/// <param name="Height">The page height the analysis stored.</param>
public sealed record PanelFilePage(string EntryName, IReadOnlyList<Panel>? Panels, int? Width = null, int? Height = null);

/// <summary>What <see cref="IComicFiles.WritePanels"/> wrote.</summary>
/// <param name="DocumentName">The entry name of the ACBF document in the CBZ.</param>
/// <param name="Created">True when the CBZ had no ACBF document and got a new one.</param>
/// <param name="Pages">Pages whose frames were written.</param>
public sealed record PanelFileResult(string DocumentName, bool Created, int Pages);
