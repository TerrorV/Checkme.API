using Checkme.Accounts;
using Yarp.ReverseProxy;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// The gateway's own calls to Checkme.API (api-v2.md, "Internal calls"), with the key no browser sees. Needs
/// <see cref="AccountsSettings.CheckmeApiKey"/>.
/// </summary>
internal sealed partial class CheckmeInternal(AccountsSettings settings, IProxyStateLookup proxy, ILogger<CheckmeInternal> logger) : IDisposable
{
    /// <summary>So that a body stays far below the 256 KB that Checkme.API takes.</summary>
    private const int ListsPerCall = 2000;

    private readonly HttpClient _client = ServiceAddress.CreateClient(TimeSpan.FromSeconds(30));

    /// <summary>
    /// Nobody waits for a deletion, and Checkme.API writes its whole database file anew for it (about 15 seconds for 1 GB).
    /// Giving up too early would only start that again.
    /// </summary>
    private readonly HttpClient _deleting = ServiceAddress.CreateClient(TimeSpan.FromMinutes(10));

    public void Dispose()
    {
        _client.Dispose();
        _deleting.Dispose();
    }

    /// <summary>The status of the answer: a success when nothing of the documents is left.</summary>
    /// <param name="documents">Those to delete.</param>
    /// <param name="more">Another call follows. Only one without this removes the last traces, also those of the calls before.</param>
    /// <param name="cancellationToken">Ends the call.</param>
    /// <exception cref="HttpRequestException">Checkme.API cannot be reached.</exception>
    public async Task<int> DeleteDocumentsAsync(
        IReadOnlyCollection<(Guid Id, DocumentKind Kind)> documents, bool more, CancellationToken cancellationToken)
    {
        using var response = await PostAsync(_deleting, "delete-documents", new { lists = Of(DocumentKind.List), stores = Of(DocumentKind.Store), more }, cancellationToken);
        return (int)response.StatusCode;

        Guid[] Of(DocumentKind kind) => [.. documents.Where(document => document.Kind == kind).Select(document => document.Id)];
    }

    /// <summary>
    /// Bytes that the pictures of these lists take, without the picture <paramref name="picture"/> of <paramref name="list"/>.
    /// Null when Checkme.API does not say.
    /// </summary>
    public async Task<long?> GetPictureBytesAsync(IReadOnlyList<Guid> lists, Guid list, Guid picture, CancellationToken cancellationToken)
    {
        var bytes = 0L;
        try
        {
            foreach (var some in lists.Chunk(ListsPerCall))
            {
                using var response = await PostAsync(_client, "picture-bytes", new { lists = some, except = new { list, picture } }, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    LogNoSize(logger, (int)response.StatusCode, null);
                    return null;
                }

                bytes += (await response.Content.ReadFromJsonAsync<PictureBytes>(cancellationToken))!.Bytes;
            }

            return bytes;
        }
        catch (Exception exception) when (exception is HttpRequestException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogNoSize(logger, null, exception);
            return null;
        }
    }

    private async Task<HttpResponseMessage> PostAsync(HttpClient client, string call, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ServiceAddress.Of(proxy, ServiceAddress.Checkme)}/api/internal/{call}")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add(InventoryGate.KeyHeader, settings.CheckmeApiKey);
        return await client.SendAsync(request, cancellationToken);
    }

    [LoggerMessage(EventId = 35, Level = LogLevel.Warning, Message = "Checkme.API does not say how much the pictures of a party take (status {Status}); a picture was refused")]
    private static partial void LogNoSize(ILogger logger, int? status, Exception? exception);

    private sealed record PictureBytes(long Bytes);
}
