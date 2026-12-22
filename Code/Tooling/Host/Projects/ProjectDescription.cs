// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json.Serialization;

namespace Fluxion.Code.Tooling.Host.Projects;

/// <summary>What there is to know of a project under one framework, as its build says it.</summary>
/// <param name="Outputs">The files it makes, any of which another project may name.</param>
/// <param name="References">The outputs of the projects it refers to.</param>
/// <param name="Arguments">How the compiler is called for it.</param>
public sealed record ProjectDescription(string Path, string Name, string Framework, string Kind, string[] Outputs, string[] References, string[] Arguments)
{
    [JsonIgnore]
    public (string, string) Key => (Path.ToUpperInvariant(), Framework.ToUpperInvariant());

    [JsonIgnore]
    public bool IsRunnable => Kind is "Exe" or "WinExe";

    public bool IsSameAs(ProjectDescription other) => Key == other.Key && Name == other.Name && Kind == other.Kind &&
        Outputs.SequenceEqual(other.Outputs) && References.SequenceEqual(other.References) && Arguments.SequenceEqual(other.Arguments);
}

[JsonSerializable(typeof(ProjectDescription[]))]
internal sealed partial class ProjectJson : JsonSerializerContext;
