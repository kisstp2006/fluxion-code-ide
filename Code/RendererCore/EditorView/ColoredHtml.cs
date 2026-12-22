// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Text;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>A run of a text in a colour of its own. A list of them is in order and does not overlap.</summary>
public readonly record struct ColoredRun(int Start, int End, Color Color);

/// <summary>Pieces of a text with the colours they are shown in, for other programs.</summary>
public static class ColoredHtml
{
    private const string Fonts = "'Cascadia Mono',Consolas,monospace";

    public static string Write(EditorBuffer buffer, IReadOnlyList<(int Start, int End)> pieces, IReadOnlyList<ColoredRun> runs, Color text, Color ground, int fontSize)
    {
        var html = new StringBuilder($"<pre style=\"font-family:{Fonts};font-size:{fontSize}px;color:{Name(text)};background-color:{Name(ground)}\">");
        var next = 0;
        for (var index = 0; index < pieces.Count; index++)
        {
            if (index > 0) html.Append('\n');
            var (at, end) = pieces[index];
            while (at < end)
            {
                while (next < runs.Count && runs[next].End <= at) next++;
                var isPlain = next == runs.Count || runs[next].Start > at;
                var until = next == runs.Count ? end : Math.Min(end, isPlain ? runs[next].Start : runs[next].End);
                if (!isPlain) html.Append("<span style=\"color:").Append(Name(runs[next].Color)).Append("\">");
                for (; at < until; at++) Write(buffer[at]);
                if (!isPlain) html.Append("</span>");
            }
        }

        return html.Append("</pre>").ToString();

        void Write(char letter) => _ = letter switch
        {
            '&' => html.Append("&amp;"),
            '<' => html.Append("&lt;"),
            '>' => html.Append("&gt;"),
            _ => html.Append(letter),
        };
    }

    private static string Name(Color color) => $"#{Part(color.R):X2}{Part(color.G):X2}{Part(color.B):X2}";

    private static byte Part(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * byte.MaxValue);
}
