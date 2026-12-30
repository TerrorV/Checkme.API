using System.Text.Json.Serialization;

namespace Checkme.Accounts;

/// <summary>What a member may do in a party.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartyRole>))]
public enum PartyRole
{
    [JsonStringEnumMemberName("member")]
    Member,

    [JsonStringEnumMemberName("owner")]
    Owner,

    /// <summary>Works in a business: reaches the party and its stock, but none of its lists, stores and invitations.</summary>
    [JsonStringEnumMemberName("staff")]
    Staff,
}

/// <summary>The roles as they are written in JSON and in <c>X-Member-Role</c>.</summary>
public static class RoleNames
{
    /// <summary>Null for anything but the three words; the enum's own parser would also take numbers.</summary>
    public static PartyRole? Parse(string? name) => name switch
    {
        "owner" => PartyRole.Owner,
        "member" => PartyRole.Member,
        "staff" => PartyRole.Staff,
        _ => null,
    };

    public static string Of(PartyRole role) => role switch
    {
        PartyRole.Owner => "owner",
        PartyRole.Member => "member",
        PartyRole.Staff => "staff",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };
}

/// <summary>What a party is. Only a business has staff.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartyKind>))]
public enum PartyKind
{
    [JsonStringEnumMemberName("household")]
    Household,

    [JsonStringEnumMemberName("business")]
    Business,
}

/// <summary>
/// What a party may use of what the installation pays for. The services behind the gateway decide what each plan allows.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartyPlan>))]
public enum PartyPlan
{
    [JsonStringEnumMemberName("free")]
    Free,

    [JsonStringEnumMemberName("paid")]
    Paid,

    [JsonStringEnumMemberName("unlimited")]
    Unlimited,
}

/// <summary>The plans as they are written in configuration, on the command line, in JSON and in <c>X-Party-Plan</c>.</summary>
public static class PlanNames
{
    public const string All = "free, paid or unlimited";

    /// <summary>
    /// Only for the services behind the gateway: a party on the plan <c>free</c> whose owners have their free photos in
    /// another one (<see cref="FreePhotoStore"/>). No party is ever given it.
    /// </summary>
    public const string NoFreePhotos = "none";

    /// <summary>Null for anything but the three words; the enum's own parser would also take numbers.</summary>
    public static PartyPlan? Parse(string? name) => name switch
    {
        "free" => PartyPlan.Free,
        "paid" => PartyPlan.Paid,
        "unlimited" => PartyPlan.Unlimited,
        _ => null,
    };

    public static string Of(PartyPlan plan) => plan switch
    {
        PartyPlan.Free => "free",
        PartyPlan.Paid => "paid",
        PartyPlan.Unlimited => "unlimited",
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, null),
    };
}

/// <summary>The plan of every party for which the operator has not chosen one.</summary>
public sealed record DefaultPlan(PartyPlan Plan);

/// <summary>What the caller is in a party, and the party's plan.</summary>
public sealed record Membership(PartyRole Role, PartyPlan Plan);

/// <summary>The signed-in person and the parties they belong to.</summary>
public sealed record Me(Guid Id, string DisplayName, IReadOnlyList<MyParty> Parties);

/// <summary>A party as one of its members sees it in <see cref="Me"/>.</summary>
public sealed record MyParty(Guid Id, string Name, PartyKind Kind, PartyRole Role);

/// <summary>A household or a business.</summary>
public sealed record Party(Guid Id, string Name, PartyKind Kind, PartyPlan Plan, IReadOnlyList<Member> Members);

public sealed record Member(Guid AccountId, string DisplayName, PartyRole Role);

/// <summary>An open invitation; whoever accepts it gets <paramref name="Role"/>. Its token is shown once, in <see cref="NewInvitation"/>.</summary>
public sealed record Invitation(Guid Id, PartyRole Role, DateTimeOffset ExpiresAt, int UsesLeft);

/// <summary>An invitation just made; <paramref name="Token"/> is not stored.</summary>
public sealed record NewInvitation(Guid Id, PartyRole Role, DateTimeOffset ExpiresAt, int UsesLeft, string Token);

/// <summary>What someone holding a token sees before joining.</summary>
public sealed record InvitationPreview(string PartyName, PartyKind PartyKind, PartyRole Role, string InvitedBy);

