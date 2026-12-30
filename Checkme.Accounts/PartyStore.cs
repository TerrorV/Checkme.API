using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

public enum CreatePartyStatus
{
    Created,

    /// <summary>The caller owns a party with this id already: a repeated request.</summary>
    AlreadyOwned,

    /// <summary>The id belongs to a party the caller does not own, or to one that was deleted.</summary>
    IdTaken,

    /// <summary>The caller owns as many parties as <see cref="AccountLimits.PartiesPerOwner"/> allows.</summary>
    TooMany,

    /// <summary>The caller made as many parties within a day as <see cref="AccountLimits.NewPartiesPerDay"/> allows.</summary>
    TooManyToday,
}

public enum PartyAccess
{
    Allowed,

    /// <summary>No such party, or the caller is no member of it; the two are not told apart.</summary>
    NotFound,

    /// <summary>The caller is in the party, and the call is an owner's.</summary>
    OwnerOnly,

    /// <summary>The caller is staff, and the call is for owners and members.</summary>
    OwnerOrMemberOnly,

    /// <summary>Only a business has staff, and the party is a household.</summary>
    NotABusiness,

    /// <summary>A business with staff cannot become a household.</summary>
    HasStaff,
}

public enum MemberChange
{
    Done,

    /// <summary>No such party or member, or the caller does not belong to the party.</summary>
    NotFound,

    /// <summary>The caller is in the party, and the call is an owner's.</summary>
    OwnerOnly,

    /// <summary>Only a business has staff, and the party is a household.</summary>
    NotABusiness,

    /// <summary>The party would be left without an owner.</summary>
    LastOwner,

    /// <summary>The member owns as many parties as <see cref="AccountLimits.PartiesPerOwner"/> allows.</summary>
    TooManyParties,
}

