namespace Checkme.Gateway.Accounts;

/// <summary>
/// Tells a service behind the gateway about parties, one after the other, and repeats it until the service has it. What is
/// sent is read from the database at that moment, so late or repeated sending is never wrong, and nothing is lost when the
/// gateway stops: at its start it sends everything that is open.
/// </summary>
/// <param name="service">Its name in the log.</param>
internal abstract partial class PartySync(string service, IServiceScopeFactory scopes, ILogger logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(1);

    private readonly WakeSignal _wake = new();

    /// <summary>The parties to tell about, each once, and in <see cref="_order"/> the one that has waited longest first.</summary>
    private readonly HashSet<Guid> _waiting = [];
    private readonly Queue<Guid> _order = new();

    /// <summary>One warning is enough until the service has everything again.</summary>
    private bool _warned;

    /// <summary>There is something to tell about the party. Returns at once; call after the commit.</summary>
    public virtual void Update(Guid partyId)
    {
        Enqueue(partyId);
        _wake.Set();
    }

    /// <summary>The parties to tell about at the start.</summary>
    protected abstract Task<IReadOnlyList<Guid>> ListAsync(IServiceProvider services, CancellationToken cancellationToken);

    /// <summary>
    /// Tells what there is to tell of this party now, and notes down what does not have to be told again. False when it has
    /// to be sent again; an exception when the service cannot be reached.
    /// </summary>
    protected abstract Task<bool> SendAsync(IServiceProvider services, Guid partyId, CancellationToken cancellationToken);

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
                LogFailed(logger, ProblemLevel(), service, exception);
            }

            if (done && _warned)
            {
                _warned = false;
                LogRecovered(logger, service);
            }

            try
            {
                await _wake.WaitAsync(done ? Timeout.InfiniteTimeSpan : retry, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            retry = done ? FirstRetry : retry * 2 < LongestRetry ? retry * 2 : LongestRetry;
        }
    }

    private async Task EnqueueAllAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        foreach (var partyId in await ListAsync(scope.ServiceProvider, cancellationToken))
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
    /// without an answer the rest is not tried, because the service is probably away. False when some are left.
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
                await using var scope = scopes.CreateAsyncScope();
                sent = await SendAsync(scope.ServiceProvider, partyId, cancellationToken);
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

    /// <summary>For the log: the service has answered with something else than a success.</summary>
    protected void Refused(Guid partyId, int status) => LogRefused(logger, ProblemLevel(), service, status, partyId);

    private LogLevel ProblemLevel()
    {
        var level = _warned ? LogLevel.Debug : LogLevel.Warning;
        _warned = true;
        return level;
    }

    // Rule 6: IDs of parties, never of lists.
    [LoggerMessage(EventId = 30, Message = "{Service} answered {Status} to a change of party {PartyId}; repeated until it takes it")]
    private static partial void LogRefused(ILogger logger, LogLevel level, string service, int status, Guid partyId);

    [LoggerMessage(EventId = 31, Message = "{Service} cannot be told about changes of parties; repeated until it can")]
    private static partial void LogFailed(ILogger logger, LogLevel level, string service, Exception exception);

    [LoggerMessage(EventId = 32, Level = LogLevel.Information, Message = "{Service} knows all parties again")]
    private static partial void LogRecovered(ILogger logger, string service);
}
