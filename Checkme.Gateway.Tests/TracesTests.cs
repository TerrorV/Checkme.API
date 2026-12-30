using System.Net;
using System.Net.Http.Json;
using System.Text;
using Checkme.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Checkme.Gateway.Tests;

/// <summary>
/// CM-143: names of what was deleted cannot be read in the files of the accounts database ("Deleted means" of
/// docs/accounts-v1.md). Everything that goes has "Gone" in its name, everything that stays "Kept".
/// </summary>
public sealed class TracesTests : IAsyncLifetime
{
    private const string Me = "/accounts/v1/me";
    private const string Parties = "/accounts/v1/parties";
    private const string Warning = "Warning Checkme.Gateway.Accounts.TraceRemover";
    private const string Removed = "Information Checkme.Gateway.Accounts.TraceRemover";
    private FakeService _checkme = null!;
    private FakeService _inventory = null!;
    private AccountsHost _host = null!;
    private int _names;

    public async Task InitializeAsync()
    {
        _checkme = await FakeService.StartAsync();
        _inventory = await FakeService.StartAsync();
        _host = new AccountsHost(Settings);
    }

    public async Task DisposeAsync()
    {
        _host.Dispose();
        await _checkme.DisposeAsync();
        await _inventory.DisposeAsync();
    }

    /// <summary>
    /// Written in turns, the rows of all parties share pages, and SQLite leaves old bytes behind in the unused part of pages
    /// it has rebuilt. Not with every seed, hence several.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task No_name_of_what_was_deleted_is_left_while_others_go_on(int seed)
    {
        var random = new Random(seed);
        var people = new List<Person>();
        var homes = new List<Home>();
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var (sessions, parties) = (scope.ServiceProvider.GetRequiredService<SessionStore>(), scope.ServiceProvider.GetRequiredService<PartyStore>());
            var (documents, invitations) = (scope.ServiceProvider.GetRequiredService<DocumentStore>(), scope.ServiceProvider.GetRequiredService<InvitationStore>());
            var db = scope.ServiceProvider.GetRequiredService<AccountsDbContext>();
            for (var round = 0; round < 2000; round++)
            {
                db.ChangeTracker.Clear(); // as if each were a request of its own
                if (round % 25 == 0)
                {
                    // The number comes first, so that those who go and those who stay are neighbours in the index.
                    var word = round % 50 == 0 ? "Gone" : "Kept";
                    var session = await sessions.BeginAsync(
                        "https://provider.example", $"{random.Next(100_000):D5}.{Name(random, word, 150)}@mail.example", Name(random, word, 60), default);
                    var browser = _host.Browser(handleCookies: false);
                    browser.DefaultRequestHeaders.Add("Cookie", $"gateway-session={session.Token}");
                    people.Add(new Person(word, session.AccountId, browser));
                }

                var person = people[random.Next(people.Count)];
                var own = homes.Where(home => home.Owner == person).ToList();
                var kind = random.NextDouble();
                if (own.Count == 0 || kind < 0.03)
                {
                    // Parties of someone who stays go too, each by itself.
                    var home = new Home(person.Word == "Gone" || random.Next(3) == 0 ? "Gone" : "Kept", person, NewId(random), []);
                    homes.Add(home);
                    await parties.CreateAsync(person.Id, home.Id, Name(random, home.Word, 60), PartyKind.Household, default);
                    continue;
                }

                var one = own[random.Next(own.Count)];
                if (kind < 0.15)
                {
                    await parties.ChangeAsync(person.Id, one.Id, Name(random, one.Word, 60), null, default);
                }
                else if (kind < 0.25)
                {
                    await parties.RenameMeAsync(person.Id, Name(random, person.Word, 60), default);
                }
                else if (kind < 0.3)
                {
                    await invitations.CreateAsync(person.Id, one.Id, PartyRole.Member, default);
                }
                else
                {
                    if (one.Documents.Count == 0 || kind < 0.6)
                    {
                        one.Documents.Add(NewId(random));
                    }

                    var id = kind < 0.6 ? one.Documents[^1] : one.Documents[random.Next(one.Documents.Count)];
                    var document = new DocumentRequest(id, DocumentKind.List, Name(random, one.Word, 100), DocumentAccess.Members, false);
                    Assert.NotNull((await documents.RegisterAsync(person.Id, one.Id, document, default)).Document);
                }
            }
        }

