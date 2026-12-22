// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;

namespace Fluxion.Code.Tooling.Client;

public sealed record DotnetToolchain(string Executable, string Version, string SdkDirectory, string WorkspaceDirectory)
{
    /// <summary>The program that runs .NET's own.</summary>
    public static string HostExecutable => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path ? path : "dotnet";

    public static async Task<DotnetToolchain> ResolveAsync(string workingDirectory, CancellationToken token)
    {
        var executable = HostExecutable;
        var start = CreateProcess(executable, workingDirectory, ["--info"]);
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        using var process = Process.Start(start) ?? throw new IOException("Could not start dotnet.");
        using var cancellation = token.Register(() => Stop(process));
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        var info = await output.ConfigureAwait(false);
        var errors = await error.ConfigureAwait(false);
        var basePath = info.Split('\n').Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("Base Path:", StringComparison.Ordinal));
        if (process.ExitCode != 0 || basePath is null)
            throw new InvalidOperationException($"No compatible .NET SDK was found for {workingDirectory}. {errors.Trim()}");

        var sdkDirectory = Path.TrimEndingDirectorySeparator(basePath["Base Path:".Length..].Trim());
        if (!File.Exists(Path.Combine(sdkDirectory, "MSBuild.dll")))
            throw new DirectoryNotFoundException($"MSBuild is missing from SDK {sdkDirectory}.");
        return new DotnetToolchain(executable, Path.GetFileName(sdkDirectory), sdkDirectory, workingDirectory);
    }

    internal static ProcessStartInfo CreateProcess(string executable, string directory, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    /// <summary>Reads what a process says, line by line until it is told to stop. It has a thread of its own: waiting would hold one that all background work shares.</summary>
    internal static Task ReadLines(StreamReader from, Func<string, bool> take) => Task.Factory.StartNew(() =>
    {
        while (from.ReadLine() is { } line && take(line)) { }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Has a process and all it starts take only the time nobody else wants.</summary>
    internal static void RunBehind(Process process)
    {
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    internal static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
