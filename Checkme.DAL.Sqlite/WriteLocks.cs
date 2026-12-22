namespace Checkme.DAL.Sqlite;

/// <summary>Write locks per list id (api-v2.md rule 8). Register as a singleton.</summary>
public sealed class ListWriteLocks : WriteLocks;

/// <summary>Write locks per store id (stores-v2.md rule 1). Register as a singleton.</summary>
public sealed class StoreWriteLocks : WriteLocks;

/// <summary>
/// One async lock per document id so writers to the same document run one after another in arrival order.
/// Entries are dropped when no writer holds or waits for them.
/// </summary>
public abstract class WriteLocks
{
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Lock _gate = new();

    /// <summary>Number of documents with a writer holding or waiting for the lock.</summary>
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

    /// <summary>Waits for the document's lock; dispose the result to release it.</summary>
    public async Task<IDisposable> AcquireAsync(Guid id, CancellationToken cancellationToken)
    {
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out entry!))
            {
                entry = new Entry();
                _entries.Add(id, entry);
            }

            entry.RefCount++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Leave(id, entry);
            throw;
        }

        return new Releaser(this, id, entry);
    }

    private void Leave(Guid id, Entry entry)
    {
        lock (_gate)
        {
            if (--entry.RefCount == 0)
            {
                _entries.Remove(id);
            }
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int RefCount { get; set; }
    }

    private sealed class Releaser(WriteLocks owner, Guid id, Entry entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                entry.Semaphore.Release();
                owner.Leave(id, entry);
            }
        }
    }
}
