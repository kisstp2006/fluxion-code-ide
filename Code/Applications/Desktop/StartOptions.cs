// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Desktop;

/// <summary>What the program was started with.</summary>
internal sealed record StartOptions
{
    private const string UserData = "--user-data", Started = "--started", GoTo = "--goto";

    /// <summary>The file, project or folder to open.</summary>
    public string? Target { get; private init; }

    /// <summary>The file to show in it, with a line and a column after colons where there are any.</summary>
    public string? Place { get; private init; }

    /// <summary>Where the person's settings, session and remembered projects are; null keeps none.</summary>
    public string? UserDirectory { get; private init; } = DefaultUserDirectory();

    /// <summary>The system's event that is set once the window shows its first picture, for whoever waits for that.</summary>
    public string? StartedEvent { get; private init; }

    public static StartOptions Of(ReadOnlySpan<string> args) => args switch
    {
        [UserData, var folder, .. var rest] => Of(rest) with { UserDirectory = Path.GetFullPath(folder) },
        [Started, var name, .. var rest] => Of(rest) with { StartedEvent = name },
        [GoTo, var place, .. var rest] => Of(rest) with { Place = place },
        [var target, .. var rest] => Of(rest) with { Target = target },
        [] => new StartOptions(),
    };

    public void TellStarted()
    {
        if (StartedEvent is null || !OperatingSystem.IsWindows() || !EventWaitHandle.TryOpenExisting(StartedEvent, out var started)) return;
        started.Set();
        started.Dispose();
    }

    private static string? DefaultUserDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return local.Length == 0 ? null : Path.Combine(local, "Fluxion", "Code");
    }
}
