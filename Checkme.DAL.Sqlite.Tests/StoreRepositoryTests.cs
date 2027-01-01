using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite.Tests;

public sealed class StoreRepositoryTests : IAsyncLifetime
{
    private const string BarcodeA = "3800000000017";
    private const string BarcodeB = "3800000000024";

    private readonly SqliteDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    private static Guid Id() => Guid.NewGuid();

    /// <summary>Runs <paramref name="action"/> as one request: with a repository of its own scope.</summary>
    private async Task<T> With<T>(Func<IStoreRepository, Task<T>> action)
    {
        await using var scope = _db.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<IStoreRepository>());
    }

    private async Task<Guid> NewStore()
    {
        var id = Id();
        Assert.True(await With(r => r.CreateAsync(id, "Shop")));
        return id;
    }

    private async Task<StoreApplyResult> Apply(Guid storeId, params StoreOp[] ops)
    {
        var result = await With(r => r.ApplyAsync(storeId, ops));
        Assert.NotNull(result);
        return result;
    }

    private async Task<Store> Get(Guid storeId)
    {
        var store = await With(r => r.GetAsync(storeId));
        Assert.NotNull(store);
        return store;
    }

    [Fact]
    public async Task Twenty_parallel_batches_on_one_store_lose_nothing()
    {
        const int batches = 20;
        const int opsPerBatch = 5;
        var storeId = await NewStore();
        var shared = Id();
        await Apply(storeId, StoreOp.AddSection(Id(), shared, "Shared"));

        // Each batch adds a section with products of its own, and writes the shared section's row and the shared product.
        var batchOps = Enumerable.Range(0, batches).Select(b =>
        {
            var section = Id();
            return new[]
            {
                StoreOp.AddSection(Id(), section, $"Section {b}", shared),
                StoreOp.Place(Id(), $"Product {b}a", section, $"{10000000 + b}"),
                StoreOp.Place(Id(), $"Product {b}b", section),
                StoreOp.Place(Id(), "Shared product", section, BarcodeA),
                StoreOp.RenameSection(Id(), shared, $"Shared by {b}"),
            };
        }).ToList();

        using var start = new ManualResetEventSlim(false);
        var tasks = batchOps.Select(ops => Task.Run(async () =>
        {
            start.Wait();
            return await Apply(storeId, ops);
        })).ToList();
        start.Set();
        var results = (await Task.WhenAll(tasks)).ToList();

        Assert.All(results, r => Assert.All(r.Results, o => Assert.Equal(StoreOpStatus.Applied, o.Status)));
        const int expectedVersion = 1 + batches * opsPerBatch;
        Assert.Equal(
            Enumerable.Range(1, batches).Select(b => 1 + b * opsPerBatch),
            results.Select(r => r.Version).Order());

        var store = await Get(storeId);
        Assert.Equal(expectedVersion, store.Version);
        Assert.Equal(2 * batches + 1, store.Placements.Count);
        foreach (var ops in batchOps)
        {
            Assert.Contains(new Section(ops[0].SectionId!.Value, ops[0].Name!), store.Sections);
            Assert.Contains(new Placement(ops[1].Name!, ops[1].Barcode, ops[0].SectionId!.Value), store.Placements);
            Assert.Contains(new Placement(ops[2].Name!, null, ops[0].SectionId!.Value), store.Placements);
        }

        // Every section went in front of the shared one in order of arrival, and the last batch wins what they share.
        var arrival = batchOps.Zip(results).OrderBy(x => x.Second.Version).Select(x => x.First).ToList();
        Assert.Equal([.. arrival.Select(ops => ops[0].Name!), arrival[^1][4].Name!], store.Sections.Select(s => s.Name));
        Assert.Equal(arrival[^1][0].SectionId, store.FindPlacement("Shared product")!.SectionId);

        await using var scope = _db.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        Assert.Equal(expectedVersion, await context.StoreAppliedOps.CountAsync(a => a.StoreId == storeId));
        Assert.Equal(0, _db.Services.GetRequiredService<StoreWriteLocks>().ActiveCount);
    }

    [Fact]
    public async Task A_read_during_writes_is_of_one_version()
    {
        var storeId = await NewStore();

        // Version 3n+2 holds one section with one product, version 3n holds nothing; 3n+1 exists only inside a batch.
        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 60; i++)
            {
                var section = Id();
                await Apply(storeId, StoreOp.AddSection(Id(), section, "Dairy"), StoreOp.Place(Id(), "Milk", section));
                await Apply(storeId, StoreOp.RemoveSection(Id(), section));
            }
        });

        do
        {
            var store = await Get(storeId);
            var expected = store.Version % 3 == 2 ? 1 : 0;
            Assert.Equal((expected, expected), (store.Sections.Count, store.Placements.Count));
            Assert.All(store.Placements, p => Assert.Equal(store.Sections[0].Id, p.SectionId));
        }
        while (!writer.IsCompleted);

        await writer;
        Assert.Equal(180, (await Get(storeId)).Version);
    }

    [Fact]
    public async Task Create_returns_false_for_an_existing_id_and_keeps_the_store()
    {
        var storeId = await NewStore();

        Assert.False(await With(r => r.CreateAsync(storeId, "Other")));

        var store = await Get(storeId);
        Assert.Equal(("Shop", 0), (store.Name, store.Version));
        Assert.Empty(store.Sections);
        Assert.Empty(store.Placements);
    }

    [Fact]
    public async Task Unknown_store_returns_null_everywhere()
    {
        Assert.Null(await With(r => r.GetAsync(Id())));
        Assert.Null(await With(r => r.GetVersionAsync(Id())));
        Assert.Null(await With(r => r.ApplyAsync(Id(), [StoreOp.RenameStore(Id(), "Shop")])));
    }

    [Fact]
    public async Task Everything_round_trips_and_changes_are_written_back()
    {
        var storeId = await NewStore();
        Guid a = Id(), b = Id(), c = Id();
        await Apply(storeId,
            StoreOp.RenameStore(Id(), "Пазар"),
            StoreOp.AddSection(Id(), a, "A"),
            StoreOp.AddSection(Id(), b, "B"),
            StoreOp.AddSection(Id(), c, "C"),
            StoreOp.Place(Id(), "мляко", a, BarcodeA),
            StoreOp.Place(Id(), "Хляб", b, BarcodeB),
            StoreOp.Place(Id(), "Сол", c));

        // The barcodes change places, a name changes case, a product goes and the last section comes first.
        await Apply(storeId,
            StoreOp.Place(Id(), "Мляко", c, BarcodeB),
            StoreOp.Place(Id(), "Хляб", b, BarcodeA),
            StoreOp.Unplace(Id(), "СОЛ"),
            StoreOp.MoveSection(Id(), c, a),
            StoreOp.RenameSection(Id(), a, "Млечни"));

        var store = await Get(storeId);
        Assert.Equal(("Пазар", 12), (store.Name, store.Version));
        Assert.Equal(12, await With(r => r.GetVersionAsync(storeId)));
        Assert.Equal([new Section(c, "C"), new Section(a, "Млечни"), new Section(b, "B")], store.Sections);
        Assert.Equal(
            [new Placement("Мляко", BarcodeB, c), new Placement("Хляб", BarcodeA, b)],
            store.Placements);
    }

    [Fact]
    public async Task Map_and_boxes_round_trip_and_are_cleared()
    {
        var storeId = await NewStore();
        Guid a = Id(), b = Id();
        await Apply(storeId,
            StoreOp.AddSection(Id(), a, "A"),
            StoreOp.AddSection(Id(), b, "B"),
            StoreOp.SetMap(Id(), new StoreMap(10, 8, new Cell(9, 7))),
            StoreOp.SetBox(Id(), a, new Box(1, 2, 3, 4)),
            StoreOp.SetBox(Id(), b, new Box(0, 0, 10, 8)));

        var drawn = await Get(storeId);
        Assert.Equal(new StoreMap(10, 8, new Cell(9, 7)), drawn.Map);
        Assert.Equal([new Section(a, "A", new Box(1, 2, 3, 4)), new Section(b, "B", new Box(0, 0, 10, 8))], drawn.Sections);

        // The big box and the entrance go, so the map can shrink; a removed section keeps no box in its row.
        await Apply(storeId, StoreOp.RemoveSection(Id(), b), StoreOp.SetMap(Id(), new StoreMap(4, 6)));
        var shrunk = await Get(storeId);
        Assert.Equal(new StoreMap(4, 6), shrunk.Map);
        Assert.Equal([new Section(a, "A", new Box(1, 2, 3, 4))], shrunk.Sections);
        await using var scope = _db.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        var removed = await context.Sections.AsNoTracking().SingleAsync(s => s.StoreId == storeId && s.Id == b);
        Assert.Equal((null, null, null, null), (removed.BoxX, removed.BoxY, removed.BoxWidth, removed.BoxHeight));

        await Apply(storeId, StoreOp.SetMap(Id()));
        var cleared = await Get(storeId);
        Assert.Null(cleared.Map);
        Assert.Equal([new Section(a, "A")], cleared.Sections);
    }

    [Fact]
    public async Task Aisles_round_trip_and_are_cleared()
    {
        var storeId = await NewStore();
        Guid a = Id(), b = Id(), c = Id();
        await Apply(storeId,
            StoreOp.AddSection(Id(), a, "A"),
            StoreOp.AddSection(Id(), b, "B"),
            StoreOp.AddSection(Id(), c, "C"),
            StoreOp.SetAisle(Id(), a, 99),
            StoreOp.SetAisle(Id(), b, 1),
            StoreOp.SetAisle(Id(), c, 1));
        Assert.Equal(
            [new Section(a, "A", Aisle: 99), new Section(b, "B", Aisle: 1), new Section(c, "C", Aisle: 1)],
            (await Get(storeId)).Sections);

        // A removed section keeps no aisle in its row.
        await Apply(storeId, StoreOp.SetAisle(Id(), a, 2), StoreOp.SetAisle(Id(), b), StoreOp.RemoveSection(Id(), c));

        Assert.Equal([new Section(a, "A", Aisle: 2), new Section(b, "B")], (await Get(storeId)).Sections);
        await using var scope = _db.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        Assert.Null((await context.Sections.AsNoTracking().SingleAsync(s => s.StoreId == storeId && s.Id == c)).Aisle);
    }

    [Fact]
    public async Task Removed_section_ids_stay_used_across_requests()
    {
        var storeId = await NewStore();
        Guid removed = Id(), removedAtOnce = Id();
        await Apply(storeId, StoreOp.AddSection(Id(), removed, "A"), StoreOp.Place(Id(), "Milk", removed));
        await Apply(storeId,
            StoreOp.RemoveSection(Id(), removed),
            StoreOp.AddSection(Id(), removedAtOnce, "B"),
            StoreOp.RemoveSection(Id(), removedAtOnce));

        var again = await Apply(storeId,
            StoreOp.AddSection(Id(), removed, "A"),
            StoreOp.AddSection(Id(), removedAtOnce, "B"),
            StoreOp.Place(Id(), "Milk", removed));

        Assert.Equal(
            [StoreOpStatus.Duplicate, StoreOpStatus.Duplicate, StoreOpStatus.Rejected],
            again.Results.Select(r => r.Status));
        var store = await Get(storeId);
        Assert.Equal(5, store.Version);
        Assert.Empty(store.Sections);
        Assert.Empty(store.Placements);
    }

    [Fact]
    public async Task Repeated_ops_are_duplicates_across_requests_with_their_reason()
    {
        var storeId = await NewStore();
        var applied = StoreOp.AddSection(Id(), Id(), "Dairy");
        var rejected = StoreOp.Place(Id(), "Milk", Id());
        await Apply(storeId, applied, rejected);

        var repeat = await Apply(storeId, applied, rejected);

        Assert.Equal(1, repeat.Version);
        Assert.Equal(
            [
                new StoreOpResult(applied.OpId, StoreOpStatus.Duplicate),
                new StoreOpResult(rejected.OpId, StoreOpStatus.Duplicate, StoreOpReasons.NotFound),
            ],
            repeat.Results);
    }

    [Fact]
    public async Task Malformed_batch_stores_nothing()
    {
        var storeId = await NewStore();

        await Assert.ThrowsAsync<ArgumentException>(() => Apply(storeId,
            StoreOp.AddSection(Id(), Id(), "Dairy"),
            StoreOp.AddSection(Id(), Id(), "")));

        Assert.Empty((await Get(storeId)).Sections);
    }

    [Fact]
    public async Task One_repository_can_read_write_and_read_again()
    {
        var storeId = await NewStore();

        var versions = await With(async r => new[]
        {
            (await r.GetAsync(storeId))!.Version,
            (await r.ApplyAsync(storeId, [StoreOp.RenameStore(Id(), "New")]))!.Version,
            (await r.GetAsync(storeId))!.Version,
        });

        Assert.Equal([0, 1, 1], versions);
    }
}
