using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// Makes SQLite write zeros over what is deleted or replaced. Otherwise it only marks the space as free, and the names stay
/// readable in the file. It does not reach every trace; <see cref="DocumentEraser"/> removes the rest. A setting of the connection, so it is made whenever one is opened: a name that was changed long
/// before its list is deleted has to be gone too.
/// </summary>
internal sealed class SecureDelete : DbConnectionInterceptor
{
    public static readonly SecureDelete Instance = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = Command(connection);
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = Command(connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DbCommand Command(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON";
        return command;
    }
}
