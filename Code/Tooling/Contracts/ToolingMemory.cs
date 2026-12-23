// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Fluxion.Code.Tooling.Contracts;

/// <summary>Keeps what solutions and projects looked like, so that opening one again does not wait for it to be read.</summary>
/// <param name="folder">Where to keep it, or null to keep nothing.</param>
public sealed class ToolingMemory(string? folder)
{
    /// <summary>Goes up with what is kept: what an earlier version wrote is then not read.</summary>
    private const int Format = 4;
    private const int NameLength = 32;
    /// <summary>The same thing may be read twice at once, and is then kept one after the other.</summary>
    private readonly Lock _keeping = new();

    public SolutionInfo? RecallSolution(string target) => Recall(target, nameof(SolutionInfo), ToolingJson.Default.SolutionInfo);

    public void KeepSolution(string target, SolutionInfo solution) => Keep(target, nameof(SolutionInfo), solution, ToolingJson.Default.SolutionInfo);

    /// <param name="what">What is kept of the target: it may have several things kept of it.</param>
    public T? Recall<T>(string target, string what, JsonTypeInfo<T> type) where T : class
    {
        if (folder is null) return null;
        try
        {
            var path = PathOf(target, what);
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllBytes(path), type) : null;
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or JsonException)
        {
            // It is only a shortcut: the target is read instead.
            return null;
        }
    }

    public void Keep<T>(string target, string what, T value, JsonTypeInfo<T> type) where T : class
    {
        if (folder is null) return;
        try
        {
            Directory.CreateDirectory(folder);
            var path = PathOf(target, what);
            // Written beside its place and moved there, so that nobody reads half of it.
            var part = $"{path}.{Environment.ProcessId}.part";
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, type);
            lock (_keeping)
            {
                File.WriteAllBytes(part, bytes);
                File.Move(part, path, overwrite: true);
            }
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(failed.Message);
        }
    }

    private string PathOf(string target, string what) => Path.Combine(folder!,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Format}|{target.ToUpperInvariant()}|{what}")))[..NameLength] + ".json");
}
