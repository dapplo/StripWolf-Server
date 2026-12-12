using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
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

            // The waits are races, not cancelled reads: a cancellation throws, and an open stream would throw at every keep-alive
            // (every 30 s) and at its end (debugger noise, a stack trace each time). The read stays pending across keep-alives and is
            // never cancelled; the end of the stream (client gone, lifetime, shutdown) completes a task of its own.
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var endRegistration = lifetime.Token.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), ended);
            Task<bool>? read = null;
            while (true)
            {
                read ??= subscriber.Reader.WaitToReadAsync(CancellationToken.None).AsTask();
                if (!read.IsCompleted)
                {
                    using var delay = new CancellationTokenSource();
                    var keepAlive = Task.Delay(hub.KeepAlive, delay.Token);
                    var first = await Task.WhenAny(read, keepAlive, ended.Task);
                    delay.Cancel();
                    if (first == ended.Task)
                    {
                        break; // the client went away, the stream reached its lifetime or the server stops
                    }
                    if (first == keepAlive)
                    {
                        await writer.WriteAsync(KeepAliveComment, lifetime.Token);
                        continue;
                    }
                }
                var more = read.Result;
                read = null;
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
