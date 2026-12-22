using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace StripWolf.Helpers;

/// <summary>The helper's side of the conversation with its server (docs/helpers.md), over HTTP; the key goes in <c>Authorization: Bearer</c></summary>
/// <param name="http">The connection. It must not follow redirects (the key would go along to another host); its own timeout must be
/// longer than <see cref="Timeout"/>, or none</param>
/// <param name="program">The program and its version for the <c>User-Agent</c>, such as <c>StripWolf/1.2.3</c></param>
/// <param name="buffer">Makes an empty, seekable stream for an answer, such as one of pooled memory (a page may have several MB)</param>
public sealed class HelperServerClient(HttpClient http, string program, Func<Stream> buffer) : IHelperServer
{
    /// <summary>A larger answer is refused (64 books with the text kept of each are a few MB)</summary>
    private const long MaxAnswerBytes = 64 * 1024 * 1024;

    /// <summary>A larger page is refused (as the server's own limit for one image)</summary>
    private const long MaxPageBytes = 256 * 1024 * 1024;

    /// <summary>For the headers of an answer; a page of a large archive on a sleeping disk takes a while</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(100);

    private readonly string _userAgent = program + " (helper)";

    public Task<HelperPairAnswer> PairAsync(string address, HelperPairRequest request, CancellationToken cancellationToken) =>
        JsonAsync(address, null, HttpMethod.Post, "/pair", JsonContent.Create(request, HelperJsonContext.Default.HelperPairRequest),
            HelperJsonContext.Default.HelperPairAnswer, cancellationToken);

    public Task<HelperFolders> FoldersAsync(HelperConnection connection, CancellationToken cancellationToken) =>
        JsonAsync(connection.Address, connection.Key, HttpMethod.Get, "/folders", null, HelperJsonContext.Default.HelperFolders, cancellationToken);

    public Task<HelperWorkAnswer> WorkAsync(HelperConnection connection, HelperWorkRequest request, CancellationToken cancellationToken) =>
        JsonAsync(connection.Address, connection.Key, HttpMethod.Post, "/work", JsonContent.Create(request, HelperJsonContext.Default.HelperWorkRequest),
            HelperJsonContext.Default.HelperWorkAnswer, cancellationToken);

    public Task<Stream?> ReadPageAsync(HelperConnection connection, string bookId, int page, CancellationToken cancellationToken) =>
        SendAsync<Stream?>(connection.Address, connection.Key, HttpMethod.Get, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"/books/{Uri.EscapeDataString(bookId)}/pages/{page}"),
            null, async (response, token) =>
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }
                Check(response);
                return await ReadAsync(response, MaxPageBytes, token);
            }, cancellationToken);

    public Task LeaveAsync(HelperConnection connection, CancellationToken cancellationToken) =>
        SendAsync(connection.Address, connection.Key, HttpMethod.Delete, "", null, (response, _) =>
        {
            Check(response);
            return Task.FromResult(true);
        }, cancellationToken);

    private Task<T> JsonAsync<T>(string address, string? key, HttpMethod method, string path, HttpContent? content, JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        SendAsync(address, key, method, path, content, async (response, token) =>
        {
            Check(response, pairing: key is null);
            try
            {
                await using var body = await ReadAsync(response, MaxAnswerBytes, token);
                return await JsonSerializer.DeserializeAsync(body, type, token) ?? throw new JsonException("The answer is empty");
            }
            catch (InvalidDataException exception)
            {
                throw new JsonException(exception.Message, exception);
            }
        }, cancellationToken);

    private async Task<T> SendAsync<T>(string address, string? key, HttpMethod method, string path, HttpContent? content,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, address.TrimEnd('/') + HelperProtocol.Path + path) { Content = content };
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return await read(response, timeout.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HelperServerException(HelperServerProblem.Unreachable, $"{address} did not answer in time", exception);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            throw new HelperServerException(HelperServerProblem.Unreachable, $"{address} cannot be reached: {exception.Message}", exception);
        }
    }

    /// <summary>The body in memory, positioned at its start; one of more than <paramref name="most"/> bytes is refused</summary>
    private async Task<Stream> ReadAsync(HttpResponseMessage response, long most, CancellationToken cancellationToken)
    {
        var read = buffer();
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            var block = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                while (await body.ReadAsync(block, cancellationToken) is > 0 and var count)
                {
                    if (read.Length + count > most)
                    {
                        throw new InvalidDataException("The answer is too large");
                    }
                    await read.WriteAsync(block.AsMemory(0, count), cancellationToken);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(block);
            }
            read.Position = 0;
            return read;
        }
        catch
        {
            await read.DisposeAsync();
            throw;
        }
    }

    private static void Check(HttpResponseMessage response, bool pairing = false)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new HelperServerException(HelperServerProblem.NotAllowed, "The server does not know this helper (any more)"),
            HttpStatusCode.BadRequest when pairing => new HelperServerException(HelperServerProblem.NotAllowed, "The code is invalid or has expired"),
            HttpStatusCode.NotFound => new HelperServerException(HelperServerProblem.TooOld, "The server has no helpers: is it a StripWolf Server, and as new as this program?"),
            HttpStatusCode.TooManyRequests => new HelperServerException(HelperServerProblem.Unreachable, "Too many attempts, try again later"),
            >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => new HelperServerException(HelperServerProblem.Unreachable,
                $"The server redirects to {response.Headers.Location}: use that address instead"),
            _ => new HelperServerException(HelperServerProblem.Unreachable, $"The server answered {(int)response.StatusCode} {response.ReasonPhrase}"),
        };
    }
}
