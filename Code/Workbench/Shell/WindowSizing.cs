// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Platform;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>The window's size in the screen's pixels, from sizes at a scale of one.</summary>
public static class WindowSizing
{
    /// <summary>About how high a window's title is at a scale of one.</summary>
    private const float TitleHeight = 32;

    /// <summary>Gives a new window the place and size it had, or else the size the layout names.</summary>
    public static void Open(Context context, Window window, LayoutMetrics metrics, SavedBounds? bounds = null)
    {
        // First where it is: that is what its scale depends on.
        if (bounds is not null) window.SetPosition(bounds.X, bounds.Y);
        Fit(context, window, metrics, bounds?.Width ?? metrics.WindowWidth, bounds?.Height ?? metrics.WindowHeight);
    }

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
        // Its place is told without its title, which has to be on the screen as well.
        var (x, y, title) = (window.Position.X, window.Position.Y, (int)(TitleHeight * scale));
        var (left, top) = (Within(x, area.X, area.Width, size.Width), Within(y, area.Y + title, area.Height - (uint)title, size.Height));
        if (left != x || top != y) window.SetPosition(left, top);

        static int Within(int at, int start, uint room, uint length) => Math.Max(start, Math.Min(at, start + (int)room - (int)length));
    }

    /// <summary>A size at a scale, but no larger than <paramref name="share"/> of the screen.</summary>
    public static (uint Width, uint Height) Pixels(float width, float height, float scale, Rect? screen, float share)
    {
        return (Length(width, screen?.Width), Length(height, screen?.Height));

        uint Length(float length, uint? available) => (uint)MathF.Round(Math.Min(length * scale, available * share ?? float.PositiveInfinity));
    }
}
