// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Tooling.Contracts;
using Microsoft.Build.Framework;

namespace Fluxion.Code.Tooling.BuildLogger;

public sealed class DiagnosticLogger : ILogger
{
    public LoggerVerbosity Verbosity { get; set; }
    public string? Parameters { get; set; }
    private IEventSource? _source;

    public void Initialize(IEventSource eventSource)
    {
        _source = eventSource;
        eventSource.ErrorRaised += OnError;
        eventSource.WarningRaised += OnWarning;
    }

    public void Shutdown()
    {
        if (_source is not { } source) return;
        source.ErrorRaised -= OnError;
        source.WarningRaised -= OnWarning;
        _source = null;
    }

    private static void OnError(object sender, BuildErrorEventArgs item) =>
        Console.WriteLine(BuildDiagnosticWire.Write(true, item.Code, item.Message, item.File,
            item.LineNumber, item.ColumnNumber, item.ProjectFile));

    private static void OnWarning(object sender, BuildWarningEventArgs item) =>
        Console.WriteLine(BuildDiagnosticWire.Write(false, item.Code, item.Message, item.File,
            item.LineNumber, item.ColumnNumber, item.ProjectFile));
}
