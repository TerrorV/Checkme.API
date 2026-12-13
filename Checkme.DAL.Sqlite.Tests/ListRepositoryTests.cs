using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite.Tests;

public sealed class ListRepositoryTests : IAsyncLifetime
{
    private readonly SqliteDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Twenty_parallel_batches_on_one_list_lose_no_op_and_keep_versions_contiguous()
    {
        const int batches = 20;
        const int addsPerBatch = 4;
        const int changesPerBatch = addsPerBatch + 1;
        var listId = Guid.NewGuid();
        var sharedItem = Guid.NewGuid();
        Assert.True(await _db.WithRepository(r => r.CreateAsync(listId)));
        await _db.WithRepository(r => r.ApplyAsync(listId, [Op.Add(Guid.NewGuid(), sharedItem, "shared")]));

        // Each batch adds its own items and renames the shared item: every op changes something,
        // and the rename makes the batches write the same row.
        var batchOps = Enumerable.Range(0, batches)
            .Select(b => (IReadOnlyList<Op>)
            [
                .. Enumerable.Range(0, addsPerBatch).Select(i => Op.Add(Guid.NewGuid(), Guid.NewGuid(), $"batch {b} item {i}")),
                Op.Rename(Guid.NewGuid(), sharedItem, $"shared by batch {b}"),
            ])
            .ToList();

        using var start = new ManualResetEventSlim(false);
        var tasks = batchOps
            .Select(ops => Task.Run(async () =>
            {
                start.Wait();
                return await _db.WithRepository(r => r.ApplyAsync(listId, ops));
            }))
            .ToList();
        start.Set();
        var results = (await Task.WhenAll(tasks)).Select(r => r!).ToList();

        // No lost op: every op of every batch was applied and stored.
        Assert.All(results, r => Assert.All(r.Results, o => Assert.Equal(OpStatus.Applied, o.Status)));
        const int expectedVersion = 1 + batches * changesPerBatch;
        var list = await _db.WithRepository(r => r.GetAsync(listId));
        Assert.NotNull(list);
        Assert.Equal(expectedVersion, list.Version);
        Assert.Equal(1 + batches * addsPerBatch, list.LiveItems.Count());
        foreach (var ops in batchOps)
        {
            foreach (var add in ops.Where(o => o.Type == OpType.Add))
            {
                Assert.Equal(add.Name, list.Find(add.ItemId)?.Name);
            }
        }

        await using (var scope = _db.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
            Assert.Equal(1 + batches * changesPerBatch, await context.AppliedOps.CountAsync(a => a.ListId == listId));
        }

        // Versions contiguous: the log holds exactly 1..N, each batch got a block of consecutive versions.
        var changes = await _db.WithRepository(r => r.GetChangesAsync(listId, 0));
        Assert.NotNull(changes);
        Assert.Equal(expectedVersion, changes.Version);
        Assert.Equal(Enumerable.Range(1, expectedVersion), changes.Changes.Select(c => c.Version));
        Assert.All(changes.Changes, c => Assert.Equal($"{listId}:{c.Version}", c.ChangeId));
        var batchEnds = results.Select(r => r.Version).Order().ToList();
        Assert.Equal(Enumerable.Range(1, batches).Select(b => 1 + b * changesPerBatch), batchEnds);
        Assert.All(results, r => Assert.Equal(
            Enumerable.Range(r.Version - changesPerBatch + 1, changesPerBatch),
            r.Changes.Select(c => c.Version)));

        // Rule 8: the batch that arrived last (highest version) wins the shared item's name.
        var last = batchOps[results.FindIndex(r => r.Version == expectedVersion)];
        Assert.Equal(last[^1].Name, list.Find(sharedItem)?.Name);
    }

