using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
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

        var documentPath = args.Length > 0 ? args[0] : GetWelcomeDocumentPath();
        var document = EditorDocument.Open(documentPath);
        window.Title = $"Fluxion Code — {Path.GetFileName(document.Path)}";

        var themePath = Path.Combine(AppContext.BaseDirectory, "Data", "Base", "Themes", "Dark.theme");
        using var editor = new EditorView(graphics, font, document, themePath);
        var workbench = new WorkbenchShell(context, window, graphics, editor);
        workbench.Run();
        return 0;
    }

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
