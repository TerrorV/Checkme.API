using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite.Tests;

/// <summary>CM-147: a store written before the aisle column existed keeps its data, has no aisles and accepts one.</summary>
public sealed class SectionAisleMigrationTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"checkme-section-aisle-migration-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Store_from_before_aisles_keeps_its_data_and_accepts_an_aisle()
    {
        var services = new ServiceCollection();
        services.AddCheckmeSqlite(_ => $"Data Source={_path}");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        var repository = scope.ServiceProvider.GetRequiredService<IStoreRepository>();
        Guid storeId = Guid.NewGuid(), dairy = Guid.NewGuid(), bakery = Guid.NewGuid(), removed = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);

        await db.GetService<IMigrator>().MigrateAsync("Pictures");
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO stores (id, version, name, map_columns, map_rows, created_at) VALUES ({storeId}, 7, 'Shop', 10, 8, {at})");
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO store_sections (store_id, id, position, name, box_x, box_y, box_width, box_height, removed) VALUES
            ({storeId}, {dairy}, 1, 'Dairy', 0, 0, 2, 2, 0),
            ({storeId}, {bakery}, 0, 'Bakery', NULL, NULL, NULL, NULL, 0),
            ({storeId}, {removed}, 0, 'Gone', NULL, NULL, NULL, NULL, 1)
            """);
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO store_placements (store_id, name, section_id) VALUES ({storeId}, 'Milk', {dairy})");

        await provider.MigrateCheckmeDatabaseAsync();

        var before = (await repository.GetAsync(storeId))!;
        Assert.Equal((7, "Shop"), (before.Version, before.Name));
        Assert.Equal(new StoreMap(10, 8), before.Map);
        Assert.Equal([new Section(bakery, "Bakery"), new Section(dairy, "Dairy", new Box(0, 0, 2, 2))], before.Sections);
        Assert.All(before.Sections, s => Assert.Null(s.Aisle));
        Assert.Equal([removed], before.RemovedSectionIds);
        Assert.Equal(new Placement("Milk", null, dairy), Assert.Single(before.Placements));

        await repository.ApplyAsync(storeId, [StoreOp.SetAisle(Guid.NewGuid(), dairy, 4)]);

        var after = (await repository.GetAsync(storeId))!;
        Assert.Equal(8, after.Version);
        Assert.Equal([new Section(bakery, "Bakery"), new Section(dairy, "Dairy", new Box(0, 0, 2, 2), 4)], after.Sections);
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
