using Checkme.Accounts;

namespace Checkme.Gateway.Accounts;

/// <summary>The registry of a party's lists and stores (accounts-v1.md). What it is for: <see cref="DocumentGate"/>.</summary>
internal static partial class AccountEndpoints
{
    private static async Task<IResult> ListDocuments(
        Guid partyId, HttpContext context, DocumentStore documents, CancellationToken cancellationToken)
    {
        var (access, found) = await documents.ListAsync(Caller(context), partyId, cancellationToken);
        return access == PartyAccess.Allowed ? Results.Ok(found) : Refused(access);
    }

    private static async Task<IResult> RegisterDocument(
        Guid partyId, Guid documentId, HttpContext context, DocumentStore documents, InventorySync inventory, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var (body, problem) = await ReadBody<RegisterDocumentRequest>(context.Request, cancellationToken);
        if (body is null)
        {
            return problem!;
        }

        if (documentId == Guid.Empty)
        {
            return AccountProblems.Invalid("id", "id must not be the empty GUID.");
        }

        // Read as text: the enums' own converters would also take numbers.
        DocumentKind? kind = body.Kind switch { "list" => DocumentKind.List, "store" => DocumentKind.Store, _ => null };
        if (kind is null)
        {
            return AccountProblems.Invalid("kind", "The kind must be \"list\" or \"store\".");
        }

        if (DocumentRequest.NormalizeName(body.Name) is not { } name)
        {
            return AccountProblems.Invalid("name", "The name must have 1 to 100 characters. " + AllowedInNames);
        }

        DocumentAccess? access = body.Access switch { "members" => DocumentAccess.Members, "link" => DocumentAccess.Link, _ => null };
        if (access is null)
        {
            return AccountProblems.Invalid("access", "The access must be \"members\" or \"link\".");
        }

        if (kind == DocumentKind.Store ? body.FeedsInventory == true : body.FeedsInventory is null)
        {
            return AccountProblems.Invalid("feedsInventory", "A list needs true or false here; a store never feeds the inventory.");
        }

        var wanted = new DocumentRequest(documentId, kind.Value, name, access.Value, body.FeedsInventory ?? false);
        var (status, document) = await documents.RegisterAsync(Caller(context), partyId, wanted, cancellationToken);
        switch (status)
        {
            case RegisterStatus.Created:
                inventory.Update(partyId);
                LogRegistered(Logger(loggers), Caller(context), kind.Value, access.Value, partyId);
                return Results.Json(document, statusCode: StatusCodes.Status201Created);
            case RegisterStatus.Known:
                inventory.Update(partyId);
                LogRegistered(Logger(loggers), Caller(context), kind.Value, access.Value, partyId);
                return Results.Ok(document);
            case RegisterStatus.OwnerOrMemberOnly:
                return AccountProblems.OwnerOrMemberOnly();
            case RegisterStatus.OtherParty:
                return AccountProblems.OtherParty();
            case RegisterStatus.OtherKind:
                return AccountProblems.Invalid("kind", "The kind of a document cannot be changed.");
            case RegisterStatus.TooMany:
                return AccountProblems.TooManyDocuments();
            default:
                return AccountProblems.NotFound();
        }
    }

    private static async Task<IResult> EndDocument(
        Guid partyId, Guid documentId, HttpContext context, DocumentStore documents, InventorySync inventory, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var access = await documents.EndAsync(Caller(context), partyId, documentId, cancellationToken);
        if (access != PartyAccess.Allowed)
        {
            return Refused(access);
        }

        inventory.Update(partyId);
        LogEnded(Logger(loggers), Caller(context), partyId);
        return Results.NoContent();
    }

    // Without the document's id: for one shared by link the id is the secret that opens it (api-v2.md).
    [LoggerMessage(EventId = 17, Level = LogLevel.Information, Message = "Account {AccountId} registered or changed a document ({Kind}, access {Access}) of party {PartyId}")]
    private static partial void LogRegistered(ILogger logger, Guid accountId, DocumentKind kind, DocumentAccess access, Guid partyId);

    [LoggerMessage(EventId = 18, Level = LogLevel.Information, Message = "Account {AccountId} ended a document of party {PartyId}")]
    private static partial void LogEnded(ILogger logger, Guid accountId, Guid partyId);

    private sealed record RegisterDocumentRequest(string? Kind, string? Name, string? Access, bool? FeedsInventory);
}
