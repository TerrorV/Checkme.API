using Checkme.DAL.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Checkme.DAL.Sqlite;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="CheckmeDbContext"/> on SQLite and the <see cref="IListRepository"/> on top of it.
    /// The connection string is resolved when the context is first created, so configuration overrides
    /// applied after registration (for example in tests) take effect.
    /// </summary>
    public static IServiceCollection AddCheckmeSqlite(
        this IServiceCollection services,
        Func<IServiceProvider, string> connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        services.AddDbContext<CheckmeDbContext>((sp, options) => options.UseSqlite(connectionString(sp)));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ListWriteLocks>();
        services.TryAddScoped<IListRepository, ListRepository>();
        return services;
    }

    /// <summary>Creates the database file if needed and applies pending migrations (D5: migrations at startup).</summary>
    public static async Task MigrateCheckmeDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
    }
}
