using Checkme.Accounts;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Model;

namespace Checkme.Gateway.Accounts;

/// <summary>
/// Forwards <c>/parties/{p}/inventory/**</c> to InventoryService for everyone in the party (accounts-v1.md,
/// "Forwarded calls"). InventoryService believes whoever has its key, so the party, its plan, the member and the role
/// are the ones found here, and the path is written anew from the segments read here.
/// </summary>
internal static class InventoryGate
{
    /// <summary>InventoryService's cluster in the <c>ReverseProxy</c> section.</summary>
    public const string Cluster = "inventory";

    public const string KeyHeader = "X-Api-Key";
    private const string PartyHeader = "X-Party-Id";
    private const string MemberHeader = "X-Member-Id";
    private const string RoleHeader = "X-Member-Role";
    private const string PlanHeader = "X-Party-Plan";

    /// <summary>The only way to InventoryService with accounts on.</summary>
    public static readonly RouteConfig Route = new()
    {
        RouteId = "party-inventory",
        ClusterId = Cluster,
        Match = new RouteMatch { Path = "/parties/{partyId}/inventory/{**rest}" },
    };

    /// <summary>Goes after the session is known and before the call is forwarded.</summary>
    public static async Task Middleware(HttpContext context, RequestDelegate next)
    {
        // From every call, wherever it goes: only the gateway may say these things.
        var headers = context.Request.Headers;
        headers.Remove(KeyHeader);
        headers.Remove(PartyHeader);
        headers.Remove(MemberHeader);
        headers.Remove(RoleHeader);
        headers.Remove(PlanHeader);

        // By the route chosen and not by the path, so that no spelling and no other configured route gets past this.
        var route = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config;
        if (!Cluster.Equals(route?.ClusterId, StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        if (route.RouteId != Route.RouteId || Read(context.Request.Path.Value ?? "") is not { } call)
        {
            await RefuseAsync(context, AccountProblems.NotFound());
            return;
        }

        var calls = context.RequestServices.GetRequiredService<PartyCalls>();
        calls.Begin(call.PartyId);
        try
        {
            if (await RefuseCallerAsync(context, call.PartyId) is { } refusal)
            {
                await RefuseAsync(context, refusal);
                return;
            }

            context.Request.Path = call.Path;
            await next(context);
        }
        finally
        {
            calls.End(call.PartyId);
        }
    }

    /// <summary>Null when the caller may use the party's inventory; the headers that say so are set then.</summary>
    private static async Task<IResult?> RefuseCallerAsync(HttpContext context, Guid partyId)
    {
        if (context.Features.Get<Session>() is not { } session)
        {
            return AccountProblems.SignedOut();
        }

        if (!DocumentGate.IsRead(context.Request.Method) && !AccountEndpoints.IsFromApp(context))
        {
            return AccountProblems.BadOrigin();
        }

        var parties = context.RequestServices.GetRequiredService<PartyStore>();
        if (await parties.FindMembershipAsync(session.AccountId, partyId, context.RequestAborted) is not { } membership)
        {
            return AccountProblems.NotFound();
        }

        var settings = context.RequestServices.GetRequiredService<AccountsSettings>();
        if (membership.Role == PartyRole.Staff && !settings.StaffInventory)
        {
            return AccountProblems.OwnerOrMemberOnly();
        }

        var headers = context.Request.Headers;
        headers[KeyHeader] = settings.InventoryApiKey;
        headers[PartyHeader] = partyId.ToString();
        headers[MemberHeader] = session.AccountId.ToString();
        headers[RoleHeader] = RoleNames.Of(membership.Role);
        headers[PlanHeader] = await PlanToSendAsync(context, partyId, membership.Plan);
        return null;
    }

    /// <summary>Free photos are counted per owner, which no service behind the gateway can do ("Limits").</summary>
    private static async Task<string> PlanToSendAsync(HttpContext context, Guid partyId, PartyPlan plan)
    {
        if (plan != PartyPlan.Free)
        {
            return PlanNames.Of(plan);
        }

        // A photo comes with a changing call.
        var settle = !DocumentGate.IsRead(context.Request.Method);
        return await context.RequestServices.GetRequiredService<FreePhotoStore>().HasPhotosAsync(partyId, settle, context.RequestAborted)
            ? PlanNames.Of(plan)
            : PlanNames.NoFreePhotos;
    }

    /// <summary>
    /// The party and the path at InventoryService; null for a path of another shape and for <c>/api/internal</c>, which
    /// is the gateway's own.
    /// </summary>
    private static (Guid PartyId, string Path)? Read(string path)
    {
        // InventoryService's routes take one slash at the end.
        var segments = (path.EndsWith('/') ? path[..^1] : path).Split('/');
        return segments is ["", _, var party, _, var api, var area, .. var rest]
            && Guid.TryParse(party, out var partyId)
            && api.Equals("api", StringComparison.OrdinalIgnoreCase)
            && !area.Equals("internal", StringComparison.OrdinalIgnoreCase)
            && IsPlain(area) && rest.All(IsPlain)
                ? (partyId, string.Join('/', ["/api", area, .. rest]))
                : null;
    }

    /// <summary>What ids, barcodes and names of engines are made of: nothing that anyone could read as a slash or a step upwards.</summary>
    private static bool IsPlain(string segment) =>
        segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && segment.Trim('.').Length > 0;

    private static Task RefuseAsync(HttpContext context, IResult refusal)
    {
        context.Response.Headers.CacheControl = "no-store";
        return refusal.ExecuteAsync(context);
    }
}
