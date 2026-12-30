using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

/// <summary>
/// Invitations to a party (accounts-v1.md). Whoever holds a token can join while the invitation is open: not
/// expired, not used up and not withdrawn. Changes run in a transaction that holds SQLite's write lock from its
/// start, so what it has read stays true until it commits.
/// </summary>
public sealed class InvitationStore(AccountsDbContext db, TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>How many people can join with one invitation.</summary>
    public const int Uses = 20;

    /// <summary>
    /// Invites people to become <paramref name="role"/>, which is not the owner's. The invitation is null unless access
    /// is <see cref="PartyAccess.Allowed"/>.
    /// </summary>
    public async Task<(PartyAccess Access, NewInvitation? Invitation)> CreateAsync(
        Guid accountId, Guid partyId, PartyRole role, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return (access, null);
        }

        if (role == PartyRole.Staff && !await db.IsBusinessAsync(partyId, cancellationToken))
        {
            return (PartyAccess.NotABusiness, null);
        }

        // Whole milliseconds, as stored, so that the answer now and the list later show the same time.
        var now = DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
        await db.Invitations.Where(i => i.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);

        var token = SecretToken.New();
        var row = new InvitationRow
        {
            Id = Guid.NewGuid(),
            PartyId = partyId,
            InvitedBy = accountId,
            Role = role,
            TokenHash = SecretToken.Hash(token),
            ExpiresAt = now + Lifetime,
            UsesLeft = Uses,
        };
        db.Invitations.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (access, new NewInvitation(row.Id, row.Role, row.ExpiresAt, row.UsesLeft, token));
    }

    /// <summary>The party's open invitations, the first to expire first.</summary>
    public async Task<(PartyAccess Access, IReadOnlyList<Invitation> Invitations)> ListAsync(
        Guid accountId, Guid partyId, CancellationToken cancellationToken)
    {
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return (access, []);
        }

        return (access, await Open()
            .Where(i => i.PartyId == partyId)
            .OrderBy(i => i.ExpiresAt).ThenBy(i => i.Id)
            .Select(i => new Invitation(i.Id, i.Role, i.ExpiresAt, i.UsesLeft))
            .ToListAsync(cancellationToken));
    }

    /// <summary><see cref="PartyAccess.NotFound"/> also when the party has no such open invitation.</summary>
    public async Task<PartyAccess> WithdrawAsync(
        Guid accountId, Guid partyId, Guid invitationId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var access = await db.OwnerAccessAsync(accountId, partyId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return access;
        }

        var withdrawn = await Open()
            .Where(i => i.PartyId == partyId && i.Id == invitationId)
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return withdrawn > 0 ? PartyAccess.Allowed : PartyAccess.NotFound;
    }

    /// <summary>What the invitation is for; null when it is not open, whatever the reason.</summary>
    public Task<InvitationPreview?> LookAsync(string token, CancellationToken cancellationToken)
    {
        var hash = SecretToken.Hash(token);
        return (from invitation in Open()
                where invitation.TokenHash == hash
                join party in db.Parties on invitation.PartyId equals party.Id
                join account in db.Accounts on invitation.InvitedBy equals account.Id
                select new InvitationPreview(party.Name, party.Kind, invitation.Role, account.DisplayName))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Gives the caller the invitation's role and counts one use. Someone who is in the party already stays what they are and uses
    /// nothing up, also when the last use was their own: that is a repeated request. Null when the invitation is
    /// not open, whatever the reason.
    /// </summary>
    public async Task<AcceptedInvitation?> AcceptAsync(Guid accountId, string token, CancellationToken cancellationToken)
    {
        var hash = SecretToken.Hash(token);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var found = await db.Invitations
            .Where(i => i.TokenHash == hash && i.ExpiresAt > now)
            .Select(i => new { i.Id, i.PartyId, i.Role, i.UsesLeft })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return null;
        }

        if (await db.RoleAsync(accountId, found.PartyId, cancellationToken) is not null)
        {
            return new AcceptedInvitation(found.Id, found.PartyId, Joined: false);
        }

        if (found.UsesLeft <= 0)
        {
            return null;
        }

        await db.Invitations.Where(i => i.Id == found.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.UsesLeft, i => i.UsesLeft - 1), cancellationToken);
        db.Members.Add(new MemberRow
        {
            PartyId = found.PartyId,
            AccountId = accountId,
            Role = found.Role,
            JoinedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AcceptedInvitation(found.Id, found.PartyId, Joined: true);
    }

    private IQueryable<InvitationRow> Open()
    {
        var now = clock.GetUtcNow();
        return db.Invitations.Where(i => i.UsesLeft > 0 && i.ExpiresAt > now);
    }
}
