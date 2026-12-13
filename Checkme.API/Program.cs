using Checkme.API;
using Checkme.DAL.Sqlite;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi("v2");
builder.Services.AddCheckmeSqlite(sp =>
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Checkme")
    ?? throw new InvalidOperationException("Connection string 'Checkme' is not configured."));
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

var app = builder.Build();

// D5: the schema is created or upgraded before the first request.
await app.Services.MigrateCheckmeDatabaseAsync();

// Unhandled exceptions and bare error status codes become RFC 7807 problem documents.
app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapOpenApi(); // /openapi/v2.json
app.MapHealthChecks("/health");

await app.RunAsync();

// Exposes the entry point to WebApplicationFactory in Checkme.API.Tests.
public partial class Program;
