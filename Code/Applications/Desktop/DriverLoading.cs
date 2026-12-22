// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Fluxion.Plugins.UI;

namespace Fluxion.Code.Desktop;

/// <summary>
/// Has the system load the card's driver on a thread of its own, which takes longer than the rest of the start: it opens a
/// device there and makes on it what the interface is drawn with. A device belongs to the thread that opened it, so the
/// window opens its own after that, and then quickly. This one is kept until then, as the driver would go with it.
/// </summary>
internal sealed class DriverLoading
{
    private readonly Context _context;
    private readonly ManualResetEventSlim _isLoaded = new(), _isReleased = new();

    public DriverLoading(Context context, Task<InterfaceFonts> fonts)
    {
        _context = context;
        new Thread(() => Load(fonts)) { IsBackground = true, Name = "driver" }.Start();
    }

    /// <summary>Waits until the driver is there, while the window goes on answering. Only its being closed counts by then.</summary>
    public void Wait(Window window)
    {
        while (!_isLoaded.IsSet)
        {
            _context.PumpWait(-1);
            while (_context.Poll(out var happened))
                if (happened.Kind == EventKind.Close) window.ShouldClose = true;
        }
    }

    public void Release() => _isReleased.Set();

    private void Load(Task<InterfaceFonts> fonts)
    {
        try
        {
            using var graphics = GraphicsDevice.Offscreen(1, 1, software: false);
            using var renderer = new InterfaceRenderer(graphics, fonts.GetAwaiter().GetResult().Code);
            Tell();
            _isReleased.Wait();
        }
        catch (Exception)
        {
            // The window's own device and fonts meet the same, and say so where somebody hears it.
            Tell();
        }
    }

    private void Tell()
    {
        _isLoaded.Set();
        _context.Post();
    }
}
