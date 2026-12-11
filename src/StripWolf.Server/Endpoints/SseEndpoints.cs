using System.Text;
using Microsoft.AspNetCore.Http.Features;
using StripWolf.Server.Events;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// <c>GET /sse/v1/events</c>: Komga's server-sent events (<c>text/event-stream</c>), authenticated like every endpoint. The events
/// come from the <see cref="EventHub"/>; a comment line keeps an idle stream alive. See docs/komga-compatibility.md, "Server-sent events".
/// </summary>
public static class SseEndpoints
{
    private static readonly byte[] KeepAliveComment = ":keep-alive\n\n"u8.ToArray();
    private static readonly byte[] OpenComment = ":open\n\n"u8.ToArray();

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/sse/v1/events", StreamAsync);
    }

    private static async Task StreamAsync(HttpContext context, EventHub hub)
    {
        var aborted = context.RequestAborted;
        using var subscriber = await hub.SubscribeAsync(context.CurrentUser(), aborted);
        if (subscriber is null)
        {
            context.Response.Headers.RetryAfter = "30";
            await ApiErrors.WriteAsync(context, StatusCodes.Status429TooManyRequests, "Too many open event streams");
            return;
        }

        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-store";
        // nginx and similar proxies must not buffer the stream
        response.Headers["X-Accel-Buffering"] = "no";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        lifetime.CancelAfter(hub.MaxStreamLifetime);
        var writer = response.BodyWriter;
        try
        {
            // headers and a first comment go out now, so the client (and every proxy) sees the stream open before the first event
            await writer.WriteAsync(OpenComment, lifetime.Token);

            while (true)
            {
                bool more;
                using (var keepAlive = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                {
                    keepAlive.CancelAfter(hub.KeepAlive);
                    try
                    {
                        more = await subscriber.Reader.WaitToReadAsync(keepAlive.Token);
                    }
                    catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
                    {
                        await writer.WriteAsync(KeepAliveComment, lifetime.Token);
                        continue;
                    }
                }
                // everything that is queued goes out in one flush
                while (subscriber.Reader.TryRead(out var message))
                {
                    Write(writer, message);
                }
                await writer.FlushAsync(lifetime.Token);
                if (!more)
                {
                    break; // the hub ended the stream
                }
            }
        }
        catch (OperationCanceledException)
        {
            // the client went away, the stream reached its lifetime or the server stops
        }
    }

    private static void Write(System.IO.Pipelines.PipeWriter writer, SseMessage message)
    {
        // JSON written by System.Text.Json never contains a line break, so one data line holds it
        Encoding.UTF8.GetBytes("event:" + message.Name + "\ndata:" + message.Data + "\n\n", writer);
    }
}
