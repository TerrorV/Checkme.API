using Checkme.Accounts;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// Makes the names of deleted parties and accounts unreadable in the files of the accounts database (accounts-v1.md, "Deleted
/// means"). Nobody waits for it. What it could not do, because somebody was reading all the time or the disk was full, is
/// tried again; what is to do is in the database, so a restart forgets nothing.
/// </summary>
internal sealed partial class TraceRemover(IServiceScopeFactory scopes, ILogger<TraceRemover> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(1);

    private readonly WakeSignal _wake = new();

    /// <summary>
    /// The deletion after which the file was written anew, while the log still has to be emptied: only that is tried again
    /// then. Writing the file anew each time would make the log longer by the whole database, for as long as somebody reads.
    /// </summary>
    private long? _rewritten;

    /// <summary>Something was deleted. Returns at once; call after the commit.</summary>
    public void Wake() => _wake.Set();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retry = FirstRetry;
        var warned = false;
        while (true)
        {
            var done = false;
            Exception? problem = null;
            try
            {
                done = await RemoveAsync(stoppingToken);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                problem = exception;
            }

            if (!done)
            {
                // One warning is enough until it has worked.
                LogNotYet(logger, warned ? LogLevel.Debug : LogLevel.Warning, problem);
            }

            warned = !done;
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

    /// <summary>True when no trace is left, but of what is deleted meanwhile; that wakes this again.</summary>
    private async Task<bool> RemoveAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<TraceStore>();
        if (await store.FindLastAsync(cancellationToken) is not { } last)
        {
            return true;
        }

        if (_rewritten != last)
        {
            await store.RewriteFileAsync(cancellationToken);
            _rewritten = last;
        }

        if (!await store.TryEmptyLogAsync(cancellationToken))
        {
            return false;
        }

        await store.ConfirmAsync(last, cancellationToken);
        LogRemoved(logger);
        return true;
    }

    [LoggerMessage(EventId = 36, Level = LogLevel.Information, Message = "Nothing of what was deleted is left in the files of the accounts database")]
    private static partial void LogRemoved(ILogger logger);

    [LoggerMessage(EventId = 37, Message = "Names of what was deleted may still be in the files of the accounts database: they are in use or cannot be written; repeated until it works")]
    private static partial void LogNotYet(ILogger logger, LogLevel level, Exception? exception);
}
