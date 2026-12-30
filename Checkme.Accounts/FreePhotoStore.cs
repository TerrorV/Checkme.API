using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

/// <summary>
/// Which party has the free photos of a month (accounts-v1.md, "The free photos of an owner"): every owner
/// has them in one party on the plan <c>free</c>, of those they own the one they came into first. The first change made there in a
/// month settles it for that month, so that nobody gets them again by deleting the party, leaving it or making a new
/// account.
/// </summary>
public sealed class FreePhotoStore(AccountsDbContext db, DefaultPlan defaultPlan, TimeProvider clock)
{
    /// <summary>Is <paramref name="partyId"/>, which is on the plan <c>free</c>, the party of one of its owners?</summary>
    /// <param name="settle">The call may use a photo, so the choice has to stay as it is for this month.</param>
    public async Task<bool> HasPhotosAsync(Guid partyId, bool settle, CancellationToken cancellationToken)
    {
        var month = MonthOf(clock.GetUtcNow());
        var choices = await ChooseAsync(partyId, month, cancellationToken);
        if (settle && choices.Any(choice => !choice.Settled))
        {
            // The transaction holds SQLite's write lock from its start: what is read again here stays true.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            choices = await ChooseAsync(partyId, month, cancellationToken);
            db.FreePhotos.AddRange(choices.Where(choice => !choice.Settled)
                .Select(choice => new FreePhotosRow { Person = choice.Person, Month = month, PartyId = choice.PartyId }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return choices.Any(choice => choice.PartyId == partyId);
    }

    /// <summary>The calendar month in UTC, as RecognitionService counts its photos.</summary>
    internal static int MonthOf(DateTimeOffset time) => time.UtcDateTime.Year * 12 + time.UtcDateTime.Month;

    /// <summary>What <see cref="MonthOf"/> made of a month, such as <c>2026-12</c>.</summary>
    internal static string MonthName(int month) => FormattableString.Invariant($"{(month - 1) / 12:0000}-{(month - 1) % 12 + 1:00}");

    /// <summary>For each owner of the party, the party that has their free photos.</summary>
    private async Task<IReadOnlyList<Choice>> ChooseAsync(Guid partyId, int month, CancellationToken cancellationToken)
    {
        var owners = (await db.Members
            .Where(m => m.PartyId == partyId && m.Role == PartyRole.Owner)
            .Join(db.Accounts, m => m.AccountId, a => a.Id, (m, a) => new { a.Id, a.Provider, a.Subject })
            .ToListAsync(cancellationToken))
            .ToDictionary(a => PersonKey.Of(a.Provider, a.Subject), a => a.Id);
        var persons = owners.Keys.ToList();
        var choices = await db.FreePhotos
            .Where(f => f.Month == month && persons.Contains(f.Person))
            .Select(f => new Choice(f.Person, f.PartyId, true))
            .ToListAsync(cancellationToken);

        var isFreeByDefault = defaultPlan.Plan == PartyPlan.Free;
        foreach (var person in persons.Except(choices.Select(choice => choice.Person)).ToList())
        {
            var accountId = owners[person];
            var longestOwned = await db.Members
                .Where(m => m.AccountId == accountId && m.Role == PartyRole.Owner)
                .Join(
                    db.Parties.Where(p => p.Plan == PartyPlan.Free || (p.Plan == null && isFreeByDefault)),
                    m => m.PartyId, p => p.Id, (m, p) => new { p.Id, m.JoinedAt })
                .OrderBy(p => p.JoinedAt).ThenBy(p => p.Id)
                .Select(p => (Guid?)p.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (longestOwned is { } found)
            {
                choices.Add(new Choice(person, found, false));
            }
        }

        return choices;
    }

    private sealed record Choice(string Person, Guid PartyId, bool Settled);
}
