using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace StripWolf.Server.Web.Infrastructure;

/// <summary>
/// An error answer returned instead of thrown: the same status and body as an <see cref="ServiceException"/> through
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

/// <summary>Spring Boot's error body, which Komga returns for 4xx/5xx (both APIs answer with it)</summary>
public sealed record ErrorBody(
    [property: JsonConverter(typeof(SpringErrorTimestampConverter))] DateTimeOffset Timestamp,
    int Status,
    string Error,
    string Message,
    string Path);

/// <summary>Spring's error timestamp: <c>2024-01-02T03:04:05.678+00:00</c></summary>
public sealed class SpringErrorTimestampConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String
            || !DateTimeOffset.TryParse(reader.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value))
        {
            throw new JsonException("Invalid timestamp");
        }
        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'+00:00'", CultureInfo.InvariantCulture));
}

/// <summary>Writes Spring's error body (<see cref="ErrorBody"/>)</summary>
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
        var body = new ErrorBody(DateTimeOffset.UtcNow, status, reason, message ?? reason, context.Request.Path.Value ?? "");
        await JsonSerializer.SerializeAsync(response.Body, body, WebJsonContext.Default.ErrorBody, context.RequestAborted);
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
                ServiceException api => (api.Status, api.Message),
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
            if (exception is ServiceException { Headers: { } headers })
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
