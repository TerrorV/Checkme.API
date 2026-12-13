using Microsoft.EntityFrameworkCore;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// EF Core context for the Checkme SQLite database. Tables, migrations and the
/// repository arrive with CM-011; for now it only backs the health check.
/// </summary>
public sealed class CheckmeDbContext(DbContextOptions<CheckmeDbContext> options) : DbContext(options)
{
}
