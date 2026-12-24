// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Diagnostics;
using Fluxion.Code.EditorCore.Markdown;
using static Fluxion.Code.EditorCore.Tests.Expect;

namespace Fluxion.Code.EditorCore.Tests;

/// <summary>What a Markdown text comes to, told in short: a block a line, with signs around what looks different.</summary>
internal static class MarkdownTests
{
    public static void Blocks()
    {
        Check("# One\n\nTwo\nthree  \nfour\\\nfive\n\nSix\n===\nSeven\n---\n## Eight ##\n#Nine",
            "1 H1:One", "3 P:Two three⏎four⏎five", "8 H1:Six", "10 H2:Seven", "12 H2:Eight", "13 P:#Nine");
        Check("a\n\n***\n- - -\n\n    code\n\n      more\n\nb", "1 P:a", "3 -", "4 -", "6 C():code⏎⏎  more", "10 P:b");
        Check("```cs\nint a;\n\n# no\n```\n~~~~ json x\n```\n~~~\n~~~~\n```\nopen", "2 C(cs):int a;⏎⏎# no", "7 C(json):```⏎~~~", "11 C():open");
        Check("---\ntitle: x\n---\n# A", "4 H1:A");
        Check("<!-- not\n\nshown -->\n<p align=\"center\">\n  <b>Bold</b> &amp; plain<br>next\n</p>\n\n<div>\n</div>", "4 P:Bold & plain⏎next");
        Check(string.Empty);
    }

    public static void Lists()
    {
        Check("- one\n- two\n  more\n\n  own\n  - in\n    1. deep\n- [ ] open\n- [x] done\n\nout",
            "1 .• P:one", "2 .• P:two more", "5 . P:own", "6 ..• P:in", "7 ...1. P:deep", "8 .☐ P:open", "9 .☑ P:done", "11 P:out");
        Check("3) three\n4) four\nlazy\n\n   ```\n   code\n   ```\n+ plus\n-\n- after", "1 .3) P:three", "2 .4) P:four lazy", "6 . C():code", "8 .• P:plus", "9 .• P:", "10 .• P:after");
        // A number in a text starts no list, but for the first.
        Check("In\n1999. it was", "1 P:In 1999. it was");
        Check("In\n1. it was", "1 P:In", "2 .1. P:it was");
        Check("> a\n> b\nlazy\n>\n> - c\n> > d\n\n> e", "1 > P:a b lazy", "5 >.• P:c", "6 >> P:d", "8 > P:e");
    }

    public static void Tables()
    {
        Check("a | b\n--|:-:\n1 | `x\\|y`\n2\n\n| a |\n|---|\n| c \\| d | e |\nout", "1 TH:a|b", "3 TR:1|`x|y`", "4 TR:2|", "6 TH:a", "8 TR:c | d", "9 TR:out");
        Check("a | b\nc | d", "1 P:a | b c | d");
    }

    public static void Runs()
    {
        Check("**b** *i* ***x*** __b__ _i_ ~~s~~ `` a`b `` a*b*c a_b_c 2 * 3 * 4 **open", "1 P:*b* /i/ */x/* *b* /i/ ~s~ `a`b` a/b/c a_b_c 2 * 3 * 4 **open");
        Check("**b *i* `*c*` b**", "1 P:*b **/i/** **`*c*`** b*");
        Check("[a *b*](x.md \"t\") [c][r] [r] [none] [d](<a b>) <https://e.f/g> see https://h.i/j. \\*no\\* &lt;\n\n[r]: http://r.s 'title'",
            "1 P:[a ](x.md)[/b/](x.md) [c](http://r.s) [r](http://r.s) [none] [d](a b) [https://e.f/g](https://e.f/g) see [https://h.i/j](https://h.i/j). *no* <");
        Check("![logo](a.png)\n\nsee ![logo](a.png) [![badge](b.svg)](c)", "1 I(a.png):logo", "3 P:see logo [badge](c)");
    }

    /// <summary>A text made to be hard to read is still read at once.</summary>
    public static void Hostile()
    {
        var watch = Stopwatch.StartNew();
        foreach (var part in (string[])["*", "_a", "[", "![", "`", "``a`", "<", "&", "~~", "[a](", "> ", "- ", "| ", "\\", "**a "])
        {
            _ = MarkdownReader.Read(string.Concat(Enumerable.Repeat(part, 30_000)));
            _ = MarkdownReader.Read(string.Join('\n', Enumerable.Repeat(part, 30_000)));
            _ = MarkdownReader.Read(string.Join('\n', Enumerable.Range(0, 2_000).Select(depth => string.Concat(Enumerable.Repeat(' ', depth % 200)) + part)));
        }

        if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new InvalidOperationException($"It took {watch.Elapsed.TotalSeconds:0.0} s.");
    }

    private static void Check(string text, params string[] expected) =>
        Equal(string.Join('\n', expected), string.Join('\n', MarkdownReader.Read(text.Replace("\n", text.Contains("open") ? "\r\n" : "\n", StringComparison.Ordinal)).Select(Tell)));

    private static string Tell(MarkdownBlock block)
    {
        var place = $"{new string('>', block.Quotes)}{new string('.', block.Lists)}{block.IsDone switch { true => "☑", false => "☐", _ => block.Marker }}";
        var words = string.Join('|', block.Cells.Select(static cell => string.Concat(cell.Select(Tell)))).Replace("\n", "⏎", StringComparison.Ordinal);
        return $"{block.Line} {place}{(place.Length > 0 ? " " : "")}{block.Kind switch
        {
            MarkdownKind.Heading => $"H{block.Level}:{words}",
            MarkdownKind.Code => $"C({block.Source}):{words}",
            MarkdownKind.Picture => $"I({block.Source}):{words}",
            MarkdownKind.TableHead => $"TH:{words}",
            MarkdownKind.TableRow => $"TR:{words}",
            MarkdownKind.Rule => "-",
            _ => $"P:{words}",
        }}";
    }

    private static string Tell(MarkdownRun run)
    {
        var text = run.Text;
        if (run.Style.HasFlag(MarkdownStyle.Code)) text = $"`{text}`";
        if (run.Style.HasFlag(MarkdownStyle.Emphasis)) text = $"/{text}/";
        if (run.Style.HasFlag(MarkdownStyle.Strong)) text = $"*{text}*";
        if (run.Style.HasFlag(MarkdownStyle.Struck)) text = $"~{text}~";
        return run.Link is { } link ? $"[{text}]({link})" : text;
    }
}
