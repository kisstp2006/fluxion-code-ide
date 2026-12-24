// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Platform;

/// <summary>New files from a person's own templates, and files that are nobody's.</summary>
internal static class TemplateTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a file becomes a template, and a new file is made of it", desktop =>
        {
            desktop.Open(desktop.SecondPath);
            desktop.Run("template.save");
            desktop.Settle();
            desktop.Check(desktop.HasBox("dialog-name"), "The template is not asked for a name.");
            desktop.SelectField();
            desktop.TypeText("Bee");
            desktop.Key(Key.Enter);
            var kept = desktop.UserFile("Templates/Bee.cs");
            desktop.WaitFor(() => File.Exists(kept) && File.ReadAllText(kept) == "class $name$ { }", "The template was not kept.");

            desktop.RightClick(desktop.ChildPath is var child ? Path.GetDirectoryName(child)! : string.Empty);
            desktop.Settle();
            desktop.Click("entry:project.newItem");
            desktop.WaitFor(() => desktop.HasBox("quick-open"), "Nothing is offered to add.");
            desktop.TypeText("Bee");
            desktop.Settle();
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.HasBox("dialog-name"), "The new file is not asked for a name.");
            desktop.SelectField();
            desktop.TypeText("Wasp");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => Path.GetFileName(desktop.Path) == "Wasp.cs", "The new file did not open.");
            desktop.Check(desktop.Text == "class Wasp { }", $"The new file is '{desktop.Text}'.");
        }),
        ("a given template has the namespace of its folder where there is no project", desktop =>
        {
            desktop.RightClick(Path.GetDirectoryName(desktop.ChildPath)!);
            desktop.Settle();
            desktop.Click("entry:project.newItem");
            desktop.WaitFor(() => desktop.HasBox("quick-open"), "Nothing is offered to add.");
            desktop.TypeText("Class");
            desktop.Settle();
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.HasBox("dialog-name"), "The new file is not asked for a name.");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => Path.GetFileName(desktop.Path) == "Class1.cs", "The new class did not open.");
            desktop.Check(desktop.Text.StartsWith("namespace ", StringComparison.Ordinal) && desktop.Text.Contains($".{Path.GetFileName(Path.GetDirectoryName(desktop.ChildPath))};", StringComparison.Ordinal), $"The class is '{desktop.Text}'.");
        }),
        ("a scratch file has a language, saves itself and is found again", desktop =>
        {
            desktop.Run("scratch.new");
            desktop.Settle();
            desktop.TypeText("Python");
            desktop.Settle();
            desktop.Key(Key.Enter);
            var scratch = desktop.UserFile("Scratches/scratch-1.py");
            desktop.WaitFor(() => desktop.Path.Equals(scratch, StringComparison.OrdinalIgnoreCase), "The scratch file did not open.");
            foreach (var letter in "import os") desktop.Type(letter);
            desktop.WaitFor(() => File.ReadAllText(scratch) == "import os", "The scratch file does not save itself.");
            desktop.Run("file.close");
            desktop.WaitFor(() => !desktop.HasBox($"document:{scratch}"), "The scratch file did not close.");
            OpenScratch();

            // It is closed before it has saved itself.
            desktop.Type('x');
            desktop.Run("file.close");
            desktop.WaitFor(() => !desktop.HasBox($"document:{scratch}"), "The scratch file asks to be saved.");
            desktop.Check(File.ReadAllText(scratch).Contains('x'), "What was typed last is lost.");

            // It is closed while it is written, and there is more to write.
            OpenScratch();
            desktop.Type('y');
            desktop.Run("file.save");
            desktop.Type('z');
            desktop.Run("file.close");
            desktop.WaitFor(() => !desktop.HasBox($"document:{scratch}"), "The scratch file does not close while it is written.");
            desktop.Check(File.ReadAllText(scratch).Contains("yz", StringComparison.Ordinal), $"What was typed while the file was written is lost: '{File.ReadAllText(scratch)}'.");

            void OpenScratch()
            {
                desktop.Run("scratch.open");
                desktop.WaitFor(() => desktop.HasBox("quick-open"), "The scratch files are not offered.");
                desktop.Settle();
                desktop.Key(Key.Enter);
                desktop.WaitFor(() => desktop.Path.Equals(scratch, StringComparison.OrdinalIgnoreCase), "The scratch file did not open again.");
            }
        }),
    ];
}

internal sealed partial class DesktopFixture
{
    /// <summary>A file the program keeps for a person.</summary>
    public string UserFile(string name) => System.IO.Path.GetFullPath(System.IO.Path.Combine(workspaceFolder, "bin", name));

    /// <summary>Has what is typed next go over all that is in the field.</summary>
    public void SelectField() => Key(Fluxion.Platform.Key.A, Mods.Control);
}
