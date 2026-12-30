using Checkme.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Checkme.Accounts;

/// <summary>
/// For removing what is left in the database's files of deleted parties, accounts and members (accounts-v1.md, "Deleted
/// means"). Every such deletion notes itself down (<see cref="TraceRow"/>); one pass is enough for all that are noted.
/// Not for callers from outside.
/// </summary>
public sealed class TraceStore(AccountsDbContext db)
{
    /// <summary>The last deletion that may have left traces; null when none has.</summary>
    public Task<long?> FindLastAsync(CancellationToken cancellationToken) =>
        db.Traces.MaxAsync(t => (long?)t.Id, cancellationToken);

    /// <inheritdoc cref="DeletedTraces.RewriteFileAsync"/>
    public Task RewriteFileAsync(CancellationToken cancellationToken) => db.Database.RewriteFileAsync(cancellationToken);

    /// <inheritdoc cref="DeletedTraces.TryEmptyLogAsync"/>
    public Task<bool> TryEmptyLogAsync(CancellationToken cancellationToken) => db.Database.TryEmptyLogAsync(cancellationToken);

    /// <summary>The file was written anew after the deletion <paramref name="last"/>, and then the log was emptied.</summary>
    public Task ConfirmAsync(long last, CancellationToken cancellationToken) =>
        db.Traces.Where(t => t.Id <= last).ExecuteDeleteAsync(cancellationToken);
}
