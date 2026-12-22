// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Tooling.Contracts;

/// <summary>A configuration in one text, as solutions write it: its name, and after a bar its platform where that is another than the usual one.</summary>
public static class SolutionConfiguration
{
    public const string UsualPlatform = "Any CPU";
    private const char Between = '|';

    public static string Of(string name, string? platform) => platform is null ? name : $"{name}{Between}{platform}";

    public static string NameOf(string configuration) => configuration.Split(Between)[0];

    /// <summary>The platform as MSBuild wants it: a project writes "Any CPU" as one word.</summary>
    public static string? PlatformOf(string configuration, bool isProject) =>
        configuration.Split(Between, 2) is [_, var platform] ? isProject ? platform.Replace(" ", string.Empty, StringComparison.Ordinal) : platform : null;
}
