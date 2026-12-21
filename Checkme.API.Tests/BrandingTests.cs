using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

namespace Checkme.API.Tests;

/// <summary>CM-072: the service title comes from <c>Branding:ProductName</c> (PLAN.md D15).</summary>
public sealed class BrandingTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    [Theory]
    [InlineData("Listly", "Listly API")]
    [InlineData("  ", "Checkme API")] // blank means the default
    public async Task Product_name_is_the_openapi_title_the_health_service_and_the_startup_log(string name, string title)
    {
        var logs = new BannerLog();
        using var branded = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Branding:ProductName", name);
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
        });
        using var client = branded.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/openapi/v2.json");
        Assert.Equal(title, document.GetProperty("info").GetProperty("title").GetString());

        var health = await client.GetFromJsonAsync<JsonElement>("/health");
        Assert.Equal(title, health.GetProperty("service").GetString());

        Assert.Equal([$"{title} started"], logs.Messages);
    }

    /// <summary>Keeps the messages of the startup category.</summary>
    private sealed class BannerLog : ILoggerProvider, ILogger
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName) =>
            categoryName == Branding.StartupCategory ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _messages.Add(formatter(state, exception));

        public void Dispose()
        {
        }
    }
}
