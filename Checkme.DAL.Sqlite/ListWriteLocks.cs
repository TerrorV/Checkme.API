namespace Checkme.DAL.Sqlite;

/// <summary>
/// One async lock per list id so writers to the same list run one after another in arrival order
/// (rule 8). Entries are dropped when no writer holds or waits for them. Register as a singleton.
/// </summary>
public sealed class ListWriteLocks
{
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Lock _gate = new();

    /// <summary>Number of lists with a writer holding or waiting for the lock.</summary>
    public int ActiveCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Waits for the list's lock; dispose the result to release it.</summary>
    public async Task<IDisposable> AcquireAsync(Guid listId, CancellationToken cancellationToken)
    {
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(listId, out entry!))
            {
                entry = new Entry();
                _entries.Add(listId, entry);
            }

            entry.RefCount++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Leave(listId, entry);
            throw;
        }

        return new Releaser(this, listId, entry);
    }

    private void Leave(Guid listId, Entry entry)
    {
        lock (_gate)
        {
            if (--entry.RefCount == 0)
            {
                _entries.Remove(listId);
            }
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int RefCount { get; set; }
    }

    private sealed class Releaser(ListWriteLocks owner, Guid listId, Entry entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                entry.Semaphore.Release();
                owner.Leave(listId, entry);
            }
        }
    }
}
