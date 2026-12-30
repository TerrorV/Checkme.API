using System.Text.Json;
using System.Text.Json.Serialization;
using Checkme.API;
using Checkme.DAL.Sqlite;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();

// api-v2.md: JSON, camelCase, enums as camelCase strings ("setState", "pcs"); absent optional fields are omitted.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    // Numbers are JSON numbers: "5" is not accepted for 5 (the web default would), so openapi-v2.json types them as numbers.
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
});

// A body or query value that cannot be bound is a 400 problem document in every environment,
// not an exception (which the Development exception page would turn into an HTML page).
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
// D15: the product name shown by the OpenAPI title, /health and the startup log (Branding:ProductName).
builder.Services.AddCheckmeBranding(builder.Configuration);
builder.Services.AddCheckmeOpenApi(); // /openapi/v2.json, committed as docs/openapi-v2.json
builder.Services.AddCheckmeSqlite(sp =>
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Checkme")
    ?? throw new InvalidOperationException("Connection string 'Checkme' is not configured."));
// api-v2.md rule 9: the change log keeps the last ChangeLog:MaxChangesPerList changes per list (default 1,000).
builder.Services.Configure<ChangeLogOptions>(builder.Configuration.GetSection(ChangeLogOptions.Section));
// api-v2.md rule 13: what the pictures of one list may take together (default 50 MB). They are files beside the database.
builder.Services.Configure<PictureOptions>(builder.Configuration.GetSection(PictureOptions.Section));
builder.Services.AddSingleton<ListEventNotifier>();
builder.Services.Configure<EventStreamOptions>(builder.Configuration.GetSection(EventStreamOptions.Section));
// api-v2.md, "Internal calls": for the gateway only, with a key.
builder.Services.Configure<InternalAccessOptions>(builder.Configuration.GetSection(InternalAccessOptions.Section));
builder.Services.AddCheckmeProtection(builder.Configuration);
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

var app = builder.Build();

// D5: the schema is created or upgraded before the first request.
await app.Services.MigrateCheckmeDatabaseAsync();
// api-v2.md rule 12, for lists nobody writes to any more.
await app.Services.DeleteExpiredPicturesAsync();

// Behind the local stack's gateway (CM-051): the client IP from X-Forwarded-For, trusted from loopback only.
app.UseCheckmeForwardedHeaders(app.Configuration);

// One structured log entry per request, without list IDs or contents (RequestLogging.cs).
app.UseCheckmeRequestLogging();

// Unhandled exceptions and bare error status codes become RFC 7807 problem documents.
app.UseExceptionHandler();
app.UseStatusCodePages();

// CORS from configuration, body cap 256 KB, rate limit per client IP (api-v2.md rule 10).
app.UseCheckmeProtection();

app.MapOpenApi(); // /openapi/v2.json
app.MapHealthChecks("/health", Branding.HealthOutput());
app.MapListEndpoints();
app.MapPictureEndpoints();
app.MapStoreEndpoints();
app.MapInternalEndpoints();

app.LogCheckmeBanner();

await app.RunAsync();

// Exposes the entry point to WebApplicationFactory in Checkme.API.Tests.
public partial class Program;
