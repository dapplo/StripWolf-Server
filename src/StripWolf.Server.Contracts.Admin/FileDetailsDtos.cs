namespace StripWolf.Server.Contracts.Admin;

/// <summary>The values of <see cref="FileDetailsDto.State"/> (docs/comicinfo.md, "Writing details into the files")</summary>
public static class FileDetailsStates
{
    /// <summary>A CBZ the server may change (in a writable library or its write folder): the details go into its ComicInfo.xml</summary>
    public const string Writable = "WRITABLE";

    /// <summary>Not a CBZ, but its library keeps a CBZ of it in the write folder: the details go into that CBZ, the original stays</summary>
    public const string Converted = "CONVERTED";

    /// <summary>Like <see cref="Converted"/>, but that CBZ is not made yet: writing converts the book, and the conversion takes the details</summary>
    public const string Convert = "CONVERT";

    /// <summary>The book is being converted to that CBZ</summary>
    public const string Converting = "CONVERTING";

    /// <summary>The library is read-only and has no write folder: the server never changes its files</summary>
    public const string ReadOnly = "READ_ONLY";

    /// <summary>Not a CBZ and no CBZ of it kept (a PDF, EPUB or RAR of a library that does not convert to CBZ): no ComicInfo.xml to write</summary>
    public const string Format = "FORMAT";

    /// <summary>The file is not there (or its library is unavailable)</summary>
    public const string Missing = "MISSING";

    /// <summary>The CBZ cannot be changed safely (a ZIP64 or otherwise odd ZIP, or a ComicInfo.xml that cannot be read): it stays as it is</summary>
    public const string Unsupported = "UNSUPPORTED";
}

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/books/{id}/file-details</c>: whether the book's details can be written into its file and which
/// ComicInfo.xml elements the file lacks; also the answer of <c>POST</c> on the same path, which writes them (then <see cref="Changes"/>
/// are the elements written, empty when the file had them already)
/// </summary>
/// <param name="State">One of <see cref="FileDetailsStates"/></param>
/// <param name="Changes">The ComicInfo.xml elements that get the server's value (or lose the file's, for a value locked empty)</param>
/// <param name="WrittenDate">When the server last wrote into the book's own file; null when it never did</param>
public sealed record FileDetailsDto(string State, IReadOnlyList<string> Changes, DateTime? WrittenDate = null);
