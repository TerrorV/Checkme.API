using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Checkme.API.Tests;

/// <summary>Runs the API in memory against a throw-away SQLite file.</summary>
public sealed class CheckmeApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"checkme-test-{Guid.NewGuid():N}.db");

    /// <summary>Where the pictures are; made with the first one.</summary>
    public string PictureFolder => Path.ChangeExtension(_dbPath, null) + "-pictures";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Checkme", $"Data Source={_dbPath};Pooling=False");

        // Every in-memory request comes from the same (missing) client IP; only ProtectionTests test the limit.
        builder.UseSetting("RateLimiting:PermitLimit", "100000");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }

        if (disposing && Directory.Exists(PictureFolder))
        {
            Directory.Delete(PictureFolder, recursive: true);
        }
    }
}
