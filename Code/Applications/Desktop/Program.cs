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
        var options = StartOptions.Of(args);
        // The platform wants this thread, and the rest is loaded beside it.
        var loading = Task.Run(() => WorkbenchData.Load(userDirectory: options.UserDirectory));
        var fontLoading = Task.Run(async () =>
        {
            var data = await loading.ConfigureAwait(false);
            return InterfaceFonts.Load(data.Fonts.Text, data.Fonts.Strong, data.Fonts.Code, data.Fonts.Slanted, data.IconFontFile);
        });
        using var context = Context.Create();
        var driver = new DriverLoading(context, fontLoading);
        var data = loading.GetAwaiter().GetResult();
        var session = Session.Load(data);
        var settings = new Settings(data.Settings, data.UserFile(Settings.FileName));
        var (file, root, project) = ResolveStartup(options.Target, session, settings);
        var opening = Task.Run(() => file is null ? null : EditorDocument.Open(file));

        // The window is there first, in the theme's colour, and gets its picture as soon as there is a device.
        var metrics = data.Layout.Metrics;
        var window = context.CreateWindow(new WindowOptions { Title = data.Locale(settings)["app.title"], Width = metrics.WindowWidth, Height = metrics.WindowHeight, Visible = false });
        var bounds = session.Windows is [var main, ..] ? main.Bounds : null;
        WindowSizing.Open(context, window, metrics, bounds);
        WindowGround.Set(window, data.Theme(settings).Ground);
        window.Show();
        if (bounds is { IsMaximized: true }) window.Maximize();
        driver.Wait(window);
        if (window.ShouldClose) return 0;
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
        driver.Release();
        workbench.Run(options.TellStarted);
        return 0;
    }

    /// <summary>What to open: the file, project or folder that was named, else what was open the last time.</summary>
    private static (string? File, string? Root, string? Project) ResolveStartup(string? target, Session session, Settings settings)
    {
        if (target is null)
            return settings.IsOn("files.restoreSession") && Directory.Exists(session.Workspace) ? (null, session.Workspace, session.Project) : (null, null, null);

        target = Path.GetFullPath(target);
        if (Directory.Exists(target)) return (null, target, null);
        if (!File.Exists(target)) throw new FileNotFoundException("The requested file or workspace could not be found.", target);
        var folder = Path.GetDirectoryName(target)!;
        return ProjectTarget.IsSupported(target) ? (null, folder, target) : (target, folder, null);
    }
}
