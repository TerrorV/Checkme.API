using System.Globalization;

namespace Checkme.Gateway.Accounts;

/// <summary>The problem documents of accounts-v1.md, each with its stable <c>code</c>.</summary>
internal static class AccountProblems
{
    public static IResult Invalid(string field, string error) => Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = [error] },
        title: "The request is malformed.",
        extensions: Code("invalid"));

    public static IResult SignedOut() => Problem(StatusCodes.Status401Unauthorized, "signed_out", "Sign in first.");

    public static IResult BadOrigin() => Problem(StatusCodes.Status403Forbidden, "bad_origin", "The call does not come from this app.");

    public static IResult OwnerOnly() => Problem(StatusCodes.Status403Forbidden, "owner_only", "Only an owner can do this.");

    /// <summary>For staff. InventoryService answers with the same code what it does not let staff do.</summary>
    public static IResult OwnerOrMemberOnly() =>
        Problem(StatusCodes.Status403Forbidden, "owner_or_member_only", "This is not for staff.");

    public static IResult NotRegistered() =>
        Problem(StatusCodes.Status403Forbidden, "not_registered", "Register the id to a party of yours first.");

    public static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "not_found", "Not found.");

    public static IResult PartyExists() => Problem(StatusCodes.Status409Conflict, "party_exists", "The id is already in use.");

    public static IResult LastOwner() => Problem(StatusCodes.Status409Conflict, "last_owner", "A party needs an owner.");

    public static IResult NotABusiness() => Problem(StatusCodes.Status409Conflict, "not_a_business", "Only a business has staff.");

    public static IResult HasStaff() => Problem(StatusCodes.Status409Conflict, "has_staff", "A business with staff cannot become a household.");

    public static IResult OtherParty() => Problem(StatusCodes.Status409Conflict, "other_party", "Another party has this document.");

    public static IResult TooManyParties(string title) => Problem(StatusCodes.Status409Conflict, "too_many_parties", title);

    /// <summary>The same for a day only; with <see cref="SetRetryAfter"/>.</summary>
    public static IResult TooManyNewParties() =>
        Problem(StatusCodes.Status429TooManyRequests, "too_many_new_parties", "You made as many households and businesses today as one person can.");

    public static IResult TooManyDocuments() =>
        Problem(StatusCodes.Status409Conflict, "too_many_documents", "There is no room for another list or store.");

    /// <summary>Also with the <c>reason</c> by which clients know the same refusal of Checkme.API (api-v2.md rule 13).</summary>
    public static IResult PicturesFull() => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The picture was not stored.",
        detail: "There is no room for this picture: the pictures of the household or business would take too much space.",
        extensions: new Dictionary<string, object?> { ["code"] = "pictures_full", ["reason"] = "pictures_full" });

    /// <summary>As the reverse proxy answers when it cannot reach a service, but with a <c>code</c>.</summary>
    public static IResult ServiceUnavailable() => Problem(StatusCodes.Status502BadGateway, "service_unavailable", "The service does not answer. Retry later.");

    /// <summary>With <see cref="SetRetryAfter"/>.</summary>
    public static IResult ExportUnavailable() =>
        Problem(StatusCodes.Status503ServiceUnavailable, "export_unavailable", "The data cannot be read now. Retry later.");

    /// <summary>One answer for unknown, used up, expired and withdrawn: it tells a guesser nothing.</summary>
    public static IResult InvitationInvalid() => Problem(StatusCodes.Status404NotFound, "invitation_invalid", "The invitation is not valid.");

    public static IResult TooLarge() => Problem(StatusCodes.Status413PayloadTooLarge, "too_large", "Request body too large.");

    public static IResult RateLimited() => Problem(StatusCodes.Status429TooManyRequests, "rate_limited", "Too many requests. Retry later.");

    /// <summary>In whole seconds, at least one.</summary>
    public static void SetRetryAfter(HttpContext context, TimeSpan wait) =>
        context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

    private static IResult Problem(int status, string code, string title) =>
        Results.Problem(statusCode: status, title: title, extensions: Code(code));

    private static Dictionary<string, object?> Code(string code) => new() { ["code"] = code };
}
