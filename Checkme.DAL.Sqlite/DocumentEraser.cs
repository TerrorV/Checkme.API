using Checkme.DAL.Abstract;
using Checkme.Sqlite;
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
    /// False when somebody is reading all the time. Always done, also when this call found nothing to delete: an earlier one
    /// may have got no further.
    /// </summary>
    private async Task<bool> RemoveTracesAsync(CancellationToken cancellationToken)
    {
        await db.Database.RewriteFileAsync(cancellationToken);
        return await db.Database.TryEmptyLogAsync(cancellationToken);
    }
}
