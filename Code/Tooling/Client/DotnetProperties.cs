// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;

namespace Fluxion.Code.Tooling.Client;

/// <summary>What the properties of a project come to, with all it takes from the SDK and from the files above it.</summary>
public static class DotnetProperties
{
    public static async Task<Dictionary<string, string>> ReadAsync(DotnetToolchain toolchain, string project, IReadOnlyCollection<string> names, CancellationToken stop)
    {
        // Asked for one alone, it says the bare value.
        var (code, output, errors) = await DotnetToolchain.RunAsync(toolchain.Executable, toolchain.WorkspaceDirectory,
            ["msbuild", project, "-nologo", $"-getProperty:{string.Join(',', names)}", "-getProperty:MSBuildProjectName"], stop).ConfigureAwait(false);
        if (code != 0) throw new InvalidOperationException((errors.Trim() is { Length: > 0 } said ? said : output.Trim()).ReplaceLineEndings(" "));
        using var json = JsonDocument.Parse(output);
        return json.RootElement.GetProperty("Properties").EnumerateObject().ToDictionary(static property => property.Name, static property => property.Value.GetString() ?? string.Empty, StringComparer.OrdinalIgnoreCase);
    }
}
