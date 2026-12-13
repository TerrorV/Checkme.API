using Checkme.BL.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Checkme.DAL.Sqlite.Tests;

/// <summary>CM-015: the change log keeps the last N changes per list, trimmed on write (api-v2.md rule 9).</summary>
public sealed class ChangeLogRetentionTests : IAsyncLifetime
{
    private const int Keep = 3;

    private readonly SqliteDatabase _db = new(services =>
        services.Configure<ChangeLogOptions>(o => o.MaxChangesPerList = Keep));

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Nothing_is_trimmed_until_the_log_is_full()
    {
        var listId = await NewList();
        await AddItems(listId, Keep);

        Assert.Equal([1, 2, 3], await StoredVersions(listId));
        var changes = await Changes(listId, 0);
        Assert.False(changes.SinceTooOld);
        Assert.Equal(0, changes.OldestSince);
        Assert.Equal([1, 2, 3], changes.Changes.Select(c => c.Version));
    }

    [Fact]
    public async Task Each_write_keeps_only_the_last_N_changes()
    {
        var listId = await NewList();
        await AddItems(listId, Keep + 1);
        Assert.Equal([2, 3, 4], await StoredVersions(listId));

        await AddItems(listId, 1);
        Assert.Equal([3, 4, 5], await StoredVersions(listId));
    }

    [Fact]
    public async Task A_batch_with_more_than_N_changes_keeps_its_last_N()
    {
        var listId = await NewList();

        var result = await _db.WithRepository(r => r.ApplyAsync(listId,
            [.. Enumerable.Range(0, Keep + 4).Select(i => Op.Add(Guid.NewGuid(), Guid.NewGuid(), $"item {i}"))]));

        // The response still reports every change of the batch; only the stored log is trimmed.
        Assert.Equal(Keep + 4, result!.Changes.Count);
        Assert.Equal([5, 6, 7], await StoredVersions(listId));
    }

    [Fact]
    public async Task Boundary_since_one_before_the_oldest_kept_change_is_answered_and_one_less_is_too_old()
    {
        var listId = await NewList();
        await AddItems(listId, 5); // keeps 3, 4, 5

        var boundary = await Changes(listId, 2);
        Assert.False(boundary.SinceTooOld);
        Assert.Equal((5, 2), (boundary.Version, boundary.OldestSince));
        Assert.Equal([3, 4, 5], boundary.Changes.Select(c => c.Version));

        var tooOld = await Changes(listId, 1);
        Assert.True(tooOld.SinceTooOld);
        Assert.Equal((5, 2), (tooOld.Version, tooOld.OldestSince));
        Assert.Empty(tooOld.Changes);
        Assert.True((await Changes(listId, 0)).SinceTooOld);

        Assert.Equal([5], (await Changes(listId, 4)).Changes.Select(c => c.Version));
        Assert.Empty((await Changes(listId, 5)).Changes);
        Assert.False((await Changes(listId, 99)).SinceTooOld);
    }

    [Fact]
    public async Task Writes_without_changes_do_not_trim()
    {
        var listId = await NewList();
        var milk = Guid.NewGuid();
        await _db.WithRepository(r => r.ApplyAsync(listId, [Op.Add(Guid.NewGuid(), milk, "Milk")]));
        await AddItems(listId, Keep - 1);

        var noop = await _db.WithRepository(r => r.ApplyAsync(listId, [Op.SetState(Guid.NewGuid(), milk, ItemState.Outstanding)]));

        Assert.Equal(OpStatus.Noop, noop!.Results[0].Status);
        Assert.Equal([1, 2, 3], await StoredVersions(listId));
    }

    [Fact]
    public async Task Trimming_one_list_leaves_other_lists_alone()
    {
        var busy = await NewList();
        var quiet = await NewList();
        await AddItems(quiet, 2);

        await AddItems(busy, Keep + 5);

        Assert.Equal([1, 2], await StoredVersions(quiet));
        Assert.Equal([6, 7, 8], await StoredVersions(busy));
    }

    [Fact]
    public async Task Default_retention_keeps_the_last_1000_changes()
    {
        await using var db = new SqliteDatabase();
        await db.InitializeAsync();
        Assert.Equal(1000, db.Services.GetRequiredService<IOptions<ChangeLogOptions>>().Value.MaxChangesPerList);
        var listId = Guid.NewGuid();
        Assert.True(await db.WithRepository(r => r.CreateAsync(listId)));

        // 1,001 changes in batches of 100 (the batch limit).
        for (var added = 0; added < 1001; added += 100)
        {
            var count = Math.Min(100, 1001 - added);
            await db.WithRepository(r => r.ApplyAsync(listId,
                [.. Enumerable.Range(added, count).Select(i => Op.Add(Guid.NewGuid(), Guid.NewGuid(), $"item {i}"))]));
        }

        var kept = await db.WithRepository(r => r.GetChangesAsync(listId, 1));
        Assert.False(kept!.SinceTooOld);
        Assert.Equal(Enumerable.Range(2, 1000), kept.Changes.Select(c => c.Version));
        Assert.True((await db.WithRepository(r => r.GetChangesAsync(listId, 0)))!.SinceTooOld);
    }

    [Fact]
    public async Task Retention_below_one_is_refused()
    {
        await using var db = new SqliteDatabase(services =>
            services.Configure<ChangeLogOptions>(o => o.MaxChangesPerList = 0));
        await db.InitializeAsync();

        Assert.Throws<OptionsValidationException>(() =>
            db.Services.GetRequiredService<IOptions<ChangeLogOptions>>().Value);
    }

    private async Task<Guid> NewList()
    {
        var id = Guid.NewGuid();
        Assert.True(await _db.WithRepository(r => r.CreateAsync(id)));
        return id;
    }

    /// <summary>One write per item, so each write adds exactly one change.</summary>
    private async Task AddItems(Guid listId, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var result = await _db.WithRepository(r => r.ApplyAsync(listId, [Op.Add(Guid.NewGuid(), Guid.NewGuid(), $"item {Guid.NewGuid()}")]));
            Assert.Equal(OpStatus.Applied, result!.Results[0].Status);
        }
    }

    private async Task<Abstract.ChangesSince> Changes(Guid listId, int since)
    {
        var changes = await _db.WithRepository(r => r.GetChangesAsync(listId, since));
        Assert.NotNull(changes);
        return changes;
    }

    private async Task<List<int>> StoredVersions(Guid listId)
    {
        await using var scope = _db.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
        return await context.Changes.Where(c => c.ListId == listId).OrderBy(c => c.Version).Select(c => c.Version).ToListAsync();
    }
}
