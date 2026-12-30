// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fluxion.Platform;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>What the system takes a part of a window for.</summary>
public enum WindowPart
{
    /// <summary>The program's: a button, or what is below the title.</summary>
    Content = 1,
    /// <summary>What the window is moved by. The system maximizes it on two clicks, and opens its menu on a right one.</summary>
    Title = 2,
    /// <summary>The button the system shows its layouts at. The program draws it and hears of its clicks like of any other.</summary>
    MaximizeButton = 9,
}

/// <summary>
/// Gives the place of a window's title to the program, which draws its own there. The system goes on with everything else
/// of the frame: its edges to size it by, its shadow, and where it snaps to.
/// </summary>
public sealed unsafe partial class WindowFrame
{
    private const string User = "user32";
    private const int ProcedureIndex = -4;
    private const uint NoOrder = 0x4, NoActivation = 0x10, FrameChanged = 0x20;
    private const int EdgeMetric = 33, PaddingMetric = 92;
    private const uint OfFrame = 0x10, WhenLeft = 0x2;
    private const nint LeftButton = 1;

    // What the system tells a window, and the parts of its edge.
    private const uint Resized = 0x05, FrameDestroyed = 0x82, SizeAsked = 0x83, PartAsked = 0x84, FramePointerMoved = 0xA0, FramePressed = 0xA1, FrameReleased = 0xA2, FramePressedTwice = 0xA3,
        Pressed = 0x201, LoopEntered = 0x231, LoopLeft = 0x232, FramePointerLeft = 0x2A2, PointerLeft = 0x2A3;
    private const nint TopEdge = 12, TopLeftCorner = 13, TopRightCorner = 14;

    private static readonly Dictionary<nint, WindowFrame> Frames = [];

    private readonly nint _window;
    private readonly nint _before;
    private bool _isInLoop;

