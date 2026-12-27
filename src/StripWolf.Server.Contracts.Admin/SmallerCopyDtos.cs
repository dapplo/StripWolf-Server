namespace StripWolf.Server.Contracts.Admin;

/// <summary>The values of <see cref="SmallerCopyDto.State"/></summary>
public static class SmallerCopyStates
{
    /// <summary>No smaller copy is offered: the book is not oversized, is no archive, or its library has no write folder</summary>
    public const string None = "NONE";

    /// <summary>The book is oversized and a smaller copy can be made</summary>
    public const string Available = "AVAILABLE";

    /// <summary>The copy waits for the conversion that runs now</summary>
    public const string Queued = "QUEUED";

    /// <summary>The copy is being made</summary>
    public const string Running = "RUNNING";

    /// <summary>The book is read and downloaded as its smaller copy; the original is still there</summary>
    public const string Ready = "READY";

    /// <summary>The copy could not be made (<see cref="SmallerCopyDto.Error"/>); it can be asked for again</summary>
    public const string Failed = "FAILED";
}

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/books/{id}/smaller</c>: the smaller copy of an oversized book, whose JPEG pages were written again at
/// the same resolution. <c>POST</c> makes it, <c>DELETE</c> goes back to the original, <c>POST …/smaller/keep</c> deletes the original.
/// </summary>
/// <param name="State">One of <see cref="SmallerCopyStates"/></param>
/// <param name="OriginalBytes">The size of the original</param>
/// <param name="SmallerBytes">The size of the copy, before it is made an estimate; 0 when none is offered</param>
/// <param name="PagesDone">Pages written so far</param>
/// <param name="PagesTotal">Pages of the book</param>
/// <param name="CanDeleteOriginal">The server may delete the original; false in a library it only reads, where an admin deletes it by hand</param>
/// <param name="Error">Why the copy could not be made</param>
public sealed record SmallerCopyDto(string State, long OriginalBytes, long SmallerBytes, int PagesDone, int PagesTotal, bool CanDeleteOriginal, string? Error = null);
