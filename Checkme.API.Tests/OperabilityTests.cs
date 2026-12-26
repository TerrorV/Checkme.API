using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

namespace Checkme.API.Tests;

/// <summary>CM-017 operability: /health checks the database can be written; request logs carry no list contents.</summary>
public sealed class OperabilityTests
{
    // ---- /health ----

    [Fact]
    public async Task Health_is_200_while_the_database_is_writable()
    {
        using var host = new DirectoryHost();
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"Healthy","service":"Checkme API"}""", await response.Content.ReadAsStringAsync());
        // The write probe is rolled back: no table is left behind and the database stays writable.
        using var again = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        using var create = await client.PostAsync("/api/v2/lists", content: null);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
    }

    [Theory]
    [InlineData("file")]      // the database file itself is read-only
    [InlineData("directory")] // the file is writable but its directory is not, so no -wal/-shm file can be created
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")] // file modes are POSIX; CI runs on Linux
    public async Task Health_is_503_when_the_database_path_is_unwritable(string what)
    {
        using var host = new DirectoryHost();
        using var client = host.CreateClient(); // starts the host: the database exists and is migrated
        using (var before = await client.GetAsync("/health"))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        var target = what == "file" ? host.DatabasePath : host.Directory;
        var original = File.GetUnixFileMode(target);
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            using var response = await client.GetAsync("/health");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("""{"status":"Unhealthy","service":"Checkme API"}""", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            File.SetUnixFileMode(target, original);
        }

        // A writable directory again is picked up at once. A file made writable again is not, in this
        // process: SQLite reuses the read-only descriptor it already holds for that file (README: restart).
        if (what == "directory")
        {
            using var after = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        }
    }

    [Fact]
    public async Task Database_runs_in_wal_mode_so_the_wal_and_shm_files_sit_next_to_it()
    {
        // README (configuration reference, backup) relies on this: SQLite writes checkme.db-wal and -shm, not -journal.
        using var host = new DirectoryHost();
        using var client = host.CreateClient();
        using (var create = await client.PostAsync("/api/v2/lists", content: null))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }

        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={host.DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", (string?)await command.ExecuteScalarAsync());
        Assert.True(File.Exists(host.DatabasePath + "-wal"));
        Assert.True(File.Exists(host.DatabasePath + "-shm"));
        Assert.False(File.Exists(host.DatabasePath + "-journal"));
    }

    // ---- request logging ----

    [Fact]
    public async Task Each_request_is_logged_with_route_template_status_and_time_but_no_list_id_or_contents()
    {
        var logs = new CapturingLoggerProvider();
        using var host = new DirectoryHost(logs);
        using var client = host.CreateClient();
        const string secretName = "Secret-item-name-7f3a";

        using var created = await client.PostAsync("/api/v2/lists", content: null);
        var listId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var ops = await client.PostAsJsonAsync($"/api/v2/lists/{listId}/ops", new
        {
            ops = new[] { new { opId = Guid.NewGuid(), type = "add", itemId = Guid.NewGuid(), name = secretName } },
        });
        Assert.Equal(HttpStatusCode.OK, ops.StatusCode);
        using var read = await client.GetAsync($"/api/v2/lists/{listId}");
        using var changes = await client.GetAsync($"/api/v2/lists/{listId}/changes?since=0");
        var pictureUrl = $"/api/v2/lists/{listId}/pictures/{Guid.NewGuid()}";
        using var upload = await client.PutAsync(pictureUrl, new ByteArrayContent(Checkme.Tests.SamplePictures.Jpeg));
        using var picture = await client.GetAsync(pictureUrl);
        using var missing = await client.GetAsync($"/api/v2/lists/{Guid.NewGuid()}");
        using var unmatched = await client.GetAsync($"/no-such-route/{listId}");

        var requests = logs.Entries.Where(e => e.Category == RequestLogging.Category).ToList();
        Assert.Equal(
            [
                ("POST", "/api/v2/lists/", 201),
                ("POST", "/api/v2/lists/{listId:guid}/ops", 200),
                ("GET", "/api/v2/lists/{listId:guid}", 200),
                ("GET", "/api/v2/lists/{listId:guid}/changes", 200),
                ("PUT", "/api/v2/lists/{listId:guid}/pictures/{pictureId:guid}", 201),
                ("GET", "/api/v2/lists/{listId:guid}/pictures/{pictureId:guid}", 200),
                ("GET", "/api/v2/lists/{listId:guid}", 404),
                ("GET", "-", 404),
            ],
            requests.Select(e => ((string)e.Properties["Method"]!, (string)e.Properties["Route"]!, (int)e.Properties["StatusCode"]!)));
        Assert.All(requests, e =>
        {
            Assert.Equal(LogLevel.Information, e.Level);
            Assert.IsType<double>(e.Properties["ElapsedMs"]);
            Assert.False(string.IsNullOrEmpty((string?)e.Properties["TraceId"]));
        });

        // Nothing logged by any category, at the configured levels, holds a list ID or an item name.
        Assert.NotEmpty(logs.Entries);
        Assert.All(logs.Entries, e =>
        {
            var text = e.Message + " " + string.Join(" ", e.Properties.Values);
            Assert.DoesNotContain(secretName, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(listId.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(listId.ToString("N"), text, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>Runs the API on a database file in its own temporary directory, so its permissions can change.</summary>
    private sealed class DirectoryHost(CapturingLoggerProvider? logs = null) : WebApplicationFactory<Program>
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("checkme-ops-").FullName;

        public string DatabasePath => Path.Combine(Directory, "checkme.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Checkme", $"Data Source={DatabasePath};Pooling=False");
            builder.UseSetting("RateLimiting:PermitLimit", "100000");
            if (logs is not null)
            {
                builder.ConfigureLogging(logging => logging.AddProvider(logs));
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
    }

    private sealed record LogEntry(string Category, LogLevel Level, string Message, IReadOnlyDictionary<string, object?> Properties);

    /// <summary>Keeps every entry that passes the host's configured log filters, with its structured properties.</summary>
    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogEntry> _entries = new();

        public IReadOnlyList<LogEntry> Entries => _entries.ToList();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? pairs.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().Value)
                    : new Dictionary<string, object?>();
                entries.Enqueue(new LogEntry(category, logLevel, formatter(state, exception) + " " + exception, properties));
            }
        }
    }
}
