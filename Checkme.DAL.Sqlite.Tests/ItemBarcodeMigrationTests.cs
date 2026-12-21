using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite.Tests;

/// <summary>CM-060: a database written before the barcode columns existed keeps its data and accepts barcodes.</summary>
public sealed class ItemBarcodeMigrationTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"checkme-barcode-migration-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Database_from_before_the_barcode_keeps_items_and_changes_and_accepts_barcodes()
    {
        var services = new ServiceCollection();
        services.AddCheckmeSqlite(_ => $"Data Source={_path}");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        var repository = scope.ServiceProvider.GetRequiredService<IListRepository>();
        var listId = Guid.NewGuid();
        var milk = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

        await db.GetService<IMigrator>().MigrateAsync("InitialSchema");
        await db.Database.ExecuteSqlAsync($"INSERT INTO lists (id, version, created_at) VALUES ({listId}, 1, {at})");
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO items (list_id, id, position, name, state, quantity, unit, updated_at, removed)
            VALUES ({listId}, {milk}, 0, 'Milk', 'Outstanding', '1.5', 'L', {at}, 0)
            """);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO changes (list_id, version, kind, at, item_id, item_name, item_state, item_quantity, item_unit, item_updated_at, item_removed)
            VALUES ({listId}, 1, 'Added', {at}, {milk}, 'Milk', 'Outstanding', '1.5', 'L', {at}, 0)
            """);

        await provider.MigrateCheckmeDatabaseAsync();

        var expected = new Item(milk, "Milk", ItemState.Outstanding, 1.5m, Unit.L, at);
        Assert.Equal(expected, Assert.Single((await repository.GetAsync(listId))!.AllItems));
        Assert.Equal(expected, Assert.Single((await repository.GetChangesAsync(listId, 0))!.Changes).Item);

        await repository.ApplyAsync(listId, [Op.SetBarcode(Guid.NewGuid(), milk, "0012345678905")]);

        Assert.Equal("0012345678905", (await repository.GetAsync(listId))!.Find(milk)!.Barcode);
        Assert.Equal(
            [null, "0012345678905"],
            (await repository.GetChangesAsync(listId, 0))!.Changes.Select(c => c.Item.Barcode));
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
