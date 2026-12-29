namespace StripWolf.Server.Contracts.Admin;

/// <summary>The values of <see cref="SmallerCopyDto.State"/></summary>
public static class SmallerCopyStates
{
    /// <summary>No smaller copy is offered: the book is not oversized, is no archive, or its library has no write folder</summary>
    public const string None = "NONE";

    /// <summary>The book is oversized and a smaller copy can be made</summary>
    public const string Available = "AVAILABLE";

    /// <summary>A few pages are being tried out, to say what a smaller copy would be like</summary>
    public const string Trying = "TRYING";

    /// <summary>The copy waits for the conversion that runs now</summary>
    public const string Queued = "QUEUED";

    /// <summary>The copy is being made</summary>
    public const string Running = "RUNNING";

    /// <summary>The book is read and downloaded as its smaller copy; the original is still there</summary>
    public const string Ready = "READY";

    /// <summary>The copy could not be made (<see cref="SmallerCopyDto.Error"/>); it can be asked for again</summary>
    public const string Failed = "FAILED";
}

/// <summary>The values of <see cref="SmallerCopyChoiceDto.Resolution"/></summary>
public static class SmallerCopyResolutions
{
    /// <summary>Pages far larger than a screen shows are scaled down; the others keep their size</summary>
    public const string Reduced = "REDUCED";

    /// <summary>Every page keeps its size</summary>
    public const string Same = "SAME";

    /// <summary>Pages are scaled down to the height of a 4K screen, ordinary scans too: the smallest file</summary>
    public const string Smallest = "SMALLEST";
}

/// <summary>A smaller copy to choose</summary>
/// <param name="Resolution">One of <see cref="SmallerCopyResolutions"/></param>
/// <param name="Bytes">Its expected size</param>
/// <param name="Recommended">The one the server would take</param>
/// <param name="ScreenColours">Pages stored in printing colours (CMYK) get screen colours in it: the information for printing is lost with the original</param>
/// <param name="Samples">The pages tried out, by number: <c>GET …/smaller/samples/{resolution}?page={number}</c> shows them</param>
public sealed record SmallerCopyChoiceDto(string Resolution, long Bytes, bool Recommended, bool ScreenColours, IReadOnlyList<SmallerSamplePageDto> Samples);

/// <summary>A page tried out, as it would be in the copy</summary>
/// <param name="Number">The page of the book (1-based)</param>
/// <param name="Width">In pixels, 0 when unknown</param>
/// <param name="Height">In pixels, 0 when unknown</param>
/// <param name="Bytes">The size of its image</param>
public sealed record SmallerSamplePageDto(int Number, int Width, int Height, long Bytes);

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/books/{id}/smaller</c>: the smaller copy of an oversized book, whose pages were written again with
/// fewer bytes. <c>POST …/smaller/samples</c> tries out a few pages for the choices, <c>POST</c> makes it, <c>DELETE</c> goes back to the original, <c>POST …/smaller/keep</c> deletes the original.
/// </summary>
/// <param name="State">One of <see cref="SmallerCopyStates"/></param>
/// <param name="OriginalBytes">The size of the original</param>
/// <param name="SmallerBytes">The size of the copy, 0 until it is made</param>
/// <param name="PagesDone">Pages written so far; while pages are tried out, the page images tried</param>
/// <param name="PagesTotal">Pages of the book; while pages are tried out, the page images to try (0 until they are read)</param>
/// <param name="CanDeleteOriginal">The server may delete the original; false in a library it only reads, where an admin deletes it by hand</param>
/// <param name="Error">Why the copy could not be made</param>
/// <param name="Choices">The copies to choose from, the recommended one first; null before the pages were tried out, empty when no copy would be worth it</param>
/// <param name="SamplePage">The page tried out to show first, 0 without choices</param>
public sealed record SmallerCopyDto(string State, long OriginalBytes, long SmallerBytes, int PagesDone, int PagesTotal, bool CanDeleteOriginal, string? Error = null,
    IReadOnlyList<SmallerCopyChoiceDto>? Choices = null, int SamplePage = 0);
