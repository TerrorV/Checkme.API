using System.Globalization;
using Checkme.DAL.Abstract;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Checkme.API;

/// <summary>Settings of the event stream, bound from the <c>Events</c> configuration section.</summary>
public sealed class EventStreamOptions
{
    public const string Section = "Events";

    /// <summary>Time between heartbeat comment lines (api-v2.md: 25 s).</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(25);

    /// <summary>api-v2.md rule 14: streams one client address may have open on one list.</summary>
    public int MaxPerClientAndList { get; set; } = 20;
}

/// <summary>
/// <c>GET /api/v2/lists/{listId}/events</c> (api-v2.md, PLAN.md D6): a server-sent event stream that sends
/// <c>event: version</c> / <c>data: {"version":N}</c> on connect and after every change, and a comment line
/// as heartbeat. The subscription lives exactly as long as the request: it is removed when the client
/// disconnects (the request's cancellation token) or the host stops. An unknown list is a <c>404</c> problem.
/// </summary>
public static class ListEventsEndpoint
{
    public static RouteGroupBuilder MapListEvents(this RouteGroupBuilder lists)
    {
        lists.MapGet("/{listId:guid}/events", StreamEvents)
            .WithName("ListEvents")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return lists;
    }

    internal static async Task<IResult> StreamEvents(
        Guid listId,
        HttpContext context,
        IListRepository repository,
        ListEventNotifier notifier,
        IOptions<EventStreamOptions> options,
        IHostApplicationLifetime lifetime)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var cancellationToken = stop.Token;

        // Subscribe before reading the version, so a change committed in between is not missed.
        using var subscription = notifier.Subscribe(
            listId, Protection.ClientOf(context.Connection.RemoteIpAddress), options.Value.MaxPerClientAndList);
        if (subscription is null)
        {
            // A stream whose client is gone without a word is noticed with its next heartbeat.
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(options.Value.HeartbeatInterval.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
            return TypedResults.Problem(
                statusCode: StatusCodes.Status429TooManyRequests,
                title: "Too many open event streams.",
                detail: $"One client may have {options.Value.MaxPerClientAndList} event streams of a list open at once.");
        }

        // since = int.MaxValue: only the list's current version is wanted, not its changes.
        var current = await repository.GetChangesAsync(listId, int.MaxValue, cancellationToken);
        if (current is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "List not found.",
                detail: $"There is no list with id {listId}.");
        }

        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no"; // keep reverse proxies from buffering the stream
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        try
        {
            var sent = current.Version;
            await WriteAsync(response, VersionEvent(sent), cancellationToken);

            // One pending wait each for the next version and the next heartbeat tick, kept across loop turns.
            using var heartbeat = new PeriodicTimer(options.Value.HeartbeatInterval);
            Task<bool>? nextVersion = null;
            Task<bool>? nextBeat = null;
            while (true)
            {
                nextVersion ??= subscription.Versions.WaitToReadAsync(cancellationToken).AsTask();
                nextBeat ??= heartbeat.WaitForNextTickAsync(cancellationToken).AsTask();
                if (await Task.WhenAny(nextVersion, nextBeat) == nextBeat)
                {
                    await nextBeat; // throws when cancelled
                    nextBeat = null;
                    await WriteAsync(response, ": heartbeat\n\n", cancellationToken);
                    continue;
                }

                var open = await nextVersion; // throws when cancelled
                nextVersion = null;
                if (!open)
                {
                    break; // subscription completed
                }

                while (subscription.Versions.TryRead(out var version))
                {
                    if (version > sent)
                    {
                        sent = version;
                        await WriteAsync(response, VersionEvent(sent), cancellationToken);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Client disconnected or host stopping: end the stream quietly.
        }
        catch (IOException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The connection broke while writing.
        }

        return TypedResults.Empty;
    }

    private static string VersionEvent(int version) => $"event: version\ndata: {{\"version\":{version}}}\n\n";

    private static async Task WriteAsync(HttpResponse response, string text, CancellationToken cancellationToken)
    {
        await response.WriteAsync(text, cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
    }
}
