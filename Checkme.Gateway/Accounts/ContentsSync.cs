using Checkme.Accounts;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// Has Checkme.API delete what is in the lists and stores of deleted parties (accounts-v1.md, "What Checkme.API gets"). Runs
/// only with <see cref="AccountsSettings.CheckmeApiKey"/>; what was deleted without one is done at the first start with one.
/// </summary>
internal sealed partial class ContentsSync(
    AccountsSettings settings, IServiceScopeFactory scopes, CreatingCalls creating, CheckmeInternal checkme, ILogger<ContentsSync> logger)
    : PartySync("Checkme.API", scopes, logger)
{
    /// <summary>In one call. Each can have many pictures, and what one call has done need not be done again.</summary>
    private const int DocumentsPerCall = 50;

    /// <summary>The party was deleted. Returns at once; call after the commit.</summary>
    public override void Update(Guid partyId)
    {
        if (settings.CheckmeApiKey is not null)
        {
            base.Update(partyId);
        }
    }

    protected override Task<IReadOnlyList<Guid>> ListAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<DocumentStore>().ListPartiesWithContentsToDeleteAsync(cancellationToken);

    protected override async Task<bool> SendAsync(IServiceProvider services, Guid partyId, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<DocumentStore>();
        if (await store.FindContentsToDeleteAsync(partyId, cancellationToken) is not { } documents)
        {
            return true;
        }

        if (documents.Any(document => creating.Any(document.Id)))
        {
            return false;
        }

        // From the first one whenever something fails: only the last call says that nothing is left of any of them.
        var left = documents.Count;
        foreach (var some in documents.Chunk(DocumentsPerCall))
        {
            left -= some.Length;
            var status = await checkme.DeleteDocumentsAsync(some, more: left > 0, cancellationToken);
            if (status is < 200 or > 299)
            {
                Refused(partyId, status);
                return false;
            }
        }

        await store.ConfirmContentsDeletedAsync(partyId, cancellationToken);
        LogDeleted(logger, partyId);
        return true;
    }

    [LoggerMessage(EventId = 34, Level = LogLevel.Information, Message = "Checkme.API deleted what was in the lists and stores of party {PartyId}")]
    private static partial void LogDeleted(ILogger logger, Guid partyId);
}
