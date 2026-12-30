using System.Net;
using System.Text.Json;
using Checkme.Accounts;
using Yarp.ReverseProxy;

namespace Checkme.Gateway.Accounts.Exports;

/// <summary>About how large an export gets.</summary>
internal sealed record ExportSize(int Lists, int Stores, int Pictures, long Bytes);

/// <summary>
/// Makes the exports of parties, one after the other, and deletes their files (accounts-v1.md, "Your data"). What there is to
/// do is read from the database each time, so nothing is lost when the gateway stops: an export that was being made is
/// begun again, and a file without a row in the database goes.
/// </summary>
internal sealed partial class PartyExporter(
    AccountsSettings settings, IServiceScopeFactory scopes, PartyCalls calls, IProxyStateLookup proxy, ExportFiles files, TimeProvider clock, ILogger<PartyExporter> logger)
    : BackgroundService
{
    /// <summary>How often to look by itself, for exports whose time is over and those another gateway has begun.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>One that hangs must not hold up all others for good. 50 GB of pictures take about three hours, at Checkme.API's usual 300 calls a minute.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromHours(8);

    /// <summary>With the waits between them, about seven seconds.</summary>
    private const int Attempts = 4;

    /// <summary>
    /// Checkme.API counts calls by address and believes the gateway about it. One of its own, which no client can have (RFC 5737), so
    /// that an export uses up neither the calls of a person nor those of InventoryService.
    /// </summary>
    private const string OwnAddress = "192.0.2.1";

    private readonly HttpClient _client = ServiceAddress.CreateClient(TimeSpan.FromSeconds(100));
    private readonly WakeSignal _waiting = new();
    private readonly WakeSignal _changed = new();
    private readonly Lock _lock = new();
    private Making? _making;

    /// <summary>There may be an export to make. Returns at once, like <see cref="Stop"/>; call both after the commit.</summary>
    public void Begin()
    {
        _waiting.Set();
        _changed.Set(); // the file of the one it replaces
    }

    /// <summary>The export of the party was deleted, alone or with the party.</summary>
    public void Stop(Guid partyId)
    {
        lock (_lock)
        {
            if (_making?.PartyId == partyId)
            {
                _making.Stopped = true;
                _making.Cancellation.Cancel();
            }
        }

        _changed.Set();
    }

    /// <summary>About how large the export of the party would be now. Null when there is no such party.</summary>
    /// <param name="address">Of the one who asks and waits for it: the calls to Checkme.API count as theirs.</param>
    /// <exception cref="ServiceUnavailableException">A service does not answer, or not now.</exception>
    public async Task<ExportSize?> MeasureAsync(Guid partyId, IPAddress? address, CancellationToken cancellationToken)
    {
        calls.Begin(partyId);
        try
        {
            if (await WithStoreAsync(store => store.ReadPartyAsync(partyId, cancellationToken)) is not { } party)
            {
                return null;
            }

            await using var measure = new ExportMeasure();
            await ExportWriter.WriteAsync(Reader(partyId, address?.ToString(), attempts: 1), party, measure, files, clock.GetUtcNow(), cancellationToken);
            var open = party.Documents.Where(document => !document.Ended).ToLookup(document => document.Kind);
            return new ExportSize(open[DocumentKind.List].Count(), open[DocumentKind.Store].Count(), measure.Pictures, measure.Bytes);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            // It broke off in the middle of an answer.
            throw new ServiceUnavailableException("A service did not finish its answer", cause: exception);
        }
        finally
        {
            calls.End(partyId);
        }
    }

    public override void Dispose()
    {
        _client.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var held = await LockAsync(stoppingToken);
            await Task.WhenAll(
                RepeatAsync(_waiting, MakeWaitingAsync, stoppingToken),
                RepeatAsync(_changed, DeleteUnwantedAsync, stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Waits until no other gateway works on these files.</summary>
    private async Task<IDisposable> LockAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                if (files.TryLock() is { } held)
                {
                    files.DeleteUnfinished();
                    return held;
                }

                LogLocked(logger);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LogProblem(logger, exception);
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    private async Task RepeatAsync(WakeSignal signal, Func<CancellationToken, Task> work, CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await work(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                LogProblem(logger, exception);
            }

            await signal.WaitAsync(Interval, stoppingToken);
        }
    }

    private async Task MakeWaitingAsync(CancellationToken stoppingToken)
    {
        while (await WithStoreAsync(store => store.NextAsync(stoppingToken)) is { } export)
        {
            await MakeAsync(export, stoppingToken);
        }
    }

    private async Task MakeAsync(WaitingExport export, CancellationToken stoppingToken)
    {
        using var making = new Making(export.PartyId, CancellationTokenSource.CreateLinkedTokenSource(stoppingToken));
        lock (_lock)
        {
            _making = making;
        }

        // From here on the party's inventory is not deleted until this has ended, and a deletion before is seen below: a
        // late call would make InventoryService begin a new inventory for a party that is gone.
        calls.Begin(export.PartyId);
        long? bytes = null;
        try
        {
            making.Cancellation.CancelAfter(Longest);
            bytes = await WriteAsync(export, making.Cancellation.Token);
            if (bytes is null)
            {
                return; // not wanted any more
            }

            files.Finish(export.Id);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            files.Delete(export.Id);
            if (making.Stopped)
            {
                return; // if one is waiting again by now, it is the next
            }

            bytes = null;
            LogFailed(logger, export.PartyId, exception);
        }
        finally
        {
            calls.End(export.PartyId);
            lock (_lock)
            {
                _making = null;
            }
        }

        if (!await WithStoreAsync(store => store.FinishAsync(export.Id, bytes, stoppingToken)))
        {
            files.Delete(export.Id);
        }
        else if (bytes is not null)
        {
            LogReady(logger, export.PartyId, bytes.Value);
        }
    }

    /// <summary>The size of the file; null when the export was deleted before this began.</summary>
    private async Task<long?> WriteAsync(WaitingExport export, CancellationToken cancellationToken)
    {
        if (!await WithStoreAsync(store => store.IsWaitingAsync(export.Id, cancellationToken))
            || await WithStoreAsync(store => store.ReadPartyAsync(export.PartyId, cancellationToken)) is not { } party)
        {
            return null;
        }

        files.EnsureSpace();
        await using var file = files.Create(export.Id);
        await ExportWriter.WriteAsync(Reader(export.PartyId, OwnAddress, Attempts), party, file, files, clock.GetUtcNow(), cancellationToken);
        await file.FlushAsync(cancellationToken);
        return file.Length;
    }

    private async Task DeleteUnwantedAsync(CancellationToken stoppingToken)
    {
        // The files first: each had its row before it was made, so one without a row now is not wanted any more.
        var found = files.List();
        var wanted = await WithStoreAsync(store => store.DeleteExpiredAsync(stoppingToken));
        foreach (var exportId in found.Where(id => !wanted.ContainsKey(id)))
        {
            files.Delete(exportId);
        }

        // After a restored database, for example.
        foreach (var (exportId, _) in wanted.Where(export => export.Value == ExportStatus.Ready && !files.HasFinished(export.Key)))
        {
            await WithStoreAsync(async store =>
            {
                await store.ForgetAsync(exportId, stoppingToken);
                return true;
            });
        }
    }

    private PartyReader Reader(Guid partyId, string? onBehalfOf, int attempts) => new(
        _client,
        ServiceAddress.Of(proxy, ServiceAddress.Checkme),
        settings.InventoryApiKey is null ? null : ServiceAddress.Of(proxy, ServiceAddress.Inventory),
        settings.InventoryApiKey, partyId, onBehalfOf, attempts);

    private async Task<T> WithStoreAsync<T>(Func<ExportStore, Task<T>> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ExportStore>());
    }

    // Rule 6: IDs of parties, never of lists.
    [LoggerMessage(EventId = 40, Level = LogLevel.Information, Message = "The export of party {PartyId} is ready ({Bytes} bytes)")]
    private static partial void LogReady(ILogger logger, Guid partyId, long bytes);

    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "The export of party {PartyId} failed")]
    private static partial void LogFailed(ILogger logger, Guid partyId, Exception exception);

    [LoggerMessage(EventId = 42, Level = LogLevel.Warning, Message = "Exports cannot be made or deleted now; tried again")]
    private static partial void LogProblem(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 43, Level = LogLevel.Information, Message = "Another gateway makes the exports")]
    private static partial void LogLocked(ILogger logger);

    /// <summary>The export that is being made.</summary>
    private sealed class Making(Guid partyId, CancellationTokenSource cancellation) : IDisposable
    {
        public Guid PartyId { get; } = partyId;

        public CancellationTokenSource Cancellation { get; } = cancellation;

        /// <summary>By <see cref="Stop"/>, and not because something went wrong.</summary>
        public bool Stopped { get; set; }

        public void Dispose() => Cancellation.Dispose();
    }
}
