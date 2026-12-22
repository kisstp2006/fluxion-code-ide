// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Runtime.InteropServices;
using Fluxion.Platform;

namespace Fluxion.Code.Workbench.Clipboard;

/// <summary>Where copied text goes to, and comes from.</summary>
public interface IClipboard
{
    string Text { get; }

    /// <param name="html">The same with its colours, for programs that show them.</param>
    void Put(string text, string? html = null);
}

public sealed partial class SystemClipboard(Context context, nint window) : IClipboard
{
    private const string User = "user32", Kernel = "kernel32";
    private const uint UnicodeText = 13, MovableAndZeroed = 0x42;

    public string Text => context.ClipboardText;

    public void Put(string text, string? html = null)
    {
        if (html is null || !TryPut(text, HtmlFormat.Wrap(html))) context.ClipboardText = text;
    }

    /// <summary>Puts both at once, so that nobody sees the one without the other.</summary>
    private bool TryPut(string text, byte[] html)
    {
        if (!OpenClipboard(window)) return false;
        try
        {
            return EmptyClipboard() && Give(UnicodeText, MemoryMarshal.AsBytes($"{text.ReplaceLineEndings("\r\n")}\0".AsSpan()))
                && Give(RegisterClipboardFormatW(HtmlFormat.Name), html);
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static unsafe bool Give(uint format, ReadOnlySpan<byte> bytes)
    {
        var memory = GlobalAlloc(MovableAndZeroed, (nuint)bytes.Length);
        if (memory == 0) return false;
        bytes.CopyTo(new Span<byte>(GlobalLock(memory), bytes.Length));
        GlobalUnlock(memory);
        // The memory is the system's once it was taken.
        if (SetClipboardData(format, memory) != 0) return true;
        GlobalFree(memory);
        return false;
    }

    [LibraryImport(User)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint window);

    [LibraryImport(User)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport(User)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport(User)]
    private static partial nint SetClipboardData(uint format, nint memory);

    [LibraryImport(User, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormatW(string name);

    [LibraryImport(Kernel)]
    private static partial nint GlobalAlloc(uint flags, nuint size);

    [LibraryImport(Kernel)]
    private static unsafe partial void* GlobalLock(nint memory);

    [LibraryImport(Kernel)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint memory);

    [LibraryImport(Kernel)]
    private static partial nint GlobalFree(nint memory);
}
