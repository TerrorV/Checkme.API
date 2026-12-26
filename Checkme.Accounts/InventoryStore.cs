using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

/// <summary>What InventoryService has to know of a party.</summary>
/// <param name="Deleted">The party is gone, and its stock has to go too. There are no lists then.</param>
/// <param name="Lists">The lists whose ticked items feed the party's intake, the oldest first.</param>
public sealed record PartyInventory(bool Deleted, IReadOnlyList<Guid> Lists);

/// <summary>For telling InventoryService about the parties (accounts-v1.md, "What InventoryService gets"). Not for callers from outside.</summary>
public sealed class InventoryStore(AccountsDbContext db)
{
    /// <summary>Every party, and every deleted one whose stock is not known to be deleted.</summary>
    public async Task<IReadOnlyList<Guid>> ListAsync(CancellationToken cancellationToken) =>
        await db.DeletedParties.Where(p => !p.InventoryDeleted).Select(p => p.Id)
            .Concat(db.Parties.Select(p => p.Id))
            .ToListAsync(cancellationToken);

    /// <summary>Null when there is nothing to tell: no such party, or its stock is deleted already.</summary>
    public async Task<PartyInventory?> FindAsync(Guid partyId, CancellationToken cancellationToken)
    {
        if (await db.DeletedParties.SingleOrDefaultAsync(p => p.Id == partyId, cancellationToken) is { } deleted)
        {
            return deleted.InventoryDeleted ? null : new PartyInventory(Deleted: true, []);
        }

        if (!await db.Parties.AnyAsync(p => p.Id == partyId, cancellationToken))
        {
            return null;
        }

        var lists = await db.Documents
            .Where(d => d.PartyId == partyId && d.Kind == DocumentKind.List && d.FeedsInventory && !d.Ended)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id)
            .Select(d => d.Id)
            .ToListAsync(cancellationToken);
        return new PartyInventory(Deleted: false, lists);
    }

    /// <summary>InventoryService has deleted the stock of this deleted party.</summary>
    public Task ConfirmDeletedAsync(Guid partyId, CancellationToken cancellationToken) =>
        db.DeletedParties.Where(p => p.Id == partyId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.InventoryDeleted, true), cancellationToken);
}
