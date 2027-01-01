using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Checkme.DAL.Sqlite.Rows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// SQLite implementation of <see cref="IStoreRepository"/>. Writes work as in <see cref="ListRepository"/>: the store's
/// lock from <see cref="StoreWriteLocks"/>, then one <c>BEGIN IMMEDIATE</c> transaction, with the version as a
/// concurrency token.
/// </summary>
public sealed class StoreRepository(CheckmeDbContext db, StoreWriteLocks locks, TimeProvider clock) : IStoreRepository
{
    private const int SqliteConstraint = 19;

    public async Task<bool> CreateAsync(Guid storeId, string name, CancellationToken cancellationToken = default)
    {
        db.Stores.Add(new StoreRow { Id = storeId, Version = 0, Name = name, CreatedAt = clock.GetUtcNow() });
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

    public Task<int?> GetVersionAsync(Guid storeId, CancellationToken cancellationToken = default) =>
        db.Stores.AsNoTracking()
            .Where(s => s.Id == storeId)
            .Select(s => (int?)s.Version)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<Store?> GetAsync(Guid storeId, CancellationToken cancellationToken = default)
    {
        // Clients keep what they read under its version (ETag), so all tables are read from one snapshot. A deferred
        // transaction takes no write lock; EF Core's own BeginTransaction would be BEGIN IMMEDIATE.
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = (SqliteConnection)db.Database.GetDbConnection();
            await using var snapshot = connection.BeginTransaction(deferred: true);
            await using var transaction = await db.Database.UseTransactionAsync(snapshot, cancellationToken);

            var store = await db.Stores.AsNoTracking().SingleOrDefaultAsync(s => s.Id == storeId, cancellationToken);
            if (store is null)
            {
                return null;
            }

            var sections = await SectionsOf(storeId).AsNoTracking().ToListAsync(cancellationToken);
            var placements = await PlacementsOf(storeId).AsNoTracking().ToListAsync(cancellationToken);
            return ToStore(store, sections, placements, []);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public async Task<StoreApplyResult?> ApplyAsync(
        Guid storeId, IReadOnlyList<StoreOp> ops, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ops);

        using var writeLock = await locks.AcquireAsync(storeId, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var storeRow = await db.Stores.SingleOrDefaultAsync(s => s.Id == storeId, cancellationToken);
        if (storeRow is null)
        {
            return null;
        }

        var sectionRows = await SectionsOf(storeId).ToListAsync(cancellationToken);
        var placementRows = await PlacementsOf(storeId).ToListAsync(cancellationToken);

        // Rule 1 needs the stored results of this batch's opIds only, not the whole history.
        var opIds = ops.Where(o => o is not null).Select(o => o.OpId).Distinct().ToList();
        var appliedRows = await db.StoreAppliedOps.AsNoTracking()
            .Where(a => a.StoreId == storeId && opIds.Contains(a.OpId))
            .ToListAsync(cancellationToken);

        var store = ToStore(storeRow, sectionRows, placementRows, appliedRows);

        // Throws ArgumentException for a malformed batch; the transaction is rolled back on dispose.
        var result = StoreOps.Apply(store, ops);

        if (result.Version != storeRow.Version)
        {
            storeRow.Version = result.Version;
            storeRow.Name = store.Name;
            storeRow.MapColumns = store.Map?.Columns;
            storeRow.MapRows = store.Map?.Rows;
            storeRow.EntranceX = store.Map?.Entrance?.X;
            storeRow.EntranceY = store.Map?.Entrance?.Y;
            SaveSections(store, sectionRows);
            SavePlacements(store, placementRows);
        }

        var at = clock.GetUtcNow();
        db.StoreAppliedOps.AddRange(result.RecordedOps.Select(r => new StoreAppliedOpRow
        {
            StoreId = storeId,
            OpId = r.OpId,
            Status = r.Status,
            Reason = r.Reason,
            AppliedAt = at,
        }));

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return result;
    }

    private IQueryable<SectionRow> SectionsOf(Guid storeId) =>
        db.Sections.Where(s => s.StoreId == storeId).OrderBy(s => s.Position);

    private IQueryable<PlacementRow> PlacementsOf(Guid storeId) =>
        db.Placements.Where(p => p.StoreId == storeId).OrderBy(p => p.Name);

    /// <summary>Writes the sections back in walking order. A section that is gone keeps its row, marked removed.</summary>
    private void SaveSections(Store store, IReadOnlyList<SectionRow> sectionRows)
    {
        var rowsById = sectionRows.ToDictionary(r => r.Id);
        for (var position = 0; position < store.Sections.Count; position++)
        {
            var section = store.Sections[position];
            var row = RowFor(section.Id);

            // Unchanged values leave the row unmodified; EF only updates what differs.
            row.Name = section.Name;
            row.Position = position;
            SetBox(row, section.Box);
            row.Aisle = section.Aisle;
        }

        foreach (var id in store.RemovedSectionIds)
        {
            var row = RowFor(id);
            row.Removed = true;
            SetBox(row, null);
            row.Aisle = null;
        }

        static void SetBox(SectionRow row, Box? box)
        {
            row.BoxX = box?.X;
            row.BoxY = box?.Y;
            row.BoxWidth = box?.Width;
            row.BoxHeight = box?.Height;
        }

        // A section added and removed in the same batch gets a row too: its id must stay used.
        SectionRow RowFor(Guid id)
        {
            if (!rowsById.TryGetValue(id, out var row))
            {
                row = new SectionRow { StoreId = store.Id, Id = id };
                rowsById.Add(id, row);
                db.Sections.Add(row);
            }

            return row;
        }
    }

    /// <summary>Writes the placements back. One whose name changed case is a new row in place of the old one.</summary>
    private void SavePlacements(Store store, IReadOnlyList<PlacementRow> placementRows)
    {
        var rowsByName = placementRows.ToDictionary(r => r.Name, StringComparer.Ordinal);
        foreach (var placement in store.Placements)
        {
            if (!rowsByName.Remove(placement.Name, out var row))
            {
                row = new PlacementRow { StoreId = store.Id, Name = placement.Name };
                db.Placements.Add(row);
            }

            row.Barcode = placement.Barcode;
            row.SectionId = placement.SectionId;
        }

        db.Placements.RemoveRange(rowsByName.Values);
    }

    private static Store ToStore(
        StoreRow store,
        IReadOnlyList<SectionRow> sections,
        IEnumerable<PlacementRow> placements,
        IEnumerable<StoreAppliedOpRow> appliedOps) =>
        new(
            store.Id,
            store.Version,
            store.Name,
            sections.Where(s => !s.Removed).Select(s => new Section(s.Id, s.Name, BoxOf(s), s.Aisle)),
            sections.Where(s => s.Removed).Select(s => s.Id),
            placements.Select(p => new Placement(p.Name, p.Barcode, p.SectionId)),
            appliedOps.Select(a => new StoreOpResult(a.OpId, a.Status, a.Reason)),
            MapOf(store));

    private static StoreMap? MapOf(StoreRow row) =>
        row is { MapColumns: { } columns, MapRows: { } rows }
            ? new StoreMap(columns, rows, row is { EntranceX: { } x, EntranceY: { } y } ? new Cell(x, y) : null)
            : null;

    private static Box? BoxOf(SectionRow row) =>
        row is { BoxX: { } x, BoxY: { } y, BoxWidth: { } width, BoxHeight: { } height }
            ? new Box(x, y, width, height)
            : null;
}
