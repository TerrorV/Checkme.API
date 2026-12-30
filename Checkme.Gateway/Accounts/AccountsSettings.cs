using System.Globalization;
using System.Text.RegularExpressions;
using Checkme.Accounts;
using Microsoft.Data.Sqlite;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// A provider people sign in with, <c>Accounts:Providers:{Name}</c>. A class and not a record, so that its secret is
/// in no <c>ToString()</c>.
/// </summary>
public sealed class ProviderSettings
{
    /// <summary>The one provider that speaks its own dialect of OAuth; all others speak OpenID Connect.</summary>
    public const string Facebook = "facebook";

    /// <summary>Part of the addresses <c>/accounts/v1/signin/{Name}</c> and <c>.../callback</c>.</summary>
    public required string Name { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>Where the OpenID Connect discovery document is; null for <see cref="Facebook"/>.</summary>
    public required string? Authority { get; init; }

    public required string ClientId { get; init; }

    public required string ClientSecret { get; init; }
}

/// <summary>
/// Configuration section <c>Accounts</c> plus <c>ConnectionStrings:Accounts</c>, checked at start (accounts-v1.md
/// rules 3 to 5 and "Limits"): a gateway that would sign people in insecurely does not start.
/// </summary>
public sealed partial class AccountsSettings
{
    public const string Section = "Accounts";

    /// <summary>What stands in place of a number for no limit.</summary>
    private const string Unlimited = "unlimited";

    private const string PrivateOnly = "It is for test hosts at a loopback or private address only.";

    /// <summary>The one origin of the app as a browser writes it in <c>Origin</c>, e.g. <c>https://app.example</c>.</summary>
    public required string PublicOrigin { get; init; }

    /// <summary>For test hosts only: plain HTTP is fine, and the cookie has neither <c>Secure</c> nor the prefix.</summary>
    public required bool AllowInsecureHttp { get; init; }

    /// <summary>Offers the provider <c>test</c>, which takes any name.</summary>
    public required bool TestSignIn { get; init; }

    /// <summary>The real providers, in alphabetical order.</summary>
    public required IReadOnlyList<ProviderSettings> Providers { get; init; }

    public required string ConnectionString { get; init; }

    /// <summary>
    /// InventoryService's API key (its <c>Access:ApiKey</c>), which no browser sees. Null: this installation has no
    /// inventory.
    /// </summary>
    public required string? InventoryApiKey { get; init; }

    /// <summary>
    /// Checkme.API's API key (its <c>Access:ApiKey</c>), for the gateway's own calls to it. Null: what is in the documents of
    /// deleted parties stays there until there is one. At a public address there has to be one.
    /// </summary>
    public required string? CheckmeApiKey { get; init; }

    /// <summary>Nobody opens a list or store that no party has registered. While false, whoever has its id does.</summary>
    public required bool CloseUnregistered { get; init; }

    /// <summary>
    /// InventoryService knows the role <c>staff</c> and decides what they may do. While false the gateway refuses every
    /// inventory call of staff: a version that does not know the role would treat them as members.
    /// </summary>
    public required bool StaffInventory { get; init; }

    /// <summary>The plan of parties for which the operator has not chosen one (<see cref="PlanCommand"/>).</summary>
    public required PartyPlan DefaultPlan { get; init; }

    /// <summary>Sign-in and invitation calls (together) one address may make per <see cref="RateLimitWindow"/>.</summary>
    public required int RateLimitPermits { get; init; }

    public required TimeSpan RateLimitWindow { get; init; }

    /// <summary>How much one person and one party may have.</summary>
    public required AccountLimits Limits { get; init; }

    /// <summary>Sign-ins that one address may have in an hour. Null: no limit.</summary>
    public required int? SignInsPerHour { get; init; }

    /// <summary>Accounts that may be made from one address in an hour. Null: no limit.</summary>
    public required int? NewAccountsPerHour { get; init; }

    /// <summary>Full path of the folder for the files of exports. By default <c>accounts-exports/</c> beside <c>accounts.db</c>.</summary>
    public required string ExportFolder { get; init; }

    /// <summary>An export stops when less than this would stay free on the disk of <see cref="ExportFolder"/>.</summary>
    public required long ExportKeepFreeBytes { get; init; }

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
        var configuredProviders = section.GetSection("Providers").GetChildren().ToList();
        if (testSignIn && configuredProviders.Count > 0)
        {
            throw Refused("Accounts:TestSignIn lets anyone in under any name and cannot be on together with a real provider (Accounts:Providers).");
        }

        if (testSignIn && !allowInsecureHttp)
        {
            throw Refused("Accounts:TestSignIn lets anyone in under any name; it is for test hosts only and needs Accounts:AllowInsecureHttp=true.");
        }

        var providers = configuredProviders.ConvertAll(provider => ReadProvider(provider, allowInsecureHttp));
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

        var origin = ReadOrigin(section["PublicOrigin"], allowInsecureHttp);
        var isPublic = !PrivateHost.IsPrivate(new Uri(origin).Host);
        if (isPublic && testSignIn)
        {
            throw Refused($"Accounts:TestSignIn lets anyone in under any name, and Accounts:PublicOrigin ({origin}) is a public address. {PrivateOnly}");
        }

        if (isPublic && allowInsecureHttp)
        {
            throw Refused($"Accounts:AllowInsecureHttp leaves sessions unprotected, and Accounts:PublicOrigin ({origin}) is a public address. {PrivateOnly}");
        }

