using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

public enum RegisterStatus
{
    Created,

    /// <summary>The party has the document already; it now is as asked, unless it has ended.</summary>
    Known,

    /// <summary>No such party, or the caller is no member of it.</summary>
    NotFound,

    /// <summary>Another party has the document.</summary>
    OtherParty,

    /// <summary>The party has it as the other kind, and a kind never changes.</summary>
    OtherKind,
}

/// <summary>
/// Which list or store belongs to which party, and who may open it (accounts-v1.md, "Forwarded calls"). An id is
/// registered once: a party keeps it for good, also after the document has ended.
/// </summary>
public sealed class DocumentStore(AccountsDbContext db, TimeProvider clock)
{
    /// <summary>The party's documents, ended ones included, the oldest first; null when the caller is no member.</summary>
    public async Task<IReadOnlyList<Document>?> ListAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        if (await db.RoleAsync(accountId, partyId, cancellationToken) is null)
        {
            return null;
        }

        return await db.Documents
            .Where(d => d.PartyId == partyId)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id)
            .Select(d => new Document(d.Id, d.Kind, d.Name, d.Access, d.FeedsInventory, d.Ended))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Registers the document to the party, or changes its name and settings. An ended document stays as it is: the
    /// call may be a late retry from before it was ended. The document is null unless the status is
    /// <see cref="RegisterStatus.Created"/> or <see cref="RegisterStatus.Known"/>.
    /// </summary>
    public async Task<(RegisterStatus Status, Document? Document)> RegisterAsync(
        Guid accountId, Guid partyId, DocumentRequest wanted, CancellationToken cancellationToken)
    {
        // The transaction holds SQLite's write lock from its start: of two parties asking at once the second one
        // sees the first one's document.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await db.RoleAsync(accountId, partyId, cancellationToken) is null)
        {
            return (RegisterStatus.NotFound, null);
        }

        var row = await db.Documents.SingleOrDefaultAsync(d => d.Id == wanted.Id, cancellationToken);
        if (row is not null && row.PartyId != partyId)
        {
            return (RegisterStatus.OtherParty, null);
        }

        if (row is not null && row.Kind != wanted.Kind)
        {
            return (RegisterStatus.OtherKind, null);
        }

        var status = row is null ? RegisterStatus.Created : RegisterStatus.Known;
        if (row is null)
        {
            row = new DocumentRow { Id = wanted.Id, PartyId = partyId, Kind = wanted.Kind, CreatedAt = clock.GetUtcNow() };
            db.Documents.Add(row);
        }

        if (!row.Ended)
        {
            row.Name = wanted.Name;
            row.Access = wanted.Access;
            row.FeedsInventory = wanted.FeedsInventory;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return (status, new Document(row.Id, row.Kind, row.Name, row.Access, row.FeedsInventory, row.Ended));
    }

    /// <summary>Ends the document for everyone, for good. False when the caller's party has no such document.</summary>
    public async Task<bool> EndAsync(Guid accountId, Guid partyId, Guid documentId, CancellationToken cancellationToken) =>
        await db.Documents
            .Where(d => d.Id == documentId && d.PartyId == partyId
                && db.Members.Any(m => m.PartyId == partyId && m.AccountId == accountId))
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Ended, true), cancellationToken) > 0;

    /// <summary>What decides whether a call may reach the document; null when no party has registered the id.</summary>
    public async Task<DocumentGrant?> FindGrantAsync(Guid documentId, Guid? accountId, CancellationToken cancellationToken) =>
        await db.Documents
            .Where(d => d.Id == documentId)
            .Select(d => new DocumentGrant(
                d.Kind, d.Access, d.Ended, db.Members.Any(m => m.PartyId == d.PartyId && m.AccountId == accountId)))
            .SingleOrDefaultAsync(cancellationToken);
}
