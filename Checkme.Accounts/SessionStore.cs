using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

/// <summary>
/// Accounts as sign-in sees them, and their sessions (accounts-v1.md rule 1). A session is a random token; the
/// database holds its hash, so a copy of the file lets nobody in.
/// </summary>
public sealed class SessionStore(AccountsDbContext db, TimeProvider clock)
{
    /// <summary>How long a session lives without being used.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    /// <summary>A session in use is extended at most this often, so that reading does not mean writing.</summary>
    public static readonly TimeSpan RenewalInterval = TimeSpan.FromHours(1);

    /// <summary>Has this person signed in before? If not, <see cref="BeginAsync"/> makes an account.</summary>
    public async Task<bool> HasAccountAsync(string provider, string subject, CancellationToken cancellationToken) =>
        await FindAccountAsync(provider, subject, cancellationToken) is not null;

    /// <summary>
    /// Begins a session for the person known to <paramref name="provider"/> as <paramref name="subject"/>. For an
    /// OpenID Connect provider that is its issuer: a subject means nothing without the issuer that gave it. The
    /// account is made at the first sign-in; <paramref name="firstDisplayName"/> is used only then.
    /// </summary>
    public async Task<NewSession> BeginAsync(
        string provider, string subject, string firstDisplayName, CancellationToken cancellationToken)
    {
        var accountId = await FindAccountAsync(provider, subject, cancellationToken)
            ?? await CreateAccountAsync(provider, subject, firstDisplayName, cancellationToken);

        var now = clock.GetUtcNow();
        await db.Sessions.Where(s => s.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
        await ForgetPersonsAsync(now, cancellationToken);

        var token = SecretToken.New();
        var row = new SessionRow
        {
            Id = Guid.NewGuid(),
            TokenHash = SecretToken.Hash(token),
            AccountId = accountId,
            CreatedAt = now,
            ExpiresAt = now + Lifetime,
        };
        db.Sessions.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return new NewSession(row.Id, accountId, token);
    }

    /// <summary>The live session of <paramref name="token"/>, extended when due; null when unknown, ended or expired.</summary>
    public async Task<Session?> CheckAsync(string token, CancellationToken cancellationToken)
    {
        var hash = SecretToken.Hash(token);
        var now = clock.GetUtcNow();
        var found = await db.Sessions
            .Where(s => s.TokenHash == hash && s.ExpiresAt > now)
            .Select(s => new { s.Id, s.AccountId, s.ExpiresAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return null;
        }

        var renew = found.ExpiresAt - now <= Lifetime - RenewalInterval;
        if (renew)
        {
            var expiresAt = now + Lifetime;
            await db.Sessions.Where(s => s.Id == found.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.ExpiresAt, expiresAt), cancellationToken);
        }

        return new Session(found.Id, found.AccountId, renew);
    }

    /// <summary>Ends <paramref name="session"/>, or with <paramref name="everywhere"/> every session of its account.</summary>
    public Task EndAsync(Session session, bool everywhere, CancellationToken cancellationToken) =>
        db.Sessions
            .Where(s => everywhere ? s.AccountId == session.AccountId : s.Id == session.Id)
            .ExecuteDeleteAsync(cancellationToken);

    /// <summary>What limits had to remember beyond an account is deleted as soon as it counts for nothing.</summary>
    private async Task ForgetPersonsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var month = FreePhotoStore.MonthOf(now);
        await db.FreePhotos.Where(f => f.Month < month).ExecuteDeleteAsync(cancellationToken);
        var dayAgo = now - AccountLimits.Day;
        await db.NewParties.Where(p => p.MadeAt <= dayAgo).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<Guid?> FindAccountAsync(string provider, string subject, CancellationToken cancellationToken) =>
        await db.Accounts
            .Where(a => a.Provider == provider && a.Subject == subject)
            .Select(a => (Guid?)a.Id)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<Guid> CreateAccountAsync(
        string provider, string subject, string displayName, CancellationToken cancellationToken)
    {
        var row = new AccountRow
        {
            Id = Guid.NewGuid(),
            Provider = provider,
            Subject = subject,
            DisplayName = displayName,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Accounts.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return row.Id;
        }
        catch (DbUpdateException)
        {
            // The same person signed in for the first time twice at once: the other request made the account.
            db.ChangeTracker.Clear();
            if (await FindAccountAsync(provider, subject, cancellationToken) is { } existing)
            {
                return existing;
            }

            throw;
        }
    }
}
