// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Shell;

namespace Fluxion.Code.Workbench.Configuration;

public sealed record OpenFile(string Path, int Line, int Column)
{
    public bool IsPinned { get; set; }
    public bool IsPreview { get; set; }
    /// <summary>Whether it is shown as it is read, beside its text.</summary>
    public bool IsRendered { get; set; }
}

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

    /// <summary>All places in it, from the left to the right and from above down.</summary>
    internal IEnumerable<SavedSide> Sides => Parts is { } parts ? parts.SelectMany(static part => part.Sides) : Side is { } side ? [side] : [];
}

/// <summary>Where a window is on the desktop, and its size at a scale of one. A maximized one has what it goes back to.</summary>
public sealed record SavedBounds(int X, int Y, float Width, float Height, bool IsMaximized);

/// <summary>A window with editors in it. The first one of a session is the main window.</summary>
public sealed record SavedWindow
{
    public SavedBounds? Bounds { get; set; }
    public SavedSplit Grid { get; set; } = new();
    /// <summary>Which of the places was typed in.</summary>
    public int ActiveSide { get; set; }
}

/// <summary>What was picked for a solution: what it starts, with which launch profile, and how it is built.</summary>
public sealed record SolutionState(string Path, string? Startup, string? Framework, string? Configuration, string? Profile = null);

/// <summary>Where the bars and the panel are, and what they show.</summary>
/// <remarks>The JSON reader keeps a default only where it can set the property later, so these are not init-only.</remarks>
public record SavedLayout
{
    public bool ExplorerShowsFiles { get; set; }
    public string? SideView { get; set; }
    public bool SideBarShown { get; set; } = true;
    public float? SideWidth { get; set; }
    /// <summary>The views in the second side bar, or null for those the layout names.</summary>
    public string[]? SecondViews { get; set; }
    public string? SecondView { get; set; }
    public bool SecondBarShown { get; set; }
    public float? SecondWidth { get; set; }
    public string? PanelView { get; set; }
    public bool PanelShown { get; set; } = true;
    public GridEdge PanelEdge { get; set; } = GridEdge.Below;
    public float? PanelHeight { get; set; }
    public float? PanelWidth { get; set; }

    /// <summary>The same without what else a session has.</summary>
    public SavedLayout LayoutOnly() => new(this);
}

/// <summary>What was open when the program was last closed.</summary>
public sealed record Session : SavedLayout
{
    private const string FileName = "session.json";
    private const int MostRecent = 8;
    private const int MostSolutions = 50;

    public string? Workspace { get; set; }
    public string? Project { get; set; }
    public SavedWindow[] Windows { get; set; } = [];
    /// <summary>Which of the windows was typed in.</summary>
    public int ActiveWindow { get; set; }
    /// <summary>What sessions held before there were several windows. It is read, and not written any more.</summary>
    public OpenFile[]? Files { get; set; }
    public string? ActiveFile { get; set; }
    public string[] RecentWorkspaces { get; set; } = [];
    /// <summary>Those something was picked for, the latest first.</summary>
    public SolutionState[] Solutions { get; set; } = [];

    /// <summary>The last session, or an empty one where there is none that can be read.</summary>
    public static Session Load(WorkbenchData data)
    {
        try
        {
            return data.UserFile(FileName) is { } path && File.Exists(path) ? WorkbenchData.Read(path, DataJson.Default.Session).InWindows() : new Session();
        }
        catch (DataException)
        {
            return new Session();
        }
    }

    private Session InWindows() => Files is null ? this : this with
    {
        Windows = [new SavedWindow { Grid = new SavedSplit { Side = new SavedSide { Files = Files, Active = ActiveFile } } }], Files = null, ActiveFile = null,
    };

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
