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
    public async Task<bool> EraseAsync(
        IReadOnlyCollection<Guid> lists, IReadOnlyCollection<Guid> stores, CancellationToken cancellationToken = default)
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

        return await EmptyWriteAheadLogAsync(cancellationToken) && all;
    }

    /// <summary>
    /// The write-ahead log still has the pages as they were (<see cref="SecureDelete"/> only sees to the database file), and
    /// would keep them until it happens to be written over. False when somebody is reading right now.
    /// </summary>
    private async Task<bool> EmptyWriteAheadLogAsync(CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            return await command.ExecuteScalarAsync(cancellationToken) is 0L; // the first column says "busy"
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
