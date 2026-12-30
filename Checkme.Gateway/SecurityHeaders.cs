using Microsoft.Net.Http.Headers;

namespace Checkme.Gateway;

/// <summary>
/// What a browser is told about every answer (docs/accounts-v1.md, "Headers"). An answer that has one of these already, such
/// as a picture of Checkme.API with its stricter policy, keeps its own.
/// </summary>
internal static class SecurityHeaders
{
    /// <summary>
    /// Fits both apps. <c>wasm-unsafe-eval</c>: the barcode reader is WebAssembly. <c>unsafe-inline</c> for styles: the
    /// component library writes its styles into the page, and a nonce is no way out, because the service worker keeps
    /// the page. <c>blob:</c>: photos and pictures shown before or without an address of their own.
    /// </summary>
    private const string Policy =
        "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; "
        + "media-src 'self' blob:; font-src 'self'; manifest-src 'self'; worker-src 'self'; "
        + "form-action 'self'; base-uri 'none'; frame-ancestors 'none'; connect-src 'self'";

    /// <summary>Without accounts the address of the inventory is typed into the app and can be on another host.</summary>
    private const string AnyInventory = " http: https:";

    /// <summary>
    /// Not <c>no-referrer</c>: browsers then send <c>Origin: null</c> with a form, and rule 2 of accounts-v1.md refuses it.
    /// </summary>
    private const string Referrer = "same-origin";

    private const string Permissions = "camera=(self), microphone=(), geolocation=(), payment=(), usb=()";

    /// <summary>One year.</summary>
    private const string Hsts = "max-age=31536000";

    /// <param name="publicOrigin">The app's one origin with accounts on, else null.</param>
    public static void UseSecurityHeaders(this IApplicationBuilder app, string? publicOrigin)
    {
        var policy = publicOrigin is null ? Policy + AnyInventory : Policy;
        var origin = publicOrigin is null ? null : new Uri(publicOrigin);
        app.Use((HttpContext context, RequestDelegate next) =>
        {
            // The origin is the public one also behind a proxy that ends TLS and does not say so.
            var isHttps = context.Request.IsHttps || origin?.Scheme == Uri.UriSchemeHttps;
            var isThisMachine = PrivateHost.IsLoopback(origin?.Host ?? context.Request.Host.Host);
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.TryAdd(HeaderNames.ContentSecurityPolicy, policy);
                headers.TryAdd("Referrer-Policy", Referrer);
                headers.TryAdd("Permissions-Policy", Permissions);
                headers.TryAdd(HeaderNames.XContentTypeOptions, "nosniff");
                if (isHttps && !isThisMachine)
                {
                    headers.TryAdd(HeaderNames.StrictTransportSecurity, Hsts);
                }

                return Task.CompletedTask;
            });
            return next(context);
        });
    }
}
