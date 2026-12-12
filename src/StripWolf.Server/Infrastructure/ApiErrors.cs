using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Endpoints.Search;
using StripWolf.Server.Contracts.Komga;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence;

namespace StripWolf.Server.Infrastructure;

/// <summary>Thrown by endpoints to answer with a Komga error body (like Spring's <c>ResponseStatusException</c>)</summary>
public sealed class ApiException(int status, string? message = null) : Exception(message ?? ReasonPhrases.GetReasonPhrase(status))
{
    public int Status { get; } = status;

    /// <summary>Response headers sent with the error body (e.g. <c>Upload-Offset</c>)</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    public static ApiException NotFound(string? message = null) => new(StatusCodes.Status404NotFound, message);

    public static ApiException BadRequest(string message) => new(StatusCodes.Status400BadRequest, message);

    public static ApiException Forbidden() => new(StatusCodes.Status403Forbidden);
}

/// <summary>
/// An error answer returned instead of thrown: the same status and body as an <see cref="ApiException"/> through
/// <see cref="ApiErrorMiddleware"/>, without an exception. For the paths the browser hits routinely (covers of books without one,
/// the next book at the end of a series, pages of a book not analyzed yet): every exception costs a stack trace and floods the
/// debugger's output, and these are not errors of the server.
/// </summary>
public sealed class ApiErrorResult(int status, string? message = null) : IResult
{
    public int Status { get; } = status;

    public string? Message { get; } = message;

    public static ApiErrorResult NotFound(string? message = null) => new(StatusCodes.Status404NotFound, message);

    public Task ExecuteAsync(HttpContext context)
    {
        if (ApiErrors.IsApiPath(context))
        {
            return ApiErrors.WriteAsync(context, Status, Message);
        }
        context.Response.StatusCode = Status;
        return Task.CompletedTask;
    }
}

/// <summary>Writes Spring's error body (<see cref="KomgaErrorDto"/>)</summary>
public static class ApiErrors
{
    public static bool IsApiPath(HttpContext context) => context.Request.Path.StartsWithSegments("/api");

    public static async Task WriteAsync(HttpContext context, int status, string? message)
    {
        var response = context.Response;
        response.StatusCode = status;
        response.ContentType = "application/json";
        response.Headers.CacheControl = "no-store";
        var reason = ReasonPhrases.GetReasonPhrase(status);
        var body = new KomgaErrorDto(DateTimeOffset.UtcNow, status, reason, message ?? reason, context.Request.Path.Value ?? "");
        var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        var typeInfo = (JsonTypeInfo<KomgaErrorDto>)options.GetTypeInfo(typeof(KomgaErrorDto));
        await JsonSerializer.SerializeAsync(response.Body, body, typeInfo, context.RequestAborted);
    }
}

/// <summary>
/// Maps exceptions to Komga error bodies. Client mistakes (bad search, invalid patch values, duplicates, malformed JSON) are 400
/// with their message; anything else is a 500 with a generic message, the details only in the log (no stack traces, paths or SQL).
/// </summary>
public sealed class ApiErrorMiddleware(RequestDelegate next, ILogger<ApiErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client went away; nothing to answer
        }
        catch (Exception exception)
        {
            var (status, message) = exception switch
            {
                ApiException api => (api.Status, api.Message),
                BadHttpRequestException bad => (bad.StatusCode, bad.StatusCode == 413 ? "Request body too large" : "Bad request"),
                SearchRequestException or DataConflictException => (400, exception.Message),
                JsonException => (400, "Invalid JSON body"),
                NotSupportedException or ArgumentException => (400, exception.Message),
                _ => (500, null),
            };
            if (status >= 500)
            {
                logger.LogError(exception, "Unhandled error for {Method} {Path}", context.Request.Method, context.Request.Path);
            }
            else
            {
                logger.LogDebug(exception, "Request failed with {Status}", status);
            }
            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }
            context.Response.Clear();
            if (exception is ApiException { Headers: { } headers })
            {
                foreach (var (name, value) in headers)
                {
                    context.Response.Headers[name] = value;
                }
            }
            if (ApiErrors.IsApiPath(context))
            {
                await ApiErrors.WriteAsync(context, status, status >= 500 ? null : message);
            }
            else
            {
                context.Response.StatusCode = status;
            }
        }
    }
}
