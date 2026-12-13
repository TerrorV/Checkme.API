using Checkme.DAL.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Checkme.API;

/// <summary>
/// Healthy when the SQLite database can be opened and queried. Runs a real query
/// instead of <c>CanConnectAsync</c>, which for SQLite only reports whether the file
/// exists yet (it is created on first open; migrations arrive with CM-011).
/// </summary>
public sealed class DatabaseHealthCheck(CheckmeDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Database is not reachable.", ex);
        }
    }
}