    [Fact]
    public async Task Create_returns_false_when_the_id_exists()
    {
        var listId = Guid.NewGuid();

        Assert.True(await _db.WithRepository(r => r.CreateAsync(listId)));
        Assert.False(await _db.WithRepository(r => r.CreateAsync(listId)));

        var list = await _db.WithRepository(r => r.GetAsync(listId));
        Assert.NotNull(list);
        Assert.Equal(0, list.Version);
        Assert.Empty(list.AllItems);
    }

    [Fact]
    public async Task Unknown_list_returns_null_everywhere()
    {
        var listId = Guid.NewGuid();

        Assert.Null(await _db.WithRepository(r => r.GetAsync(listId)));
        Assert.Null(await _db.WithRepository(r => r.ApplyAsync(listId, [Op.Add(Guid.NewGuid(), Guid.NewGuid(), "milk")])));
        Assert.Null(await _db.WithRepository(r => r.GetChangesAsync(listId, 0)));
    }

    [Fact]
    public async Task Items_round_trip_with_every_field_in_insertion_order()
    {
        var listId = await NewList();
        Guid milk = Guid.NewGuid(), flour = Guid.NewGuid(), eggs = Guid.NewGuid();

        await Apply(listId,
            Op.Add(Guid.NewGuid(), milk, "Milk", 1.5m, Unit.L),
            Op.Add(Guid.NewGuid(), flour, "Flour", 0.125m, Unit.Kg),
            Op.Add(Guid.NewGuid(), eggs, "Eggs"),
            Op.SetState(Guid.NewGuid(), flour, ItemState.Done));

        var list = await _db.WithRepository(r => r.GetAsync(listId));
        Assert.NotNull(list);
        Assert.Equal(4, list.Version);
        Assert.Equal([milk, flour, eggs], list.AllItems.Select(i => i.Id));
        var storedFlour = list.Find(flour)!;
        Assert.Equal(("Flour", ItemState.Done, 0.125m, (Unit?)Unit.Kg), (storedFlour.Name, storedFlour.State, storedFlour.Quantity, storedFlour.Unit));
        Assert.Null(list.Find(eggs)!.Quantity);
        Assert.Null(list.Find(eggs)!.Unit);
    }

    [Fact]
    public async Task Replayed_ops_return_the_stored_result_as_duplicate_across_requests()
    {
        var listId = await NewList();
        var add = Op.Add(Guid.NewGuid(), Guid.NewGuid(), "Milk");
        var rejected = Op.Rename(Guid.NewGuid(), Guid.NewGuid(), "Nothing");

        var first = await Apply(listId, add, rejected);
        var replay = await Apply(listId, add, rejected);

        Assert.Equal([OpStatus.Applied, OpStatus.Rejected], first.Results.Select(r => r.Status));
        Assert.Equal([OpStatus.Duplicate, OpStatus.Duplicate], replay.Results.Select(r => r.Status));
        Assert.Equal(OpReasons.NotFound, replay.Results[1].Reason);
        Assert.Equal(1, replay.Version);
        Assert.Empty(replay.Changes);
    }

    [Fact]
    public async Task Removed_items_stay_stored_and_never_return()
    {
        var listId = await NewList();
        var milk = Guid.NewGuid();
        await Apply(listId, Op.Add(Guid.NewGuid(), milk, "Milk"), Op.Remove(Guid.NewGuid(), milk));

        var list = await _db.WithRepository(r => r.GetAsync(listId));
        Assert.NotNull(list);
        Assert.True(list.Find(milk)!.Removed);
        Assert.Empty(list.LiveItems);

        var again = await Apply(listId,
            Op.Add(Guid.NewGuid(), milk, "Milk"),
            Op.SetState(Guid.NewGuid(), milk, ItemState.Done));
        Assert.Equal(OpStatus.Duplicate, again.Results[0].Status);
        Assert.Equal((OpStatus.Rejected, OpReasons.NotFound), (again.Results[1].Status, again.Results[1].Reason));
        Assert.Equal(2, again.Version);
    }

