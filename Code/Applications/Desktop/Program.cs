// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Tooling.Client;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using FontFace = Fluxion.RendererCore.Fonts.Font;
using WorkbenchShell = Fluxion.Code.Workbench.Shell.Workbench;

namespace Fluxion.Code.Desktop;

internal static class Program
{
    private static int Main(string[] args)
    {
        using var context = Context.Create();
        var window = context.CreateWindow(new WindowOptions { Title = "Fluxion Code" });
        var (width, height) = window.FramebufferSize;
        using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height);

        var fontPath = FindMonospaceFont();
        using var font = new FontFace(File.ReadAllBytes(fontPath));

        var (documentPath, workspaceRoot, workspaceProject) = ResolveStartup(args);
        var document = EditorDocument.Open(documentPath);
        window.Title = $"Fluxion Code — {Path.GetFileName(document.Path)}";

        var themeDirectory = Path.Combine(AppContext.BaseDirectory, "Data", "Base", "Themes");
        var darkThemePath = Path.Combine(themeDirectory, "Dark.theme");
        var lightThemePath = Path.Combine(themeDirectory, "Light.theme");
        using var editor = new EditorView(graphics, font, document, darkThemePath);
        var tooling = new ToolingPaths(
            Path.Combine(AppContext.BaseDirectory, "Tooling", "Language", "Fluxion.Code.Tooling.Host.dll"),
            Path.Combine(AppContext.BaseDirectory, "Tooling", "Build", "Fluxion.Code.Tooling.BuildLogger.dll"));
        using var workbench = new WorkbenchShell(context, window, graphics, editor, workspaceRoot,
            File.ReadAllText(darkThemePath), File.ReadAllText(lightThemePath), tooling: tooling, workspaceProject: workspaceProject);
        workbench.Run();
        return 0;
    }

    private static (string DocumentPath, string WorkspaceRoot, string? WorkspaceProject) ResolveStartup(string[] args)
    {
        if (args.Length == 0)
        {
            var welcome = GetWelcomeDocumentPath();
            return (welcome, Path.GetDirectoryName(welcome)!, null);
        }

        var target = Path.GetFullPath(args[0]);
        if (Directory.Exists(target))
        {
            var firstSource = FindSourceFile(target);
            return (firstSource ?? GetWelcomeDocumentPath(), target, null);
        }

        if (!File.Exists(target)) throw new FileNotFoundException("The requested file or workspace could not be found.", target);
        var root = Path.GetDirectoryName(target)!;
        return ProjectTarget.IsSupported(target)
            ? (FindSourceFile(root) ?? GetWelcomeDocumentPath(), root, target)
            : (target, root, null);
    }

    private static string? FindSourceFile(string directory) => Directory
        .EnumerateFiles(directory, "*.cs", SearchOption.TopDirectoryOnly)
        .Order(StringComparer.OrdinalIgnoreCase)
        .FirstOrDefault();

    private static string FindMonospaceFont()
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [@"C:\Windows\Fonts\consola.ttf", @"C:\Windows\Fonts\cour.ttf"]
            : OperatingSystem.IsMacOS()
                ? ["/System/Library/Fonts/Menlo.ttc", "/System/Library/Fonts/Monaco.ttf"]
                : [
                    "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
                    "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
                    "/usr/share/fonts/truetype/liberation2/LiberationMono-Regular.ttf",
                ];

        foreach (var candidate in candidates)
            if (File.Exists(candidate)) return candidate;

        throw new FileNotFoundException("A supported system monospace font could not be found.");
    }

    private static string GetWelcomeDocumentPath()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localData))
            throw new InvalidOperationException("The current user data directory could not be resolved.");

        var shippedSample = Path.Combine(AppContext.BaseDirectory, "Data", "Samples", "Welcome.cs");
        try
        {
            var directory = Path.Combine(localData, "Fluxion", "Code");
            Directory.CreateDirectory(directory);
            var destination = Path.Combine(directory, "Welcome.cs");
            if (!File.Exists(destination)) File.Copy(shippedSample, destination);
            return destination;
        }
        catch (UnauthorizedAccessException)
        {
            return shippedSample;
        }
    }
}
