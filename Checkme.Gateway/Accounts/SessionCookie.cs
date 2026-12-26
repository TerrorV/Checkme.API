using Checkme.Accounts;
using Yarp.ReverseProxy.Transforms;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// The session in the browser (accounts-v1.md rule 1): an <c>HttpOnly</c>, <c>SameSite=Lax</c>, <c>Secure</c>
/// cookie whose <c>__Host-</c> prefix ties it to this one host. Test hosts on plain HTTP cannot have the last two.
/// </summary>
internal sealed class SessionCookie(AccountsSettings settings)
{
    private const string InsecureName = "gateway-session";
    private const string SecureName = "__Host-" + InsecureName;

    private string Name => settings.AllowInsecureHttp ? InsecureName : SecureName;

    /// <summary>
    /// Checks the session against the database on every request that carries the cookie, and makes it available as
    /// the <see cref="Session"/> feature.
    /// </summary>
    public async Task Middleware(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Cookies[Name] is { Length: > 0 } token)
        {
            var sessions = context.RequestServices.GetRequiredService<SessionStore>();
            if (await sessions.CheckAsync(token, context.RequestAborted) is { } session)
            {
                context.Features.Set(session);
                if (session.Renewed)
                {
                    Write(context.Response, token);
                }
            }
        }

        await next(context);
    }

    public void Write(HttpResponse response, string token)
    {
        var options = Options();
        options.MaxAge = SessionStore.Lifetime;
        response.Cookies.Append(Name, token, options);
    }

    public void Delete(HttpResponse response) => response.Cookies.Delete(Name, Options());

    /// <summary>The services behind the gateway never see a session: the cookie is taken out of forwarded calls.</summary>
    public static ValueTask RemoveFromForwardedCall(RequestTransformContext context)
    {
        var kept = context.HttpContext.Request.Headers.Cookie
            .SelectMany(line => (line ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Where(cookie => cookie.Split('=')[0].TrimEnd() is not (SecureName or InsecureName))
            .ToList();
        context.ProxyRequest.Headers.Remove("Cookie");
        if (kept.Count > 0)
        {
            context.ProxyRequest.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", kept));
        }

        return ValueTask.CompletedTask;
    }

    private CookieOptions Options() => new()
    {
        Path = "/",
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = !settings.AllowInsecureHttp,
    };
}
