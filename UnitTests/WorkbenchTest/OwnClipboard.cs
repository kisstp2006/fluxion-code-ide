// SPDX-License-Identifier: MIT OR Apache-2.0
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>A clipboard of this program alone, so that a test leaves the person's as it is: each window station has one.</summary>
internal static class OwnClipboard
{
    private const string User = "user32", Kernel = "kernel32";
    private const uint AllOfStation = 0x37F, AllOfDesktop = 0x1FF;

    /// <summary>Runs a test on a thread of the station.</summary>
    public static void Run(Action test)
    {
        Exception? failure = null;
        var before = GetProcessWindowStation();
        var station = Made(CreateWindowStationW(null, 0, AllOfStation, 0));
        True(SetProcessWindowStation(station));
        try
        {
            var desktop = Made(CreateDesktopW("clipboard", 0, 0, 0, AllOfDesktop, 0));
            var thread = new Thread(() =>
            {
                try
                {
                    True(SetThreadDesktop(desktop));
                    test();
                }
                catch (Exception error) { failure = error; }
            });
            thread.Start();
            thread.Join();
            CloseDesktop(desktop);
        }
        finally
        {
            True(SetProcessWindowStation(before));
            CloseWindowStation(station);
        }

        if (failure is not null) throw new InvalidOperationException("The clipboard's test failed.", failure);
    }

    public static string TextOf(uint format, Encoding encoding)
    {
        True(OpenClipboard(0));
        try
        {
            var memory = Made(GetClipboardData(format));
            var bytes = new byte[(int)GlobalSize(memory)];
            Marshal.Copy(GlobalLock(memory), bytes, 0, bytes.Length);
            GlobalUnlock(memory);
            return encoding.GetString(bytes).TrimEnd('\0');
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static nint Made(nint handle) => handle != 0 ? handle : throw new Win32Exception();

    private static void True(bool done)
    {
        if (!done) throw new Win32Exception();
    }

    [DllImport(User)] private static extern nint GetProcessWindowStation();
    [DllImport(User, SetLastError = true)] private static extern bool SetProcessWindowStation(nint station);
    [DllImport(User, CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowStationW(string? name, uint flags, uint access, nint security);
    [DllImport(User)] private static extern bool CloseWindowStation(nint station);
    [DllImport(User, CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport(User, SetLastError = true)] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport(User)] private static extern bool CloseDesktop(nint desktop);
    [DllImport(User, SetLastError = true)] private static extern bool OpenClipboard(nint window);
    [DllImport(User, SetLastError = true)] private static extern nint GetClipboardData(uint format);
    [DllImport(User)] private static extern bool CloseClipboard();
    [DllImport(User, CharSet = CharSet.Unicode)] public static extern uint RegisterClipboardFormatW(string name);
    [DllImport(Kernel)] private static extern nint GlobalLock(nint memory);
    [DllImport(Kernel)] private static extern bool GlobalUnlock(nint memory);
    [DllImport(Kernel)] private static extern nuint GlobalSize(nint memory);
}
