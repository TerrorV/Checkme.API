using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite.Tests;

/// <summary>CM-081: a store written before the map columns existed keeps its data, has no map and accepts one.</summary>
public sealed class StoreMapMigrationTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"checkme-store-map-migration-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Store_from_before_the_map_keeps_its_data_and_accepts_a_map()
    {
        var services = new ServiceCollection();
        services.AddCheckmeSqlite(_ => $"Data Source={_path}");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        var repository = scope.ServiceProvider.GetRequiredService<IStoreRepository>();
        Guid storeId = Guid.NewGuid(), dairy = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

        await db.GetService<IMigrator>().MigrateAsync("Stores");
        await db.Database.ExecuteSqlAsync($"INSERT INTO stores (id, version, name, created_at) VALUES ({storeId}, 2, 'Shop', {at})");
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO store_sections (store_id, id, position, name, removed) VALUES ({storeId}, {dairy}, 0, 'Dairy', 0)");
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO store_placements (store_id, name, section_id) VALUES ({storeId}, 'Milk', {dairy})");

        await provider.MigrateCheckmeDatabaseAsync();

        var before = (await repository.GetAsync(storeId))!;
        Assert.Equal((2, "Shop"), (before.Version, before.Name));
        Assert.Null(before.Map);
        Assert.Equal(new Section(dairy, "Dairy"), Assert.Single(before.Sections));
        Assert.Equal(new Placement("Milk", null, dairy), Assert.Single(before.Placements));

        await repository.ApplyAsync(storeId, [
            StoreOp.SetMap(Guid.NewGuid(), new StoreMap(10, 8)),
            StoreOp.SetBox(Guid.NewGuid(), dairy, new Box(0, 0, 2, 2)),
        ]);

        var after = (await repository.GetAsync(storeId))!;
        Assert.Equal(new StoreMap(10, 8), after.Map);
        Assert.Equal(new Section(dairy, "Dairy", new Box(0, 0, 2, 2)), Assert.Single(after.Sections));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-journal", _path + "-wal", _path + "-shm" })
        {
            File.Delete(file);
        }
    }
}
