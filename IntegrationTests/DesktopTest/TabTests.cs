// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Platform;

/// <summary>What tabs do: being used again, staying, being dragged, and saving what is in them.</summary>
internal static class TabTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("one tab shows what is clicked in the explorer until it is changed", desktop =>
        {
            var (second, third, fourth) = (desktop.SecondPath, desktop.AddFile("C.cs"), desktop.AddFile("D.cs"));
            Click(second);
            Click(third);
            desktop.Settle();
            desktop.Check(desktop.HasBox($"document:{desktop.FirstPath}") && !desktop.HasBox($"document:{second}"), "The tab was not used again, or one that was open went with it.");

            desktop.Type('x');
            desktop.Settle();
            Click(second);
            desktop.Settle();
            desktop.Check(desktop.HasBox($"document:{third}"), "A changed file lost its tab.");

            // Two clicks are for good.
            desktop.DoubleClick(second);
            desktop.Settle();
            Click(fourth);
            desktop.Settle();
            desktop.Check(desktop.HasBox($"document:{second}"), "A file that was opened with two clicks lost its tab.");
            desktop.DoubleClick($"document:{fourth}");
            desktop.Settings.Set("files.previewTab", false);
            var fifth = desktop.AddFile("E.cs");
            var sixth = desktop.AddFile("F.cs");
            Click(fifth);
            Click(sixth);
            desktop.Settle();
            desktop.Check(desktop.HasBox($"document:{fourth}") && desktop.HasBox($"document:{fifth}"), "Two clicks on a tab do not keep it, or the setting does nothing.");

            void Click(string path)
            {
                desktop.Click(path);
                desktop.WaitFor(() => desktop.Path == path, $"{path} did not open.");
            }
        }),
        ("a pinned tab stays in front and outlasts the closing of others", desktop =>
        {
            var (first, second, third) = ($"document:{desktop.FirstPath}", $"document:{desktop.SecondPath}", $"document:{desktop.AddFile("C.cs")}");
            desktop.Open(desktop.SecondPath);
            desktop.Open(third["document:".Length..]);
            desktop.Run("file.pinTab");
            desktop.Settle();
            desktop.Check(desktop.BoxOf(third).X < desktop.BoxOf(first).X && desktop.BoxOf(first).X < desktop.BoxOf(second).X, "The pinned tab is not in front of the others.");
            desktop.Click(second);
            desktop.Run("file.closeOthers");
            desktop.Settle();
            desktop.Check(desktop.HasBox(third) && desktop.HasBox(second) && !desktop.HasBox(first), "The others were not closed, or the pinned one was.");
            // The pin is where the cross would be, and lets go of it.
            desktop.Click($"{third}:close");
            desktop.Settle();
            desktop.Check(desktop.HasBox(third), "The pin closed its tab.");
            desktop.Run("file.closeOthers");
            desktop.Settle();
            desktop.Check(!desktop.HasBox(third), "The tab is still pinned.");
        }),
        ("a tab is dragged to another place, another side and an edge", desktop =>
        {
            var (first, second) = ($"document:{desktop.FirstPath}", $"document:{desktop.SecondPath}");
            desktop.Open(desktop.SecondPath);
            desktop.Settle();
            desktop.DragTo(first, second, 0.75f, 0.5f);
            desktop.Check(desktop.BoxOf(second).X < desktop.BoxOf(first).X, "The tab was not put after the other one.");
            desktop.Check(desktop.Path == desktop.FirstPath, "The dragged tab is not in front.");

            desktop.DragTo(first, "editor-pane", 0.5f, 0.9f);
            desktop.Check(!desktop.HasBox(first) && desktop.HasBox($"{first}:2") && desktop.BoxOf("source:2").Y > desktop.BoxOf("source").Y, "The tab did not make a side below.");
            desktop.DragTo(second, "editor-pane:2", 0.5f, 0.5f);
            desktop.Check(!desktop.HasBox("source") && desktop.HasBox($"{second}:2") && desktop.HasBox($"{first}:2"), "The tab did not go into the other side, or left an empty one.");
            desktop.DragTo(first + ":2", "editor-pane:2", 0.05f, 0.5f);
            desktop.Check(desktop.HasBox(first) && desktop.BoxOf("source").X < desktop.BoxOf("source:2").X, "The tab did not make a side at the left.");
            desktop.DragTo(first, $"{second}:2", 0.25f, 0.5f);
            desktop.Check(desktop.BoxOf($"{first}:2").X < desktop.BoxOf($"{second}:2").X, "The tab did not go into the other row, before its tab.");
        }),
        ("changed files are saved by themselves, after a rest or when the window is left", desktop =>
        {
            desktop.Type('x');
            desktop.Turn(TimeSpan.FromSeconds(0.4));
            desktop.Check(desktop.IsModified, "The file was saved unasked.");

            desktop.Settings.Set("files.autoSave", "leave");
            desktop.Turn(TimeSpan.FromSeconds(0.4));
            desktop.Check(desktop.IsModified, "The file was saved before the window was left.");
            desktop.LeaveWindow();
            desktop.WaitFor(() => !desktop.IsModified, "The file was not saved when the window was left.");
            desktop.Check(File.ReadAllText(desktop.FirstPath) == desktop.Text, "The file has another text.");

            desktop.Settings.Set("files.autoSaveRest", 0.2);
            desktop.Settings.Set("files.autoSave", "rest");
            desktop.Type('y');
            desktop.WaitFor(() => !desktop.IsModified, "The file was not saved after a rest.");
            desktop.Check(File.ReadAllText(desktop.FirstPath) == desktop.Text, "The file has another text.");
            // One that has no name yet is not asked for it.
            desktop.Run("file.untitled");
            desktop.Settle();
            desktop.Type('z');
            desktop.Turn(TimeSpan.FromSeconds(0.6));
            desktop.Check(desktop.IsModified && !desktop.HasBox("dialog.save"), "A text without a file was saved or asked about.");
        }),
    ];
}

/// <summary>What the checks of the tabs need of the window.</summary>
internal sealed partial class DesktopFixture
{
    /// <summary>Writes a file beside the others, and has the explorer show it.</summary>
    public string AddFile(string name, string text = "")
    {
        var path = System.IO.Path.Combine(workspaceFolder, name);
        File.WriteAllText(path, text);
        Run("explorer.refresh");
        WaitFor(() => HasBox(path), $"The explorer does not show {name}.");
        return path;
    }

    public void DoubleClick(string id)
    {
        var (x, y) = CenterOf(id);
        MovePointer((x, y));
        for (var click = 0; click < 2; click++)
        {
            SendMouseButton(KeyAction.Press, x, y);
            SendMouseButton(KeyAction.Release, x, y);
            Draw();
        }
    }

    /// <summary>Drags something to a place in something else, told in parts of its size.</summary>
    public void DragTo(string id, string to, float across, float down)
    {
        var from = CenterOf(id);
        var target = BoxOf(to);
        Pull(id, target.X + target.Width * across - from.X, target.Y + target.Height * down - from.Y);
        Settle();
    }

    public void LeaveWindow() => workbench.Handle(new Event { Kind = EventKind.Focus, Window = window.Id, State = new StateData { Value = false } });
}
