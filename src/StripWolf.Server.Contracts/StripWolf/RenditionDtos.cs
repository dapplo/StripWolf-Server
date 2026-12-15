namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>The renditions of a book (<see cref="RenditionDto.Rendition"/>, and the <c>?rendition=</c> of <c>GET books/{id}/file</c>)</summary>
public static class BookRenditions
{
    /// <summary>The book's own file, as the scanner found it (a PDF, EPUB, CBR, CB7, ...)</summary>
    public const string Original = "original";

    /// <summary>The book as CBZ: the file itself for a CBZ book, else the CBZ the server made from it</summary>
    public const string Cbz = "cbz";
}

/// <summary>
/// One way to download a book (<c>GET /api/stripwolf/v1/books/{id}/renditions</c>)
/// </summary>
/// <param name="Rendition">One of <see cref="BookRenditions"/></param>
/// <param name="MediaType">What the download is (for example <c>application/pdf</c> or <c>application/zip</c>)</param>
/// <param name="FileName">The file name the download is sent with</param>
/// <param name="SizeBytes">The size of the download in bytes; null while a CBZ is not made yet</param>
/// <param name="State"><c>ready</c> (download it), or for a CBZ that is not made yet the state of its conversion: <c>none</c>, <c>queued</c>,
/// <c>running</c> or <c>failed</c> (downloading it starts the conversion and answers 202 until it is ready, see <see cref="ConversionStatusDto"/>)</param>
/// <param name="Default">True for the rendition <c>GET books/{id}/file</c> sends without <c>?rendition=</c></param>
/// <param name="Url">Where to download it, relative to the server's base address</param>
public sealed record RenditionDto(string Rendition, string MediaType, string FileName, long? SizeBytes, string State, bool Default, string Url);

/// <summary><c>GET /api/stripwolf/v1/books/{id}/renditions</c>: the ways to download a book, the default first</summary>
public sealed record BookRenditionsDto(string BookId, IReadOnlyList<RenditionDto> Renditions);
