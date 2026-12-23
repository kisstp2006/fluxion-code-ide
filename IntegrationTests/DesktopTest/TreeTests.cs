// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Platform;

/// <summary>Files under files in the explorer, and looking for one there.</summary>
internal static class TreeTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a file is under the one it belongs to, by rules a person can change", desktop =>
        {
            var part = Path.Combine(Path.GetDirectoryName(desktop.FirstPath)!, "A.Parts.cs");
            File.WriteAllText(part, "partial class A { }");
            desktop.Run("explorer.refresh");
            // The arrow stands at the row's left end. It is there once the folder is read again.
            var row = desktop.BoxOf(desktop.FirstPath);
            desktop.WaitFor(() =>
            {
                if (!desktop.HasBox(part)) desktop.ClickAt(row.X + 10, row.Y + row.Height / 2);
                return desktop.HasBox(part);
            }, "The arrow does not open what is under a file.");
            desktop.Settle();
            desktop.Check(desktop.BoxOf(part).Y > row.Y, "The part of a class is not under it.");
            desktop.Click(part);
            desktop.WaitFor(() => desktop.HasBox($"document:{part}"), "A file under another one does not open.");
            desktop.Settings.Set("files.nesting", string.Empty);
            desktop.WaitFor(() => desktop.HasBox(part) && desktop.BoxOf(part).X <= desktop.BoxOf(desktop.FirstPath).X + 1 && desktop.BoxOf(part).Y < desktop.BoxOf(desktop.SecondPath).Y, "Without rules all files are not beside each other.");
        }),
        ("the explorer shows only what is looked for", desktop =>
        {
            desktop.Check(!desktop.HasBox("explorer-filter"), "The field is there unasked.");
            desktop.Run("explorer.filter");
            desktop.Settle();
            desktop.TypeText("nest");
            desktop.WaitFor(() => desktop.HasBox(desktop.ChildPath) && !desktop.HasBox(desktop.SecondPath), "The explorer does not show only what fits.");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.HasBox($"document:{desktop.ChildPath}"), "Enter does not open the first file that fits.");
            desktop.Run("explorer.filter");
            desktop.Settle();
            desktop.TypeText("zzz");
            desktop.WaitFor(() => !desktop.HasBox(desktop.ChildPath), "What does not fit is still shown.");
            desktop.Key(Key.Escape);
            desktop.WaitFor(() => !desktop.HasBox("explorer-filter") && desktop.HasBox(desktop.SecondPath), "Escape does not bring all files back.");
        }),
    ];
}

internal sealed partial class DesktopFixture
{
    public void ClickAt(float x, float y)
    {
        SendMouseButton(KeyAction.Press, x, y);
        Draw();
        SendMouseButton(KeyAction.Release, x, y);
        Draw();
    }

    public void TypeText(string text)
    {
        foreach (var letter in text) Type(letter);
    }
}
