using System.Threading.Channels;
using Checkme.Accounts;
using Yarp.ReverseProxy;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// Tells InventoryService which lists feed each party's intake and which parties are gone (accounts-v1.md, "What
/// InventoryService gets"), and repeats it until InventoryService has it. What is sent is read from the database at
/// that moment, so late or repeated sending is never wrong, and nothing is lost when the gateway stops: at its start
/// it sends everything. Runs only with <see cref="AccountsSettings.InventoryApiKey"/>.
/// </summary>
internal sealed partial class InventorySync(
    AccountsSettings settings, IServiceScopeFactory scopes, PartyCalls calls, IProxyStateLookup proxy, ILogger<InventorySync> logger)
    : BackgroundService
{
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(1);

    // No redirects: the key goes to InventoryService only. Not from IHttpClientFactory, whose log at Trace has the headers.
    private readonly HttpClient _client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>The parties to tell about, each once, and in <see cref="_order"/> the one that has waited longest first.</summary>
    private readonly HashSet<Guid> _waiting = [];
    private readonly Queue<Guid> _order = new();

    /// <summary>One warning is enough until InventoryService has everything again.</summary>
    private bool _warned;

    /// <summary>The party's documents have changed or the party was deleted. Returns at once; call after the commit.</summary>
    public void Update(Guid partyId)
    {
        if (settings.InventoryApiKey is not null)
        {
            Enqueue(partyId);
            _wake.Writer.TryWrite(true);
        }
    }

    public override void Dispose()
    {
        _client.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retry = FirstRetry;
        var knowsAll = false;
        while (true)
        {
            var done = false;
            try
            {
                if (!knowsAll)
                {
                    await EnqueueAllAsync(stoppingToken);
                    knowsAll = true;
                }

                done = await SendWaitingAsync(stoppingToken);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                LogFailed(logger, ProblemLevel(), exception);
            }

            if (done && _warned)
            {
                _warned = false;
                LogRecovered(logger);
            }

            try
            {
                await WaitAsync(done ? Timeout.InfiniteTimeSpan : retry, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            retry = done ? FirstRetry : retry * 2 < LongestRetry ? retry * 2 : LongestRetry;
        }
    }

    /// <summary>Until there is something new, but not longer than <paramref name="longest"/>.</summary>
    private async Task WaitAsync(TimeSpan longest, CancellationToken stoppingToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        wait.CancelAfter(longest);
        try
        {
            await _wake.Reader.ReadAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task EnqueueAllAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        foreach (var partyId in await scope.ServiceProvider.GetRequiredService<InventoryStore>().ListAsync(cancellationToken))
        {
            Enqueue(partyId);
        }
    }

    private void Enqueue(Guid partyId)
    {
        lock (_order)
        {
            if (_waiting.Add(partyId))
            {
                _order.Enqueue(partyId);
            }
        }
    }

    private Guid? Dequeue()
    {
        lock (_order)
        {
            if (!_order.TryDequeue(out var partyId))
            {
                return null;
            }

            _waiting.Remove(partyId);
            return partyId;
        }
    }

    /// <summary>
    /// One attempt for each party that waits now. One that is refused goes to the end and does not hold up the others;
    /// without an answer the rest is not tried, because InventoryService is probably away. False when some are left.
    /// </summary>
    private async Task<bool> SendWaitingAsync(CancellationToken cancellationToken)
    {
        int count;
        lock (_order)
        {
            count = _order.Count;
        }

        var all = true;
        for (; count > 0 && Dequeue() is { } partyId; count--)
        {
            var sent = false;
            try
            {
                sent = await SendAsync(partyId, cancellationToken);
            }
            finally
            {
                if (!sent)
                {
                    Enqueue(partyId);
                    all = false;
                }
            }
        }

        return all;
    }

    /// <summary>False when it has to be sent again.</summary>
    private async Task<bool> SendAsync(Guid partyId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<InventoryStore>();
        if (await store.FindAsync(partyId, cancellationToken) is not { } party)
        {
            return true;
        }

        if (party.Deleted && calls.Any(partyId))
        {
            return false;
        }

        var address = $"{Address()}/api/internal/parties/{partyId}";
        using var request = party.Deleted
            ? new HttpRequestMessage(HttpMethod.Delete, address)
            : new HttpRequestMessage(HttpMethod.Put, address + "/intake-lists") { Content = JsonContent.Create(new { listIds = party.Lists }) };
        request.Headers.Add(InventoryGate.KeyHeader, settings.InventoryApiKey);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            LogRefused(logger, ProblemLevel(), (int)response.StatusCode, partyId);
            return false;
        }

        if (party.Deleted)
        {
            await store.ConfirmDeletedAsync(partyId, cancellationToken);
            LogDeleted(logger, partyId);
        }

        return true;
    }

    /// <summary>Where the reverse proxy finds InventoryService, so that the address is configured once.</summary>
    private string Address() =>
        proxy.TryGetCluster(InventoryGate.Cluster, out var cluster) && cluster.Destinations.Values.FirstOrDefault() is { } destination
            ? destination.Model.Config.Address.TrimEnd('/')
            : throw new InvalidOperationException($"ReverseProxy:Clusters:{InventoryGate.Cluster} has no destination.");

    private LogLevel ProblemLevel()
    {
        var level = _warned ? LogLevel.Debug : LogLevel.Warning;
        _warned = true;
        return level;
    }

    // Rule 6: IDs of parties, never of lists.
    [LoggerMessage(EventId = 30, Message = "InventoryService answered {Status} to a change of party {PartyId}; repeated until it takes it")]
    private static partial void LogRefused(ILogger logger, LogLevel level, int status, Guid partyId);

    [LoggerMessage(EventId = 31, Message = "InventoryService cannot be told about changes of parties; repeated until it can")]
    private static partial void LogFailed(ILogger logger, LogLevel level, Exception exception);

    [LoggerMessage(EventId = 32, Level = LogLevel.Information, Message = "InventoryService knows all parties again")]
    private static partial void LogRecovered(ILogger logger);

    [LoggerMessage(EventId = 33, Level = LogLevel.Information, Message = "InventoryService deleted the stock of party {PartyId}")]
    private static partial void LogDeleted(ILogger logger, Guid partyId);
}
