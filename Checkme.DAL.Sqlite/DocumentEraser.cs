using Checkme.DAL.Abstract;
using Microsoft.EntityFrameworkCore;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// SQLite rows and <see cref="PictureFiles"/>. Each document goes by itself, under its write lock: first its files, then its
/// row, and with that everything that refers to it. Whatever breaks off in between leaves rows that say what is still to do.
/// </summary>
public sealed class DocumentEraser(CheckmeDbContext db, PictureFiles files, ListWriteLocks listLocks, StoreWriteLocks storeLocks)
    : IDocumentEraser
{
    private const int CheckpointAttempts = 20;
    private static readonly TimeSpan CheckpointRetry = TimeSpan.FromMilliseconds(50);

    public async Task<bool> EraseAsync(
        IReadOnlyCollection<Guid> lists, IReadOnlyCollection<Guid> stores, bool more = false, CancellationToken cancellationToken = default)
    {
        var all = true;
        foreach (var listId in lists)
        {
            using var writeLock = await listLocks.AcquireAsync(listId, cancellationToken);
            var pictures = await db.Pictures.Where(p => p.ListId == listId).Select(p => p.File).ToListAsync(cancellationToken);
            if (pictures.Count(files.TryDelete) == pictures.Count)
            {
                await db.Lists.Where(l => l.Id == listId).ExecuteDeleteAsync(cancellationToken);
            }
            else
            {
                all = false;
            }
        }

        foreach (var storeId in stores)
        {
            using var writeLock = await storeLocks.AcquireAsync(storeId, cancellationToken);
            await db.Stores.Where(s => s.Id == storeId).ExecuteDeleteAsync(cancellationToken);
        }

        return (more || await RemoveTracesAsync(cancellationToken)) && all;
    }

    /// <summary>
    /// What is left of names that no row has any more. <see cref="SecureDelete"/> overwrites deleted rows, but when SQLite
    /// moves rows between pages it leaves their old bytes in the unused part of a page that stays. <c>VACUUM</c> writes the
    /// whole file anew from the rows there are; writers wait for it, readers do not. After that the write-ahead log still
    /// has the pages as they were, and would keep them until it happens to be written over. False when somebody is reading
    /// all the time. Always done, also when this call found nothing to delete: an earlier one may have got no further.
    /// </summary>
    private async Task<bool> RemoveTracesAsync(CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "VACUUM";
            await command.ExecuteNonQueryAsync(cancellationToken);

            // Most reads are over in a moment, and coming back later means another VACUUM.
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            for (var attempt = 1; ; attempt++)
            {
                if (await command.ExecuteScalarAsync(cancellationToken) is 0L) // the first column says "busy"
                {
                    return true;
                }

                if (attempt == CheckpointAttempts)
                {
                    return false;
                }

                await Task.Delay(CheckpointRetry, cancellationToken);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
