// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Platform;

/// <summary>Setting the program up in several ways.</summary>
internal static class ProfileTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a profile brings back its settings, keys and bars", desktop =>
        {
            var zoom = desktop.Settings.Number("editor.fontSize");
            desktop.Run("profile.save");
            desktop.WaitFor(() => desktop.HasBox("dialog-name"), "The profile is not asked for a name.");
            desktop.Settle();
            desktop.TypeText("Talk");
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => desktop.Profile == "Talk", "The profile was not made.");
            desktop.Settings.Set("editor.fontSize", (double)(zoom + 6));
            desktop.Run("view.sideBar");
            desktop.Settle();
            desktop.Check(!desktop.HasBox("project-pane"), "The side bar did not close.");

            Pick("Default");
            desktop.WaitFor(() => desktop.Profile == "Default", "The first profile did not come back.");
            desktop.Settle();
            desktop.Check(desktop.Settings.Number("editor.fontSize") == zoom && desktop.HasBox("project-pane"), "The first profile is not as it was.");
            Pick("Talk");
            desktop.WaitFor(() => desktop.Profile == "Talk", "The second profile did not come back.");
            desktop.Settle();
            desktop.Check(desktop.Settings.Number("editor.fontSize") == zoom + 6 && !desktop.HasBox("project-pane"), "The second profile is not as it was.");
            desktop.Check(desktop.Path == desktop.FirstPath, "The open file went with the profile.");

            void Pick(string name)
            {
                desktop.Run("profile.pick");
                desktop.WaitFor(() => desktop.HasBox("choice:0"), "The profiles are not offered.");
                desktop.TypeText(name);
                desktop.Settle();
                desktop.Key(Key.Enter);
            }
        }),
        ("a profile is taken in from a file, and used once that is wanted", desktop =>
        {
            var file = desktop.UserFile("Given.zip");
            desktop.Run("profile.export");
            desktop.WaitFor(() => desktop.HasBox("dialog-name"), "The file is not asked for.");
            desktop.Settle();
            desktop.SelectField();
            desktop.TypeText(file);
            desktop.Key(Key.Enter);
            desktop.WaitFor(() => File.Exists(file), "The profile was not exported.");
            desktop.ImportProfile(file);
            desktop.WaitFor(() => desktop.HasBox("profile.use"), "Nobody asks whether it is to be used.");
            desktop.Check(desktop.Profile == "Default", "It is in use unasked.");
            desktop.Click("profile.use");
            desktop.WaitFor(() => desktop.Profile == "Given", "It is not used.");
        }),
    ];
}

internal sealed partial class DesktopFixture
{
    /// <summary>The profile in use, as the window has taken it up.</summary>
    public string Profile => workbench.Profile;
    public void ImportProfile(string path) => workbench.ImportProfile(path);
}
