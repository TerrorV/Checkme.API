using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Checkme.Accounts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Facebook;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// Sign-in with real providers (CM-095): ASP.NET Core's own OpenID Connect handler, and Microsoft's for Facebook. They
/// do the protocol (state, nonce, PKCE, tokens); from the outcome only the subject and a first display name are taken,
/// for a session of our own. What to enter at each provider: docs/sign-in-providers.md.
/// </summary>
internal static partial class ProviderSignIn
{
    private const string SignInPath = "/accounts/v1/signin";
    private const string Subject = "sub";
    private const string Name = "name";

    // Values of the query parameter "signin" that the app finds in its address after a sign-in that came to nothing.
    private const string Cancelled = "cancelled";
    private const string Failed = "failed";

    public static void AddProviderSignIn(this IServiceCollection services, AccountsSettings settings)
    {
        if (settings.Providers.Count == 0)
        {
            return;
        }

        // The name of no scheme: a provider that is the only one would otherwise become the default and be asked who
        // the caller is on every request. That is what SessionCookie is for.
        var authentication = services.AddAuthentication(options => options.DefaultScheme = "none");
        foreach (var provider in settings.Providers)
        {
            if (provider.Name == ProviderSettings.Facebook)
            {
                authentication.AddOAuth<FacebookOptions, FacebookSignInHandler>(
                    provider.Name, provider.DisplayName, options => Configure(options, provider, settings));
            }
            else
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>());
                authentication.AddRemoteScheme<OpenIdConnectOptions, OpenIdConnectSignInHandler>(
                    provider.Name, provider.DisplayName, options => Configure(options, provider, settings));
            }
        }
    }

    /// <summary>Adds the callbacks. Goes behind the rate limiter and the session check.</summary>
    public static void UseProviderSignIn(this WebApplication app, AccountsSettings settings)
    {
        if (settings.Providers.Count == 0)
        {
            return;
        }

        // The address given to the provider is built from the request. It has to be the public one, also behind a proxy
        // that ends TLS, and must not depend on a Host header.
        var origin = new Uri(settings.PublicOrigin);
        app.Use((HttpContext context, RequestDelegate next) =>
        {
            if (context.Request.Path.StartsWithSegments(SignInPath))
            {
                context.Request.Scheme = origin.Scheme;
                context.Request.Host = new HostString(origin.Authority);
            }

            return next(context);
        });
        app.UseAuthentication();
    }

    /// <summary>Redirects to the provider, or back to the app when the provider cannot be reached.</summary>
    public static async Task SendToProviderAsync(HttpContext context, string provider, string? returnUrl)
    {
        var properties = new AuthenticationProperties { RedirectUri = ReturnUrl.Local(returnUrl) };
        try
        {
            await context.ChallengeAsync(provider, properties);
        }
        catch (Exception e) when (!context.RequestAborted.IsCancellationRequested)
        {
            LogFailed(Logger(context), provider, Reason(e));
            SendBack(context, properties.RedirectUri, Failed);
        }
    }

    private static void Configure(OpenIdConnectOptions options, ProviderSettings provider, AccountsSettings settings)
    {
        ConfigureCommon(options, provider, settings);
        options.Authority = provider.Authority;
        options.RequireHttpsMetadata = !settings.AllowInsecureHttp;
        options.ClientId = provider.ClientId;
        options.ClientSecret = provider.ClientSecret;
        options.DisableTelemetry = true;

        // The code comes back in a redirect (GET), so that the browser sends its SameSite=Lax cookies along and rule 2
        // needs no exception. The handler adds PKCE.
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.NonceCookie.SameSite = SameSiteMode.Lax;
        options.NonceCookie.SecurePolicy = options.CorrelationCookie.SecurePolicy;

        // No e-mail address is asked for. The name can be missing in the ID token (Okta), so user info is read too.
        options.Scope.Clear();
        options.Scope.Add("openid");
        options.Scope.Add("profile");
        options.MapInboundClaims = false;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.ClaimActions.Clear();
        options.ClaimActions.MapUniqueJsonKey(Name, Name);
    }

    private static void Configure(FacebookOptions options, ProviderSettings provider, AccountsSettings settings)
    {
        ConfigureCommon(options, provider, settings);
        options.AppId = provider.ClientId;
        options.AppSecret = provider.ClientSecret;

        // The defaults ask for the e-mail address.
        options.Scope.Clear();
        options.Scope.Add("public_profile");
        options.Fields.Clear();
        options.Fields.Add("id");
        options.Fields.Add("name");
        options.ClaimActions.Clear();
        options.ClaimActions.MapJsonKey(Subject, "id");
        options.ClaimActions.MapJsonKey(Name, "name");
    }

    private static void ConfigureCommon(RemoteAuthenticationOptions options, ProviderSettings provider, AccountsSettings settings)
    {
        options.CallbackPath = $"{SignInPath}/{provider.Name}/callback";
        options.SaveTokens = false;
        options.BackchannelTimeout = TimeSpan.FromSeconds(15);
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.SecurePolicy = settings.AllowInsecureHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        options.Events.OnTicketReceived = SignedIn;
        options.Events.OnAccessDenied = context =>
        {
            LogCancelled(Logger(context.HttpContext), context.Scheme.Name);
            SendBack(context.HttpContext, context.ReturnUrl, Cancelled);
            context.HandleResponse();
            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            LogFailed(Logger(context.HttpContext), context.Scheme.Name, Reason(context.Failure));
            SendBack(context.HttpContext, context.Properties?.RedirectUri, Failed);
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }

    /// <summary>The provider has vouched for someone: our own session begins, and nothing else of the answer is kept.</summary>
    private static async Task SignedIn(TicketReceivedContext context)
    {
        // The handler would now sign in with a scheme of the framework; there is none.
        context.HandleResponse();
        if (context.Principal?.FindFirst(Subject) is not { Value.Length: > 0 } subject)
        {
            LogFailed(Logger(context.HttpContext), context.Scheme.Name, "no_subject");
            SendBack(context.HttpContext, context.ReturnUri, Failed);
            return;
        }

        // The claim's issuer is that of the checked ID token, not the name in our configuration: when a provider is
        // configured anew under an old name, its subjects are other people. For Facebook it is the scheme's name.
        var refused = await AccountEndpoints.BeginSession(
            context.HttpContext,
            context.Scheme.Name,
            issuer: subject.Issuer,
            subject.Value,
            AccountNames.FromProvider(context.Principal.FindFirst(Name)?.Value));
        SendBack(context.HttpContext, context.ReturnUri, outcome: refused is null ? null : Failed);
    }

    private static void SendBack(HttpContext context, string? returnUrl, string? outcome)
    {
        var target = ReturnUrl.Local(returnUrl);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Redirect(outcome is null ? target : QueryHelpers.AddQueryString(target, "signin", outcome));
    }

    /// <summary>
    /// What may be logged of a failure: the error code of the protocol or of the token library, else the exception's
    /// type. The messages quote answers of the provider, and those can hold tokens, names and addresses.
    /// </summary>
    private static string Reason(Exception? failure) =>
        failure?.Data["error"] is string error && ErrorCode().IsMatch(error) ? error
        : LibraryCode().Match(failure?.Message ?? "") is { Success: true } code ? code.Value
        : failure?.GetType().Name ?? "unknown";

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ProviderSignIn).Namespace!);

    [GeneratedRegex(@"\A[a-z_]{1,64}\z")]
    private static partial Regex ErrorCode();

    [GeneratedRegex(@"\AIDX\d+")]
    private static partial Regex LibraryCode();

    [LoggerMessage(EventId = 20, Level = LogLevel.Information, Message = "Sign-in with {Provider} was cancelled or refused there")]
    private static partial void LogCancelled(ILogger logger, string provider);

    [LoggerMessage(EventId = 21, Level = LogLevel.Warning, Message = "Sign-in with {Provider} failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, string provider, string reason);

    /// <summary>Only the redirect back from the provider is a callback.</summary>
    private static bool IsCallback(HttpRequest request, RemoteAuthenticationOptions options) =>
        HttpMethods.IsGet(request.Method) && request.Path == options.CallbackPath;

    /// <summary>
    /// Without a logger, because the framework's handler logs the person's data at Trace (rule 6), and without the
    /// sign-out addresses it answers outside <c>/accounts</c>.
    /// </summary>
    private sealed class OpenIdConnectSignInHandler(IOptionsMonitor<OpenIdConnectOptions> options, HtmlEncoder html, UrlEncoder url)
        : OpenIdConnectHandler(options, NullLoggerFactory.Instance, html, url)
    {
        public override Task<bool> HandleRequestAsync() =>
            IsCallback(Request, Options) ? base.HandleRequestAsync() : Task.FromResult(false);
    }

    /// <summary>Without a logger, as above.</summary>
    private sealed class FacebookSignInHandler(IOptionsMonitor<FacebookOptions> options, UrlEncoder url)
        : FacebookHandler(options, NullLoggerFactory.Instance, url)
    {
        public override Task<bool> HandleRequestAsync() =>
            IsCallback(Request, Options) ? base.HandleRequestAsync() : Task.FromResult(false);
    }
}
