using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

[JsonConverter(typeof(JsonStringEnumConverter<ExportStatus>))]
public enum ExportStatus
{
    /// <summary>Being made, or waiting for its turn.</summary>
    [JsonStringEnumMemberName("running")]
    Running,

    [JsonStringEnumMemberName("ready")]
    Ready,

    [JsonStringEnumMemberName("failed")]
    Failed,
}

/// <summary>Everything a party has, as a file to take away (accounts-v1.md, "Your data").</summary>
public sealed record Export(
    Guid Id,
    ExportStatus Status,
    DateTimeOffset StartedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? FinishedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Bytes);

/// <summary>An export that has to be made.</summary>
public sealed record WaitingExport(Guid Id, Guid PartyId);

/// <summary>What the accounts database puts into the export of a party.</summary>
/// <param name="Documents">Ended ones included, the oldest first.</param>
public sealed record PartyRecord(
    Guid Id, string Name, PartyKind Kind, PartyPlan Plan, DateTimeOffset CreatedAt, IReadOnlyList<MemberRecord> Members,
    [property: JsonIgnore] IReadOnlyList<Document> Documents);

public sealed record MemberRecord(Guid AccountId, string DisplayName, PartyRole Role, DateTimeOffset JoinedAt);

/// <summary>
/// The exports of parties: at most one for each. The file is not here; whoever changes a row by this class tells the one who
/// makes and deletes the files.
/// </summary>
public sealed class ExportStore(AccountsDbContext db, DefaultPlan defaultPlan, TimeProvider clock)
{
    /// <summary>How long a finished export is kept.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>May the caller take the party's data away?</summary>
    public Task<PartyAccess> CheckAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken) =>
        db.OwnerAccessAsync(accountId, partyId, cancellationToken);

    /// <summary>The one that is being made; when none is, a new one in place of what the party had.</summary>
    public async Task<(PartyAccess Access, Export? Export)> StartAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        // The transaction holds SQLite's write lock from its start: two starts at once make one export.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return (access, null);
        }

        var row = await db.Exports.AsNoTracking()
            .SingleOrDefaultAsync(e => e.PartyId == partyId && e.Status == ExportStatus.Running, cancellationToken);
        if (row is null)
        {
            await db.Exports.Where(e => e.PartyId == partyId).ExecuteDeleteAsync(cancellationToken);
            row = new ExportRow { Id = Guid.NewGuid(), PartyId = partyId, Status = ExportStatus.Running, StartedAt = clock.GetUtcNow() };
            db.Exports.Add(row);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return (access, Read(row));
    }

    /// <summary>Null when the party has none, or had one for as long as it is kept.</summary>
    public async Task<(PartyAccess Access, Export? Export)> FindAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return (access, null);
        }

        var now = clock.GetUtcNow();
        var row = await db.Exports.AsNoTracking()
            .SingleOrDefaultAsync(e => e.PartyId == partyId && (e.ExpiresAt == null || e.ExpiresAt > now), cancellationToken);
        return (access, row is null ? null : Read(row));
    }

    public async Task<PartyAccess> DeleteAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access == PartyAccess.Allowed)
        {
            await db.Exports.Where(e => e.PartyId == partyId).ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return access;
    }

    // ---- For the one who makes them, not for callers from outside

    /// <summary>The one that has waited longest.</summary>
    public async Task<WaitingExport?> NextAsync(CancellationToken cancellationToken) =>
        await db.Exports
            .Where(e => e.Status == ExportStatus.Running)
            .OrderBy(e => e.StartedAt).ThenBy(e => e.Id)
            .Select(e => new WaitingExport(e.Id, e.PartyId))
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>Is it still wanted?</summary>
    public Task<bool> IsWaitingAsync(Guid exportId, CancellationToken cancellationToken) =>
        db.Exports.AnyAsync(e => e.Id == exportId && e.Status == ExportStatus.Running, cancellationToken);

    /// <summary>False when it was deleted meanwhile, alone or with its party.</summary>
    /// <param name="bytes">The size of its file; null when making it failed.</param>
    public async Task<bool> FinishAsync(Guid exportId, long? bytes, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var expiresAt = now + Lifetime;
        var status = bytes is null ? ExportStatus.Failed : ExportStatus.Ready;
        return await db.Exports
            .Where(e => e.Id == exportId && e.Status == ExportStatus.Running)
            .ExecuteUpdateAsync(
                set => set.SetProperty(e => e.Status, status).SetProperty(e => e.Bytes, bytes)
                    .SetProperty(e => e.FinishedAt, now).SetProperty(e => e.ExpiresAt, expiresAt),
                cancellationToken) == 1;
    }

    /// <summary>Deletes the rows whose time is over and returns those that are left.</summary>
    public async Task<IReadOnlyDictionary<Guid, ExportStatus>> DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (await db.Exports.AnyAsync(e => e.ExpiresAt <= now, cancellationToken))
        {
            await db.Exports.Where(e => e.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
        }

        return await db.Exports.ToDictionaryAsync(e => e.Id, e => e.Status, cancellationToken);
    }

    /// <summary>For one whose file is gone.</summary>
    public Task ForgetAsync(Guid exportId, CancellationToken cancellationToken) =>
        db.Exports.Where(e => e.Id == exportId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>Null when there is no such party.</summary>
    public async Task<PartyRecord?> ReadPartyAsync(Guid partyId, CancellationToken cancellationToken)
    {
        if (await db.Parties.AsNoTracking().SingleOrDefaultAsync(p => p.Id == partyId, cancellationToken) is not { } party)
        {
            return null;
        }

        var members = await db.Members
            .Where(m => m.PartyId == partyId)
            .Join(db.Accounts, m => m.AccountId, a => a.Id, (m, a) => new { a.Id, a.DisplayName, m.Role, m.JoinedAt })
            .OrderBy(m => m.JoinedAt).ThenBy(m => m.Id)
            .Select(m => new MemberRecord(m.Id, m.DisplayName, m.Role, m.JoinedAt))
            .ToListAsync(cancellationToken);
        var documents = await db.Documents
            .Where(d => d.PartyId == partyId)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id)
            .Select(d => new Document(d.Id, d.Kind, d.Name, d.Access, d.FeedsInventory, d.Ended))
            .ToListAsync(cancellationToken);
        return new PartyRecord(party.Id, party.Name, party.Kind, party.Plan ?? defaultPlan.Plan, party.CreatedAt, members, documents);
    }

    private static Export Read(ExportRow row) => new(row.Id, row.Status, row.StartedAt, row.FinishedAt, row.ExpiresAt, row.Bytes);
}
