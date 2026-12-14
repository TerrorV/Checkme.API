using Microsoft.AspNetCore.HttpOverrides;

namespace Checkme.API;

/// <summary>
/// Configuration section <c>ForwardedHeaders</c> (CM-051). Behind the local stack's gateway every request
/// reaches the API from 127.0.0.1, so the rate limit (per client IP) would put all clients in one bucket.
/// </summary>
public sealed class ForwardedHeadersSettings
{
    public const string Section = "ForwardedHeaders";

    /// <summary>
    /// When true, <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> are honoured, but only from a loopback
    /// peer (the gateway on the same host) and only one hop. Default false: the headers are ignored.
    /// </summary>
    public bool Enabled { get; set; }
}

public static class ForwardedHeadersSetup
{
    public static IApplicationBuilder UseCheckmeForwardedHeaders(this IApplicationBuilder app, IConfiguration configuration)
    {
        var settings = configuration.GetSection(ForwardedHeadersSettings.Section).Get<ForwardedHeadersSettings>()
            ?? new ForwardedHeadersSettings();
        if (!settings.Enabled)
        {
            return app;
        }

        // The defaults trust only loopback proxies (KnownProxies 127.0.0.1 and ::1), so a remote client
        // cannot choose its own rate-limit bucket by sending the header itself.
        return app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        });
    }
}
