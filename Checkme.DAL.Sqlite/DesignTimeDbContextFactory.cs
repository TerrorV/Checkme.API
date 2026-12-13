using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// Lets <c>dotnet ef migrations add &lt;Name&gt; --project Checkme.DAL.Sqlite</c> build the model without
/// starting the API. The connection string is never opened by that command.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CheckmeDbContext>
{
    public CheckmeDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<CheckmeDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
