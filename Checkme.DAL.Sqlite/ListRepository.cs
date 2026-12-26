using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Checkme.DAL.Sqlite.Rows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// SQLite implementation of <see cref="IListRepository"/>. A write takes the list's lock from
/// <see cref="ListWriteLocks"/> (writers to one list are serialised in this process) and runs in one
/// <c>BEGIN IMMEDIATE</c> transaction (writers in other processes wait for SQLite's write lock).
/// The list version is a concurrency token, so a write based on a stale read fails rather than
/// overwriting. A write that adds changes also deletes the list's changes older than the last
/// <see cref="ChangeLogOptions.MaxChangesPerList"/> in the same transaction (api-v2.md rule 9). The files of pictures
/// that no item uses any more are deleted right after it.
/// </summary>
public sealed class ListRepository(
    CheckmeDbContext db,
    PictureRepository pictures,
    ListWriteLocks locks,
    TimeProvider clock,
    IOptions<ChangeLogOptions> changeLog) : IListRepository
{
    private const int SqliteConstraint = 19;

    public async Task<bool> CreateAsync(Guid listId, CancellationToken cancellationToken = default)
    {
        db.Lists.Add(new ListRow { Id = listId, Version = 0, CreatedAt = clock.GetUtcNow() });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraint })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<List?> GetAsync(Guid listId, CancellationToken cancellationToken = default)
    {
        var list = await db.Lists.AsNoTracking().SingleOrDefaultAsync(l => l.Id == listId, cancellationToken);
        if (list is null)
        {
            return null;
        }

        var items = await db.Items.AsNoTracking()
            .Where(i => i.ListId == listId)
            .OrderBy(i => i.Position)
            .ToListAsync(cancellationToken);
        return new List(list.Id, list.Version, items.Select(ToItem), []);
    }

    public async Task<ApplyResult?> ApplyAsync(Guid listId, IReadOnlyList<Op> ops, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ops);

        using var writeLock = await locks.AcquireAsync(listId, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var listRow = await db.Lists.SingleOrDefaultAsync(l => l.Id == listId, cancellationToken);
        if (listRow is null)
        {
            return null;
        }

        var itemRows = await db.Items
            .Where(i => i.ListId == listId)
            .OrderBy(i => i.Position)
            .ToListAsync(cancellationToken);

        // Rule 2 needs the stored results of this batch's opIds only, not the whole history.
        var opIds = ops.Where(o => o is not null).Select(o => o.OpId).Distinct().ToList();
        var appliedRows = await db.AppliedOps.AsNoTracking()
            .Where(a => a.ListId == listId && opIds.Contains(a.OpId))
            .ToListAsync(cancellationToken);

        var pictureRows = await db.Pictures.Where(p => p.ListId == listId).ToListAsync(cancellationToken);
        var list = new List(
            listId, listRow.Version, itemRows.Select(ToItem), appliedRows.Select(ToOpResult), pictureRows.Select(p => p.Id));
        var at = clock.GetUtcNow();

        // Throws ArgumentException for a malformed batch; the transaction is rolled back on dispose.
        var result = ListOps.Apply(list, ops, at);

        if (result.Changes.Count > 0)
        {
            SaveItems(listId, list, itemRows);
            PictureRepository.MarkUsed(pictureRows, list, result.Changes, at);
            db.Changes.AddRange(result.Changes.Select(c => ToChangeRow(listId, c)));
            listRow.Version = result.Version;
        }

        db.AppliedOps.AddRange(result.RecordedOps.Select(r => new AppliedOpRow
        {
            ListId = listId,
            OpId = r.OpId,
            Status = r.Status,
            ItemId = r.ItemId,
            Reason = r.Reason,
            AppliedAt = at,
        }));

        await db.SaveChangesAsync(cancellationToken);
        if (result.Changes.Count > 0)
        {
            await TrimChangesAsync(listId, result.Version, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        if (pictureRows.Count > 0)
        {
            // The batch is stored, so the caller going away must not stop this.
            await pictures.DeleteExpiredAsync(listId, CancellationToken.None);
        }

        return result;
    }

    public async Task<ChangesSince?> GetChangesAsync(Guid listId, int since, CancellationToken cancellationToken = default)
    {
        var version = await db.Lists.AsNoTracking()
            .Where(l => l.Id == listId)
            .Select(l => (int?)l.Version)
            .SingleOrDefaultAsync(cancellationToken);
        if (version is null)
        {
            return null;
        }

        // The oldest kept change decides what the log can still answer. With no change at all the list is
        // at version 0 (every write keeps at least its latest change), so every since is answerable.
        var oldest = await db.Changes.AsNoTracking()
            .Where(c => c.ListId == listId)
            .MinAsync(c => (int?)c.Version, cancellationToken);
        var oldestSince = oldest is { } o ? o - 1 : version.Value;
        if (since < oldestSince)
        {
            return new ChangesSince(version.Value, [], oldestSince, SinceTooOld: true);
        }

        var rows = await db.Changes.AsNoTracking()
            .Where(c => c.ListId == listId && c.Version > since)
            .OrderBy(c => c.Version)
            .ToListAsync(cancellationToken);
        return new ChangesSince(version.Value, rows.Select(r => ToChange(listId, r)).ToList(), oldestSince, SinceTooOld: false);
    }

    /// <summary>Deletes the list's changes older than the last <see cref="ChangeLogOptions.MaxChangesPerList"/>.</summary>
    private async Task TrimChangesAsync(Guid listId, int version, CancellationToken cancellationToken)
    {
        // Keep versions keepFrom..version; versions start at 1, so nothing is due before the log is full.
        var keepFrom = version - changeLog.Value.MaxChangesPerList + 1;
        if (keepFrom > 1)
        {
            await db.Changes
                .Where(c => c.ListId == listId && c.Version < keepFrom)
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    /// <summary>Writes the domain list's items back: changed rows are updated, new items appended.</summary>
    private void SaveItems(Guid listId, List list, IReadOnlyList<ItemRow> itemRows)
    {
        var rowsById = itemRows.ToDictionary(r => r.Id);
        var nextPosition = itemRows.Count == 0 ? 0 : itemRows[^1].Position + 1;
        foreach (var item in list.AllItems)
        {
            if (!rowsById.TryGetValue(item.Id, out var row))
            {
                row = new ItemRow { ListId = listId, Id = item.Id, Position = nextPosition++ };
                db.Items.Add(row);
            }

            // Unchanged values leave the row unmodified; EF only updates what differs.
            row.Name = item.Name;
            row.State = item.State;
            row.Quantity = item.Quantity;
            row.Unit = item.Unit;
            row.Barcode = item.Barcode;
            row.Picture = item.Picture;
            row.UpdatedAt = item.UpdatedAt;
            row.Removed = item.Removed;
        }
    }

    private static Item ToItem(ItemRow r) => new(r.Id, r.Name, r.State, r.Quantity, r.Unit, r.UpdatedAt, r.Removed, r.Barcode, r.Picture);

    private static OpResult ToOpResult(AppliedOpRow r) => new(r.OpId, r.Status, r.ItemId, r.Reason);

    private static ChangeRow ToChangeRow(Guid listId, Change c) => new()
    {
        ListId = listId,
        Version = c.Version,
        Kind = c.Kind,
        At = c.At,
        ItemId = c.Item.Id,
        ItemName = c.Item.Name,
        ItemState = c.Item.State,
        ItemQuantity = c.Item.Quantity,
        ItemUnit = c.Item.Unit,
        ItemBarcode = c.Item.Barcode,
        ItemPicture = c.Item.Picture,
        ItemUpdatedAt = c.Item.UpdatedAt,
        ItemRemoved = c.Item.Removed,
    };

    private static Change ToChange(Guid listId, ChangeRow r) => new(
        Change.IdFor(listId, r.Version),
        r.Version,
        r.Kind,
        new Item(r.ItemId, r.ItemName, r.ItemState, r.ItemQuantity, r.ItemUnit, r.ItemUpdatedAt, r.ItemRemoved, r.ItemBarcode, r.ItemPicture),
        r.At);
}
