using StripWolf.Formats.Archives;
using StripWolf.Formats.Metadata;

namespace StripWolf.Formats.Panels;

/// <summary>A page of a book whose panels are written into its CBZ (<c>CbzPanelWriter.Write</c> in Dapplo.StripWolf.Archives), in page order.</summary>
/// <param name="EntryName">The page's entry name in the archive (untrusted; only compared).</param>
/// <param name="Panels">The panels to write for the page, normalized, in reading order (empty: none); null keeps what the book's ACBF
/// document has for it. They are written in pixels of the image as its header gives its size (else <paramref name="Width"/> and
/// <paramref name="Height"/>); a page whose size is unknown keeps what the document has.</param>
/// <param name="Width">The page width as known from elsewhere (the server's analysis), used when the image header cannot be read.</param>
/// <param name="Height">The page height as known from elsewhere.</param>
/// <param name="Type">The page type a person set (written into the CBZ's ComicInfo.xml when it has one), null to keep the file's.</param>
public sealed record PanelFilePage(string EntryName, IReadOnlyList<Panel>? Panels, int? Width = null, int? Height = null, ComicInfoPageType? Type = null);

/// <summary>What <c>CbzPanelWriter.Write</c> wrote.</summary>
/// <param name="DocumentName">The entry name of the ACBF document in the CBZ; null when no page had panels to write.</param>
/// <param name="Created">True when the CBZ had no ACBF document and got a new one.</param>
/// <param name="Pages">Pages whose frames were written.</param>
/// <param name="PageTypes">Pages whose type was written into the CBZ's ComicInfo.xml (0 without one).</param>
public sealed record PanelFileResult(string? DocumentName, bool Created, int Pages, int PageTypes = 0);

/// <summary><c>CbzPanelWriter.Write</c> had nothing to write: no page with panels, and no page type for a ComicInfo.xml</summary>
public sealed class NothingToWriteException() : ArchiveException("There is nothing to write into the book.");
