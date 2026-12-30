// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;

/// <summary>What a program that is started later has shown here.</summary>
internal static class StartTests
{
    public static readonly (string Name, Action<DesktopFixture> Run)[] All =
    [
        ("a file is shown at the place that a later start names", desktop =>
        {
            File.WriteAllText(desktop.SecondPath, "one\ntwo\nthree\nfour\n");
            desktop.ShowFromOutside(new SourceLocation(desktop.SecondPath, 3, 2));
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath && desktop.Position == (3, 2), "The file is not shown at its place.");
            // Without a line it stays where it was.
            desktop.ShowFromOutside(new SourceLocation(desktop.FirstPath, 0, 0));
            desktop.WaitFor(() => desktop.Path == desktop.FirstPath, "The other file is not shown.");
            desktop.ShowFromOutside(new SourceLocation(desktop.SecondPath, 0, 0));
            desktop.WaitFor(() => desktop.Path == desktop.SecondPath && desktop.Position == (3, 2), "The file was not left where it was.");
            desktop.ShowFromOutside(null);
            var missing = Path.Combine(Path.GetDirectoryName(desktop.FirstPath)!, "missing.cs");
            desktop.ShowFromOutside(new SourceLocation(missing, 1, 1));
            desktop.WaitFor(() => desktop.Output.Any(line => line.Contains(missing, StringComparison.Ordinal)), "Nothing is said of a file that is not there.");
            desktop.Check(desktop.Path == desktop.SecondPath, "The open file went away.");
        }),
    ];
}

/// <summary>What the checks of starting need of the window.</summary>
internal sealed partial class DesktopFixture
{
    public void ShowFromOutside(SourceLocation? place)
    {
        // It comes from the thread that hears of other programs.
        Task.Run(() => workbench.ShowFromOutside(place)).Wait();
        Draw();
    }
}
