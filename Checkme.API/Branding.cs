using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Checkme.API;

/// <summary>
/// The name this deployment goes by (PLAN.md D15: one deployment per brand, configured by
/// <c>Branding:ProductName</c>). It shows in the OpenAPI title, the <c>/health</c> body and the startup log line.
/// </summary>
public sealed class BrandingOptions
{
    public const string Section = "Branding";
    public const string DefaultProductName = "Checkme";

    public string? ProductName { get; set; }

    /// <summary>"&lt;product name&gt; API"; a missing or blank name means the default.</summary>
    public string ServiceTitle =>
        $"{(string.IsNullOrWhiteSpace(ProductName) ? DefaultProductName : ProductName.Trim())} API";
}

public static partial class Branding
{
    public const string StartupCategory = "Checkme.API.Startup";

    public static IServiceCollection AddCheckmeBranding(this IServiceCollection services, IConfiguration configuration) =>
        services.Configure<BrandingOptions>(configuration.GetSection(BrandingOptions.Section));

    public static string ServiceTitle(this IServiceProvider services) =>
        services.GetRequiredService<IOptions<BrandingOptions>>().Value.ServiceTitle;

    /// <summary>One log entry naming the service once it is listening.</summary>
    public static void LogCheckmeBanner(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(StartupCategory);
        var title = app.Services.ServiceTitle();
        app.Lifetime.ApplicationStarted.Register(() => LogStarted(logger, title));
    }

    /// <summary><c>/health</c> answers with the status and the service title (the status code carries the result).</summary>
    public static HealthCheckOptions HealthOutput() => new()
    {
        ResponseWriter = (context, report) => context.Response.WriteAsJsonAsync(
            new HealthOutputBody(report.Status.ToString(), context.RequestServices.ServiceTitle()),
            context.RequestAborted),
    };

    private sealed record HealthOutputBody(string Status, string Service);

    [LoggerMessage(EventId = 2, EventName = "Started", Level = LogLevel.Information, Message = "{Service} started")]
    private static partial void LogStarted(ILogger logger, string service);
}
