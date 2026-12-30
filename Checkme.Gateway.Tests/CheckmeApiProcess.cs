using System.Text;

namespace Checkme.Gateway.Tests;

/// <summary>The real Checkme.API. It runs from its own output folder, which the build of this project brings up to date.</summary>
public sealed class CheckmeApiProcess : ServiceProcess
{
    public const string ApiKey = "test-key-of-checkme-api";

    private CheckmeApiProcess(Started started)
        : base(started)
    {
    }

    public static async Task<CheckmeApiProcess> StartAsync()
    {
        // <repo>/Checkme.Gateway.Tests/bin/<configuration>/<framework>/
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var repository = output.Parent!.Parent!.Parent!.Parent!.FullName;
        var assembly = Path.Combine(repository, "Checkme.API", "bin", output.Parent.Name, output.Name, "Checkme.API.dll");
        Assert.True(File.Exists(assembly), $"{assembly} is missing: build the solution first.");
        return new CheckmeApiProcess(await StartAsync(assembly, new()
        {
            ["ConnectionStrings__Checkme"] = "Data Source=checkme.db", // in the process's own folder
            ["RateLimiting__PermitLimit"] = "100000",
            ["Access__ApiKey"] = ApiKey,
        }));
    }

    /// <summary>Everything in the database and its log, as anyone with the disk could read it.</summary>
    public string DatabaseText() => string.Concat(Folder.GetFiles("checkme.db*").Select(file =>
    {
        using var reader = new StreamReader(file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        return reader.ReadToEnd();
    }));

    public int PictureCount() => Directory.Exists(PictureFolder) ? Directory.GetFiles(PictureFolder).Length : 0;

    private string PictureFolder => Path.Combine(Folder.FullName, "checkme-pictures");
}
