// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Code.Workbench.Startup;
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
        var loading = Task.Run(() => WorkbenchData.Load(userDirectory: options.UserDirectory, applicationData: Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));
        var fontLoading = Task.Run(async () =>
        {
            var data = await loading.ConfigureAwait(false);
            return data.LoadFonts();
        });
        var target = StartTarget.Of(options.Target, options.Place);
        if (target is not null && RunningWindows.Show(target, options.UserDirectory)) return 0;
        using var context = Context.Create();
        var driver = new DriverLoading(context, fontLoading);
        var data = loading.GetAwaiter().GetResult();
        var session = Session.Load(data);
        var settings = new Settings(data.Settings, data.UserFile(Settings.FileName));
        // Without anything named it goes on with what was open the last time.
        target ??= settings.IsOn("files.restoreSession") && Directory.Exists(session.Workspace) ? new StartTarget(session.Workspace, session.Project, null) : null;

        // Who is started next is answered from here on, and gets its file shown once there is a workbench.
        var ready = new TaskCompletionSource<WorkbenchShell>();
        using var windows = RunningWindows.Listen(options.UserDirectory,
            () => ready.Task.IsCompleted ? ready.Task.Result.Opened : target?.Folder is { } folder ? new OpenWorkspace(folder, target.Project) : null,
            place => ready.Task.ContinueWith(made => made.Result.ShowFromOutside(place), TaskScheduler.Default));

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
        using var editor = new EditorView(graphics, fonts);
        using var workbench = new WorkbenchShell(context, window, graphics, editor, data, new WorkbenchOptions
        {
            WorkspaceRoot = target?.Folder, WorkspaceProject = target?.Project, Session = session, Tooling = new ToolingPaths(
                Path.Combine(AppContext.BaseDirectory, "Tooling", "Language", "Fluxion.Code.Tooling.Host.dll"),
                Path.Combine(AppContext.BaseDirectory, "Tooling", "Build", "Fluxion.Code.Tooling.BuildLogger.dll"), data.UserFile("Projects")),
        });
        driver.Release();
        if (target?.Place is { } place) workbench.Show(place);
        ready.SetResult(workbench);
        workbench.Run(options.TellStarted);
        return 0;
    }
}
