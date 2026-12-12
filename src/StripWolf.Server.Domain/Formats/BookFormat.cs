namespace StripWolf.Server.Domain.Formats;

/// <summary>The container format of a book file, as detected from its content (not its extension).</summary>
public enum BookFormat
{
    /// <summary>ZIP archive (.cbz, .zip).</summary>
    Cbz,

    /// <summary>RAR archive, version 4 or 5 (.cbr, .rar).</summary>
    Cbr,

    /// <summary>7-Zip archive (.cb7, .7z).</summary>
    Cb7,

    /// <summary>TAR archive (.cbt, .tar).</summary>
    Cbt,

    /// <summary>PDF document.</summary>
    Pdf,

    /// <summary>EPUB (a ZIP archive with an <c>application/epub+zip</c> mimetype entry).</summary>
    Epub,

    /// <summary>A standalone ACBF document (.acbf): XML with the page images embedded as base64 (docs/acbf.md).</summary>
    Acbf,
}

/// <summary>Media types and file extensions of book files, with the same media type strings as Komga.</summary>
public static class BookFormats
{
    /// <summary>Komga's media type of a ZIP archive.</summary>
    public const string ZipMediaType = "application/zip";

    /// <summary>Komga's media type of a RAR archive whose version is unknown.</summary>
    public const string RarMediaType = "application/x-rar-compressed";

    /// <summary>Komga's media type of a RAR 4 archive.</summary>
    public const string Rar4MediaType = "application/x-rar-compressed; version=4";

    /// <summary>Komga's media type of a RAR 5 archive.</summary>
    public const string Rar5MediaType = "application/x-rar-compressed; version=5";

    /// <summary>Komga's media type of a 7-Zip archive.</summary>
    public const string SevenZipMediaType = "application/x-7z-compressed";

    /// <summary>Komga's media type of a TAR archive.</summary>
    public const string TarMediaType = "application/x-tar";

    /// <summary>Komga's media type of a PDF document.</summary>
    public const string PdfMediaType = "application/pdf";

    /// <summary>Komga's media type of an EPUB.</summary>
    public const string EpubMediaType = "application/epub+zip";

    /// <summary>
    /// The media type of a standalone ACBF document. ACBF has no registered media type; this one says what it is (an XML document)
    /// and is what Komga-compatible clients see as <c>media.mediaType</c> (with <c>mediaProfile</c> DIVINA).
    /// </summary>
    public const string AcbfMediaType = "application/x-acbf+xml";

    /// <summary>Media type of a file whose format is not recognized.</summary>
    public const string UnknownMediaType = "application/octet-stream";

    /// <summary>The file extensions (lower case, with the dot) that the library scanner treats as books.</summary>
    public static IReadOnlySet<string> BookExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".tar", ".pdf", ".epub", ".acbf",
    };

    /// <summary>True when the file name has one of the <see cref="BookExtensions"/>.</summary>
    public static bool IsBookFile(string fileName) => BookExtensions.Contains(Path.GetExtension(fileName));

    /// <summary>The format the extension suggests (only a hint: the content decides).</summary>
    public static BookFormat? FromExtension(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".cbz" or ".zip" => BookFormat.Cbz,
        ".cbr" or ".rar" => BookFormat.Cbr,
        ".cb7" or ".7z" => BookFormat.Cb7,
        ".cbt" or ".tar" => BookFormat.Cbt,
        ".pdf" => BookFormat.Pdf,
        ".epub" => BookFormat.Epub,
        ".acbf" => BookFormat.Acbf,
        _ => null,
    };

    /// <summary>The Komga media type of a format; for RAR the version (4 or 5) is added when known.</summary>
    public static string GetMediaType(BookFormat format, int? rarVersion = null) => format switch
    {
        BookFormat.Cbz => ZipMediaType,
        BookFormat.Cbr => rarVersion switch
        {
            4 => Rar4MediaType,
            5 => Rar5MediaType,
            _ => RarMediaType,
        },
        BookFormat.Cb7 => SevenZipMediaType,
        BookFormat.Cbt => TarMediaType,
        BookFormat.Pdf => PdfMediaType,
        BookFormat.Epub => EpubMediaType,
        BookFormat.Acbf => AcbfMediaType,
        _ => UnknownMediaType,
    };

    /// <summary>The format of a Komga media type (parameters such as <c>; version=5</c> are ignored).</summary>
    public static BookFormat? FromMediaType(string? mediaType)
    {
        if (string.IsNullOrEmpty(mediaType))
        {
            return null;
        }

        var semicolon = mediaType.IndexOf(';', StringComparison.Ordinal);
        var bare = (semicolon >= 0 ? mediaType[..semicolon] : mediaType).Trim();
        return bare.ToLowerInvariant() switch
        {
            ZipMediaType => BookFormat.Cbz,
            RarMediaType => BookFormat.Cbr,
            SevenZipMediaType => BookFormat.Cb7,
            TarMediaType => BookFormat.Cbt,
            PdfMediaType => BookFormat.Pdf,
            EpubMediaType => BookFormat.Epub,
            AcbfMediaType => BookFormat.Acbf,
            _ => null,
        };
    }

    /// <summary>True for the archive formats whose pages are images inside the archive (CBZ, CBR, CB7, CBT).</summary>
    public static bool IsComicArchive(BookFormat format) => format is BookFormat.Cbz or BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Cbt;
}
