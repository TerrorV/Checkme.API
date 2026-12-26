using Checkme.BL.Domain;
using Checkme.DAL.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.DAL.Sqlite.Tests;

/// <summary>CM-103: rows and files of pictures stay in step, whatever breaks off in between.</summary>
public sealed class PictureRepositoryTests : IAsyncLifetime
{
    private static readonly byte[] Content = [1, 2, 3, 4, 5];

    private readonly ManualClock _clock = new();
    private readonly SqliteDatabase _db;
    private readonly Guid _listId = Guid.NewGuid();
    private readonly Guid _milk = Guid.NewGuid();
    private readonly Guid _picture = Guid.NewGuid();

    public PictureRepositoryTests()
    {
        _db = new SqliteDatabase(services => services
            .AddSingleton<TimeProvider>(_clock)
            .Configure<PictureOptions>(o => o.MaxBytesPerList = 100));
    }

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        await _db.WithRepository(r => r.CreateAsync(_listId));
        await Apply(Op.Add(Guid.NewGuid(), _milk, "Milk"));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    [Theory]
    [InlineData("at the start")]
    [InlineData("with the next op")]
    [InlineData("with the next upload")]
    public async Task A_picture_no_item_was_given_goes_after_24_hours(string when)
    {
        await Store(_picture);
        var used = Guid.NewGuid();
        await Store(used);
        await Apply(Op.SetPicture(Guid.NewGuid(), _milk, used));

        _clock.Now += TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1);
        await Trigger();
        Assert.NotNull(await Get(_picture));

        _clock.Now += TimeSpan.FromSeconds(1);
        await Trigger();
        Assert.Null(await Get(_picture));
        Assert.NotNull(await Get(used));
        Assert.Equal(when == "with the next upload" ? 3 : 1, Files().Length); // the two uploads are there too

