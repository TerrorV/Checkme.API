using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Checkme.API.Tests;

/// <summary>
/// <c>GET /api/v2/lists/{listId}/events</c> against the in-memory host: version on connect and after every
/// change, heartbeat comments, subscription removed on disconnect, and writes unaffected by subscribers.
/// </summary>
public sealed class ListEventsTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly HttpClient _client = factory.CreateClient();

    private ListEventNotifier Notifier => factory.Services.GetRequiredService<ListEventNotifier>();

    [Fact]
    public async Task Stream_sends_current_version_on_connect()
    {
        var listId = await CreateList();
        await PostAdd(listId, "Milk");

        await using var stream = await EventStream.Open(_client, listId);

        Assert.Equal("text/event-stream", stream.Response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(1, await stream.NextVersion());
    }

    [Fact]
    public async Task Subscriber_receives_version_after_an_op()
    {
        var listId = await CreateList();
        await using var stream = await EventStream.Open(_client, listId);
        Assert.Equal(0, await stream.NextVersion());
        Assert.Equal(1, Notifier.SubscriberCount(listId));

        await PostAdd(listId, "Milk");
        Assert.Equal(1, await stream.NextVersion());

        await PostOps(listId,
            new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = "Bread" },
            new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = "Eggs" });
        Assert.Equal(3, await stream.NextVersion());
    }

    [Fact]
    public async Task Batch_that_changes_nothing_sends_no_event()
    {
        var listId = await CreateList();
        var milk = Guid.NewGuid();
        await PostOps(listId, new { opId = Guid.NewGuid(), type = "add", itemId = milk, name = "Milk" });
        await using var stream = await EventStream.Open(_client, listId);
        Assert.Equal(1, await stream.NextVersion());

        // noop: Milk is already outstanding. Then a real change, which must be the next event.
        await PostOps(listId, new { opId = Guid.NewGuid(), type = "setState", itemId = milk, state = "outstanding" });
        await PostOps(listId, new { opId = Guid.NewGuid(), type = "setState", itemId = milk, state = "done" });

        Assert.Equal(2, await stream.NextVersion());
    }

    [Fact]
    public async Task Disconnect_removes_the_subscription_and_the_next_op_still_returns_200()
    {
        var listId = await CreateList();
        var stream = await EventStream.Open(_client, listId);
        Assert.Equal(0, await stream.NextVersion());
        Assert.Equal(1, Notifier.SubscriberCount(listId));

        await stream.DisposeAsync(); // client disconnects

        using var response = await _client.PostAsJsonAsync($"/api/v2/lists/{listId}/ops", new
        {
            ops = new[] { new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = "Milk" } },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32());

        await WaitUntil(() => Notifier.SubscriberCount(listId) == 0);
        Assert.Equal(0, Notifier.SubscriberCount(listId));
    }

    [Fact]
    public async Task Each_connection_has_its_own_subscription()
    {
        var listId = await CreateList();
        await using var first = await EventStream.Open(_client, listId);
        var second = await EventStream.Open(_client, listId);
        Assert.Equal(0, await first.NextVersion());
        Assert.Equal(0, await second.NextVersion());
        Assert.Equal(2, Notifier.SubscriberCount(listId));

        await second.DisposeAsync();
        await WaitUntil(() => Notifier.SubscriberCount(listId) == 1);

        await PostAdd(listId, "Milk");
        Assert.Equal(1, await first.NextVersion());
        Assert.Equal(1, Notifier.SubscriberCount(listId));
    }

    [Fact]
    public async Task Stream_sends_heartbeat_comments()
    {
        using var fastHeartbeat = factory.WithWebHostBuilder(b => b.UseSetting("Events:HeartbeatInterval", "00:00:00.100"));
        using var client = fastHeartbeat.CreateClient();
        var listId = await CreateList(client);

        await using var stream = await EventStream.Open(client, listId);

        Assert.Equal(0, await stream.NextVersion());
        Assert.StartsWith(":", await stream.NextLine());
    }

    [Fact]
    public async Task Stream_of_unknown_list_returns_404_problem_and_leaves_no_subscription()
    {
        var listId = Guid.NewGuid();

        using var response = await _client.GetAsync($"/api/v2/lists/{listId}/events");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(0, Notifier.SubscriberCount(listId));
    }

    [Fact]
    public async Task One_address_has_20_streams_of_a_list_and_no_more()
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("ForwardedHeaders:Enabled", "true")
            .ConfigureServices(services => services.AddSingleton<IStartupFilter, FromLoopback>()));
        using var client = host.CreateClient();
        using var neighbour = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "2001:db8:1:2::3");
        neighbour.DefaultRequestHeaders.Add("X-Forwarded-For", "2001:db8:1:3::3");
        var (listId, other) = (await CreateList(client), await CreateList(client));
        var notifier = host.Services.GetRequiredService<ListEventNotifier>();
        var streams = new List<EventStream>();
        try
        {
            for (var i = 0; i < 20; i++)
            {
                streams.Add(await EventStream.Open(client, listId));
            }

            // Another address of the same connection is the same client.
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v2/lists/{listId}/events");
            request.Headers.Add("X-Forwarded-For", "2001:db8:1:2::4");
            client.DefaultRequestHeaders.Remove("X-Forwarded-For");
            using var refused = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
            Assert.Equal(TimeSpan.FromSeconds(25), refused.Headers.RetryAfter?.Delta);
            Assert.Equal(20, notifier.SubscriberCount(listId));

            // Neither the neighbour nor another list is concerned, and one that is closed makes room.
            client.DefaultRequestHeaders.Add("X-Forwarded-For", "2001:db8:1:2::3");
            streams.Add(await EventStream.Open(neighbour, listId));
            streams.Add(await EventStream.Open(client, other));
            await streams[0].DisposeAsync();
            streams.RemoveAt(0);
            await WaitUntil(() => notifier.SubscriberCount(listId) == 20);
            streams.Add(await EventStream.Open(client, listId));
        }
        finally
        {
            foreach (var stream in streams)
            {
                await stream.DisposeAsync();
            }
        }
    }

    // ---- ListEventNotifier ----

    [Fact]
    public async Task Notifier_keeps_only_the_newest_version_for_a_subscriber_that_does_not_read()
    {
        var notifier = new ListEventNotifier(NullLogger<ListEventNotifier>.Instance);
        var listId = Guid.NewGuid();
        using var stalled = notifier.Subscribe(listId)!;

        for (var version = 1; version <= 1000; version++)
        {
            notifier.Publish(listId, version); // never blocks on the stalled reader
        }

        Assert.Equal(1000, await stalled.Versions.ReadAsync());
        Assert.False(stalled.Versions.TryRead(out _));
    }

    [Fact]
    public void Notifier_publish_ignores_disposed_subscriptions_and_lists_without_subscribers()
    {
        var notifier = new ListEventNotifier(NullLogger<ListEventNotifier>.Instance);
        var listId = Guid.NewGuid();
        var gone = notifier.Subscribe(listId)!;
        using var other = notifier.Subscribe(Guid.NewGuid())!;

        gone.Dispose();
        gone.Dispose();
        notifier.Publish(listId, 1);
        notifier.Publish(Guid.NewGuid(), 1);

        Assert.Equal(0, notifier.SubscriberCount(listId));
        Assert.True(gone.Versions.Completion.IsCompleted);
        Assert.False(other.Versions.TryRead(out _));
    }

    // ---- helpers ----

    private Task<Guid> CreateList() => CreateList(_client);

    private static async Task<Guid> CreateList(HttpClient client)
    {
        using var response = await client.PostAsync("/api/v2/lists", content: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task PostAdd(Guid listId, string name) =>
        PostOps(listId, new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name });

    private async Task PostOps(Guid listId, params object[] ops)
    {
        using var response = await _client.PostAsJsonAsync($"/api/v2/lists/{listId}/ops", new { ops });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
    }

    /// <summary>The in-memory server has no address; the gateway is on this machine.</summary>
    private sealed class FromLoopback : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    /// <summary>A client connection to the event stream, read line by line.</summary>
    private sealed class EventStream : IAsyncDisposable
    {
        private readonly CancellationTokenSource _connection = new();
        private StreamReader _reader = null!;

        public HttpResponseMessage Response { get; private set; } = null!;

        public static async Task<EventStream> Open(HttpClient client, Guid listId)
        {
            var stream = new EventStream();
            var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v2/lists/{listId}/events");
            stream.Response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stream._connection.Token);
            Assert.Equal(HttpStatusCode.OK, stream.Response.StatusCode);
            stream._reader = new StreamReader(await stream.Response.Content.ReadAsStreamAsync(stream._connection.Token));
            return stream;
        }

        public async Task<string> NextLine()
        {
            using var timeout = new CancellationTokenSource(Timeout);
            return await _reader.ReadLineAsync(timeout.Token)
                ?? throw new InvalidOperationException("The event stream ended.");
        }

        /// <summary>Reads up to the next <c>version</c> event, skipping heartbeats, and returns its version.</summary>
        public async Task<int> NextVersion()
        {
            while (await NextLine() != "event: version")
            {
            }

            var data = await NextLine();
            Assert.StartsWith("data: ", data);
            Assert.Equal(string.Empty, await NextLine());
            return JsonDocument.Parse(data["data: ".Length..]).RootElement.GetProperty("version").GetInt32();
        }

        public async ValueTask DisposeAsync()
        {
            await _connection.CancelAsync();
            _reader?.Dispose();
            Response?.Dispose();
            _connection.Dispose();
        }
    }
}
