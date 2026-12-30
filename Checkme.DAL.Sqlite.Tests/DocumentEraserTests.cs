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

    /// <summary>
    /// Written in turns, the documents of two parties share pages, and SQLite moves names between pages as these fill up and
    /// empty. It leaves some behind in unused parts of pages that stay, which overwriting deleted rows does not reach. Not
    /// with every seed, hence several.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Nothing_is_left_when_the_documents_of_two_parties_were_written_in_turns(int seed)
    {
        var random = new Random(seed);
        var names = 0;
        var lists = Enumerable.Range(0, 24).Select(i => (Id: NewId(), Party: i % 2 == 0 ? "Gone" : "Kept", Items: new List<Guid>())).ToArray();
        var stores = Enumerable.Range(0, 12).Select(i => (Id: NewId(), Party: i % 2 == 0 ? "Gone" : "Kept")).ToArray();
        foreach (var list in lists)
        {
            await _db.WithRepository(r => r.CreateAsync(list.Id));
        }

        foreach (var store in stores)
        {
            await _db.With((IStoreRepository r) => r.CreateAsync(store.Id, store.Party + " store"));
        }

        for (var round = 0; round < 500; round++)
        {
            var list = lists[random.Next(lists.Length)];
            await Apply(list.Id, [.. Enumerable.Range(0, random.Next(1, 13)).Select(_ => NextOp(list.Party, list.Items))]);
            if (round % 5 == 0)
            {
                var (store, section) = (stores[random.Next(stores.Length)], NewId());
                await _db.With((IStoreRepository r) => r.ApplyAsync(store.Id,
                [
                    new StoreOp(NewId(), StoreOpType.AddSection, section, NewName(store.Party)[..9]),
                    .. Enumerable.Range(0, 5).Select(_ => new StoreOp(NewId(), StoreOpType.Place, section, NewName(store.Party))),
                ]));
            }
        }

        Assert.Contains("Gone", await Files());

        // In two calls, as for a party with many documents.
        Assert.True(await _db.With((IDocumentEraser eraser) => eraser.EraseAsync(Gone(lists.Select(l => (l.Id, l.Party))), [], more: true)));
        Assert.True(await Erase([], Gone(stores)));

        var files = await Files();
        Assert.DoesNotContain("Gone", files, StringComparison.OrdinalIgnoreCase); // placements have them in small letters
        Assert.Contains("Kept", files);
        foreach (var list in lists.Where(l => l.Party == "Kept"))
        {
            Assert.Equal(list.Items.Order(), (await _db.WithRepository(r => r.GetAsync(list.Id)))!.LiveItems.Select(i => i.Id).Order());
        }

        Op NextOp(string party, List<Guid> items)
        {
            var kind = random.NextDouble();
            if (kind < 0.55 || items.Count == 0)
            {
                items.Add(NewId());
                return Op.Add(NewId(), items[^1], NewName(party));
            }

            var item = items[random.Next(items.Count)];
            if (kind < 0.8)
            {
                return Op.Rename(NewId(), item, NewName(party));
            }

            items.Remove(item);
            return Op.Remove(NewId(), item);
        }

        string NewName(string party) => $"{party}{++names:D5}{new string('x', random.GetItems([0, 5, 20, 80, 180], 1)[0])}";

        // From the seed as well: where a row goes depends on its id.
        Guid NewId()
        {
            var bytes = new byte[16];
            random.NextBytes(bytes);
            return new Guid(bytes);
        }

        static Guid[] Gone(IEnumerable<(Guid Id, string Party)> documents) => [.. documents.Where(d => d.Party == "Gone").Select(d => d.Id)];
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
