namespace StripWolf.Server.Application.Uploads;

/// <summary>The fields of a one-request (multipart) upload; the file itself is already in the temp file</summary>
public sealed record MultipartUploadForm(string? Series, string? FileName, string? ReplacesBookId, string? Xxh128, long Size, string? Placement = null);

/// <summary>
/// The body of an upload request as the use case sees it; implemented by the HTTP adapter over the request stream, so the upload
/// rules (offsets, limits, disk space, verification) stay out of ASP.NET Core.
/// </summary>
public interface IUploadBody
{
    /// <summary>The declared length (<c>Content-Length</c>), null when the client sent none</summary>
    long? Length { get; }

    /// <summary>Cancelled when the client goes away</summary>
    CancellationToken Aborted { get; }

    /// <summary>Caps the body at <paramref name="maxBytes"/> where the server can still change its limit</summary>
    void Limit(long maxBytes);

    /// <summary>Reads the next bytes, 0 at the end</summary>
    /// <exception cref="UploadBodyException">The body is over the limit or malformed.</exception>
    /// <exception cref="IOException">The connection dropped.</exception>
    ValueTask<int> ReadAsync(Memory<byte> buffer);

    /// <summary>Reads a multipart body: the file part goes to a file made by <paramref name="create"/> at <paramref name="tempPath"/></summary>
    Task<MultipartUploadForm> ReadFormAsync(string tempPath, long maxBytes, Func<string, FileStream> create);
}

/// <summary>The request body was refused while reading it (over the limit or malformed)</summary>
public sealed class UploadBodyException(bool tooLarge, Exception? innerException = null)
    : Exception(tooLarge ? "Request body too large" : "Malformed request body", innerException)
{
    public bool TooLarge { get; } = tooLarge;
}