/// <param name="Joined">False when the person was a member already.</param>
public sealed record AcceptedInvitation(Guid InvitationId, Guid PartyId, bool Joined);

[JsonConverter(typeof(JsonStringEnumConverter<DocumentKind>))]
public enum DocumentKind
{
    [JsonStringEnumMemberName("list")]
    List,

    [JsonStringEnumMemberName("store")]
    Store,
}

/// <summary>Who may open a document.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DocumentAccess>))]
public enum DocumentAccess
{
    /// <summary>The members of its party.</summary>
    [JsonStringEnumMemberName("members")]
    Members,

    /// <summary>Anyone who has its id.</summary>
    [JsonStringEnumMemberName("link")]
    Link,
}

/// <summary>A list or a store of Checkme.API, registered to a party.</summary>
/// <param name="Ended">Nobody can open it any more.</param>
public sealed record Document(Guid Id, DocumentKind Kind, string Name, DocumentAccess Access, bool FeedsInventory, bool Ended);

/// <summary>What a member wants a document to be. The name must have passed <see cref="NormalizeName"/>.</summary>
public sealed record DocumentRequest(Guid Id, DocumentKind Kind, string Name, DocumentAccess Access, bool FeedsInventory)
{
    public const int MaxNameLength = 100;

    /// <summary>The trimmed name, or null when it is none: <see cref="AccountNames.Normalize(string?, int)"/>.</summary>
    public static string? NormalizeName(string? name) => AccountNames.Normalize(name, MaxNameLength);
}

/// <summary>A registered document as seen by one caller, who may be nobody known.</summary>
/// <param name="PartyId">The party that has registered it.</param>
/// <param name="CallerIsMember">The caller is an owner or a member of its party. Staff do not count: its documents are not theirs.</param>
public sealed record DocumentGrant(Guid PartyId, DocumentKind Kind, DocumentAccess Access, bool Ended, bool CallerIsMember);

/// <summary>A valid session. Its token is known to the browser only.</summary>
/// <param name="Renewed">The session was just extended, so the browser's cookie has to be extended too.</param>
public sealed record Session(Guid Id, Guid AccountId, bool Renewed);

/// <summary>A session just begun; <paramref name="Token"/> goes into the cookie and is not stored.</summary>
public sealed record NewSession(Guid Id, Guid AccountId, string Token);

/// <summary>The rules for display names, party names and names of documents (accounts-v1.md, "Names").</summary>
public static class AccountNames
{
    public const int MaxLength = 60;

    /// <summary>
    /// The trimmed name, or null when it has not 1 to <paramref name="maxLength"/> characters or has one that no name may
    /// have. With those it could look like another name, for example in an invitation.
    /// </summary>
    public static string? Normalize(string? name, int maxLength = MaxLength) =>
        name?.Trim() is { Length: >= 1 } trimmed && trimmed.Length <= maxLength && !trimmed.Any(c => BreaksLine(c) || TurnsDirection(c))
            ? trimmed
            : null;

    /// <summary>
    /// The first display name of someone a provider calls <paramref name="name"/>: without the characters no name may have,
    /// cut to length, and a stand-in when there is none or when it is an e-mail address, which some providers use as a name
    /// and we do not keep.
    /// </summary>
    public static string FromProvider(string? name)
    {
        var trimmed = string.Concat((name ?? "").Where(c => !TurnsDirection(c)).Select(c => BreaksLine(c) ? ' ' : c)).Trim();
        if (trimmed.Length > MaxLength)
        {
            // Not through the middle of a character made of two code units.
            trimmed = trimmed[..(char.IsHighSurrogate(trimmed[MaxLength - 1]) ? MaxLength - 1 : MaxLength)].TrimEnd();
        }

        return trimmed.Length == 0 || trimmed.Contains('@') ? "New member" : trimmed;
    }

    /// <summary>Line breaks, tabs and all other control characters, and Unicode's own line and paragraph separators.</summary>
    private static bool BreaksLine(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';

    /// <summary>Unicode's <c>Bidi_Control</c>: marks, embeddings, overrides and isolates. Hebrew and Arabic need none of them.</summary>
    private static bool TurnsDirection(char c) =>
        c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