    private WindowFrame(nint window)
    {
        _window = window;
        Frames[window] = this;
        var content = ContentPlace;
        _before = SetWindowLongPtrW(window, ProcedureIndex, (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&Handle);
        // What is drawn stays where it is, and as large as it is.
        GetWindowRect(window, out var outer);
        Place(new Edges { Left = outer.Left, Top = content.Top, Right = outer.Right, Bottom = outer.Bottom }, FrameChanged);
    }

    /// <summary>The frame of a window, which has the program's title from then on.</summary>
    public static WindowFrame Of(Window window) => Frames.GetValueOrDefault((nint)window.NativeHandle) ?? new WindowFrame((nint)window.NativeHandle);

    /// <summary>What a pixel of the window belongs to.</summary>
    public Func<int, int, WindowPart>? PartAt { get; set; }
    /// <summary>Hears where the pointer is in the title, or that it left the window: the system does not say that of a title otherwise.</summary>
    public Action<(int X, int Y)?>? PointerMoved { get; set; }
    /// <summary>The window has another size, and its thread is the system's until the button is let go: it is to be drawn at once.</summary>
    public Action? SizeChanged { get; set; }

    /// <summary>Ends the answers of a program that goes before its window.</summary>
    public void Forget() => (PartAt, PointerMoved, SizeChanged) = (null, null, null);

    /// <summary>Sizes what is drawn, in pixels.</summary>
    public void SetSize(uint width, uint height)
    {
        var content = ContentPlace;
        PlaceContent(content.Left, content.Top, (int)width, (int)height);
    }

    /// <summary>Has what is drawn begin at a pixel of the desktop.</summary>
    public void SetPosition(int x, int y)
    {
        var content = ContentPlace;
        PlaceContent(x, y, content.Right - content.Left, content.Bottom - content.Top);
    }

    /// <summary>The frame goes around it, as wide as it is now.</summary>
    private void PlaceContent(int x, int y, int width, int height)
    {
        var content = ContentPlace;
        GetWindowRect(_window, out var outer);
        Place(new Edges
        {
            Left = x + outer.Left - content.Left, Top = y + outer.Top - content.Top,
            Right = x + width + outer.Right - content.Right, Bottom = y + height + outer.Bottom - content.Bottom,
        });
    }

    private void Place(Edges to, uint flags = 0) => SetWindowPos(_window, 0, to.Left, to.Top, to.Right - to.Left, to.Bottom - to.Top, NoOrder | NoActivation | flags);

    /// <summary>Where the part that is drawn is on the desktop.</summary>
    private Edges ContentPlace
    {
        get
        {
            GetClientRect(_window, out var content);
            var corner = default(Point);
            ClientToScreen(_window, ref corner);
            return new Edges { Left = corner.X, Top = corner.Y, Right = corner.X + content.Right, Bottom = corner.Y + content.Bottom };
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Handle(nint window, uint message, nint first, nint second)
    {
        if (!Frames.TryGetValue(window, out var frame)) return DefWindowProcW(window, message, first, second);
        try { return frame.Answer(message, first, second); }
        // Nothing may be thrown into the system's code.
        catch (Exception) { return frame.Before(message, first, second); }
    }

    private nint Answer(uint message, nint first, nint second)
    {
        switch (message)
        {
            case SizeAsked when first != 0:
                var asked = (Edges*)second;
                var top = asked->Top;
                var answer = Before(message, first, second);
                // Of a maximized window the edges are beyond the screen, the one above as well.
                asked->Top = top + (IsZoomed(_window) ? EdgeWidth : 0);
                return answer;
            case PartAsked:
                var part = Before(message, first, second);
                return part == (nint)WindowPart.Content ? PartOf(Within(second)) : part;
            case FramePointerMoved:
                var leaving = new Tracking { Size = (uint)sizeof(Tracking), Flags = OfFrame | WhenLeft, Window = _window };
                TrackMouseEvent(ref leaving);
                var at = Within(second);
                PointerMoved?.Invoke((at.X, at.Y));
                break;
            case FramePointerLeft or PointerLeft:
                PointerMoved?.Invoke(null);
                break;
            case FramePressed or FramePressedTwice when first == (nint)WindowPart.MaximizeButton:
                var pressed = Within(second);
                // The window has the pointer from here on, and hears of the release by itself.
                Before(Pressed, LeftButton, pressed.Y << 16 | pressed.X & 0xFFFF);
                return 0;
            case FrameReleased when first == (nint)WindowPart.MaximizeButton:
                return 0;
            case LoopEntered or LoopLeft:
                _isInLoop = message == LoopEntered;
                break;
            case Resized when _isInLoop:
                Before(message, first, second);
                SizeChanged?.Invoke();
                return 0;
            case FrameDestroyed:
                Frames.Remove(_window);
                break;
        }

        return Before(message, first, second);
    }

    private nint PartOf(Point at)
    {
        // The edge above is within what is drawn, and as thin as it can be: buttons are there too.
        if (!IsZoomed(_window) && at.Y < EdgeWidth / 2)
        {
            GetClientRect(_window, out var content);
            return at.X < EdgeWidth ? TopLeftCorner : at.X >= content.Right - EdgeWidth ? TopRightCorner : TopEdge;
        }

        return (nint)(PartAt?.Invoke(at.X, at.Y) ?? WindowPart.Content);
    }

    /// <summary>A place of the desktop, as a message tells it, in what is drawn.</summary>
    private Point Within(nint place)
    {
        var at = new Point { X = (short)(place & 0xFFFF), Y = (short)(place >> 16 & 0xFFFF) };
        ScreenToClient(_window, ref at);
        return at;
    }

    private nint Before(uint message, nint first, nint second) => CallWindowProcW(_before, _window, message, first, second);

    private int EdgeWidth
    {
        get
        {
            var density = GetDpiForWindow(_window);
            return GetSystemMetricsForDpi(EdgeMetric, density) + GetSystemMetricsForDpi(PaddingMetric, density);
        }
    }

    private struct Edges { public int Left, Top, Right, Bottom; }
    private struct Point { public int X, Y; }
    private struct Tracking { public uint Size, Flags; public nint Window; public uint Rest; }

    [LibraryImport(User)] private static partial nint SetWindowLongPtrW(nint window, int index, nint value);
    [LibraryImport(User)] private static partial nint CallWindowProcW(nint before, nint window, uint message, nint first, nint second);
    [LibraryImport(User)] private static partial nint DefWindowProcW(nint window, uint message, nint first, nint second);
    [LibraryImport(User)] private static partial uint GetDpiForWindow(nint window);
    [LibraryImport(User)] private static partial int GetSystemMetricsForDpi(int index, uint density);
    [LibraryImport(User)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport(User)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Edges edges);
    [LibraryImport(User)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint window, out Edges edges);
    [LibraryImport(User)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint window, ref Point point);
    [LibraryImport(User)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool ScreenToClient(nint window, ref Point point);
    [LibraryImport(User)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool TrackMouseEvent(ref Tracking tracking);
    [LibraryImport(User)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsZoomed(nint window);
}
