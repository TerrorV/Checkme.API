using System.Text;
using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite.Tests;

/// <summary>CM-141: what is deleted is gone from the files too, not only from the answers.</summary>
public sealed class DocumentEraserTests : IAsyncLifetime
{
    private static readonly byte[] Content = [1, 2, 3, 4, 5];

    private readonly ManualClock _clock = new();
    private readonly SqliteDatabase _db;

    public DocumentEraserTests() => _db = new SqliteDatabase(services => services.AddSingleton<TimeProvider>(_clock));

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Nothing_of_a_list_and_a_store_is_left_in_the_files_and_the_others_stay()
    {
        var (list, kept) = (await NewList("Tomatoes"), await NewList("Kept milk"));
        var (store, keptStore) = (await NewStore("Tomato shop"), await NewStore("Kept shop"));

        // Also names it had before: one replaced, one removed, one long enough to need a page of its own.
        var item = Guid.NewGuid();
        await Apply(list, Op.Add(Guid.NewGuid(), item, "Aubergines"));
        await Apply(list, Op.Rename(Guid.NewGuid(), item, "Peppers"));
        await Apply(list, Op.Remove(Guid.NewGuid(), item));
        for (var i = 0; i < 40; i++)
        {
            await Apply(list, Op.Add(Guid.NewGuid(), Guid.NewGuid(), $"Radishes {i} {new string('r', 150)}"));
        }

        Assert.Contains("Radishes", await Files());
        Assert.Equal(2, Pictures().Length);

        Assert.True(await Erase([list], [store]));

        var files = await Files();
        foreach (var gone in new[] { "Tomato", "Aubergines", "Peppers", "Radishes" })
        {
            Assert.DoesNotContain(gone, files);
        }

        Assert.Contains("Kept milk", files);
        Assert.Contains("Kept shop", files);
        Assert.Single(Pictures());
        Assert.Null(await _db.WithRepository(r => r.GetAsync(list)));
        Assert.Null(await _db.With((IStoreRepository r) => r.GetAsync(store)));
        Assert.Single((await _db.WithRepository(r => r.GetAsync(kept)))!.LiveItems);
        Assert.Single((await _db.With((IStoreRepository r) => r.GetAsync(keptStore)))!.Sections);
        Assert.Equal(1, await _db.With((CheckmeDbContext db) => db.Items.Select(i => i.ListId).Distinct().CountAsync()));
        Assert.Equal(1, await _db.With((CheckmeDbContext db) => db.AppliedOps.Select(a => a.ListId).Distinct().CountAsync()));
        Assert.Equal(1, await _db.With((CheckmeDbContext db) => db.StoreAppliedOps.Select(a => a.StoreId).Distinct().CountAsync()));
    }

    [Fact]
    public async Task What_is_not_there_is_deleted_already()
    {
        var list = await NewList("Milk");

        Assert.True(await Erase([Guid.NewGuid(), list, list], [Guid.NewGuid(), list]));
        Assert.True(await Erase([list], []));
        Assert.True(await Erase([], []));
    }

    [Fact]
    public async Task A_picture_that_cannot_be_deleted_is_not_forgotten()
    {
        var (list, other) = (await NewList("Milk"), await NewList("Bread"));
        var stuck = Path.Combine(_db.PictureFolder, (await _db.With((CheckmeDbContext db) =>
            db.Pictures.Where(p => p.ListId == list).Select(p => p.File).SingleAsync())).ToString("N"));
        File.Delete(stuck);
        Directory.CreateDirectory(stuck); // File.Delete fails on a folder

        Assert.False(await Erase([list, other], []));
        Assert.Null(await _db.WithRepository(r => r.GetAsync(other)));
        Assert.Equal(1, await _db.With((CheckmeDbContext db) => db.Pictures.CountAsync()));

        Directory.Delete(stuck);
        Assert.True(await Erase([list, other], []));
        Assert.Equal(0, await _db.With((CheckmeDbContext db) => db.Pictures.CountAsync()));
    }

    [Fact]
    public async Task While_somebody_reads_the_old_pages_it_is_not_done()
    {
        var list = await NewList("Milk");
        await using (var scope = _db.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("BEGIN; SELECT count(*) FROM lists;");
            Assert.False(await Erase([list], []));
            await db.Database.ExecuteSqlRawAsync("ROLLBACK"); // the pool gives this connection to the next one
        }

        Assert.True(await Erase([list], []));
        Assert.DoesNotContain("Milk", await Files());
    }

    [Fact]
    public async Task The_size_of_pictures_counts_the_lists_asked_for_and_not_what_has_expired()
    {
        var (list, second, other) = (await NewList("Milk"), await NewList("Bread"), await NewList("Eggs"));
        var waiting = Guid.NewGuid();
        await StorePicture(list, waiting);

        Assert.Equal(15, await Size([list, second], null, null));
        Assert.Equal(10, await Size([list, second], list, waiting));
        Assert.Equal(15, await Size([list, second], second, waiting)); // no picture of that list
        Assert.Equal(5, await Size([other, Guid.NewGuid()], null, null));
        Assert.Equal(0, await Size([], null, null));

        _clock.Now += PictureRepository.WaitForItem;
        Assert.Equal(10, await Size([list, second], null, null));
    }

    // ---- Helpers

    private Task<bool> Erase(Guid[] lists, Guid[] stores) => _db.With((IDocumentEraser eraser) => eraser.EraseAsync(lists, stores));

    private Task<long> Size(Guid[] lists, Guid? exceptList, Guid? exceptId) =>
        _db.With((IPictureRepository r) => r.GetSizeAsync(lists, exceptList, exceptId));

    /// <summary>A list with one item that has a picture.</summary>
    private async Task<Guid> NewList(string item)
    {
        var (list, itemId, picture) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await _db.WithRepository(r => r.CreateAsync(list));
        await StorePicture(list, picture);
        await Apply(list, Op.Add(Guid.NewGuid(), itemId, item), Op.SetPicture(Guid.NewGuid(), itemId, picture));
        return list;
    }

    private async Task<Guid> NewStore(string name)
    {
        var (store, section) = (Guid.NewGuid(), Guid.NewGuid());
        await _db.With((IStoreRepository r) => r.CreateAsync(store, name));
        await _db.With((IStoreRepository r) => r.ApplyAsync(store,
        [
            new StoreOp(Guid.NewGuid(), StoreOpType.AddSection, section, name + " section"),
            new StoreOp(Guid.NewGuid(), StoreOpType.Place, section, name + " product"),
        ]));
        return store;
    }

    private async Task StorePicture(Guid list, Guid id) => Assert.Equal(
        StorePictureResult.Stored,
        await _db.With((IPictureRepository r) => r.StoreAsync(list, id, PictureType.Jpeg, Content)));

    private Task<ApplyResult?> Apply(Guid list, params Op[] ops) => _db.WithRepository(r => r.ApplyAsync(list, ops));

    private string[] Pictures() => Directory.GetFiles(_db.PictureFolder);

    /// <summary>The database as anyone with the disk could read it.</summary>
    private async Task<string> Files()
    {
        var text = new StringBuilder();
        foreach (var file in new[] { _db.FilePath, _db.FilePath + "-wal", _db.FilePath + "-shm" }.Where(File.Exists))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            text.Append(await reader.ReadToEndAsync());
        }

        return text.ToString();
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
