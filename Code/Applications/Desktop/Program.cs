// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using WorkbenchShell = Fluxion.Code.Workbench.Shell.Workbench;

namespace Fluxion.Code.Desktop;

internal static class Program
{
    private static int Main(string[] args)
    {
        // The platform wants this thread, and the rest is loaded beside it.
        var loading = Task.Run(() => WorkbenchData.Load(userDirectory: UserDirectory()));
        using var context = Context.Create();
        var data = loading.GetAwaiter().GetResult();
        var session = Session.Load(data);
        var (file, root, project) = ResolveStartup(args, session, new Settings(data.Settings, data.UserFile(Settings.FileName)));

        var fontLoading = Task.Run(() => InterfaceFonts.Load(data.Fonts.Text, data.Fonts.Strong, data.Fonts.Icons, data.Fonts.Code));
        var opening = Task.Run(() => file is null ? null : EditorDocument.Open(file));
        var metrics = data.Layout.Metrics;
        var window = context.CreateWindow(new WindowOptions { Title = nameof(Fluxion), Width = metrics.WindowWidth, Height = metrics.WindowHeight, Visible = false });
        window.SetSizeLimits(metrics.WindowMinimumWidth, metrics.WindowMinimumHeight);
        var (width, height) = window.FramebufferSize;
        using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height);
        using var fonts = fontLoading.GetAwaiter().GetResult();
        using var editor = new EditorView(graphics, fonts, opening.GetAwaiter().GetResult());
        using var workbench = new WorkbenchShell(context, window, graphics, editor, data, new WorkbenchOptions
        {
            WorkspaceRoot = root, WorkspaceProject = project, Session = session, Tooling = new ToolingPaths(
                Path.Combine(AppContext.BaseDirectory, "Tooling", "Language", "Fluxion.Code.Tooling.Host.dll"),
                Path.Combine(AppContext.BaseDirectory, "Tooling", "Build", "Fluxion.Code.Tooling.BuildLogger.dll"), data.UserFile("Projects")),
        });
        workbench.Run();
        return 0;
    }

    /// <summary>What to open: the file, project or folder that was named, else what was open the last time.</summary>
    private static (string? File, string? Root, string? Project) ResolveStartup(string[] args, Session session, Settings settings)
    {
        if (args.Length == 0)
            return settings.IsOn("files.restoreSession") && Directory.Exists(session.Workspace) ? (null, session.Workspace, session.Project) : (null, null, null);

        var target = Path.GetFullPath(args[0]);
        if (Directory.Exists(target)) return (null, target, null);
        if (!File.Exists(target)) throw new FileNotFoundException("The requested file or workspace could not be found.", target);
        var folder = Path.GetDirectoryName(target)!;
        return ProjectTarget.IsSupported(target) ? (null, folder, target) : (target, folder, null);
    }

    private static string? UserDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return local.Length == 0 ? null : Path.Combine(local, "Fluxion", "Code");
    }
}
