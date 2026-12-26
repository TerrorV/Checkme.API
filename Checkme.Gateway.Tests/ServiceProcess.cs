using System.Diagnostics;

namespace Checkme.Gateway.Tests;

/// <summary>A real service as a process of its own, on a free loopback port and with a throw-away folder for its data.</summary>
public abstract class ServiceProcess : IDisposable
{
    private readonly Process _process;

    private protected ServiceProcess(Started started)
    {
        Folder = started.Folder;
        _process = started.Process;
        Address = started.Address;
        Client = new HttpClient { BaseAddress = new Uri(started.Address) };
    }

    public string Address { get; }

    /// <summary>Straight to the service, past the gateway.</summary>
    public HttpClient Client { get; }

    protected DirectoryInfo Folder { get; }

    public void Dispose()
    {
        Client.Dispose();
        Stop(_process, Folder);
        GC.SuppressFinalize(this);
    }

    /// <summary>Starts <paramref name="assembly"/> in a new folder and waits until it listens.</summary>
    private protected static async Task<Started> StartAsync(string assembly, Dictionary<string, string> environment)
    {
        var name = Path.GetFileNameWithoutExtension(assembly);
        var folder = Directory.CreateTempSubdirectory("checkme-service-");
        var start = new ProcessStartInfo("dotnet", [assembly]) { WorkingDirectory = folder.FullName, RedirectStandardOutput = true };
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        start.Environment["Logging__Console__FormatterName"] = "simple";
        foreach (var (key, value) in environment)
        {
            start.Environment[key] = value;
        }

        var process = Process.Start(start)!;
        var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new List<string>();
        process.OutputDataReceived += (_, line) =>
        {
            const string Marker = "Now listening on: ";
            if (line.Data is null)
            {
                listening.TrySetException(new InvalidOperationException($"{name} stopped:\n" + string.Join('\n', log)));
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
            return new Started(folder, process, await listening.Task.WaitAsync(TimeSpan.FromSeconds(60)));
        }
        catch
        {
            Stop(process, folder);
            throw;
        }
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

    private protected sealed record Started(DirectoryInfo Folder, Process Process, string Address);
}
