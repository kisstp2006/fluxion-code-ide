// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Code.Workbench.Configuration;

public sealed record OpenFile(string Path, int Line, int Column);

/// <summary>What was open when the program was last closed.</summary>
/// <remarks>The JSON reader keeps a default only where it can set the property later, so these are not init-only.</remarks>
public sealed record Session
{
    private const string FileName = "session.json";
    private const int MostRecent = 8;

    public string? Workspace { get; set; }
    public string? Project { get; set; }
    public OpenFile[] Files { get; set; } = [];
    public string? ActiveFile { get; set; }
    public string[] RecentWorkspaces { get; set; } = [];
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

    public Session WithRecent(string workspace) => this with
    {
        RecentWorkspaces = [workspace, .. RecentWorkspaces.Where(path => !path.Equals(workspace, StringComparison.OrdinalIgnoreCase)).Take(MostRecent - 1)],
    };
}
