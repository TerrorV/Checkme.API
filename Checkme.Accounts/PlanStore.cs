using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

/// <summary>A party as the operator sees it.</summary>
/// <param name="IsDefault">The operator has not chosen a plan for it: it has the one configuration names.</param>
/// <param name="Owners">The display names of its owners, because many households have the same name.</param>
public sealed record PartyPlanEntry(Guid Id, string Name, PartyPlan Plan, bool IsDefault, IReadOnlyList<string> Owners);

/// <summary>The plans of all parties, for the operator of the installation. Not for callers from outside.</summary>
public sealed class PlanStore(AccountsDbContext db, DefaultPlan defaultPlan)
{
    /// <summary>Every party, the oldest first.</summary>
    public Task<IReadOnlyList<PartyPlanEntry>> ListAsync(CancellationToken cancellationToken) =>
        ReadAsync(db.Parties, cancellationToken);

    /// <summary>Gives the party a plan. Returns the party as it was before; null when there is no such party.</summary>
    public async Task<PartyPlanEntry?> SetAsync(Guid partyId, PartyPlan plan, CancellationToken cancellationToken)
    {
        // The transaction holds SQLite's write lock from its start: nobody changes or deletes the party in between.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await ReadAsync(db.Parties.Where(p => p.Id == partyId), cancellationToken) is not [var before])
        {
            return null;
        }

        await db.Parties.Where(p => p.Id == partyId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Plan, plan), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return before;
    }

    private async Task<IReadOnlyList<PartyPlanEntry>> ReadAsync(IQueryable<PartyRow> parties, CancellationToken cancellationToken)
    {
        var rows = await parties
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Name, p.Plan })
            .ToListAsync(cancellationToken);
        var owners = (await db.Members
            .Where(m => m.Role == PartyRole.Owner && parties.Any(p => p.Id == m.PartyId))
            .Join(db.Accounts, m => m.AccountId, a => a.Id, (m, a) => new { m.PartyId, m.JoinedAt, a.Id, a.DisplayName })
            .OrderBy(o => o.JoinedAt).ThenBy(o => o.Id)
            .ToListAsync(cancellationToken))
            .ToLookup(o => o.PartyId, o => o.DisplayName);
        return rows.ConvertAll(p => new PartyPlanEntry(p.Id, p.Name, p.Plan ?? defaultPlan.Plan, p.Plan is null, [.. owners[p.Id]]));
    }
}
