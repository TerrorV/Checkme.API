using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="CheckmeDbContext"/> on SQLite. The connection string is
    /// resolved when the context is first created, so configuration overrides
    /// applied after registration (for example in tests) take effect.
    /// </summary>
    public static IServiceCollection AddCheckmeSqlite(
        this IServiceCollection services,
        Func<IServiceProvider, string> connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        services.AddDbContext<CheckmeDbContext>((sp, options) => options.UseSqlite(connectionString(sp)));
        return services;
    }
}
