// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.EditorCore.Documents;

/// <summary>How a file is written, as far as its .editorconfig or its text tells.</summary>
/// <param name="LongestLine">How many columns a line should have at most.</param>
public readonly record struct FileStyle(FileIndentation Indentation, int? LongestLine)
{
    public static FileStyle Read(string path, string text)
    {
        var properties = EditorConfig.Read(path);
        return new FileStyle(FileIndentation.Of(properties).Or(FileIndentation.Detect(text)), EditorConfig.LongestLine(properties));
    }
}
