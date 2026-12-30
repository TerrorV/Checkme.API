using Checkme.DAL.Abstract;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite.Tests;

/// <summary>
/// A throw-away SQLite file with the real service registration and migrations applied.
/// Each <see cref="CreateScope"/> is one request: its own context and repository.
/// </summary>
/// <param name="configure">Extra registrations after the real ones, e.g. options overrides.</param>
public sealed class SqliteDatabase(Action<IServiceCollection>? configure = null) : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"checkme-dal-test-{Guid.NewGuid():N}.db");
    private ServiceProvider? _services;

    public string FilePath => _path;

    /// <summary>Where the pictures are; made with the first one.</summary>
    public string PictureFolder => Path.ChangeExtension(_path, null) + "-pictures";

    public IServiceProvider Services => _services ?? throw new InvalidOperationException("Not initialised.");

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddCheckmeSqlite(_ => $"Data Source={_path}");
        configure?.Invoke(services);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await _services.MigrateCheckmeDatabaseAsync();
    }

    public AsyncServiceScope CreateScope() => Services.CreateAsyncScope();

    /// <summary>Runs <paramref name="action"/> with a repository of its own scope.</summary>
    public Task<T> WithRepository<T>(Func<IListRepository, Task<T>> action) => With(action);

    /// <summary>Runs <paramref name="action"/> with a service of its own scope.</summary>
    public async Task<T> With<TService, T>(Func<TService, Task<T>> action)
        where TService : notnull
    {
        await using var scope = CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-journal", _path + "-wal", _path + "-shm" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        if (Directory.Exists(PictureFolder))
        {
            Directory.Delete(PictureFolder, recursive: true);
        }
    }
}
