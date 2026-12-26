using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Checkme.Accounts;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the accounts database and the stores on top of it.</summary>
    public static IServiceCollection AddAccountsSqlite(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<AccountsDbContext>(options => options.UseSqlite(connectionString));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<SessionStore>();
        services.TryAddScoped<PartyStore>();
        services.TryAddScoped<InvitationStore>();
        services.TryAddScoped<DocumentStore>();
        services.TryAddScoped<InventoryStore>();
        return services;
    }

    /// <summary>Creates the database file if needed and applies pending migrations.</summary>
    public static async Task MigrateAccountsDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDbContext>().Database.MigrateAsync(cancellationToken);
    }
}
