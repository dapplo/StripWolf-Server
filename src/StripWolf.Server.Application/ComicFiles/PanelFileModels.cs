using StripWolf.Formats.Metadata;

namespace StripWolf.Server.Application.ComicFiles;

/// <summary>A page of a book whose panels are written into its CBZ (<see cref="IComicFiles.WritePanels"/>), in page order.</summary>
/// <param name="EntryName">The page's entry name in the archive, as the analysis stored it (untrusted; only compared).</param>
/// <param name="Frames">The frames to write for the page, in image pixels and reading order (empty: none); null keeps what the book's
/// ACBF document has for it.</param>
public sealed record PanelFilePage(string EntryName, IReadOnlyList<AcbfFrame>? Frames);

/// <summary>What <see cref="IComicFiles.WritePanels"/> wrote.</summary>
/// <param name="DocumentName">The entry name of the ACBF document in the CBZ.</param>
/// <param name="Created">True when the CBZ had no ACBF document and got a new one.</param>
/// <param name="Pages">Pages whose frames were written.</param>
public sealed record PanelFileResult(string DocumentName, bool Created, int Pages);
