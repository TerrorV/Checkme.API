using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Checkme.Gateway.Tests;

/// <summary>A service behind the gateway that writes down what it is asked and answers what the test says.</summary>
public sealed class FakeService : IAsyncDisposable
{
    private readonly ConcurrentQueue<Call> _calls = new();
    private WebApplication? _app;
    private int _port;

    public string Address => $"http://127.0.0.1:{_port}";

    public IReadOnlyList<Call> Calls => [.. _calls];

    /// <summary>The status of the answer; <c>204</c> until the test sets another one. May wait.</summary>
    public Func<Call, Task<int>> Answer { get; set; } = _ => Task.FromResult(StatusCodes.Status204NoContent);

    /// <summary>What a <c>200</c> carries; null for nothing. Asked after <see cref="Answer"/>.</summary>
    public Func<Call, Content?> Body { get; set; } = _ => null;

    /// <summary>Seconds in <c>Retry-After</c> with every answer that is not a <c>2xx</c>.</summary>
    public int? RetryAfter { get; set; }

    public static async Task<FakeService> StartAsync()
    {
        var service = new FakeService();
        await service.ListenAsync();
        return service;
    }

    /// <summary>Starts, or after <see cref="StopAsync"/> starts again at the same address.</summary>
    public async Task ListenAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, _port));
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var call = new Call(
                context.Request.Method,
                context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget,
                context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                await reader.ReadToEndAsync());
            _calls.Enqueue(call);
            context.Response.StatusCode = await Answer(call);
            if (context.Response.StatusCode >= 300 && RetryAfter is { } seconds)
            {
                context.Response.Headers.RetryAfter = $"{seconds}";
            }

            if (context.Response.StatusCode == StatusCodes.Status200OK && Body(call) is { } content)
            {
                context.Response.ContentType = content.Type;
                context.Response.ContentLength = content.Bytes.Length;
                await context.Response.Body.WriteAsync(content.Bytes);
            }
        });
        await _app.StartAsync();
        _port = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
    }

    public async Task StopAsync()
    {
        await _app!.DisposeAsync();
        _app = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await StopAsync();
        }
    }

    public sealed record Content(string Type, byte[] Bytes)
    {
        public static Content Json(object value) => new("application/json", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value));
    }

    public sealed record Call(string Method, string Target, IReadOnlyDictionary<string, string> Headers, string Body)
    {
        public override string ToString() => $"{Method} {Target} {Body}".TrimEnd();
    }
}

internal static class Eventually
{
    /// <summary>For what the gateway does on its own: waits until <paramref name="condition"/> holds.</summary>
    public static async Task True(Func<Task<bool>> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < until, $"Not within 30 s: {what}");
            await Task.Delay(50);
        }
    }

    public static Task True(Func<bool> condition, string what) => True(() => Task.FromResult(condition()), what);
}
