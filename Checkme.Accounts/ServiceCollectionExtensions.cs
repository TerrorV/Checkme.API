using Checkme.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Checkme.Accounts;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the accounts database and the stores on top of it.</summary>
    /// <param name="defaultPlan">The plan of parties for which the operator has not chosen one.</param>
    /// <param name="limits">None when left out.</param>
    public static IServiceCollection AddAccountsSqlite(
        this IServiceCollection services, string connectionString, PartyPlan defaultPlan, AccountLimits? limits = null)
    {
        services.AddSingleton(new DefaultPlan(defaultPlan));
        services.AddSingleton(limits ?? new AccountLimits());
        services.AddDbContext<AccountsDbContext>(options => options.UseSqlite(connectionString).AddInterceptors(SecureDelete.Instance));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<SessionStore>();
        services.TryAddScoped<PartyStore>();
        services.TryAddScoped<InvitationStore>();
        services.TryAddScoped<DocumentStore>();
        services.TryAddScoped<InventoryStore>();
        services.TryAddScoped<PlanStore>();
        services.TryAddScoped<FreePhotoStore>();
        services.TryAddScoped<ExportStore>();
        services.TryAddScoped<RecordStore>();
        services.TryAddScoped<TraceStore>();
        return services;
    }

    /// <summary>Creates the database file if needed and applies pending migrations.</summary>
    public static async Task MigrateAccountsDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDbContext>().Database.MigrateAsync(cancellationToken);
    }
}
