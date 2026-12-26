using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

public enum CreatePartyStatus
{
    Created,

    /// <summary>The caller owns a party with this id already: a repeated request.</summary>
    AlreadyOwned,

    /// <summary>The id belongs to a party the caller does not own.</summary>
    IdTaken,
}

public enum PartyAccess
{
    Allowed,

    /// <summary>No such party, or the caller is no member of it; the two are not told apart.</summary>
    NotFound,

    /// <summary>The caller is a member, and the call is an owner's.</summary>
    OwnerOnly,
}

/// <summary>
/// A person's own data and their parties. Every call takes the caller's account id and sees only the parties
/// that account belongs to. Names must have passed <see cref="AccountNames.Normalize"/>.
/// </summary>
public sealed class PartyStore(AccountsDbContext db, TimeProvider clock)
{
    /// <summary>Null when the account is gone.</summary>
    public async Task<Me?> GetMeAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var displayName = await db.Accounts
            .Where(a => a.Id == accountId)
            .Select(a => a.DisplayName)
            .SingleOrDefaultAsync(cancellationToken);
        if (displayName is null)
        {
            return null;
        }

        var parties = await db.Members
            .Where(m => m.AccountId == accountId)
            .Join(db.Parties, m => m.PartyId, p => p.Id, (m, p) => new { p.Id, p.Name, m.Role, m.JoinedAt })
            .OrderBy(p => p.JoinedAt).ThenBy(p => p.Id)
            .Select(p => new MyParty(p.Id, p.Name, p.Role))
            .ToListAsync(cancellationToken);
        return new Me(accountId, displayName, parties);
    }

    public Task RenameMeAsync(Guid accountId, string displayName, CancellationToken cancellationToken) =>
        db.Accounts.Where(a => a.Id == accountId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.DisplayName, displayName), cancellationToken);

    /// <summary>
    /// Creates a party owned by the caller. A repeat with the same id changes nothing, not even the name: it may
    /// be a late retry of a party renamed since.
    /// </summary>
    public async Task<CreatePartyStatus> CreateAsync(
        Guid accountId, Guid partyId, string name, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (await db.Parties.AnyAsync(p => p.Id == partyId, cancellationToken))
        {
            return await ExistingAsync();
        }

        db.Parties.Add(new PartyRow { Id = partyId, Name = name, CreatedAt = now });
        db.Members.Add(new MemberRow { PartyId = partyId, AccountId = accountId, Role = PartyRole.Owner, JoinedAt = now });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return CreatePartyStatus.Created;
        }
        catch (DbUpdateException)
        {
            // Two requests with one id at once: the other one was first.
            db.ChangeTracker.Clear();
            if (await db.Parties.AnyAsync(p => p.Id == partyId, cancellationToken))
            {
                return await ExistingAsync();
            }

            throw;
        }

        async Task<CreatePartyStatus> ExistingAsync() =>
            await RoleAsync(accountId, partyId, cancellationToken) == PartyRole.Owner
                ? CreatePartyStatus.AlreadyOwned
                : CreatePartyStatus.IdTaken;
    }

    /// <summary>Null when there is no such party or the caller is no member of it.</summary>
    public async Task<Party?> GetAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        var name = await db.Parties
            .Where(p => p.Id == partyId && db.Members.Any(m => m.PartyId == partyId && m.AccountId == accountId))
            .Select(p => p.Name)
            .SingleOrDefaultAsync(cancellationToken);
        if (name is null)
        {
            return null;
        }

        var members = await db.Members
            .Where(m => m.PartyId == partyId)
            .Join(db.Accounts, m => m.AccountId, a => a.Id, (m, a) => new { a.Id, a.DisplayName, m.Role, m.JoinedAt })
            .OrderBy(m => m.JoinedAt).ThenBy(m => m.Id)
            .Select(m => new Member(m.Id, m.DisplayName, m.Role))
            .ToListAsync(cancellationToken);
        return new Party(partyId, name, members);
    }

    public async Task<PartyAccess> RenameAsync(
        Guid accountId, Guid partyId, string name, CancellationToken cancellationToken)
    {
        var role = await RoleAsync(accountId, partyId, cancellationToken);
        if (role != PartyRole.Owner)
        {
            return role is null ? PartyAccess.NotFound : PartyAccess.OwnerOnly;
        }

        await db.Parties.Where(p => p.Id == partyId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Name, name), cancellationToken);
        return PartyAccess.Allowed;
    }

    private async Task<PartyRole?> RoleAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken) =>
        await db.Members
            .Where(m => m.PartyId == partyId && m.AccountId == accountId)
            .Select(m => (PartyRole?)m.Role)
            .SingleOrDefaultAsync(cancellationToken);
}
