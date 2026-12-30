// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;

namespace Fluxion.Code.Tooling.Client;

/// <summary>The ways a project can be started: arguments and environment, each under a name in a file of its own.</summary>
public static class LaunchProfiles
{
    public const string FileName = "launchSettings.json";
    private const string Folder = "Properties";

    /// <summary>The names of those that start the project itself, in the order of the file. The first is the usual one.</summary>
    /// <returns>None where the project has no such file, or one that cannot be read.</returns>
    public static string[] NamesOf(string project)
    {
        var path = Path.Combine(Path.GetDirectoryName(project)!, Folder, FileName);
        try
        {
            if (!File.Exists(path)) return [];
            using var stream = File.OpenRead(path);
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("profiles", out var profiles) && profiles.ValueKind == JsonValueKind.Object
                ? [.. profiles.EnumerateObject().Where(static profile => StartsProject(profile.Value)).Select(static profile => profile.Name)] : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static bool StartsProject(JsonElement profile) =>
        profile.ValueKind == JsonValueKind.Object && profile.TryGetProperty("commandName", out var command) && command.ValueKind == JsonValueKind.String && command.ValueEquals("Project");
}