        async Task Trigger()
        {
            switch (when)
            {
                case "at the start":
                    await _db.Services.DeleteExpiredPicturesAsync();
                    break;
                case "with the next op":
                    await Apply(Op.Add(Guid.NewGuid(), Guid.NewGuid(), $"Item {Guid.NewGuid()}"));
                    break;
                default:
                    Assert.Equal(StorePictureResult.Stored, await Store(Guid.NewGuid()));
                    break;
            }
        }
    }

    [Fact]
    public async Task Sending_a_waiting_picture_again_starts_its_24_hours_anew()
    {
        await Store(_picture);
        _clock.Now += TimeSpan.FromHours(23);
        Assert.Equal(StorePictureResult.AlreadyStored, await Store(_picture));
        _clock.Now += TimeSpan.FromHours(23);
        await _db.Services.DeleteExpiredPicturesAsync();

        Assert.NotNull(await Get(_picture));
        Assert.Equal(OpStatus.Applied, (await Apply(Op.SetPicture(Guid.NewGuid(), _milk, _picture))).Results[0].Status);
    }

    [Fact]
    public async Task A_picture_two_items_use_stays_until_neither_does()
    {
        var bread = Guid.NewGuid();
        await Store(_picture);
        await Apply(Op.Add(Guid.NewGuid(), bread, "Bread"), Op.SetPicture(Guid.NewGuid(), _milk, _picture), Op.SetPicture(Guid.NewGuid(), bread, _picture));

        await Apply(Op.Remove(Guid.NewGuid(), _milk));
        Assert.NotNull(await Get(_picture));

        await Apply(Op.SetPicture(Guid.NewGuid(), bread));
        Assert.Null(await Get(_picture));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task Of_two_pictures_given_in_one_batch_only_the_last_is_kept()
    {
        var second = Guid.NewGuid();
        await Store(_picture);
        await Store(second);

        await Apply(Op.SetPicture(Guid.NewGuid(), _milk, _picture), Op.SetPicture(Guid.NewGuid(), _milk, second));

        Assert.Null(await Get(_picture));
        Assert.NotNull(await Get(second));
        Assert.Single(Files());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("cut off")]
    public async Task A_picture_whose_file_is_missing_or_cut_off_is_not_there_and_can_be_sent_again(string file)
    {
        await Store(_picture);
        await Apply(Op.SetPicture(Guid.NewGuid(), _milk, _picture));
        if (file == "missing")
        {
            File.Delete(Assert.Single(Files()));
        }
        else
        {
            await File.WriteAllBytesAsync(Assert.Single(Files()), Content[..2]);
        }

        Assert.Null(await Get(_picture));
        Assert.Equal(StorePictureResult.Stored, await Store(_picture));

        Assert.Equal(Content, (await Get(_picture))!.Content);
        Assert.Single(Files());
        _clock.Now += TimeSpan.FromDays(2);
        await _db.Services.DeleteExpiredPicturesAsync();
        Assert.NotNull(await Get(_picture)); // the item still has it
    }

    [Fact]
    public async Task A_file_that_cannot_be_deleted_is_deleted_later()
    {
        await Store(_picture);
        await Apply(Op.SetPicture(Guid.NewGuid(), _milk, _picture));
        var path = Assert.Single(Files());
        File.Delete(path);
        Directory.CreateDirectory(path); // File.Delete fails on a folder

        Assert.Equal(OpStatus.Applied, (await Apply(Op.Remove(Guid.NewGuid(), _milk))).Results[0].Status);
        Assert.Equal(1, await Rows());

        Directory.Delete(path);
        await File.WriteAllBytesAsync(path, Content);
        await _db.Services.DeleteExpiredPicturesAsync();
        Assert.Empty(Files());
        Assert.Equal(0, await Rows());
    }

    [Fact]
    public async Task Parallel_uploads_do_not_exceed_the_total_of_the_list()
    {
        using var start = new ManualResetEventSlim(false);
        var uploads = Enumerable.Range(0, 30)
            .Select(_ => Task.Run(async () =>
            {
                start.Wait();
                return await Store(Guid.NewGuid());
            }))
            .ToList();
        start.Set();
        var results = await Task.WhenAll(uploads);

        Assert.Equal(20, results.Count(r => r == StorePictureResult.Stored)); // 100 bytes in pictures of 5
        Assert.Equal(10, results.Count(r => r == StorePictureResult.Full));
        Assert.Equal(20, Files().Length);
    }

    [Fact]
    public async Task File_names_do_not_give_away_the_list_or_the_picture()
    {
        await Store(_picture);

        var name = Path.GetFileName(Assert.Single(Files()));
        Assert.DoesNotContain(_listId.ToString("N"), name);
        Assert.DoesNotContain(_picture.ToString("N"), name);
    }

    [Fact]
    public async Task Database_from_before_the_pictures_keeps_its_items_and_takes_pictures()
    {
        await using (var scope = _db.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CheckmeDbContext>();
            await db.GetService<IMigrator>().MigrateAsync("StoreMap");
        }

        await _db.Services.MigrateCheckmeDatabaseAsync();

        Assert.Equal("Milk", Assert.Single((await _db.WithRepository(r => r.GetAsync(_listId)))!.LiveItems).Name);
        await Store(_picture);
        await Apply(Op.SetPicture(Guid.NewGuid(), _milk, _picture));
        Assert.Equal(_picture, (await _db.WithRepository(r => r.GetAsync(_listId)))!.Find(_milk)!.Picture);
        Assert.Equal([null, _picture], (await _db.WithRepository(r => r.GetChangesAsync(_listId, 0)))!.Changes.Select(c => c.Item.Picture));
    }

    [Theory]
    [InlineData("Data Source=/srv/data/checkme.db;Pooling=False", "/srv/data/checkme-pictures")]
    [InlineData("Data Source=lists.db", "lists-pictures")]
    public void The_folder_is_beside_the_database(string connectionString, string expected) =>
        Assert.Equal(Path.GetFullPath(expected), PictureFiles.Beside(connectionString).Folder);

    private Task<StorePictureResult> Store(Guid id) =>
        _db.With((IPictureRepository r) => r.StoreAsync(_listId, id, PictureType.Jpeg, Content));

    private Task<Picture?> Get(Guid id) => _db.With((IPictureRepository r) => r.GetAsync(_listId, id));

    private async Task<ApplyResult> Apply(params Op[] ops) => (await _db.WithRepository(r => r.ApplyAsync(_listId, ops)))!;

    private Task<int> Rows() => _db.With((CheckmeDbContext db) => db.Pictures.CountAsync());

    private string[] Files() => Directory.Exists(_db.PictureFolder) ? Directory.GetFiles(_db.PictureFolder) : [];

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
