using Checkme.DAL.Abstract;
using Checkme.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Checkme.DAL.Sqlite;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="CheckmeDbContext"/> on SQLite, with the <see cref="IListRepository"/>, the
    /// <see cref="IPictureRepository"/> (its files are kept beside the database), the <see cref="IStoreRepository"/> and the
    /// <see cref="IDocumentEraser"/> on top of it.
    /// The connection string is resolved when the context is first created, so configuration overrides
    /// applied after registration (for example in tests) take effect. Change-log retention comes from
    /// <see cref="ChangeLogOptions"/> (default 1,000 changes per list); bind it with
    /// <c>services.Configure&lt;ChangeLogOptions&gt;(...)</c>, and <see cref="PictureOptions"/> likewise.
    /// </summary>
    public static IServiceCollection AddCheckmeSqlite(
        this IServiceCollection services,
        Func<IServiceProvider, string> connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        services.AddDbContext<CheckmeDbContext>((sp, options) => options
            .UseSqlite(connectionString(sp))
            .AddInterceptors(SecureDelete.Instance));
        services.AddOptions<ChangeLogOptions>()
            .Validate(o => o.MaxChangesPerList >= 1, "ChangeLog:MaxChangesPerList must be 1 or more.");
        services.AddOptions<PictureOptions>()
            .Validate(o => o.MaxBytesPerList >= 0, "Pictures:MaxBytesPerList must be 0 or more.");
        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => PictureFiles.Beside(connectionString(sp)));
        services.TryAddSingleton<ListWriteLocks>();
        services.TryAddSingleton<StoreWriteLocks>();
        services.TryAddScoped<PictureRepository>();
        services.TryAddScoped<IPictureRepository>(sp => sp.GetRequiredService<PictureRepository>());
        services.TryAddScoped<IListRepository, ListRepository>();
        services.TryAddScoped<IStoreRepository, StoreRepository>();
        services.TryAddScoped<IDocumentEraser, DocumentEraser>();
        return services;
    }

    /// <summary>Creates the database file if needed and applies pending migrations (D5: migrations at startup).</summary>
    public static async Task MigrateCheckmeDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>Deletes the pictures that were uploaded and never used; <see cref="IPictureRepository.DeleteExpiredAsync"/>.</summary>
    public static async Task DeleteExpiredPicturesAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IPictureRepository>().DeleteExpiredAsync(cancellationToken);
    }
}