    [Fact]
    public async Task Noop_and_rejected_ops_store_their_result_without_a_version_bump()
    {
        var listId = await NewList();
        var milk = Guid.NewGuid();
        await Apply(listId, Op.Add(Guid.NewGuid(), milk, "Milk"));
        var noop = Op.SetState(Guid.NewGuid(), milk, ItemState.Outstanding);

        var result = await Apply(listId, noop);
        var replay = await Apply(listId, noop);

        Assert.Equal((OpStatus.Noop, 1), (result.Results[0].Status, result.Version));
        Assert.Equal((OpStatus.Duplicate, 1), (replay.Results[0].Status, replay.Version));
        var changes = await _db.WithRepository(r => r.GetChangesAsync(listId, 0));
        Assert.Single(changes!.Changes);
    }

    [Fact]
    public async Task Malformed_batch_throws_and_stores_nothing()
    {
        var listId = await NewList();

        await Assert.ThrowsAsync<ArgumentException>(() => _db.WithRepository(r => r.ApplyAsync(listId,
        [
            Op.Add(Guid.NewGuid(), Guid.NewGuid(), "Milk"),
            Op.Add(Guid.NewGuid(), Guid.NewGuid(), "   "),
        ])));

        var list = await _db.WithRepository(r => r.GetAsync(listId));
        Assert.Equal(0, list!.Version);
        Assert.Empty(list.AllItems);
        await using var scope = _db.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<CheckmeDbContext>().AppliedOps.AnyAsync());
    }

    [Fact]
    public async Task Changes_since_returns_later_changes_ascending_with_item_snapshots()
    {
        var listId = await NewList();
        var milk = Guid.NewGuid();
        await Apply(listId, Op.Add(Guid.NewGuid(), milk, "Milk"));
        await Apply(listId, Op.Rename(Guid.NewGuid(), milk, "Oat milk"), Op.SetQuantity(Guid.NewGuid(), milk, 2m, Unit.L));
        await Apply(listId, Op.Remove(Guid.NewGuid(), milk));

        var changes = await _db.WithRepository(r => r.GetChangesAsync(listId, 1));

        Assert.NotNull(changes);
        Assert.Equal(4, changes.Version);
        Assert.Equal(
            [(2, ChangeKind.Renamed), (3, ChangeKind.QuantityChanged), (4, ChangeKind.Removed)],
            changes.Changes.Select(c => (c.Version, c.Kind)));
        Assert.Equal("Oat milk", changes.Changes[0].Item.Name);
        Assert.Null(changes.Changes[0].Item.Quantity);
        Assert.Equal((2m, (Unit?)Unit.L), (changes.Changes[1].Item.Quantity, changes.Changes[1].Item.Unit));
        Assert.True(changes.Changes[2].Item.Removed);
        Assert.Empty((await _db.WithRepository(r => r.GetChangesAsync(listId, 4)))!.Changes);
    }

    [Fact]
    public async Task Writes_to_different_lists_run_in_parallel_without_interference()
    {
        var lists = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            lists.Add(await NewList());
        }

        await Task.WhenAll(lists.SelectMany(id => Enumerable.Range(0, 4).Select(n =>
            Task.Run(() => _db.WithRepository(r => r.ApplyAsync(id, [Op.Add(Guid.NewGuid(), Guid.NewGuid(), $"item {n}")]))))));

        foreach (var id in lists)
        {
            var list = await _db.WithRepository(r => r.GetAsync(id));
            Assert.Equal(4, list!.Version);
            Assert.Equal(4, list.LiveItems.Count());
        }

        Assert.Equal(0, _db.Services.GetRequiredService<ListWriteLocks>().ActiveCount);
    }

    private async Task<Guid> NewList()
    {
        var id = Guid.NewGuid();
        Assert.True(await _db.WithRepository(r => r.CreateAsync(id)));
        return id;
    }

    private async Task<ApplyResult> Apply(Guid listId, params Op[] ops)
    {
        var result = await _db.WithRepository(r => r.ApplyAsync(listId, ops));
        Assert.NotNull(result);
        return result;
    }
}
