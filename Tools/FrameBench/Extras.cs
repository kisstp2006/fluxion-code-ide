// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.Workbench.Configuration;

/// <summary>What of all that helps to read the code is shown while frames are measured.</summary>
internal enum Extras { None, Usual, All }

internal static class ExtrasSettings
{
    private static readonly string[] Switches = ["editor.fileRuler", "editor.bracketColors", "editor.bracketLine", "editor.colors", "editor.codeMap", "editor.readerMode"];

    public static void Set(this Extras extras, Settings settings)
    {
        if (extras == Extras.Usual) return;
        var isOn = extras == Extras.All;
        foreach (var id in Switches) settings.Set(id, isOn);
        settings.Set("editor.wordWrap", isOn ? "window" : "never");
        settings.Set("editor.whitespace", isOn ? "always" : "never");
        settings.Set("editor.rulers", isOn ? "80, 120" : string.Empty);
        settings.Set("editor.headerLines", isOn ? 4 : 0);
    }
}

internal static class Code
{
    private const int LinesPerMethod = 8;

    /// <summary>A class as long as the text, with colours in it, long lines, and brackets in brackets.</summary>
    public static string WithBlocks(int lines)
    {
        var text = new StringBuilder("namespace Long\n{\n    class Code\n    {\n");
        for (var line = 4; line < lines - 2; line += LinesPerMethod)
            text.Append($$"""
                        int Method{{line}}(int[] values)
                        {
                            foreach (var value in values)
                            {
                                var color = Pick("#33{{line % 100:00}}99", new[] { (value + {{line}}), values[(int)(value % 4)] }); // {{string.Concat(Enumerable.Repeat("words ", line % 5 * 12))}}
                            }

                            return values[{{line}}];
                        }

                """.ReplaceLineEndings("\n"));
        return text.Append("    }\n}\n").ToString();
    }
}
