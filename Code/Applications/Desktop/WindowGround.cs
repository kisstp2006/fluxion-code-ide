// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;
using Fluxion.Platform;
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Desktop;

/// <summary>What Windows fills the window with where nothing is drawn yet.</summary>
internal static partial class WindowGround
{
    private const string User = "user32", Drawing = "gdi32";
    private const int BackgroundBrush = -10;

    /// <summary>Set once, for as long as the program runs: the brush is the window class's.</summary>
    public static void Set(Window window, Color color) =>
        SetClassLongPtrW((nint)window.NativeHandle, BackgroundBrush, CreateSolidBrush(Part(color.R) | Part(color.G) << 8 | Part(color.B) << 16));

    private static uint Part(float value) => (uint)MathF.Round(Math.Clamp(value, 0, 1) * byte.MaxValue);

    [LibraryImport(User)]
    private static partial nint SetClassLongPtrW(nint window, int index, nint value);

    [LibraryImport(Drawing)]
    private static partial nint CreateSolidBrush(uint color);
}
