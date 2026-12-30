using System.Diagnostics;

namespace Checkme.Gateway.Tests;

/// <summary>
/// A test against the real InventoryService. Its repository is private and not part of this one: where it is not
/// checked out beside this one (CI), the test is reported as skipped.
/// </summary>
public sealed class InventoryServiceFactAttribute : FactAttribute
{
    public InventoryServiceFactAttribute()
    {
        if (!Directory.Exists(InventoryServiceProcess.Repository))
        {
            Skip = $"InventoryService is not checked out at {InventoryServiceProcess.Repository} (INVENTORY_DIR).";
        }
    }
}

/// <summary>
/// The real InventoryService with one database per party, reading lists from a Checkme.API every second. Built from
/// what is committed in its repository, in a folder of ours, so that work going on there is neither used nor disturbed.
/// </summary>
public sealed class InventoryServiceProcess : ServiceProcess
{
    public const string ApiKey = "test-key-of-the-inventory-service";

    /// <summary>As in <c>scripts/stack.sh</c>: <c>INVENTORY_DIR</c>, else the folder beside this repository.</summary>
    public static readonly string Repository = Environment.GetEnvironmentVariable("INVENTORY_DIR") is { Length: > 0 } configured
        ? configured
        : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../InventoryService"));

    /// <summary>One for the whole run: test classes run at the same time, and two builds would be in each other's way.</summary>
    private static readonly Lazy<Task<string>> Build = new(BuildAsync);

    private InventoryServiceProcess(Started started)
        : base(started)
    {
    }

    public static async Task<InventoryServiceProcess> StartAsync(string checkmeAddress) =>
        new(await StartAsync(await Build.Value, new()
        {
            ["Access__ApiKey"] = ApiKey,
            ["Parties__Folder"] = "parties", // in the process's own folder
            ["Checkme__BaseUrl"] = checkmeAddress,
            ["Intake__PollInterval"] = "00:00:01",
        }));

    public bool HasDatabase(string partyId) => File.Exists(Path.Combine(Folder.FullName, "parties", partyId + ".db"));

    /// <summary>The path of the built service. A commit is built once.</summary>
    private static async Task<string> BuildAsync()
    {
        var commit = (await RunAsync("git", "-C", Repository, "rev-parse", "HEAD")).Trim();
        var builds = Path.Combine(AppContext.BaseDirectory, "InventoryService");
        var build = Path.Combine(builds, commit);
        if (!Directory.Exists(build))
        {
            if (Directory.Exists(builds))
            {
                Directory.Delete(builds, recursive: true);
            }

            var work = Directory.CreateTempSubdirectory("checkme-inventory-");
            try
            {
                var (archive, source, output) = (Path.Combine(work.FullName, "source.tar"), Path.Combine(work.FullName, "source"), Path.Combine(builds, "unfinished"));
                await RunAsync("git", "-C", Repository, "archive", "--output", archive, commit);
                Directory.CreateDirectory(source);
                await RunAsync("tar", "-xf", archive, "-C", source);
                await RunAsync("dotnet", "build", Path.Combine(source, "InventoryService", "InventoryService.csproj"),
                    "--configuration", "Release", "--output", output, "--disable-build-servers", "--nologo", "--verbosity", "quiet");
                Directory.Move(output, build);
            }
            finally
            {
                work.Delete(recursive: true);
            }
        }

        return Path.Combine(build, "InventoryService.dll");
    }

    private static async Task<string> RunAsync(string command, params string[] arguments)
    {
        var start = new ProcessStartInfo(command, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };

        // The test runner's own MSBuild settings are not for this build.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var (output, errors) = (process.StandardOutput.ReadToEndAsync(timeout.Token), process.StandardError.ReadToEndAsync(timeout.Token));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(process.ExitCode == 0, $"{command} {string.Join(' ', arguments)} failed:\n{await output}\n{await errors}");
            return await output;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
