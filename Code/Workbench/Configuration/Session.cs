// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Workbench.Configuration;

public sealed record OpenFile(string Path, int Line, int Column);

/// <summary>A place for editors, with the files that have tabs in it.</summary>
public sealed record SavedSide
{
    public OpenFile[] Files { get; set; } = [];
    /// <summary>The file in front.</summary>
    public string? Active { get; set; }
}

/// <summary>A row or column of places for editors, or one of them.</summary>
public sealed record SavedSplit
{
    public float Share { get; set; } = 1;
    public bool IsColumn { get; set; }
    public SavedSplit[]? Parts { get; set; }
    public SavedSide? Side { get; set; }
}

/// <summary>What was picked for a solution: what it starts, and how it is built.</summary>
public sealed record SolutionState(string Path, string? Startup, string? Framework, string? Configuration);

/// <summary>What was open when the program was last closed.</summary>
/// <remarks>The JSON reader keeps a default only where it can set the property later, so these are not init-only.</remarks>
public sealed record Session
{
    private const string FileName = "session.json";
    private const int MostRecent = 8;
    private const int MostSolutions = 50;

    public string? Workspace { get; set; }
    public string? Project { get; set; }
    public OpenFile[] Files { get; set; } = [];
    public string? ActiveFile { get; set; }
    public string[] RecentWorkspaces { get; set; } = [];
    /// <summary>Those something was picked for, the latest first.</summary>
    public SolutionState[] Solutions { get; set; } = [];
    public bool ExplorerShowsFiles { get; set; }
    public string? SideView { get; set; }
    public bool SideBarShown { get; set; } = true;
    public string? PanelView { get; set; }
    public bool PanelShown { get; set; } = true;
    public float? SideWidth { get; set; }
    public float? PanelHeight { get; set; }

    /// <summary>The last session, or an empty one where there is none that can be read.</summary>
    public static Session Load(WorkbenchData data)
    {
        try
        {
            return data.UserFile(FileName) is { } path && File.Exists(path) ? WorkbenchData.Read(path, DataJson.Default.Session) : new Session();
        }
        catch (DataException)
        {
            return new Session();
        }
    }

    public void Save(WorkbenchData data)
    {
        if (data.UserFile(FileName) is { } path) UserFile.Write(path, this, DataJson.Default.Session);
    }

    public SolutionState? StateOf(string solution) => Array.Find(Solutions, state => state.Path.Equals(solution, StringComparison.OrdinalIgnoreCase));

    public Session WithState(SolutionState state) => this with { Solutions = [state, .. Solutions.Where(other => !other.Path.Equals(state.Path, StringComparison.OrdinalIgnoreCase)).Take(MostSolutions - 1)] };

    /// <summary>The one of several solutions that was picked last, if any was.</summary>
    public string? LastSolutionOf(string[] solutions) => Array.Find(Solutions, state => solutions.Contains(state.Path, StringComparer.OrdinalIgnoreCase))?.Path;

    public Session WithRecent(string workspace) => this with
    {
        RecentWorkspaces = [workspace, .. RecentWorkspaces.Where(path => !path.Equals(workspace, StringComparison.OrdinalIgnoreCase)).Take(MostRecent - 1)],
    };
}
