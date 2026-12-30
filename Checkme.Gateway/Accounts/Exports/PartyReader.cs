using System.Runtime.CompilerServices;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Checkme.Gateway.Accounts.Exports;

/// <summary>A service behind the gateway cannot be asked now. The message says which, never the ID of a document (rule 6).</summary>
internal sealed class ServiceUnavailableException(string message, TimeSpan? retryAfter = null, Exception? cause = null) : Exception(message, cause)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// Reads what the services have of one party, as the gateway: whoever uses this has checked that the caller may have it.
/// The documents asked for must be the party's own; InventoryService is only ever asked about <paramref name="partyId"/>.
/// </summary>
/// <param name="inventoryKey">Null: there is no inventory.</param>
/// <param name="onBehalfOf">The address Checkme.API counts these calls for. It believes the gateway about that.</param>
/// <param name="attempts">How often a call is made before giving up; between them it waits, and as long as it is told to.</param>
internal sealed class PartyReader(
    HttpClient client, string checkmeAddress, string? inventoryAddress, string? inventoryKey, Guid partyId, string? onBehalfOf, int attempts)
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    public bool HasInventory => inventoryKey is not null;

    /// <summary>Null when it was registered and never made.</summary>
    public Task<JsonObject?> ListAsync(Guid listId, CancellationToken cancellationToken) =>
        ReadObjectAsync(CheckmeAsync($"lists/{listId}", cancellationToken), cancellationToken);

    /// <summary>Null when it was registered and never made.</summary>
    public Task<JsonObject?> StoreAsync(Guid storeId, CancellationToken cancellationToken) =>
        ReadObjectAsync(CheckmeAsync($"stores/{storeId}", cancellationToken), cancellationToken);

    /// <summary>The answer with its content still to be read; null when the picture was removed meanwhile.</summary>
    public Task<HttpResponseMessage?> PictureAsync(Guid listId, Guid pictureId, CancellationToken cancellationToken) =>
        CheckmeAsync($"lists/{listId}/pictures/{pictureId}", cancellationToken);

    /// <summary>The elements of an array of InventoryService, one by one as they arrive.</summary>
    /// <param name="path">What follows <c>/api/</c>.</param>
    /// <param name="mayBeGone">They belong to something that may have been deleted: a <c>404</c> is then no records.</param>
    public async IAsyncEnumerable<JsonObject> RecordsAsync(string path, bool mayBeGone, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var response = await InventoryAsync(path, cancellationToken);
        if (response is null)
        {
            if (mayBeGone)
            {
                yield break;
            }

            // Nothing is left out silently: an inventory without this is not one we know.
            throw new ServiceUnavailableException($"InventoryService has no {path}");
        }

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        await foreach (var record in JsonSerializer.DeserializeAsyncEnumerable<JsonObject>(body, cancellationToken: cancellationToken))
        {
            if (record is not null)
            {
                yield return record;
            }
        }
    }

    /// <summary>One object of InventoryService; null when it is gone.</summary>
    public Task<JsonObject?> RecordAsync(string path, CancellationToken cancellationToken) =>
        ReadObjectAsync(InventoryAsync(path, cancellationToken), cancellationToken);

    private static async Task<JsonObject?> ReadObjectAsync(Task<HttpResponseMessage?> asked, CancellationToken cancellationToken)
    {
        using var response = await asked;
        return response is null ? null : await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
    }

    private Task<HttpResponseMessage?> CheckmeAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(
            "Checkme.API",
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"{checkmeAddress}/api/v2/{path}");
                if (onBehalfOf is not null)
                {
                    request.Headers.Add("X-Forwarded-For", onBehalfOf);
                }

                return request;
            },
            cancellationToken);

    private Task<HttpResponseMessage?> InventoryAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(
            "InventoryService",
            () => new HttpRequestMessage(HttpMethod.Get, $"{inventoryAddress}/api/{path}")
            {
                Headers =
                {
                    { InventoryGate.KeyHeader, inventoryKey },
                    { InventoryGate.PartyHeader, partyId.ToString() },
                    { InventoryGate.RoleHeader, "owner" },
                },
            },
            cancellationToken);

    /// <summary>Null for a <c>404</c>.</summary>
    private async Task<HttpResponseMessage?> SendAsync(string service, Func<HttpRequestMessage> create, CancellationToken cancellationToken)
    {
        var usualWait = TimeSpan.FromSeconds(1);
        for (var attempt = 1; ; attempt++)
        {
            ServiceUnavailableException problem;
            try
            {
                using var request = create();
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return response;
                }

                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return null;
                    }

                    problem = new ServiceUnavailableException(
                        $"{service} answered {(int)response.StatusCode}", response.Headers.RetryAfter?.Delta);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException
                || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                problem = new ServiceUnavailableException($"{service} does not answer", cause: exception);
            }

            if (attempt >= attempts)
            {
                throw problem;
            }

            var wait = problem.RetryAfter ?? usualWait;
            await Task.Delay(wait < LongestWait ? wait : LongestWait, cancellationToken);
            usualWait *= 2;
        }
    }
}
