// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>Keeps what targets looked like, so that opening one again does not wait for MSBuild.</summary>
/// <param name="folder">Where to keep it, or null to keep nothing.</param>
internal sealed class ProjectMemory(string? folder)
{
    public ProjectDescription[]? Recall(string target, string configuration)
    {
        if (folder is null) return null;
        try
        {
            var path = PathOf(target, configuration);
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllBytes(path), ProjectJson.Default.ProjectDescriptionArray) : null;
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or JsonException)
        {
            // It is only a shortcut: the target is evaluated instead.
            return null;
        }
    }

    public void Keep(string target, string configuration, ProjectDescription[] projects)
    {
        if (folder is null) return;
        try
        {
            Directory.CreateDirectory(folder);
            var path = PathOf(target, configuration);
            // Written beside its place and moved there, so that nobody reads half of it.
            var part = $"{path}.{Environment.ProcessId}.part";
            File.WriteAllBytes(part, JsonSerializer.SerializeToUtf8Bytes(projects, ProjectJson.Default.ProjectDescriptionArray));
            File.Move(part, path, overwrite: true);
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(failed.Message);
        }
    }

    private string PathOf(string target, string configuration) => Path.Combine(folder!,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{target.ToUpperInvariant()}|{configuration}")))[..32] + ".json");
}
