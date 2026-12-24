// SPDX-License-Identifier: MIT OR Apache-2.0
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Fluxion.Code.Terminal;

/// <summary>A program that runs in a console of the system's without a window: what is typed goes in, what it shows comes out.</summary>
internal sealed unsafe partial class PseudoConsole
{
    private const string Kernel = "kernel32.dll";
    private const uint ExtendedStartup = 0x00080000, UnicodeEnvironment = 0x00000400;
    private const int UsesHandles = 0x00000100;
    private const nuint ConsoleAttribute = 0x00020016;
    private readonly Lock _gate = new();
    private nint _console;

    private PseudoConsole(nint console, SafeFileHandle input, SafeFileHandle output, SafeWaitHandle process) =>
        (_console, Input, Output, Process) = (console, input, output, process);

    /// <summary>What is typed is written here.</summary>
    public SafeFileHandle Input { get; }
    /// <summary>What it shows is read here. It ends when the console is closed.</summary>
    public SafeFileHandle Output { get; }
    public SafeWaitHandle Process { get; }

    public int ExitCode => GetExitCodeProcess(Process, out var code) ? (int)code : -1;

    public static PseudoConsole Start(string commandLine, string directory, int columns, int rows)
    {
        Check(CreatePipe(out var itsInput, out var input, 0, 0));
        Check(CreatePipe(out var output, out var itsOutput, 0, 0));
        using (itsInput)
        using (itsOutput)
        {
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(SizeOf(columns, rows), itsInput, itsOutput, 0, out var console));
            try
            {
                return new PseudoConsole(console, input, output, StartProcess(console, commandLine, directory));
            }
            catch
            {
                ClosePseudoConsole(console);
                input.Dispose();
                output.Dispose();
                throw;
            }
        }
    }

    private static SafeWaitHandle StartProcess(nint console, string commandLine, string directory)
    {
        nuint size = 0;
        InitializeProcThreadAttributeList(null, 1, 0, ref size);
        var attributes = stackalloc byte[(int)size];
        Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref size));
        try
        {
            Check(UpdateProcThreadAttribute(attributes, 0, ConsoleAttribute, (void*)console, (nuint)sizeof(nint), null, null));
            // Whether Ctrl+C is ignored is handed down, and this program may have been started so.
            _ = SetConsoleCtrlHandler(0, 0);
            // Handles of none: else the program would write into those this one was started with.
            var startup = new StartupInformation { Size = sizeof(StartupInformation), Flags = UsesHandles, Attributes = attributes };
            ProcessInformation made;
            // The system writes into the command line while it reads it.
            fixed (char* command = (commandLine + '\0').ToCharArray())
            fixed (char* folder = directory)
                Check(CreateProcessW(null, command, 0, 0, 0, ExtendedStartup | UnicodeEnvironment, 0, folder, &startup, &made));
            CloseHandle(made.Thread);
            return new SafeWaitHandle(made.Process, ownsHandle: true);
        }
        finally
        {
            DeleteProcThreadAttributeList(attributes);
        }
    }

    public void Resize(int columns, int rows)
    {
        lock (_gate)
            if (_console != 0) _ = ResizePseudoConsole(_console, SizeOf(columns, rows));
    }

    /// <summary>Closes it with everything that runs in it. It may wait until its output is read to the end.</summary>
    public void Close()
    {
        nint console;
        lock (_gate) (console, _console) = (_console, 0);
        if (console != 0) ClosePseudoConsole(console);
    }

    /// <summary>Ends the program that was started in it, without asking.</summary>
    public void Stop()
    {
        try { _ = TerminateProcess(Process, 1); }
        catch (ObjectDisposedException)
        {
            // It ended in this moment.
        }
    }

    private static uint SizeOf(int columns, int rows) => (uint)(ushort)Math.Min(columns, short.MaxValue) | (uint)Math.Min(rows, short.MaxValue) << 16;

    private static void Check(int succeeded)
    {
        if (succeeded == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInformation
    {
        public int Size;
        private readonly nint _reserved, _desktop, _title;
        private readonly int _x, _y, _width, _height, _columns, _rows, _fill;
        public int Flags;
        private readonly short _show, _moreSize;
        private readonly nint _more, _input, _output, _error;
        public byte* Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [LibraryImport(Kernel)]
    private static partial int SetConsoleCtrlHandler(nint handler, int add);
    [LibraryImport(Kernel, SetLastError = true)]
    private static partial int CreatePipe(out SafeFileHandle read, out SafeFileHandle write, nint security, int size);
    [LibraryImport(Kernel)]
    private static partial int CreatePseudoConsole(uint size, SafeFileHandle input, SafeFileHandle output, uint flags, out nint console);
    [LibraryImport(Kernel)]
    private static partial int ResizePseudoConsole(nint console, uint size);
    [LibraryImport(Kernel)]
    private static partial void ClosePseudoConsole(nint console);
    [LibraryImport(Kernel)]
    private static partial int TerminateProcess(SafeWaitHandle process, uint code);
    [LibraryImport(Kernel, SetLastError = true)]
    private static partial int InitializeProcThreadAttributeList(byte* list, int count, int flags, ref nuint size);
    [LibraryImport(Kernel, SetLastError = true)]
    private static partial int UpdateProcThreadAttribute(byte* list, uint flags, nuint attribute, void* value, nuint size, void* previous, nuint* returned);
    [LibraryImport(Kernel)]
    private static partial void DeleteProcThreadAttributeList(byte* list);
    [LibraryImport(Kernel, SetLastError = true)]
    private static partial int CreateProcessW(char* application, char* commandLine, nint processSecurity, nint threadSecurity, int inherit, uint flags,
        nint environment, char* directory, StartupInformation* startup, ProcessInformation* made);
    [LibraryImport(Kernel, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeWaitHandle process, out uint code);
    [LibraryImport(Kernel)]
    private static partial int CloseHandle(nint handle);
}
