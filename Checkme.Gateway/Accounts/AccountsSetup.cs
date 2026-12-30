using System.Threading.RateLimiting;
using Checkme.Accounts;
using Checkme.Gateway.Accounts.Exports;
using Yarp.ReverseProxy.Transforms;

namespace Checkme.Gateway.Accounts;

/// <summary>Puts accounts (docs/accounts-v1.md) into the gateway. Called only with <c>Accounts:Enabled=true</c>.</summary>
public static partial class AccountsSetup
{
    /// <summary>Rate limit per address for sign-in and invitation calls together (rule 5).</summary>
    internal const string RateLimitPolicy = "accounts";

    public static void AddAccounts(this IServiceCollection services, IReverseProxyBuilder proxy, AccountsSettings settings)
    {
        services.AddSingleton(settings);
        services.AddSingleton<SessionCookie>();
        services.AddAccountsSqlite(settings.ConnectionString, settings.DefaultPlan, settings.Limits);
        services.AddSingleton<SignInLimits>();
        services.AddProviderSignIn(settings);
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                ClientAddress.Of(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.RateLimitPermits,
                    Window = settings.RateLimitWindow,
                    QueueLimit = 0,
                }));
            limiter.OnRejected = async (rejected, _) =>
            {
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    AccountProblems.SetRetryAfter(rejected.HttpContext, retryAfter);
                }

                await AccountProblems.RateLimited().ExecuteAsync(rejected.HttpContext);
            };
        });
        services.AddSingleton<PartyCalls>();
        services.AddSingleton<CreatingCalls>();
        services.AddSingleton<InventorySync>();
        services.AddSingleton<CheckmeInternal>();
        services.AddSingleton<ContentsSync>();
        services.AddSingleton<TraceRemover>();
        services.AddHostedService(provider => provider.GetRequiredService<TraceRemover>());
        services.AddSingleton<ExportFiles>();
        services.AddSingleton<PartyExporter>();
        services.AddHostedService(provider => provider.GetRequiredService<PartyExporter>());
        if (settings.InventoryApiKey is not null)
        {
            services.AddHostedService(provider => provider.GetRequiredService<InventorySync>());
            proxy.LoadFromMemory([InventoryGate.Route], []);
        }

        if (settings.CheckmeApiKey is not null)
        {
            services.AddHostedService(provider => provider.GetRequiredService<ContentsSync>());
        }

        proxy.AddTransforms(transforms => transforms.AddRequestTransform(SessionCookie.RemoveFromForwardedCall));
    }

    /// <summary>Upgrades the accounts database and adds the middleware. Goes between routing and the endpoints.</summary>
    public static async Task UseAccountsAsync(this WebApplication app, AccountsSettings settings)
    {
        await app.Services.MigrateAccountsDatabaseAsync();

        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AccountsSetup).Namespace!);
        if (settings.AllowInsecureHttp)
        {
            LogInsecure(logger);
        }

        if (settings.TestSignIn)
        {
            LogTestSignIn(logger);
        }

        if (settings.InventoryApiKey is null)
        {
            LogNoInventory(logger);
        }

        if (settings.CheckmeApiKey is null)
        {
            LogNoDeleting(logger);
        }

        app.UseRateLimiter();
        app.Use(app.Services.GetRequiredService<SessionCookie>().Middleware);
        app.UseProviderSignIn(settings);
        app.Use(DocumentGate.Middleware);
        app.Use(InventoryGate.Middleware);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning,
        Message = "Accounts:AllowInsecureHttp is on: session cookies travel unprotected. For test hosts only.")]
    private static partial void LogInsecure(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning,
        Message = "Accounts:TestSignIn is on: anyone can sign in under any name. For test hosts only.")]
    private static partial void LogTestSignIn(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information,
        Message = "Accounts:InventoryApiKey is not set: there is no inventory.")]
    private static partial void LogNoInventory(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning,
        Message = "Accounts:CheckmeApiKey is not set: what is in the lists and stores of deleted households stays in Checkme.API. It is deleted once there is a key.")]
    private static partial void LogNoDeleting(ILogger logger);
}