        var keepFree = section.GetValue("Exports:KeepFreeBytes", 1L << 30);
        if (keepFree < 0)
        {
            throw Refused("Accounts:Exports:KeepFreeBytes must be a number of bytes, 0 or more.");
        }

        var checkmeApiKey = ReadApiKey(section, "CheckmeApiKey");
        if (isPublic && checkmeApiKey is null)
        {
            throw Refused($"Accounts:CheckmeApiKey is not configured, and Accounts:PublicOrigin ({origin}) is a public address. Without Checkme.API's Access:ApiKey the lists, stores and pictures of deleted accounts would stay.");
        }

        var defaultPlan = ReadDefaultPlan(section["DefaultPlan"]);
        // Where only friends come in, or everyone may have everything, there is no limit that nobody asked for.
        var limited = isPublic && defaultPlan != PartyPlan.Unlimited;
        var pictureBytes = ReadLimit("PictureBytesPerParty", 500L * 1024 * 1024, long.MaxValue);
        if (pictureBytes is not null && checkmeApiKey is null)
        {
            throw Refused("Accounts:Limits:PictureBytesPerParty needs Accounts:CheckmeApiKey: only Checkme.API knows how much there is.");
        }

        return new AccountsSettings
        {
            PublicOrigin = origin,
            AllowInsecureHttp = allowInsecureHttp,
            TestSignIn = testSignIn,
            Providers = providers,
            ConnectionString = connectionString,
            InventoryApiKey = ReadApiKey(section, "InventoryApiKey"),
            CheckmeApiKey = checkmeApiKey,
            CloseUnregistered = section.GetValue("CloseUnregistered", false),
            StaffInventory = section.GetValue("StaffInventory", false),
            DefaultPlan = defaultPlan,
            Limits = new AccountLimits(
                PartiesPerOwner: (int?)ReadLimit("PartiesPerOwner", 10),
                NewPartiesPerDay: (int?)ReadLimit("NewPartiesPerDay", 5),
                DocumentsPerParty: (int?)ReadLimit("DocumentsPerParty", 1000),
                PictureBytesPerParty: pictureBytes),
            SignInsPerHour = (int?)ReadLimit("SignInsPerHour", 100),
            NewAccountsPerHour = (int?)ReadLimit("NewAccountsPerHour", 20),
            RateLimitPermits = permits,
            RateLimitWindow = window,
            ExportFolder = ReadExportFolder(section["Exports:Folder"], connectionString),
            ExportKeepFreeBytes = keepFree,
        };

        long? ReadLimit(string name, long usual, long most = int.MaxValue)
        {
            var configured = section[$"Limits:{name}"]?.Trim();
            return string.IsNullOrEmpty(configured) ? (limited ? usual : null)
                : configured == Unlimited ? null
                : long.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 && number <= most ? number
                : throw Refused($"Accounts:Limits:{name} must be a whole number of 1 or more, or the word {Unlimited}.");
        }
    }

    private static PartyPlan ReadDefaultPlan(string? configured) =>
        string.IsNullOrWhiteSpace(configured)
            ? PartyPlan.Free
            : PlanNames.Parse(configured.Trim()) ?? throw Refused($"Accounts:DefaultPlan must be {PlanNames.All}.");

    private static string ReadExportFolder(string? configured, string connectionString)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured.Trim());
        }

        // Relative to the working directory, as SQLite reads it.
        var database = Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource);
        return Path.Combine(Path.GetDirectoryName(database)!, Path.GetFileNameWithoutExtension(database) + "-exports");
    }

    private static string? ReadApiKey(IConfigurationSection section, string name)
    {
        var configured = section[name];
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        var key = configured.Trim();
        return key.All(c => c is > ' ' and <= '~')
            ? key
            : throw Refused($"Accounts:{name} is sent as a header and can only have printable ASCII characters without spaces.");
    }

    private static ProviderSettings ReadProvider(IConfigurationSection section, bool allowInsecureHttp)
    {
        var name = section.Key;
        if (!ProviderName().IsMatch(name) || name == "test")
        {
            throw Refused($"{section.Path}: a provider's name is part of an address and has 1 to 32 of a-z, 0-9 and '-'; 'test' is taken.");
        }

        var authority = section["Authority"];
        if (name == ProviderSettings.Facebook)
        {
            if (!string.IsNullOrWhiteSpace(authority))
            {
                throw Refused($"{section.Path}:Authority: Facebook has none. Name an OpenID Connect provider differently.");
            }

            authority = null;
        }
        else if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(allowInsecureHttp && uri.Scheme == Uri.UriSchemeHttp))
            || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
        {
            throw Refused($"{section.Path}:Authority must be the https address of the OpenID Connect provider, such as https://accounts.google.com.");
        }

        return new ProviderSettings
        {
            Name = name,
            DisplayName = section["DisplayName"] is { } displayName && !string.IsNullOrWhiteSpace(displayName)
                ? displayName.Trim()
                : char.ToUpperInvariant(name[0]) + name[1..],
            Authority = authority,
            ClientId = Required("ClientId"),
            ClientSecret = Required("ClientSecret"),
        };

        string Required(string key) => section[key] is { } value && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : throw Refused($"{section.Path}:{key} is not configured.");
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,31}\z")]
    private static partial Regex ProviderName();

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
