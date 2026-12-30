using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Checkme.Accounts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Checkme.Gateway.Tests;

/// <summary>
/// A gateway with accounts and test sign-in on, an accounts database in a folder of its own, a clock the test
/// moves, and every log entry captured at Trace. Settings given to the constructor win over the defaults.
/// </summary>
public sealed class AccountsHost : IDisposable
{
    public const string Origin = "http://app.test";

    /// <summary>Request header naming the address the gateway is to see (the in-memory server has none).</summary>
    public const string AddressHeader = "X-Test-Address";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("checkme-accounts-");
    private readonly WebApplicationFactory<Program> _factory;
    private readonly Action<IServiceCollection> _configureServices;
    private bool _onSocket;

    public AccountsHost(params (string Key, string? Value)[] settings)
        : this(_ => { }, settings)
    {
    }

    public AccountsHost(Action<IServiceCollection> configureServices, (string Key, string? Value)[] settings)
    {
        _configureServices = configureServices;
        File.WriteAllText(Path.Combine(_folder.FullName, "index.html"), "shell");
        _factory = Create(settings);
    }

    public string DatabasePath => Path.Combine(_folder.FullName, "accounts.db");

    /// <summary>Where the gateway puts the files of exports.</summary>
    public string ExportFolder => Path.Combine(_folder.FullName, "accounts-exports");

    public ManualClock Clock { get; } = new();

    public CapturedLog Log { get; } = new();

    public IServiceProvider Services => _factory.Services;

    /// <summary>Another gateway process on the same database.</summary>
    public WebApplicationFactory<Program> Create(params (string Key, string? Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            var all = new Dictionary<string, string?>
            {
                ["Gateway:ClientRoot"] = _folder.FullName,
                ["Accounts:Enabled"] = "true",
                ["Accounts:PublicOrigin"] = Origin,
                ["Accounts:AllowInsecureHttp"] = "true",
                ["Accounts:TestSignIn"] = "true",
                ["Accounts:RateLimit:PermitLimit"] = "1000",
                ["ConnectionStrings:Accounts"] = $"Data Source={DatabasePath}",
            };
            foreach (var (key, value) in settings)
            {
                all[key] = value;
            }

            foreach (var (key, value) in all.Where(setting => setting.Value is not null))
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureLogging(logging => logging
                .AddProvider(Log)
                .AddFilter<CapturedLog>(null, LogLevel.Trace));
            builder.ConfigureServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
                services.AddSingleton<IStartupFilter, AddressFilter>();
                _configureServices(services);
            });
        });

    /// <summary>Starts the gateway on a real socket instead of the in-memory server. Call before anything else.</summary>
    public void UseKestrel()
    {
        _factory.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        _factory.StartServer();
        _onSocket = true;
    }

    /// <summary>Stops the gateway; its database and files stay for another one made with <see cref="Create"/>.</summary>
    public Task StopAsync() => Services.GetRequiredService<IHost>().StopAsync();

    /// <summary>A browser of its own: it keeps cookies, sends the app's origin and does not follow redirects.</summary>
    /// <param name="handleCookies">False when the test keeps the cookies itself.</param>
    /// <param name="gateway">Another gateway made with <see cref="Create"/>.</param>
    public HttpClient Browser(string? origin = Origin, bool handleCookies = true, WebApplicationFactory<Program>? gateway = null)
    {
        // On a real socket the factory's client would follow redirects whatever its options say.
        var client = _onSocket
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = handleCookies }) { BaseAddress = _factory.ClientOptions.BaseAddress }
            : (gateway ?? _factory).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = handleCookies });
        if (origin is not null)
        {
            client.DefaultRequestHeaders.Add("Origin", origin);
        }

        return client;
    }

    public async Task<HttpClient> SignedIn(string name)
    {
        var browser = Browser();
        using var response = await SignIn(browser, name);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        return browser;
    }

    public static Task<HttpResponseMessage> SignIn(HttpClient browser, string name, string returnUrl = "/") =>
        browser.PostAsync("/accounts/v1/signin/test", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["name"] = name, ["returnUrl"] = returnUrl }));

    /// <summary>Runs <paramref name="action"/> on the database behind the gateway.</summary>
    public async Task<T> WithDatabase<T>(Func<AccountsDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AccountsDbContext>());
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        _folder.Delete(recursive: true);
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[AddressHeader], out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

public sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Every log entry with its message, structured values, scopes and exception.</summary>
public sealed class CapturedLog : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<string> _entries = new();
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public IReadOnlyCollection<string> Entries => _entries;

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    private sealed class Logger(CapturedLog owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => owner._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var parts = new List<string> { $"{logLevel} {category}: {formatter(state, exception)}", Values(state) };
            owner._scopes.ForEachScope((scope, list) => list.Add($"{scope} {Values(scope)}"), parts);
            parts.Add(exception?.ToString() ?? "");
            owner._entries.Enqueue(string.Join(" | ", parts));
        }

        private static string Values(object? state) => state is IEnumerable<KeyValuePair<string, object?>> values
            ? string.Join(", ", values.Select(value => $"{value.Key}={value.Value}"))
            : "";
    }
}

internal static class AccountsHttp
{
    public static async Task<JsonElement> Json(this HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>The response is a problem document with this status and <c>code</c>.</summary>
    public static async Task IsProblem(this HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var problem = await response.Json(status);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
    }

    public static string? SetCookie(this HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? Assert.Single(values) : null;

    /// <summary>The token in a <c>Set-Cookie</c> header.</summary>
    public static string Token(this HttpResponseMessage response) => response.SetCookie()!.Split(';')[0].Split('=', 2)[1];
}
