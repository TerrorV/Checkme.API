using Checkme.Gateway;

// CM-051 (PLAN.md D9): the local stack's single origin. The built Check-me client is served from
// Gateway:ClientRoot; the reverse proxy routes in the "ReverseProxy" section forward the APIs:
//   /api/v2/**, /health, /openapi/**  -> Checkme.API
//   /inventory/**                     -> InventoryService (the /inventory prefix is removed)
// The APIs listen on loopback only; the gateway is the one process bound to the network.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // appsettings*.json are read from the application folder, so the gateway starts from any directory.
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();

var client = ClientFiles.Open(app.Configuration, app.Environment.ContentRootPath);

// Static files run before routing: the SPA fallback endpoint matches every path, and static files
// are not served once an endpoint has been selected.
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = client.Provider });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = client.Provider,
    OnPrepareResponse = ClientFiles.SetCacheHeaders,
});
app.UseRouting();

app.MapGet("/gateway/health", () => Results.Text("Healthy"));
app.MapReverseProxy();
app.MapFallback(client.Fallback);

await app.RunAsync();

// Exposes the entry point to WebApplicationFactory in Checkme.Gateway.Tests.
public partial class Program;