/// <summary>
/// A person's own data and their parties. Every call takes the caller's account id and sees only the parties
/// that account belongs to. Names must have passed <see cref="AccountNames.Normalize"/>.
/// </summary>
public sealed class PartyStore(AccountsDbContext db, DefaultPlan defaultPlan, AccountLimits limits, TimeProvider clock)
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
            .Join(db.Parties, m => m.PartyId, p => p.Id, (m, p) => new { p.Id, p.Name, p.Kind, m.Role, m.JoinedAt })
            .OrderBy(p => p.JoinedAt).ThenBy(p => p.Id)
            .Select(p => new MyParty(p.Id, p.Name, p.Kind, p.Role))
            .ToListAsync(cancellationToken);
        return new Me(accountId, displayName, parties);
    }

    public Task RenameMeAsync(Guid accountId, string displayName, CancellationToken cancellationToken) =>
        db.Accounts.Where(a => a.Id == accountId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.DisplayName, displayName), cancellationToken);

    /// <summary>
    /// Creates a party owned by the caller. A repeat with the same id changes nothing, not even the name or the
    /// kind: it may be a late retry from before they were changed. With <see cref="CreatePartyStatus.TooManyToday"/> comes
    /// how long to wait.
    /// </summary>
    public async Task<(CreatePartyStatus Status, TimeSpan RetryAfter)> CreateAsync(
        Guid accountId, Guid partyId, string name, PartyKind kind, CancellationToken cancellationToken)
    {
        // The transaction holds SQLite's write lock from its start: of two requests with one id at once the second one
        // sees the first one's party.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await db.Parties.AnyAsync(p => p.Id == partyId, cancellationToken))
        {
            return (await db.RoleAsync(accountId, partyId, cancellationToken) == PartyRole.Owner
                ? CreatePartyStatus.AlreadyOwned
                : CreatePartyStatus.IdTaken, default);
        }

        if (await db.DeletedParties.AnyAsync(p => p.Id == partyId, cancellationToken))
        {
            return (CreatePartyStatus.IdTaken, default);
        }

        if (await OwnsTooManyAsync(accountId, cancellationToken))
        {
            return (CreatePartyStatus.TooMany, default);
        }

        var now = clock.GetUtcNow();
        if (limits.NewPartiesPerDay is { } perDay)
        {
            var account = await db.Accounts.SingleAsync(a => a.Id == accountId, cancellationToken);
            var person = PersonKey.Of(account.Provider, account.Subject);
            var dayAgo = now - AccountLimits.Day;
            // The one that has to be a day old before there is room for another.
            var blocking = await db.NewParties
                .Where(p => p.Person == person && p.MadeAt > dayAgo)
                .OrderByDescending(p => p.MadeAt)
                .Skip(perDay - 1)
                .Select(p => (DateTimeOffset?)p.MadeAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (blocking is { } madeAt)
            {
                return (CreatePartyStatus.TooManyToday, madeAt - dayAgo);
            }

            db.NewParties.Add(new NewPartyRow { PartyId = partyId, Person = person, MadeAt = now });
        }

        db.Parties.Add(new PartyRow { Id = partyId, Name = name, Kind = kind, CreatedAt = now });
        db.Members.Add(new MemberRow { PartyId = partyId, AccountId = accountId, Role = PartyRole.Owner, JoinedAt = now });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (CreatePartyStatus.Created, default);
    }

    /// <summary>What the account is in the party; null when there is no such party or it does not belong to it.</summary>
    public async Task<Membership?> FindMembershipAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        var found = await db.Members
            .Where(m => m.PartyId == partyId && m.AccountId == accountId)
            .Join(db.Parties, m => m.PartyId, p => p.Id, (m, p) => new { m.Role, p.Plan })
            .SingleOrDefaultAsync(cancellationToken);
        return found is null ? null : new Membership(found.Role, found.Plan ?? defaultPlan.Plan);
    }

    /// <summary>Null when there is no such party or the caller is no member of it.</summary>
    public async Task<Party?> GetAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        var party = await db.Parties
            .Where(p => p.Id == partyId && db.Members.Any(m => m.PartyId == partyId && m.AccountId == accountId))
            .Select(p => new { p.Name, p.Kind, p.Plan })
            .SingleOrDefaultAsync(cancellationToken);
        if (party is null)
        {
            return null;
        }

        var members = await db.Members
            .Where(m => m.PartyId == partyId)
            .Join(db.Accounts, m => m.AccountId, a => a.Id, (m, a) => new { a.Id, a.DisplayName, m.Role, m.JoinedAt })
            .OrderBy(m => m.JoinedAt).ThenBy(m => m.Id)
            .Select(m => new Member(m.Id, m.DisplayName, m.Role))
            .ToListAsync(cancellationToken);
        return new Party(partyId, party.Name, party.Kind, party.Plan ?? defaultPlan.Plan, members);
    }

    /// <summary>
    /// Changes the name, the kind or both; null leaves it as it is. A business that becomes a household has no staff
    /// from then on: it must have none now, and its open invitations for staff are withdrawn.
    /// </summary>
    public async Task<PartyAccess> ChangeAsync(
        Guid accountId, Guid partyId, string? name, PartyKind? kind, CancellationToken cancellationToken)
    {
        // The transaction holds SQLite's write lock from its start: nobody becomes staff in between.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return access;
        }

        if (kind == PartyKind.Household)
        {
            if (await db.Members.AnyAsync(m => m.PartyId == partyId && m.Role == PartyRole.Staff, cancellationToken))
            {
                return PartyAccess.HasStaff;
            }

            await WithdrawInvitationsAsync(partyId, PartyRole.Staff, cancellationToken);
        }

        await db.Parties.Where(p => p.Id == partyId)
            .ExecuteUpdateAsync(
                set => set.SetProperty(p => p.Name, p => name ?? p.Name).SetProperty(p => p.Kind, p => kind ?? p.Kind),
                cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return PartyAccess.Allowed;
    }

    /// <summary>
    /// Gives <paramref name="memberId"/> a role. The caller must be an owner; the last owner cannot step down. When
    /// someone becomes staff, the party's invitations for members are withdrawn: they may know the token of one, and
    /// could leave and come back as a member.
    /// </summary>
    public async Task<MemberChange> SetRoleAsync(
        Guid accountId, Guid partyId, Guid memberId, PartyRole role, CancellationToken cancellationToken)
    {
        // The transaction holds SQLite's write lock from its start: two owners stepping down at once run one after
        // the other, and the second one is the last.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return access == PartyAccess.OwnerOnly ? MemberChange.OwnerOnly : MemberChange.NotFound;
        }

        var current = await db.RoleAsync(memberId, partyId, cancellationToken);
        if (current is null)
        {
            return MemberChange.NotFound;
        }

        if (role == PartyRole.Staff && !await db.IsBusinessAsync(partyId, cancellationToken))
        {
            return MemberChange.NotABusiness;
        }

        if (current == PartyRole.Owner && role != PartyRole.Owner && await IsLastOwnerAsync(partyId, cancellationToken))
        {
            return MemberChange.LastOwner;
        }

        // Also here, or two accounts could hand parties to each other without end.
        if (role == PartyRole.Owner && current != PartyRole.Owner && await OwnsTooManyAsync(memberId, cancellationToken))
        {
            return MemberChange.TooManyParties;
        }

        await db.Members.Where(m => m.PartyId == partyId && m.AccountId == memberId)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, role), cancellationToken);
        if (role == PartyRole.Staff && current != PartyRole.Staff)
        {
            await WithdrawInvitationsAsync(partyId, PartyRole.Member, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return MemberChange.Done;
    }

    /// <summary>
    /// Takes <paramref name="memberId"/> out of the party: an owner anyone, all others only themselves. The last owner
    /// cannot leave. When someone is removed by another person, the party's invitations are withdrawn too: the one
    /// removed may know a token and would walk straight back in. Traces are left (<see cref="TraceStore"/>).
    /// </summary>
    public async Task<MemberChange> RemoveAsync(
        Guid accountId, Guid partyId, Guid memberId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var callerRole = await db.RoleAsync(accountId, partyId, cancellationToken);
        if (callerRole is null)
        {
            return MemberChange.NotFound;
        }

        if (callerRole != PartyRole.Owner && memberId != accountId)
        {
            return MemberChange.OwnerOnly;
        }

        var current = await db.RoleAsync(memberId, partyId, cancellationToken);
        if (current is null)
        {
            return MemberChange.NotFound;
        }

        if (current == PartyRole.Owner && await IsLastOwnerAsync(partyId, cancellationToken))
        {
            return MemberChange.LastOwner;
        }

        await db.Members.Where(m => m.PartyId == partyId && m.AccountId == memberId).ExecuteDeleteAsync(cancellationToken);
        if (memberId != accountId)
        {
            await db.Invitations.Where(i => i.PartyId == partyId).ExecuteDeleteAsync(cancellationToken);
        }

        await NoteTracesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return MemberChange.Done;
    }

    /// <summary>
    /// Deletes the party with its members and invitations and ends its documents, for good. Its stock and what is in its
    /// documents are still to be deleted then: <see cref="InventoryStore"/>, <see cref="DocumentStore"/>; and so are the
    /// traces of its names in this database's files: <see cref="TraceStore"/>.
    /// </summary>
    public async Task<PartyAccess> DeleteAsync(Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access == PartyAccess.Allowed)
        {
            await DeletePartyAsync(partyId, cancellationToken);
            await NoteTracesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return access;
    }

    /// <summary>
    /// Deletes the account with its sessions, its memberships, the invitations it made and the parties of which it is
    /// the only member. Returns those parties; null when the account is the only owner of a party with other members,
    /// and then nothing is changed. What is still to be done after it is as with <see cref="DeleteAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<Guid>?> DeleteAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var parties = await db.Members
            .Where(m => m.AccountId == accountId)
            .Select(m => new
            {
                m.PartyId,
                m.Role,
                Members = db.Members.Count(other => other.PartyId == m.PartyId),
                Owners = db.Members.Count(other => other.PartyId == m.PartyId && other.Role == PartyRole.Owner),
            })
            .ToListAsync(cancellationToken);
        if (parties.Any(p => p is { Role: PartyRole.Owner, Owners: 1, Members: > 1 }))
        {
            return null;
        }

        var deleted = parties.Where(p => p.Members == 1).Select(p => p.PartyId).ToList();
        foreach (var partyId in deleted)
        {
            await DeletePartyAsync(partyId, cancellationToken);
        }

        await db.Accounts.Where(a => a.Id == accountId).ExecuteDeleteAsync(cancellationToken);
        await NoteTracesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    /// <summary>Call in a transaction. Members and invitations go with the party's row.</summary>
    private async Task DeletePartyAsync(Guid partyId, CancellationToken cancellationToken)
    {
        // The rows stay, so that the ids stay closed; nobody can read the names any more, so they go.
        await db.Documents.Where(d => d.PartyId == partyId)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Ended, true).SetProperty(d => d.Name, ""), cancellationToken);
        db.DeletedParties.Add(new DeletedPartyRow { Id = partyId, DeletedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(cancellationToken);
        await db.Parties.Where(p => p.Id == partyId).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Call in the transaction of a deletion, once.</summary>
    private async Task NoteTracesAsync(CancellationToken cancellationToken)
    {
        db.Traces.Add(new TraceRow());
        await db.SaveChangesAsync(cancellationToken);
    }

    private Task WithdrawInvitationsAsync(Guid partyId, PartyRole role, CancellationToken cancellationToken) =>
        db.Invitations.Where(i => i.PartyId == partyId && i.Role == role).ExecuteDeleteAsync(cancellationToken);

    /// <summary>Is there no room for another party of which the account is an owner?</summary>
    private async Task<bool> OwnsTooManyAsync(Guid accountId, CancellationToken cancellationToken) =>
        limits.PartiesPerOwner is { } most
        && await db.Members.CountAsync(m => m.AccountId == accountId && m.Role == PartyRole.Owner, cancellationToken) >= most;

    /// <summary>For a party of which one owner is known: is there no other?</summary>
    private async Task<bool> IsLastOwnerAsync(Guid partyId, CancellationToken cancellationToken) =>
        await db.Members.CountAsync(m => m.PartyId == partyId && m.Role == PartyRole.Owner, cancellationToken) == 1;
}
