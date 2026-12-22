// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Tooling.Client;

public static class ProjectTarget
{
    public static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".csproj" or ".sln" or ".slnx";
}
