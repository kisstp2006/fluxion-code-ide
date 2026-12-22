// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Tooling.Client;

public static class ProjectTarget
{
    public static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".csproj" or ".sln" or ".slnx";

    /// <summary>Whether a file says what a project is made of, by itself or with others.</summary>
    public static bool IsPartOfOne(string path) => IsSupported(path) ||
        Path.GetExtension(path).ToLowerInvariant() is ".props" or ".targets" or ".editorconfig" or ".globalconfig" ||
        Path.GetFileName(path).Equals("global.json", StringComparison.OrdinalIgnoreCase);
}
