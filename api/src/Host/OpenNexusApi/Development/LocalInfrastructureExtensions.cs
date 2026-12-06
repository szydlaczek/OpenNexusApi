using System.ComponentModel;
using System.Diagnostics;

namespace OpenNexusApi.Development;

internal static class LocalInfrastructureExtensions
{
    public static async Task StartLocalInfrastructureAsync(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue<bool>("LocalInfrastructure:Enabled"))
        {
            return;
        }

        if (!builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException("LocalInfrastructure can only be enabled in Development.");
        }

        var directory = new DirectoryInfo(builder.Environment.ContentRootPath);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenNexusApi.slnx")))
        {
            directory = directory.Parent;
        }

        var composeFile = directory is null ? null : Path.Combine(directory.FullName, "compose.yaml");
        if (composeFile is null || !File.Exists(composeFile))
        {
            throw new InvalidOperationException("Cannot find api/compose.yaml for local infrastructure.");
        }

        Console.WriteLine("[OpenNexus] Preparing Docker infrastructure...");
        await EnsureDockerReadyAsync();
        var result = await RunDockerAsync(
            ["compose", "--file", composeFile, "up", "--detach", "--wait", "--wait-timeout", "180",
                "postgres", "redis", "rabbitmq"], TimeSpan.FromMinutes(10));

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Docker Compose could not start local dependencies:\n{result.Output}");
        }

        Console.WriteLine(result.Output);
        Console.WriteLine("[OpenNexus] PostgreSQL, Redis and RabbitMQ are ready. Starting API...");
    }

    private static async Task EnsureDockerReadyAsync()
    {
        var result = await RunDockerAsync(["info", "--format", "{{.ServerVersion}}"], TimeSpan.FromSeconds(10));
        if (result.ExitCode == 0)
        {
            return;
        }

        var desktopPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "Docker Desktop.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(desktopPath))
        {
            throw new InvalidOperationException($"Start Docker with Linux containers and retry:\n{result.Output}");
        }

        Console.WriteLine("[OpenNexus] Starting Docker Desktop; waiting for the engine...");
        using var desktop = Process.Start(new ProcessStartInfo(desktopPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });

        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromMinutes(3))
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            result = await RunDockerAsync(["info", "--format", "{{.ServerVersion}}"], TimeSpan.FromSeconds(10));
            if (result.ExitCode == 0)
            {
                return;
            }
        }

        throw new InvalidOperationException($"Docker did not become ready within 3 minutes:\n{result.Output}");
    }

    private static async Task<CommandResult> RunDockerAsync(string[] arguments, TimeSpan timeout)
    {
        var startInfo = new ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException("Docker CLI is unavailable. Install Docker Desktop and restart Visual Studio.", exception);
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Docker command exceeded its timeout of {timeout.TotalSeconds:0} seconds.");
        }

        return new CommandResult(process.ExitCode, $"{await output}\n{await error}".Trim());
    }

    private sealed record CommandResult(int ExitCode, string Output);
}
