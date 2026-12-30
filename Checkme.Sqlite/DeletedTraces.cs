using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Checkme.Sqlite;

/// <summary>
/// Removes what is left in a database's files of names that no row has any more. <see cref="SecureDelete"/> overwrites
/// deleted rows, but when SQLite moves rows between pages it leaves their old bytes in the unused part of a page that stays;
/// and the write-ahead log has the pages as they were until it happens to be written over. So first
/// <see cref="RewriteFileAsync"/>, then <see cref="TryEmptyLogAsync"/>.
/// </summary>
public static class DeletedTraces
{
    private const int Attempts = 20;
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(50);

    /// <summary><c>VACUUM</c>: writes the whole file anew from the rows there are. Writers wait for it, readers do not.</summary>
    public static Task RewriteFileAsync(this DatabaseFacade database, CancellationToken cancellationToken) =>
        database.ExecuteSqlRawAsync("VACUUM", cancellationToken);

    /// <summary>
    /// Moves everything from the log into the file and cuts the log to nothing. Most reads are over in a moment, so it is
    /// tried for a second; false when somebody is reading all that time.
    /// </summary>
    public static async Task<bool> TryEmptyLogAsync(this DatabaseFacade database, CancellationToken cancellationToken)
    {
        await database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            for (var attempt = 1; ; attempt++)
            {
                if (await command.ExecuteScalarAsync(cancellationToken) is 0L) // the first column says "busy"
                {
                    return true;
                }

                if (attempt == Attempts)
                {
                    return false;
                }

                await Task.Delay(Retry, cancellationToken);
            }
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }
}
