using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Checkme.API;

/// <summary>Configuration section <c>Cors</c>: the browser origins allowed to call the API.</summary>
public sealed class CorsOriginOptions
{
    public const string Section = "Cors";

    /// <summary>
    /// Exact origins such as <c>https://checkme.example</c>. Empty (the default) allows no cross-origin
    /// caller: responses then carry no CORS headers at all.
    /// </summary>
    public string[] AllowedOrigins { get; set; } = [];
}

/// <summary>Configuration section <c>RateLimiting</c>: a fixed window per client IP address.</summary>
public sealed class RateLimitOptions
{
    public const string Section = "RateLimiting";

    /// <summary>Requests one client IP may make per <see cref="Window"/>.</summary>
    public int PermitLimit { get; set; } = 300;

    /// <summary>Length of the window.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// api-v2.md rule 10 and PLAN.md D7 at the HTTP edge: CORS limited to configured origins, a rate limit per
/// client IP (<c>429</c>), and a request body cap of 256 KB, or what the endpoint sets instead (<c>413</c>). Every rejection is a problem document.
/// The item limit is enforced by the domain (<see cref="Checkme.BL.Domain.ListOps.MaxLiveItems"/>).
/// </summary>
public static class Protection
{
    /// <summary>api-v2.md rule 10: request body 256 KB.</summary>
    public const long MaxRequestBodyBytes = 256 * 1024;

    internal const string TooLargeTitle = "Request body too large.";

    internal static string TooLargeDetail(long cap) => $"The body of this request may hold at most {cap} bytes.";

    private static readonly string[] ExposedHeaders = ["ETag", "Location", "Retry-After"];

    public static IServiceCollection AddCheckmeProtection(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CorsOriginOptions>(configuration.GetSection(CorsOriginOptions.Section));
        services.Configure<RateLimitOptions>(configuration.GetSection(RateLimitOptions.Section));

        // Options are resolved lazily, so configuration added by the host (tests included) is honoured.
        services.AddCors();
        services.AddOptions<CorsOptions>().Configure<IOptions<CorsOriginOptions>>((cors, origins) =>
            cors.AddDefaultPolicy(policy => policy
                .WithOrigins(origins.Value.AllowedOrigins ?? [])
                .AllowAnyHeader()
                .AllowAnyMethod()
                .WithExposedHeaders(ExposedHeaders)));

        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitOptions>>((limiter, limits) =>
        {
            var permitLimit = limits.Value.PermitLimit;
            var window = limits.Value.Window;
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                context.Request.Path.StartsWithSegments("/health")
                    ? RateLimitPartition.GetNoLimiter("health")
                    // The gateway calls for everybody, and always from the same address.
                    : InternalEndpoints.IsFromGateway(context)
                    ? RateLimitPartition.GetNoLimiter("gateway")
                    : RateLimitPartition.GetFixedWindowLimiter(
                        ClientOf(context.Connection.RemoteIpAddress),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = permitLimit,
                            Window = window,
                            QueueLimit = 0,
                            AutoReplenishment = true,
                        }));
            limiter.OnRejected = async (rejected, cancellationToken) =>
            {
                var response = rejected.HttpContext.Response;
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                        .ToString(CultureInfo.InvariantCulture);
                }

                await WriteProblem(
                    rejected.HttpContext,
                    StatusCodes.Status429TooManyRequests,
                    "Too many requests.",
                    "The rate limit for this client was exceeded. Retry later.");
            };
        });

        return services;
    }

    /// <summary>
    /// The IPv4 address, or the first half of the IPv6 one: a connection is given all addresses with the same first
    /// half, so counting each by itself would count nothing.
    /// </summary>
    internal static string ClientOf(IPAddress? address) => address switch
    {
        null => "unknown",
        { IsIPv4MappedToIPv6: true } => address.MapToIPv4().ToString(),
        { AddressFamily: AddressFamily.InterNetworkV6 } => Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8)) + "/64",
        _ => address.ToString(),
    };

    /// <summary>
    /// CORS first, so rejections below stay readable by an allowed browser origin; then the body cap and the
    /// rate limiter.
    /// </summary>
    public static IApplicationBuilder UseCheckmeProtection(this IApplicationBuilder app)
    {
        app.UseCors();
        app.Use(CapRequestBody);
        app.UseRateLimiter();
        return app;
    }

    /// <summary>
    /// A declared length over the cap is refused at once. A body without a declared length (chunked) is cut off
    /// by the server through <see cref="IHttpMaxRequestBodySizeFeature"/>, which Kestrel and IIS enforce.
    /// </summary>
    private static Task CapRequestBody(HttpContext context, RequestDelegate next)
    {
        var cap = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize ?? MaxRequestBodyBytes;
        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } found ? found : null;
        var isTooLarge = context.Request.ContentLength > cap;
        if (feature is not null)
        {
            // Nothing reads a body that is refused, but the server then reads on for a few seconds before it closes the
            // connection. With a cap it would cut it at once, and a proxy that is still sending would answer 502.
            feature.MaxRequestBodySize = isTooLarge ? null : cap;
        }

        if (isTooLarge)
        {
            return WriteProblem(context, StatusCodes.Status413PayloadTooLarge, TooLargeTitle, TooLargeDetail(cap));
        }

        return next(context);
    }

    private static async Task WriteProblem(HttpContext context, int status, string title, string detail)
    {
        context.Response.StatusCode = status;
        var problems = context.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = status, Title = title, Detail = detail },
        });
    }
}
