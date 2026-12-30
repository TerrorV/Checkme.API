using Checkme.Gateway;
using Checkme.Gateway.Accounts;

// CM-051 (PLAN.md D9): the local stack's single origin. The built Check-me client is served from
// Gateway:ClientRoot; the reverse proxy routes in the "ReverseProxy" section forward the APIs:
//   /api/v2/**, /health, /openapi/**  -> Checkme.API
//   /inventory/**                     -> InventoryService (the /inventory prefix is removed)
// With accounts on, /inventory is closed and /parties/{p}/inventory/** leads there instead (InventoryGate).
// The APIs listen on loopback only; the gateway is the one process bound to the network.
//
// CM-115: `Checkme.Gateway plans ...` is the operator's command for the plans of households and starts no server.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // appsettings*.json are read from the application folder, so the gateway starts from any directory.
    ContentRootPath = AppContext.BaseDirectory,
});

if (args is [PlanCommand.Name, .. var planArgs])
{
    return await PlanCommand.RunAsync(planArgs, builder.Configuration, Console.Out, Console.Error);
}

var proxy = builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

// CM-091 (PLAN.md D21): sign-in, households and their own database (docs/accounts-v1.md). Off by default; then
// nothing of it is registered or mapped.
var accounts = AccountsSettings.Read(builder.Configuration);
if (accounts is not null)
{
    builder.Services.AddAccounts(proxy, accounts);
}

var app = builder.Build();

var client = ClientFiles.Open(app.Configuration, app.Environment.ContentRootPath);

// CM-139: first of all who is calling, then what every answer says.
app.UseTrustedProxies();
app.UseSecurityHeaders(accounts?.PublicOrigin);

// Static files run before routing: the SPA fallback endpoint matches every path, and static files
// are not served once an endpoint has been selected.
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = client.Provider });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = client.Provider,
    OnPrepareResponse = ClientFiles.SetCacheHeaders,
});
app.UseRouting();

if (accounts is not null)
{
    await app.UseAccountsAsync(accounts);
    app.MapAccountEndpoints(accounts);
}

app.MapGet("/gateway/health", () => Results.Text("Healthy"));
app.MapReverseProxy();
app.MapFallback(client.Fallback);

await app.RunAsync();
return 0;

// Exposes the entry point to WebApplicationFactory in Checkme.Gateway.Tests.
public partial class Program;
