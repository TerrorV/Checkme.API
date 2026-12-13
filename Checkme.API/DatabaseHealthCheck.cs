using Checkme.DAL.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Checkme.API;

/// <summary>
/// Healthy when the SQLite database can be opened and written. A read such as <c>SELECT 1</c> is not enough:
/// SQLite opens a read-only file (or a file in a read-only directory) without complaint and only fails on the
/// first write. The probe takes the write lock (<c>BEGIN IMMEDIATE</c>), creates a table so a page is written
/// and SQLite must be able to write its WAL files (<c>-wal</c>, <c>-shm</c>; the database is in WAL mode) next to the
/// database, then rolls back. Nothing is kept.
/// </summary>
public sealed class DatabaseHealthCheck(CheckmeDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            // Microsoft.Data.Sqlite starts transactions with BEGIN IMMEDIATE, which needs write access.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TABLE main.checkme_health_probe (id INTEGER)", cancellationToken);
            await transaction.RollbackAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Database is not reachable or not writable.", ex);
        }
    }
}
