using Checkme.Accounts;
using Yarp.ReverseProxy;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// Tells InventoryService which lists feed each party's intake and which parties are gone (accounts-v1.md, "What
/// InventoryService gets"). Runs only with <see cref="AccountsSettings.InventoryApiKey"/>.
/// </summary>
internal sealed partial class InventorySync(
    AccountsSettings settings, IServiceScopeFactory scopes, PartyCalls calls, IProxyStateLookup proxy, ILogger<InventorySync> logger)
    : PartySync("InventoryService", scopes, logger)
{
    private readonly HttpClient _client = ServiceAddress.CreateClient(TimeSpan.FromSeconds(30));

    /// <summary>The party's documents have changed or the party was deleted. Returns at once; call after the commit.</summary>
    public override void Update(Guid partyId)
    {
        if (settings.InventoryApiKey is not null)
        {
            base.Update(partyId);
        }
    }

    public override void Dispose()
    {
        _client.Dispose();
        base.Dispose();
    }

    protected override Task<IReadOnlyList<Guid>> ListAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<InventoryStore>().ListAsync(cancellationToken);

    protected override async Task<bool> SendAsync(IServiceProvider services, Guid partyId, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<InventoryStore>();
        if (await store.FindAsync(partyId, cancellationToken) is not { } party)
        {
            return true;
        }

        if (party.Deleted && calls.Any(partyId))
        {
            return false;
        }

        var address = $"{ServiceAddress.Of(proxy, ServiceAddress.Inventory)}/api/internal/parties/{partyId}";
        using var request = party.Deleted
            ? new HttpRequestMessage(HttpMethod.Delete, address)
            : new HttpRequestMessage(HttpMethod.Put, address + "/intake-lists") { Content = JsonContent.Create(new { listIds = party.Lists }) };
        request.Headers.Add(InventoryGate.KeyHeader, settings.InventoryApiKey);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Refused(partyId, (int)response.StatusCode);
            return false;
        }

        if (party.Deleted)
        {
            await store.ConfirmDeletedAsync(partyId, cancellationToken);
            LogDeleted(logger, partyId);
        }

        return true;
    }

    [LoggerMessage(EventId = 33, Level = LogLevel.Information, Message = "InventoryService deleted the stock of party {PartyId}")]
    private static partial void LogDeleted(ILogger logger, Guid partyId);
}
