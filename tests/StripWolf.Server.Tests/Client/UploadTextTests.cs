using System.Net;
using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Tests.Client;

public class UploadTextTests
{
    [Theory]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "Files are limited to 100 bytes", "Too large: Files are limited to 100 bytes.")]
    [InlineData(HttpStatusCode.UnsupportedMediaType, "Not a supported book format (CBZ).", "Unsupported format: Not a supported book format (CBZ).")]
    [InlineData(HttpStatusCode.Conflict, "A file with this name already exists in the series", "Conflict: A file with this name already exists in the series.")]
    [InlineData(HttpStatusCode.InsufficientStorage, "", "Not enough free space on the server.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "422 Unprocessable Entity", "The file is damaged or unsafe.")]
    [InlineData((HttpStatusCode)0, "", "The server cannot be reached. Check your connection.")]
    public void Every_refusal_has_a_clear_reason(HttpStatusCode status, string message, string expected) =>
        Assert.Equal(expected, Text.UploadError(status, message));

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(8L * 1024 * 1024, "8 MB")]
    [InlineData(2L * 1024 * 1024 * 1024, "2 GB")]
    public void Sizes_are_readable(long bytes, string expected) => Assert.Equal(expected, Text.Bytes(bytes));

    [Fact]
    public void Only_book_extensions_are_offered()
    {
        Assert.Contains(".cbz", UploadQueue.Extensions);
        Assert.Contains(".epub", UploadQueue.Extensions);
        Assert.DoesNotContain(".txt", UploadQueue.Extensions);
        Assert.All(UploadQueue.Extensions, e => Assert.Equal(e, e.ToLowerInvariant()));
    }
}
