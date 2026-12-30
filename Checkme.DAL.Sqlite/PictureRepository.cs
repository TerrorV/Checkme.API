using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Checkme.DAL.Sqlite.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// SQLite rows and <see cref="PictureFiles"/>. The row is written before its file and deleted after it, so whatever
/// breaks off in between leaves a row, never a file nobody knows of. Such a row has a <see cref="PictureRow.DeleteAfter"/>
/// and is cleaned up like any picture no item uses. Writers to one list are serialised by <see cref="ListWriteLocks"/>.
/// </summary>
public sealed partial class PictureRepository(
    CheckmeDbContext db,
    PictureFiles files,
    ListWriteLocks locks,
    TimeProvider clock,
    IOptions<PictureOptions> options,
    ILogger<PictureRepository> logger) : IPictureRepository
{
    /// <summary>api-v2.md rule 12: how long an uploaded picture waits for the op that gives it to an item.</summary>
    public static readonly TimeSpan WaitForItem = TimeSpan.FromHours(24);

    public async Task<StorePictureResult> StoreAsync(
        Guid listId, Guid pictureId, PictureType type, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        using var writeLock = await locks.AcquireAsync(listId, cancellationToken);
        if (!await db.Lists.AnyAsync(l => l.Id == listId, cancellationToken))
        {
            return StorePictureResult.UnknownList;
        }

        // First, so that a picture whose time is up neither counts nor is taken for a stored one.
        await DeleteExpiredAsync(listId, cancellationToken);
        var deleteAfter = clock.GetUtcNow() + WaitForItem;

        var row = await db.Pictures.SingleOrDefaultAsync(p => p.ListId == listId && p.Id == pictureId, cancellationToken);
        if (row?.DeleteAfter is not null)
        {
            row.DeleteAfter = deleteAfter; // saved below, when this is the same picture again
        }

        if (row is not null && await files.ReadAsync(row.File, row.Size, cancellationToken) is { } stored)
        {
            if (!content.Span.SequenceEqual(stored))
            {
                return StorePictureResult.IdTaken;
            }

            await db.SaveChangesAsync(cancellationToken);
            return StorePictureResult.AlreadyStored;
        }

        var others = await db.Pictures
            .Where(p => p.ListId == listId && p.Id != pictureId)
            .SumAsync(p => p.Size, cancellationToken);
        if (others + content.Length > options.Value.MaxBytesPerList)
        {
            return StorePictureResult.Full;
        }

        // A row without its file (cut off, or lost in a restore) gets it back; an item may be using it.
        if (row is null)
        {
            row = new PictureRow { ListId = listId, Id = pictureId, File = Guid.NewGuid(), DeleteAfter = deleteAfter };
            db.Pictures.Add(row);
        }

        row.Type = type;
        row.Size = content.Length;
        await db.SaveChangesAsync(cancellationToken);
        await files.WriteAsync(row.File, content, cancellationToken);
        return StorePictureResult.Stored;
    }

    public async Task<Picture?> GetAsync(Guid listId, Guid pictureId, CancellationToken cancellationToken = default)
    {
        var row = await db.Pictures.AsNoTracking()
            .SingleOrDefaultAsync(p => p.ListId == listId && p.Id == pictureId, cancellationToken);
        return row is not null && await files.ReadAsync(row.File, row.Size, cancellationToken) is { } content
            ? new Picture(row.Type, content)
            : null;
    }

    public async Task<long> GetSizeAsync(
        IReadOnlyCollection<Guid> lists, Guid? exceptList, Guid? exceptId, CancellationToken cancellationToken = default)
    {
        var counted = db.Pictures.Where(p => lists.Contains(p.ListId) && !(p.ListId == exceptList && p.Id == exceptId));
        var used = await counted.Where(p => p.DeleteAfter == null).SumAsync(p => p.Size, cancellationToken);

        // SQLite has no order for DateTimeOffset, so the times are compared here. Few rows have one.
        var now = clock.GetUtcNow();
        var waiting = await counted
            .Where(p => p.DeleteAfter != null)
            .Select(p => new { p.DeleteAfter, p.Size })
            .ToListAsync(cancellationToken);
        return used + waiting.Where(p => p.DeleteAfter > now).Sum(p => p.Size);
    }

    public Task DeleteExpiredAsync(CancellationToken cancellationToken = default) =>
        DeleteExpiredAsync(listId: null, cancellationToken);

    /// <summary>
    /// Deletes the pictures whose time is up, in one list or in all. The caller holds the list's lock. A file that
    /// cannot be deleted now keeps its row and is tried again the next time.
    /// </summary>
    internal async Task DeleteExpiredAsync(Guid? listId, CancellationToken cancellationToken)
    {
        // SQLite has no order for DateTimeOffset, so the times are compared here. Few rows have one.
        var now = clock.GetUtcNow();
        var waiting = await db.Pictures
            .Where(p => p.DeleteAfter != null && (listId == null || p.ListId == listId))
            .ToListAsync(cancellationToken);
        foreach (var row in waiting.Where(p => p.DeleteAfter <= now))
        {
            if (files.TryDelete(row.File))
            {
                db.Pictures.Remove(row);
            }
            else
            {
                LogNotDeleted(logger, row.File);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Notes which of the list's pictures its items use after <paramref name="changes"/>: those are kept, one that was in
    /// use and is not any more is due at once, and one that still waits for its item goes on waiting. The caller saves.
    /// </summary>
    internal static void MarkUsed(IEnumerable<PictureRow> rows, List list, IEnumerable<Change> changes, DateTimeOffset at)
    {
        var used = list.LiveItems.Select(i => i.Picture).OfType<Guid>().ToHashSet();
        var usedMeanwhile = changes.Select(c => c.Item.Picture).OfType<Guid>().ToHashSet();
        foreach (var row in rows)
        {
            row.DeleteAfter = used.Contains(row.Id) ? null
                : usedMeanwhile.Contains(row.Id) ? at
                : row.DeleteAfter ?? at;
        }
    }

    [LoggerMessage(EventId = 1, EventName = "PictureNotDeleted", Level = LogLevel.Warning,
        Message = "The picture file {File} could not be deleted; it is tried again with the next change of its list and at the next start")]
    private static partial void LogNotDeleted(ILogger logger, Guid file);
}
