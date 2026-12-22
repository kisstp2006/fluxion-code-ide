// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The window's size in the screen's pixels, from sizes at a scale of one.</summary>
public static class WindowSizing
{
    /// <summary>Gives a new window the size the layout names.</summary>
    public static void Open(Context context, Window window, LayoutMetrics metrics) => Fit(context, window, metrics, metrics.WindowWidth, metrics.WindowHeight);

    /// <summary>Gives the window a size at the scale it has now, and keeps it on its screen.</summary>
    public static void Fit(Context context, Window window, LayoutMetrics metrics, float width, float height)
    {
        var scale = window.ContentScale.X;
        var monitors = context.Monitors;
        Rect? screen = window.Monitor is var number && (uint)number < monitors.Length ? monitors[number].WorkArea : null;
        // The smallest size has to fit on the screen as well.
        var least = Pixels(metrics.WindowMinimumWidth, metrics.WindowMinimumHeight, scale, screen, metrics.WindowScreenShare);
        window.SetSizeLimits(least.Width, least.Height);
        if (window.IsMaximized || window.IsIconified) return;

        var size = Pixels(width, height, scale, screen, metrics.WindowScreenShare);
        window.SetSize(size.Width, size.Height);
        if (screen is not { } area) return;
        var (x, y) = window.Position;
        if (x >= area.X && y >= area.Y && x + size.Width <= area.X + area.Width && y + size.Height <= area.Y + area.Height) return;
        window.SetPosition(area.X + (int)(area.Width - size.Width) / 2, area.Y + (int)(area.Height - size.Height) / 2);
    }

    /// <summary>A size at a scale, but no larger than <paramref name="share"/> of the screen.</summary>
    public static (uint Width, uint Height) Pixels(float width, float height, float scale, Rect? screen, float share)
    {
        return (Length(width, screen?.Width), Length(height, screen?.Height));

        uint Length(float length, uint? available) => (uint)MathF.Round(Math.Min(length * scale, available * share ?? float.PositiveInfinity));
    }
}
