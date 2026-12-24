// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Shell;
using Fluxion.Platform;

/// <summary>Markdown as it is read, beside its text.</summary>
internal static class MarkdownTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a Markdown text is shown beside itself, and both scroll as one", desktop =>
        {
            var guide = desktop.WriteGuide(string.Concat(Enumerable.Range(1, 400).Select(static number => $"## Part {number}\n\nSome **strong** words, *slanted* ones and `code` of part {number}.\n\n```cs\nint part = {number};\n```\n\n")));
            desktop.Open(guide);
            desktop.Check(desktop.HasBox("crumbs:markdown.preview"), "A Markdown file has no button for it.");
            desktop.Run("markdown.preview");
            desktop.WaitFor(() => desktop.HasBox("markdown-row:0"), "The Markdown is not shown.");
            Meet("The text is not at its start.");
            desktop.Check(!desktop.HasBox("markdown-row:80"), "Rows are drawn that are not in view.");
            desktop.Check(desktop.BoxOf("source").X + desktop.BoxOf("source").Width <= desktop.BoxOf("markdown-view").X, "The Markdown covers its text.");

            desktop.TurnWheel("source", down: 60);
            Meet("The Markdown did not come along.");
            desktop.Check(desktop.MarkdownLine > 100, $"The Markdown is at line {desktop.MarkdownLine}.");
            var before = desktop.TopLine;
            desktop.TurnWheel("markdown-view", down: 20);
            desktop.WaitFor(() => desktop.TopLine > before + 5, "The text did not come along.");
            Meet("The text did not come as far.");
            desktop.Key(Key.End, Mods.Control);
            Meet("The caret's way was not followed.");

            desktop.Key(Key.Home, Mods.Control);
            Meet("The start was not shown again.");
            var rows = desktop.Markdown!.Rows.Length;
            foreach (var letter in "New words") desktop.Type(letter);
            desktop.Key(Key.Enter);
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.Markdown!.Rows.Length == rows + 1, "What is typed is not shown.");
            desktop.Run("markdown.preview");
            desktop.Settle();
            desktop.Check(!desktop.HasBox("markdown-view"), "It is still there.");

            void Meet(string error) => desktop.WaitFor(() =>
            {
                desktop.Settle();
                return desktop.MarkdownLine is { } line && Math.Abs(line - desktop.TopLine) < 1;
            }, $"{error} The text is at line {desktop.TopLine} and the Markdown at {desktop.MarkdownLine}.");
        }),
        ("a key in a long Markdown text does not wait for what is shown beside it", desktop =>
        {
            var guide = desktop.WriteGuide(string.Concat(Enumerable.Range(1, 5000).Select(static number => $"## Part {number}\n\nSome **strong** words, *slanted* ones and `code` of part {number}.\n\n")));
            desktop.Open(guide);
            desktop.Run("markdown.preview");
            desktop.WaitFor(() => desktop.HasBox("markdown-row:0"), "The Markdown is not shown.");
            desktop.Type('a');
            desktop.WaitFor(() => desktop.IsMarkdownNew, "The first letter is not shown.");
            desktop.Settle();
            var before = GC.GetAllocatedBytesForCurrentThread();
            desktop.Type('b');
            desktop.Draw();
            var taken = GC.GetAllocatedBytesForCurrentThread() - before;
            desktop.Check(taken < new FileInfo(guide).Length / 4, $"The key took {taken} bytes, so the text was copied for it.");
            desktop.WaitFor(() => desktop.IsMarkdownNew, "The second letter is not shown.");

            // Another tab is in front when the keys have rested.
            desktop.Type('c');
            desktop.Draw();
            desktop.Open(desktop.SecondPath);
            var left = System.Diagnostics.Stopwatch.StartNew();
            desktop.WaitFor(() => left.ElapsedMilliseconds > 400, "Time stands still.");
            desktop.Open(guide);
            desktop.WaitFor(() => desktop.IsMarkdownNew, "A letter is not shown that was typed before another tab came to the front.");
        }),
        ("a link in Markdown leads to a file or a heading of this computer", desktop =>
        {
            var guide = desktop.WriteGuide($"[file]({Path.GetFileName(desktop.SecondPath)}) [far](#far-away) [other](//nowhere/shared/a.cs)\n\n{string.Concat(Enumerable.Repeat("words\n\n", 200))}# Far away\n\nend\n");
            desktop.Open(guide);
            desktop.Run("markdown.preview");
            desktop.WaitFor(() => desktop.HasBox("markdown-link:2"), "The links are not shown.");
            desktop.Settle();
            desktop.Click("markdown-link:2");
            desktop.Settle();
            desktop.Check(desktop.Path == guide, "Another computer was asked.");
            desktop.Click("markdown-link:0");
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath, "The file did not open.");
            desktop.Open(guide);
            desktop.WaitFor(() => desktop.HasBox("markdown-link:1"), "The Markdown went with its tab.");
            desktop.Settle();
            desktop.Click("markdown-link:1");
            desktop.WaitFor(() => desktop.TopLine is > 395 and < 410, "The heading was not shown.");
        }),
        ("Markdown shows the pictures beside it, and is there again the next time", desktop =>
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Data", "Base", "Pictures", "Logo.png"), Path.Combine(desktop.WorkspacePath, "Logo.png"));
            var guide = desktop.WriteGuide("# Logo\n\n![The logo](Logo.png)\n\n![None](none.png)\n");
            desktop.Open(guide);
            desktop.Run("markdown.preview");
            desktop.WaitFor(() => desktop.HasBox("markdown-picture:1"), "The picture is not shown.");
            desktop.Check(!desktop.HasBox("markdown-picture:2"), "A picture is shown that is not there.");
            var session = desktop.SaveSession();
            desktop.Run("file.closeAll");
            desktop.Settle();
            desktop.Check(!desktop.HasBox("markdown-view"), "The Markdown stayed open.");
            desktop.Restore(session);
            desktop.WaitFor(() => desktop.HasBox("markdown-picture:1"), "The Markdown did not come back.");
        }),
    ];
}

internal sealed partial class DesktopFixture
{
    public double TopLine => editor.Code.TopLine;
    public MarkdownPage? Markdown => workbench.Markdown?.Page;
    /// <summary>Whether the Markdown is that of the text as it is now.</summary>
    public bool IsMarkdownNew => workbench.IsMarkdownNew;
    /// <summary>The line of the text that the Markdown begins with.</summary>
    public double? MarkdownLine => workbench.Markdown is { } shown ? shown.Page.LineAt(shown.Place) : null;

    public string WriteGuide(string text)
    {
        var path = System.IO.Path.Combine(workspaceFolder, "Guide.md");
        File.WriteAllText(path, text);
        return path;
    }
}
