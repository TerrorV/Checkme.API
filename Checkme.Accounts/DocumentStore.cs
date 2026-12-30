using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

public enum RegisterStatus
{
    Created,

    /// <summary>The party has the document already; it now is as asked, unless it has ended.</summary>
    Known,

    /// <summary>No such party, or the caller is no member of it.</summary>
    NotFound,

    /// <summary>The caller is staff, and documents are for owners and members.</summary>
    OwnerOrMemberOnly,

    /// <summary>Another party has the document.</summary>
    OtherParty,

    /// <summary>The party has it as the other kind, and a kind never changes.</summary>
    OtherKind,

    /// <summary>The party has as many documents as <see cref="AccountLimits.DocumentsPerParty"/> allows.</summary>
    TooMany,
}

/// <summary>
/// Which list or store belongs to which party, and who may open it (accounts-v1.md, "Forwarded calls"). An id is
/// registered once: a party keeps it for good, also after the document has ended.
/// </summary>
public sealed class DocumentStore(AccountsDbContext db, AccountLimits limits, TimeProvider clock)
{
    /// <summary>The party's documents, ended ones included, the oldest first.</summary>
    public async Task<(PartyAccess Access, IReadOnlyList<Document> Documents)> ListAsync(
        Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        var access = Access(await db.RoleAsync(accountId, partyId, cancellationToken));
        if (access != PartyAccess.Allowed)
        {
            return (access, []);
        }

        return (access, await db.Documents
            .Where(d => d.PartyId == partyId)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id)
            .Select(d => new Document(d.Id, d.Kind, d.Name, d.Access, d.FeedsInventory, d.Ended))
            .ToListAsync(cancellationToken));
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
        var access = Access(await db.RoleAsync(accountId, partyId, cancellationToken));
        if (access != PartyAccess.Allowed)
        {
            return (access == PartyAccess.NotFound ? RegisterStatus.NotFound : RegisterStatus.OwnerOrMemberOnly, null);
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
            if (limits.DocumentsPerParty is { } most
                && await db.Documents.CountAsync(d => d.PartyId == partyId, cancellationToken) >= most)
            {
                return (RegisterStatus.TooMany, null);
            }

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

    /// <summary>
    /// Ends the document for everyone, for good. <see cref="PartyAccess.NotFound"/> also when the party has no such
    /// document.
    /// </summary>
    public async Task<PartyAccess> EndAsync(Guid accountId, Guid partyId, Guid documentId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var access = Access(await db.RoleAsync(accountId, partyId, cancellationToken));
        if (access != PartyAccess.Allowed)
        {
            return access;
        }

        var ended = await db.Documents
            .Where(d => d.Id == documentId && d.PartyId == partyId)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Ended, true), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ended > 0 ? PartyAccess.Allowed : PartyAccess.NotFound;
    }

    /// <summary>What decides whether a call may reach the document; null when no party has registered the id.</summary>
    public async Task<DocumentGrant?> FindGrantAsync(Guid documentId, Guid? accountId, CancellationToken cancellationToken) =>
        await db.Documents
            .Where(d => d.Id == documentId)
            .Select(d => new DocumentGrant(
                d.PartyId, d.Kind, d.Access, d.Ended, db.Members.Any(m => m.PartyId == d.PartyId && m.AccountId == accountId
                    && (m.Role == PartyRole.Owner || m.Role == PartyRole.Member))))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>The party's lists, ended ones included. Not for callers from outside.</summary>
    public async Task<IReadOnlyList<Guid>> ListIdsAsync(Guid partyId, CancellationToken cancellationToken) =>
        await db.Documents
            .Where(d => d.PartyId == partyId && d.Kind == DocumentKind.List)
            .Select(d => d.Id)
            .ToListAsync(cancellationToken);

    /// <summary>The deleted parties whose documents Checkme.API is not known to have deleted.</summary>
    public async Task<IReadOnlyList<Guid>> ListPartiesWithContentsToDeleteAsync(CancellationToken cancellationToken) =>
        await db.DeletedParties.Where(p => !p.ContentsDeleted).Select(p => p.Id).ToListAsync(cancellationToken);

    /// <summary>
    /// The documents of a deleted party, whose contents are to be deleted. Null when there is nothing to do: the party is
    /// not deleted, or it is known to be done.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Id, DocumentKind Kind)>?> FindContentsToDeleteAsync(Guid partyId, CancellationToken cancellationToken)
    {
        if (!await db.DeletedParties.AnyAsync(p => p.Id == partyId && !p.ContentsDeleted, cancellationToken))
        {
            return null;
        }

        var documents = await db.Documents
            .Where(d => d.PartyId == partyId)
            .Select(d => new { d.Id, d.Kind })
            .ToListAsync(cancellationToken);
        return documents.ConvertAll(d => (d.Id, d.Kind));
    }

    /// <summary>Checkme.API has deleted what was in the documents of this deleted party.</summary>
    public Task ConfirmContentsDeletedAsync(Guid partyId, CancellationToken cancellationToken) =>
        db.DeletedParties.Where(p => p.Id == partyId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.ContentsDeleted, true), cancellationToken);

    /// <summary>A party's documents are for its owners and members.</summary>
    private static PartyAccess Access(PartyRole? role) => role switch
    {
        PartyRole.Owner or PartyRole.Member => PartyAccess.Allowed,
        null => PartyAccess.NotFound,
        _ => PartyAccess.OwnerOrMemberOnly,
    };
}