        // Someone who goes is a member of a party that stays.
        var (shared, guest) = (homes.First(home => home.Word == "Kept"), people.First(person => person.Word == "Gone"));
        await DocumentRegistryTests.Join(shared.Owner.Browser, guest.Browser, shared.Path);

        var gone = homes.Where(home => home.Word == "Gone").ToList();
        var goneIds = gone.ConvertAll(home => home.Id);
        var hashes = await _host.WithDatabase(db => db.Invitations.Where(i => goneIds.Contains(i.PartyId)).Select(i => i.TokenHash).ToListAsync());
        Assert.NotEmpty(hashes);
        var before = Files();
        Assert.Contains("Gone", before);
        Assert.All(hashes, hash => Assert.Contains(hash, before, StringComparison.Ordinal));
        var kept = await Kept();

        await _checkme.StopAsync();
        await _inventory.StopAsync();
        using var stop = new CancellationTokenSource();
        var others = Enumerable.Range(0, 4).Select(i => GoOn(new Random(seed * 100 + i), stop.Token)).ToList();
        foreach (var home in gone.Where(home => home.Owner.Word == "Kept"))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await home.Owner.Browser.DeleteAsync(home.Path)).StatusCode);
        }

        foreach (var person in people.Where(person => person.Word == "Gone"))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await person.Browser.DeleteAsync(Me)).StatusCode);
        }

        // The other services have confirmed nothing yet, and what is kept for them has no name.
        await NoTraces();
        NothingIsLeft();
        Assert.Equal(gone.Count, await _host.WithDatabase(db => db.DeletedParties.CountAsync(p => !p.ContentsDeleted || !p.InventoryDeleted)));
        var closed = await _host.WithDatabase(db => db.Documents.Where(d => goneIds.Contains(d.PartyId)).ToListAsync());
        Assert.Equal(gone.SelectMany(home => home.Documents).Order(), closed.Select(d => d.Id).Order());
        Assert.All(closed, document => Assert.Equal("", document.Name));

        await _checkme.ListenAsync();
        await _inventory.ListenAsync();

        // One more deletion, so that nobody waits up to a minute for the next attempt.
        Assert.Equal(HttpStatusCode.NoContent, (await shared.Owner.Browser.DeleteAsync(await DocumentRegistryTests.CreateParty(shared.Owner.Browser))).StatusCode);
        await Eventually.True(
            () => _host.WithDatabase(async db => !await db.DeletedParties.AnyAsync(p => !p.ContentsDeleted || !p.InventoryDeleted)), "the confirmations");
        NothingIsLeft();
        await stop.CancelAsync();
        Assert.All(await Task.WhenAll(others), rounds => Assert.True(rounds > 0));

        await NoTraces();
        NothingIsLeft();
        Assert.Equal(kept, await Kept());
        Assert.Contains("Kept", Files());
        Assert.Equal("ok", await _host.WithDatabase(db => db.Database.SqlQuery<string>($"SELECT integrity_check AS Value FROM pragma_integrity_check").SingleAsync()));

        void NothingIsLeft()
        {
            var files = Files();
            Assert.DoesNotContain("Gone", files, StringComparison.OrdinalIgnoreCase);
            Assert.All(hashes, hash => Assert.DoesNotContain(hash, files, StringComparison.Ordinal));
        }

        async Task<string> Kept()
        {
            var all = new StringBuilder();
            foreach (var home in homes.Where(home => home.Word == "Kept"))
            {
                // Without the member who goes.
                var party = await (await home.Owner.Browser.GetAsync(home.Path)).Json(HttpStatusCode.OK);
                all.Append(party.GetProperty("name")).Append(Assert.Single(party.GetProperty("members").EnumerateArray(), member => $"{member.GetProperty("role")}" == "owner"));
                all.AppendLine(await home.Owner.Browser.GetStringAsync($"{home.Path}/documents"));
            }

            return all.ToString();
        }
    }

    [Fact]
    public async Task While_somebody_reads_the_deletion_is_done_and_its_traces_go_afterwards()
    {
        var anna = await _host.SignedIn("Gone Anna");
        await NoTraces(); // those of the start
        var log = new FileInfo(_host.DatabasePath + "-wal");
        await using (var reader = await ReadAsync())
        {
            Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Me)).StatusCode);
            await (await anna.GetAsync(Me)).IsProblem(HttpStatusCode.Unauthorized, "signed_out");
            await Eventually.True(() => Entries(Warning) == 1, "a warning");
            Assert.Contains("Gone Anna", Files());

            // It is tried again, without writing the whole file into the log each time.
            log.Refresh();
            var length = log.Length;
            await Eventually.True(() => Entries("Debug Checkme.Gateway.Accounts.TraceRemover") >= 1, "another attempt");
            log.Refresh();
            Assert.Equal(length, log.Length);
            Assert.NotNull(await _host.WithDatabase(db => db.Traces.FirstOrDefaultAsync()));
        }

        await NoTraces();
        Assert.DoesNotContain("Gone", Files());
        Assert.Equal(1, Entries(Warning));
        Assert.DoesNotContain(_host.Log.Entries, entry => entry.Contains("TraceRemover") && entry.Contains("Gone"));
    }

    [Fact]
    public async Task What_a_stopped_gateway_left_the_next_one_removes()
    {
        var anna = await _host.SignedIn("Gone Anna");
        await NoTraces();

        // When the last connection closes, SQLite moves the log into the file and deletes it, and nothing would be left to
        // find. The gateway's own connections are no help: other tests close the pools of the whole process.
        await using var open = await OpenAsync("SELECT COUNT(*) FROM accounts;");
        await using (await ReadAsync())
        {
            Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Me)).StatusCode);
            await Eventually.True(() => Entries(Warning) == 1, "a warning");
            await _host.StopAsync();
        }

        Assert.Contains("Gone Anna", Files());
        await using var gateway = _host.Create(Settings);
        _ = gateway.Services;

        await NoTraces(gateway.Services);
        Assert.DoesNotContain("Gone", Files());
    }

    [Fact]
    public async Task The_first_start_of_this_version_removes_what_was_left_before()
    {
        await _host.SignedIn("Kept Boris");
        await NoTraces(); // and nothing wakes this gateway any more
        await _host.WithDatabase(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("ContentsDeleted");
            return 0;
        });
        await using (var connection = new SqliteConnection($"Data Source={_host.DatabasePath}"))
        {
            // As that version did it.
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA secure_delete = OFF;
                INSERT INTO parties (id, name, kind, created_at) VALUES ('1', 'Gone home', 'Household', 0);
                DELETE FROM parties WHERE id = '1';
                """;
            await command.ExecuteNonQueryAsync();
        }

        Assert.Contains("Gone home", Files());
        await using var gateway = _host.Create(Settings);
        _ = gateway.Services;

        await NoTraces();
        Assert.DoesNotContain("Gone", Files());
        Assert.Contains("Kept Boris", Files());
    }

    /// <summary>One pass for each deletion, and none for anything else.</summary>
    [Fact]
    public async Task Removing_a_member_leaves_no_token_of_an_invitation_either()
    {
        var (anna, boris) = (await _host.SignedIn("Kept Anna"), await _host.SignedIn("Kept Boris"));
        var party = await DocumentRegistryTests.CreateParty(anna);
        await DocumentRegistryTests.Join(anna, boris, party);
        await NoTraces();
        await Eventually.True(() => Entries(Removed) == 1, "the pass of the start");
        var hash = await _host.WithDatabase(db => db.Invitations.Select(i => i.TokenHash).SingleAsync());
        var borisId = (await (await boris.GetAsync(Me)).Json(HttpStatusCode.OK)).GetProperty("id").GetGuid();
        Assert.Contains(hash, Files());

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{party}/members/{borisId}")).StatusCode);

        await NoTraces();
        Assert.DoesNotContain(hash, Files());
        Assert.Contains("Kept Boris", Files()); // he still has an account
        await Eventually.True(() => Entries(Removed) == 2, "the second pass");
    }

    // ---- Helpers

    private (string Key, string? Value)[] Settings =>
    [
        ("Accounts:CheckmeApiKey", "the-key-of-checkme-api"),
        ("Accounts:InventoryApiKey", "the-key-of-the-inventory-service"),
        ("Accounts:RateLimit:PermitLimit", "1000000"),
        ("ReverseProxy:Clusters:checkme:Destinations:local:Address", _checkme.Address),
        ("ReverseProxy:Clusters:inventory:Destinations:local:Address", _inventory.Address),
    ];

    /// <summary>Signs in new people who write, until it is told to stop. Returns how many.</summary>
    private async Task<int> GoOn(Random random, CancellationToken stop)
    {
        var rounds = 0;
        for (; !stop.IsCancellationRequested; rounds++)
        {
            var browser = await _host.SignedIn(Name(random, "Kept", 60));
            var party = await (await browser.PostAsJsonAsync(Parties, new { name = Name(random, "Kept", 60) })).Json(HttpStatusCode.Created);
            var path = $"{Parties}/{party.GetProperty("id")}";
            for (var i = 0; i < 3; i++)
            {
                await (await DocumentRegistryTests.Put(browser, path, Guid.NewGuid(), new { kind = "store", name = Name(random, "Kept", 100), access = "link" })).Json(HttpStatusCode.Created);
            }

            await (await browser.GetAsync(path)).Json(HttpStatusCode.OK);
            await Task.Delay(100, CancellationToken.None);
        }

        return rounds;
    }

    private string Name(Random random, string word, int longest)
    {
        var name = $"{word}{Interlocked.Increment(ref _names):D5}";
        return name.PadRight(random.Next(name.Length, longest + 1), 'x');
    }

    /// <summary>From the seed as well: where a row goes depends on its id.</summary>
    private static Guid NewId(Random random)
    {
        var bytes = new byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes);
    }

    /// <param name="gateway">The one that is running, when it is not the first.</param>
    private Task NoTraces(IServiceProvider? gateway = null) => Eventually.True(
        async () =>
        {
            await using var scope = (gateway ?? _host.Services).CreateAsyncScope();
            return !await scope.ServiceProvider.GetRequiredService<AccountsDbContext>().Traces.AnyAsync();
        },
        "the traces to go");

    private int Entries(string beginning) => _host.Log.Entries.Count(entry => entry.StartsWith(beginning));

    /// <summary>Somebody who reads the database as it is now, until disposed.</summary>
    private Task<SqliteConnection> ReadAsync() => OpenAsync("BEGIN; SELECT COUNT(*) FROM accounts;");

    /// <summary>A connection that is in no pool, after <paramref name="sql"/>.</summary>
    private async Task<SqliteConnection> OpenAsync(string sql)
    {
        var connection = new SqliteConnection($"Data Source={_host.DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteScalarAsync();
        return connection;
    }

    /// <summary>The bytes of the database, its log and its index, as anyone with the disk could read them.</summary>
    private string Files() => string.Concat(new[] { "", "-wal", "-shm" }.Select(suffix => _host.DatabasePath + suffix).Where(File.Exists).Select(path =>
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var bytes = new MemoryStream();
        file.CopyTo(bytes);
        return Encoding.Latin1.GetString(bytes.ToArray());
    }));

    private sealed record Person(string Word, Guid Id, HttpClient Browser);

    private sealed record Home(string Word, Person Owner, Guid Id, List<Guid> Documents)
    {
        public string Path => $"{Parties}/{Id}";
    }
}
