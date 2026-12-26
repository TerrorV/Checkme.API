namespace Checkme.Gateway.Accounts;

/// <summary>
/// Configuration section <c>Accounts</c> plus <c>ConnectionStrings:Accounts</c>, checked at start (accounts-v1.md
/// rules 3 to 5): a gateway that would sign people in insecurely does not start.
/// </summary>
public sealed class AccountsSettings
{
    public const string Section = "Accounts";

    /// <summary>The one origin of the app as a browser writes it in <c>Origin</c>, e.g. <c>https://app.example</c>.</summary>
    public required string PublicOrigin { get; init; }

    /// <summary>For test hosts only: plain HTTP is fine, and the cookie has neither <c>Secure</c> nor the prefix.</summary>
    public required bool AllowInsecureHttp { get; init; }

    /// <summary>Offers the provider <c>test</c>, which takes any name.</summary>
    public required bool TestSignIn { get; init; }

    public required string ConnectionString { get; init; }

    /// <summary>Sign-in and invitation calls (together) one address may make per <see cref="RateLimitWindow"/>.</summary>
    public required int RateLimitPermits { get; init; }

    public required TimeSpan RateLimitWindow { get; init; }

    /// <summary>Null when <c>Accounts:Enabled</c> is not true; then nothing else in the section is looked at.</summary>
    /// <exception cref="InvalidOperationException">The configuration is refused; the message names the setting.</exception>
    public static AccountsSettings? Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        if (!section.GetValue("Enabled", false))
        {
            return null;
        }

        var allowInsecureHttp = section.GetValue("AllowInsecureHttp", false);
        var testSignIn = section.GetValue("TestSignIn", false);
        var hasRealProvider = section.GetSection("Providers").GetChildren().Any();
        if (testSignIn && hasRealProvider)
        {
            throw Refused("Accounts:TestSignIn lets anyone in under any name and cannot be on together with a real provider (Accounts:Providers).");
        }

        if (testSignIn && !allowInsecureHttp)
        {
            throw Refused("Accounts:TestSignIn lets anyone in under any name; it is for test hosts only and needs Accounts:AllowInsecureHttp=true.");
        }

        if (hasRealProvider)
        {
            throw Refused("Accounts:Providers is set, but this version has no real providers yet (CM-095).");
        }

        var connectionString = configuration.GetConnectionString("Accounts");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw Refused("ConnectionStrings:Accounts is not configured: name the SQLite file for accounts, e.g. 'Data Source=/path/accounts.db'.");
        }

        var permits = section.GetValue("RateLimit:PermitLimit", 30);
        var window = section.GetValue("RateLimit:Window", TimeSpan.FromMinutes(1));
        if (permits < 1 || window <= TimeSpan.Zero)
        {
            throw Refused("Accounts:RateLimit needs a PermitLimit of 1 or more and a Window longer than zero.");
        }

        return new AccountsSettings
        {
            PublicOrigin = ReadOrigin(section["PublicOrigin"], allowInsecureHttp),
            AllowInsecureHttp = allowInsecureHttp,
            TestSignIn = testSignIn,
            ConnectionString = connectionString,
            RateLimitPermits = permits,
            RateLimitWindow = window,
        };
    }

    /// <summary>Brings the origin into the form browsers send: lower case, IDN as punycode, no default port.</summary>
    private static string ReadOrigin(string? configured, bool allowInsecureHttp)
    {
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.PathAndQuery != "/" || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
        {
            throw Refused("Accounts:PublicOrigin must be the origin the app is opened at, such as https://app.example, without a path.");
        }

        if (uri.Scheme != Uri.UriSchemeHttps && !allowInsecureHttp)
        {
            throw Refused("Accounts:PublicOrigin must be https (Accounts:AllowInsecureHttp=true lifts this for test hosts only).");
        }

        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
        return uri.IsDefaultPort ? $"{uri.Scheme}://{host}" : $"{uri.Scheme}://{host}:{uri.Port}";
    }

    private static InvalidOperationException Refused(string message) => new(message);
}
