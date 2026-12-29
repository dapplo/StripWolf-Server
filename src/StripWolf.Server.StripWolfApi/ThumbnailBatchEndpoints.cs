using StripWolf.Server.Contracts.StripWolf;
using System.Buffers.Binary;
using System.Text;

namespace StripWolf.Server.StripWolfApi;

/// <summary><c>thumbnails</c>: many covers in one binary answer (docs/stripwolf-api.md)</summary>
public static class ThumbnailBatchEndpoints
{
    /// <summary>The most covers one request asks for</summary>
    public const int MaxItems = 100;

    public const string MediaType = "application/vnd.stripwolf.thumbnails";

    /// <summary>The first bytes of a thumbnail batch response (format version 1)</summary>
    public static ReadOnlySpan<byte> Magic => "SWT1"u8;

    /// <summary>Record status values of the thumbnail batch response</summary>
    public enum RecordStatus : byte
    {
        Ok = 0,
        Unchanged = 1,
        Missing = 2,
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.Prefix);

        group.MapPost("/thumbnails", WriteCoversAsync);
    }

    /// <summary>
    /// <c>POST thumbnails</c>: covers of up to <see cref="MaxItems"/> series or books as one binary stream. Covers are
    /// looked up with the caller's access (an invisible id is "missing", exactly like an unknown one) and copied from disk one after
    /// the other, never buffered whole.
    /// </summary>
    private static async Task WriteCoversAsync(HttpContext context, IThumbnailRepository thumbnails, ThumbnailFiles files)
    {
        var user = context.CurrentUser();
        var request = (await Http.ReadJsonAsync<ThumbnailBatchRequestDto>(context)).ToDomain();
        if (request.Items is null || request.Items.Count > MaxItems)
        {
            throw ServiceException.BadRequest($"items must be a list of at most {MaxItems} entries");
        }
        foreach (var item in request.Items)
        {
            if (item is null || item.Kind is not ("series" or "book") || item.Id is not { Length: > 0 and <= 64 } || !item.Id.All(char.IsAsciiLetterOrDigit)
                || (item.ETag is { } tag && (tag.Length > 200 || !tag.All(char.IsAscii))))
            {
                throw ServiceException.BadRequest("Every item needs a kind (series or book) and an id");
            }
        }
        var series = await thumbnails.GetCoversAsync(ThumbnailOwner.Series,
            request.Items.Where(i => i.Kind == ThumbnailBatchKinds.Series).Select(i => i.Id).Distinct().ToList(), user.Id, user.Access, context.RequestAborted);
        var books = await thumbnails.GetCoversAsync(ThumbnailOwner.Book,
            request.Items.Where(i => i.Kind == "book").Select(i => i.Id).Distinct().ToList(), user.Id, user.Access, context.RequestAborted);

        var response = context.Response;
        response.ContentType = MediaType;
        response.Headers.CacheControl = "no-store";
        var body = response.Body;
        await body.WriteAsync(Magic.ToArray(), context.RequestAborted);
        foreach (var item in request.Items)
        {
            var covers = item.Kind == ThumbnailBatchKinds.Series ? series : books;
            var cover = covers.GetValueOrDefault(item.Id);
            if (cover is null)
            {
                await WriteRecordAsync(body, RecordStatus.Missing, item, "", "", 0, context.RequestAborted);
                continue;
            }
            if (item.ETag is { } known && known.Trim('"') == cover.Id)
            {
                await WriteRecordAsync(body, RecordStatus.Unchanged, item, cover.Id, "", 0, context.RequestAborted);
                continue;
            }
            FileStream? file = null;
            try
            {
                if (files.Find(cover.FileName) is { } path)
                {
                    file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                }
            }
            catch (IOException)
            {
                file = null;
            }
            if (file is null || file.Length > uint.MaxValue)
            {
                file?.Dispose();
                await WriteRecordAsync(body, RecordStatus.Missing, item, "", "", 0, context.RequestAborted);
                continue;
            }
            await using (file)
            {
                var mediaType = string.IsNullOrEmpty(cover.MediaType) ? "image/jpeg" : cover.MediaType;
                await WriteRecordAsync(body, RecordStatus.Ok, item, cover.Id, mediaType, (uint)file.Length, context.RequestAborted);
                await file.CopyToAsync(body, context.RequestAborted);
            }
        }
    }

    /// <summary>One record header: status (u8), kind, id, etag, media type (each u8 length + ASCII), length (u32 big-endian)</summary>
    private static async Task WriteRecordAsync(Stream body, RecordStatus status, ThumbnailBatchItem item, string etag, string mediaType, uint length, CancellationToken cancellationToken)
    {
        var buffer = new byte[1 + 4 * 256 + 4];
        var position = 0;
        buffer[position++] = (byte)status;
        foreach (var text in new[] { item.Kind, item.Id, etag, mediaType })
        {
            var count = Encoding.ASCII.GetBytes(text.Length > 255 ? text[..255] : text, buffer.AsSpan(position + 1));
            buffer[position] = (byte)count;
            position += 1 + count;
        }
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(position), length);
        position += 4;
        await body.WriteAsync(buffer.AsMemory(0, position), cancellationToken);
    }
}
