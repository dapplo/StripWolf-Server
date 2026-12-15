using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Features;

namespace StripWolf.Server.Web.Uploads;

/// <summary>
/// Reads <c>multipart/form-data</c> with <see cref="MultipartReader"/> section by section (no form buffering): the part named
/// <c>file</c> is streamed into one temp file, the small text fields (<c>series</c>, <c>replacesBookId</c>, <c>xxh128</c>) are read with
/// a length limit, anything else is skipped.
/// </summary>
public static class MultipartUpload
{
    private const int MaxSections = 8;
    private const int MaxFieldChars = 1024;

    public static async Task<MultipartUploadForm> ReadAsync(HttpContext context, string tempPath, long maxBytes, Func<string, FileStream> create)
    {
        var cancellationToken = context.RequestAborted;
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(contentType.Boundary).Value is not { Length: > 0 and <= 200 } boundary)
        {
            throw new ServiceException(ServiceError.UnsupportedMediaType, "Expected multipart/form-data");
        }
        var reader = new MultipartReader(boundary, context.Request.Body) { HeadersCountLimit = 16, HeadersLengthLimit = 8 * 1024 };
        string? series = null, fileName = null, replaces = null, hash = null, placement = null;
        long size = -1;
        var sections = 0;
        while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
        {
            if (++sections > MaxSections)
            {
                throw ServiceException.BadRequest("Too many form fields");
            }
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            switch (HeaderUtilities.RemoveQuotes(disposition.Name).Value)
            {
                case "file" when size < 0:
                    fileName = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value;
                    size = await CopyAsync(section.Body, tempPath, maxBytes, create, cancellationToken);
                    break;
                case "series":
                    series = await FieldAsync(section, cancellationToken);
                    break;
                case "replacesBookId":
                    replaces = await FieldAsync(section, cancellationToken);
                    break;
                case "xxh128":
                    hash = await FieldAsync(section, cancellationToken);
                    break;
                case "placement":
                    placement = await FieldAsync(section, cancellationToken);
                    break;
            }
        }
        if (size <= 0)
        {
            throw ServiceException.BadRequest("A non-empty file part named 'file' is required");
        }
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw ServiceException.BadRequest("The file part needs a file name");
        }
        if (hash is not null && (hash.Length != 32 || !hash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')))
        {
            throw ServiceException.BadRequest("xxh128 must be 32 lowercase hex characters");
        }
        return new MultipartUploadForm(series, fileName, string.IsNullOrWhiteSpace(replaces) ? null : replaces.Trim(), hash, size,
            string.IsNullOrWhiteSpace(placement) ? null : placement.Trim());
    }

    private static async Task<long> CopyAsync(Stream source, string path, long maxBytes, Func<string, FileStream> create, CancellationToken cancellationToken)
    {
        await using var file = create(path);
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new ServiceException(ServiceError.PayloadTooLarge, $"Files are limited to {maxBytes} bytes");
            }
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        await file.FlushAsync(cancellationToken);
        return total;
    }

    private static async Task<string> FieldAsync(MultipartSection section, CancellationToken cancellationToken)
    {
        using var text = new StreamReader(section.Body);
        var value = new char[MaxFieldChars + 1];
        var count = await text.ReadBlockAsync(value, cancellationToken);
        if (count > MaxFieldChars)
        {
            throw ServiceException.BadRequest("A form field is too long");
        }
        return new string(value, 0, count);
    }
}

/// <summary>The <see cref="IUploadBody"/> of an HTTP request</summary>
public sealed class HttpUploadBody(HttpContext context) : IUploadBody
{
    public long? Length => context.Request.ContentLength;

    public CancellationToken Aborted => context.RequestAborted;

    public void Limit(long maxBytes)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = maxBytes;
        }
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer)
    {
        try
        {
            return await context.Request.Body.ReadAsync(buffer, context.RequestAborted);
        }
        catch (BadHttpRequestException exception)
        {
            throw new UploadBodyException(exception.StatusCode == StatusCodes.Status413PayloadTooLarge, exception);
        }
    }

    public Task<MultipartUploadForm> ReadFormAsync(string tempPath, long maxBytes, Func<string, FileStream> create) =>
        MultipartUpload.ReadAsync(context, tempPath, maxBytes, create);
}
