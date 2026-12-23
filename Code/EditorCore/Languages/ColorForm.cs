// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Languages;

/// <summary>A way a language writes a colour: read from its data file.</summary>
/// <remarks>The JSON reader keeps a default only where it can set the property later, so these are not init-only.</remarks>
public sealed record ColorForm
{
    /// <summary>What it starts with: hexadecimal digits come after a "#" or a "0x", and numbers after a bracket, until that is closed.</summary>
    public required string Start { get; init; }
    /// <summary>What has to be right before it, such as a quote.</summary>
    public string After { get; set; } = string.Empty;
    /// <summary>The order of red, green, blue and alpha, by their first letters. The alpha may be left out.</summary>
    public string Parts { get; set; } = "rgba";
    /// <summary>The number that is all of a part. Without one it is told by the numbers: 1, or 255 where whole ones are above 1.</summary>
    public double? Most { get; set; }
    /// <summary>What a number with a fraction ends with.</summary>
    public string Suffix { get; set; } = string.Empty;
    /// <summary>Words of which one has to be before it in its line, where numbers alone could be anything.</summary>
    public string[] Words { get; set; } = [];
}
