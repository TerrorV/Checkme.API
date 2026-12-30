using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

/// <summary>Everything this database has of one person (accounts-v1.md, "Your data"), without tokens and their hashes.</summary>
public sealed record AccountRecord(
    Guid Id,
    string Provider,
    string Subject,
    string DisplayName,
    DateTimeOffset CreatedAt,
    IReadOnlyList<SessionRecord> Sessions,
    IReadOnlyList<MembershipRecord> Parties,
    IReadOnlyList<InvitationRecord> Invitations,
    RememberedRecord Remembered);

public sealed record SessionRecord(DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public sealed record MembershipRecord(Guid Id, string Name, PartyKind Kind, PartyRole Role, DateTimeOffset JoinedAt);

public sealed record InvitationRecord(Guid Id, Guid PartyId, PartyRole Role, DateTimeOffset ExpiresAt, int UsesLeft);

/// <summary>What the limits remember, also beyond the account.</summary>
/// <param name="Person">The hash of provider and subject under which it is kept.</param>
public sealed record RememberedRecord(string Person, IReadOnlyList<FreePhotosRecord> FreePhotos, IReadOnlyList<NewPartyRecord> NewParties);

/// <param name="Month">Such as <c>2026-12</c>.</param>
public sealed record FreePhotosRecord(string Month, Guid PartyId);

public sealed record NewPartyRecord(Guid PartyId, DateTimeOffset MadeAt);

public sealed class RecordStore(AccountsDbContext db)
{
    /// <summary>Null when the account is gone.</summary>
    public async Task<AccountRecord?> ReadAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, cancellationToken) is not { } account)
        {
            return null;
        }

        var sessions = await db.Sessions
            .Where(s => s.AccountId == accountId)
            .OrderBy(s => s.CreatedAt)
            .Select(s => new SessionRecord(s.CreatedAt, s.ExpiresAt))
            .ToListAsync(cancellationToken);
        var parties = await db.Members
            .Where(m => m.AccountId == accountId)
            .Join(db.Parties, m => m.PartyId, p => p.Id, (m, p) => new { p.Id, p.Name, p.Kind, m.Role, m.JoinedAt })
            .OrderBy(p => p.JoinedAt).ThenBy(p => p.Id)
            .Select(p => new MembershipRecord(p.Id, p.Name, p.Kind, p.Role, p.JoinedAt))
            .ToListAsync(cancellationToken);
        var invitations = await db.Invitations
            .Where(i => i.InvitedBy == accountId)
            .OrderBy(i => i.ExpiresAt)
            .Select(i => new InvitationRecord(i.Id, i.PartyId, i.Role, i.ExpiresAt, i.UsesLeft))
            .ToListAsync(cancellationToken);

        var person = PersonKey.Of(account.Provider, account.Subject);
        var freePhotos = await db.FreePhotos.AsNoTracking()
            .Where(f => f.Person == person)
            .OrderBy(f => f.Month)
            .ToListAsync(cancellationToken);
        var newParties = await db.NewParties
            .Where(p => p.Person == person)
            .OrderBy(p => p.MadeAt)
            .Select(p => new NewPartyRecord(p.PartyId, p.MadeAt))
            .ToListAsync(cancellationToken);
        return new AccountRecord(
            account.Id, account.Provider, account.Subject, account.DisplayName, account.CreatedAt, sessions, parties, invitations,
            new RememberedRecord(person, [.. freePhotos.Select(f => new FreePhotosRecord(FreePhotoStore.MonthName(f.Month), f.PartyId))], newParties));
    }
}
