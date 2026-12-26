using System.Diagnostics;

namespace Checkme.Gateway.Tests;

/// <summary>
/// The real Checkme.API as a process of its own, on a free loopback port and a throw-away database. It runs from
/// its own output folder, which the build of this project brings up to date.
/// </summary>
public sealed class CheckmeApiProcess : IDisposable
{
    private readonly DirectoryInfo _folder;
    private readonly Process _process;

    private CheckmeApiProcess(DirectoryInfo folder, Process process, string address)
    {
        _folder = folder;
        _process = process;
        Address = address;
        Client = new HttpClient { BaseAddress = new Uri(address) };
    }

    public string Address { get; }

    /// <summary>Straight to the API, past the gateway.</summary>
    public HttpClient Client { get; }

    public static async Task<CheckmeApiProcess> StartAsync()
    {
        // <repo>/Checkme.Gateway.Tests/bin/<configuration>/<framework>/
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var repository = output.Parent!.Parent!.Parent!.Parent!.FullName;
        var assembly = Path.Combine(repository, "Checkme.API", "bin", output.Parent.Name, output.Name, "Checkme.API.dll");
        Assert.True(File.Exists(assembly), $"{assembly} is missing: build the solution first.");

        var folder = Directory.CreateTempSubdirectory("checkme-api-");
        var start = new ProcessStartInfo("dotnet", [assembly]) { WorkingDirectory = folder.FullName, RedirectStandardOutput = true };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["ConnectionStrings__Checkme"] = $"Data Source={Path.Combine(folder.FullName, "checkme.db")}";
        start.Environment["RateLimiting__PermitLimit"] = "100000";
        start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        start.Environment["Logging__Console__FormatterName"] = "simple";

        var process = Process.Start(start)!;
        var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new List<string>();
        process.OutputDataReceived += (_, line) =>
        {
            const string Marker = "Now listening on: ";
            if (line.Data is null)
            {
                listening.TrySetException(new InvalidOperationException("Checkme.API stopped:\n" + string.Join('\n', log)));
            }
            else if (line.Data.IndexOf(Marker, StringComparison.Ordinal) is >= 0 and var at)
            {
                listening.TrySetResult(line.Data[(at + Marker.Length)..].Trim());
            }
            else if (!listening.Task.IsCompleted)
            {
                log.Add(line.Data);
            }
        };
        process.BeginOutputReadLine();
        try
        {
            return new CheckmeApiProcess(folder, process, await listening.Task.WaitAsync(TimeSpan.FromSeconds(60)));
        }
        catch
        {
            Stop(process, folder);
            throw;
        }
    }

    public void Dispose()
    {
        Client.Dispose();
        Stop(_process, _folder);
    }

    private static void Stop(Process process, DirectoryInfo folder)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }

        process.Dispose();
        folder.Delete(recursive: true);
    }
}
