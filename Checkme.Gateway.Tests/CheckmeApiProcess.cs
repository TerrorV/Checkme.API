namespace Checkme.Gateway.Tests;

/// <summary>The real Checkme.API. It runs from its own output folder, which the build of this project brings up to date.</summary>
public sealed class CheckmeApiProcess : ServiceProcess
{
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
        }));
    }
}
