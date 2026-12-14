using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace Checkme.Gateway;

/// <summary>The built Check-me client (Vite <c>dist/</c>) served by the gateway.</summary>
public sealed class ClientFiles
{
    /// <summary>Configuration key: folder holding the built client's <c>index.html</c>.</summary>
    public const string RootKey = "Gateway:ClientRoot";

    /// <summary>
    /// Paths owned by the APIs or the gateway. A request under one of them that no proxy route matched is a
    /// <c>404</c>, never the app shell (for example the retired <c>/api/v1/...</c>).
    /// </summary>
    private static readonly string[] ReservedPrefixes = ["/api", "/inventory", "/openapi", "/health", "/gateway"];

    private ClientFiles(PhysicalFileProvider provider) => Provider = provider;

    public PhysicalFileProvider Provider { get; }

    /// <summary>Opens <see cref="RootKey"/> (relative paths resolve against <paramref name="contentRoot"/>).</summary>
    /// <exception cref="InvalidOperationException">The setting is missing or the folder has no index.html.</exception>
    public static ClientFiles Open(IConfiguration configuration, string contentRoot)
    {
        var configured = configuration[RootKey];
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException($"'{RootKey}' is not configured: set it to the built client folder (the one holding index.html).");
        }

        var root = Path.GetFullPath(configured, contentRoot);
        if (!File.Exists(Path.Combine(root, "index.html")))
        {
            throw new InvalidOperationException($"'{RootKey}' ({root}) holds no index.html: build the client into it first.");
        }

        return new ClientFiles(new PhysicalFileProvider(root));
    }

    /// <summary>
    /// Vite fingerprints everything under <c>/assets/</c>, so those files never change and are cached for a year.
    /// Everything else (index.html, the service worker, the manifest, icons) is revalidated on every load, so a
    /// new build reaches browsers and the PWA "new version" prompt (CM-035) sees the new service worker.
    /// </summary>
    public static void SetCacheHeaders(StaticFileResponseContext context)
    {
        var headers = context.Context.Response.Headers;
        headers.CacheControl = context.Context.Request.Path.StartsWithSegments("/assets")
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    }

    /// <summary>
    /// Any other GET or HEAD gets the app shell, so a deep link still opens the app. Reserved API paths and
    /// other methods get a bare 404.
    /// </summary>
    public async Task Fallback(HttpContext context)
    {
        var request = context.Request;
        var isRead = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        if (!isRead || ReservedPrefixes.Any(prefix => request.Path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var index = Provider.GetFileInfo("index.html");
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.ContentLength = index.Length;
        if (HttpMethods.IsHead(request.Method))
        {
            return;
        }

        await context.Response.SendFileAsync(index, context.RequestAborted);
    }
}
