// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json.Serialization;
using Fluxion.Code.Tooling.Contracts;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>What there is to know of a project under one framework, as its build says it.</summary>
/// <param name="Outputs">The files it makes, any of which another project may name.</param>
/// <param name="References">The outputs of the projects it refers to.</param>
/// <param name="Arguments">How the compiler is called for it.</param>
/// <param name="Frameworks">The shared frameworks it runs on.</param>
/// <param name="Projects">The projects it refers to itself, and not through others.</param>
/// <param name="Files">Its files that are not compiled, and those of the compiled ones that are shown elsewhere than they are.</param>
public sealed record ProjectDescription(string Path, string Name, string Framework, string Kind, string[] Outputs, string[] References, string[] Arguments,
    PackageInfo[] Packages, string[] Frameworks, string[] Projects, ProjectFile[] Files)
{
    public bool IsTest { get; init; }
    /// <summary>The file that a restore leaves behind, whether it is there or not.</summary>
    public string? Assets { get; init; }
    public string Namespace { get; init; } = string.Empty;
    /// <summary>The file that the versions of its packages are kept in, or null where it says them itself.</summary>
    public string? CentralVersions { get; init; }

    [JsonIgnore]
    public (string, string) Key => (Path.ToUpperInvariant(), Framework.ToUpperInvariant());

    [JsonIgnore]
    public bool IsRunnable => Kind is "Exe" or "WinExe";

    /// <summary>Whether it is compiled the same way. What it is only shown by may differ.</summary>
    public bool IsCompiledAs(ProjectDescription other) => Key == other.Key && Name == other.Name && Kind == other.Kind &&
        Outputs.SequenceEqual(other.Outputs) && References.SequenceEqual(other.References) && Arguments.SequenceEqual(other.Arguments);

    public bool IsSameAs(ProjectDescription other) => IsCompiledAs(other) && IsTest == other.IsTest && Assets == other.Assets && Namespace == other.Namespace && CentralVersions == other.CentralVersions &&
        Packages.SequenceEqual(other.Packages) && Frameworks.SequenceEqual(other.Frameworks) && Projects.SequenceEqual(other.Projects) && Files.SequenceEqual(other.Files);
}

[JsonSerializable(typeof(ProjectDescription[]))]
internal sealed partial class ProjectJson : JsonSerializerContext;
