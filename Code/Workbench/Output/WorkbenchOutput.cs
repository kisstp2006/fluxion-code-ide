// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;

namespace Fluxion.Code.Workbench.Output;

public sealed record WorkbenchOutputOptions
{
    public int MaximumLines { get; init; } = 2_000;
    public int MaximumCharacters { get; init; } = 1_000_000;
}

public sealed record WorkbenchOutputLine(string Text, byte[] Utf8);

public sealed class WorkbenchOutput(WorkbenchOutputOptions? options = null)
{
    private readonly WorkbenchOutputOptions _options = options ?? new WorkbenchOutputOptions();
    private readonly Queue<WorkbenchOutputLine> _lines = new();
    private int _characters;
    private WorkbenchOutputLine[]? _snapshot;

    public int Count => _lines.Count;
    public IReadOnlyList<WorkbenchOutputLine> Snapshot => _snapshot ??= _lines.ToArray();

    public WorkbenchOutput()
        : this(null)
    {
    }

    public void Add(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_options.MaximumLines <= 0 || _options.MaximumCharacters <= 0)
            throw new InvalidOperationException("Output retention limits must be positive.");
        foreach (var line in message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Length > _options.MaximumCharacters)
            {
                var shortened = line[.._options.MaximumCharacters];
                AddLine(shortened);
                continue;
            }

            AddLine(line);
        }
    }

    public void Clear()
    {
        _lines.Clear();
        _characters = 0;
        _snapshot = [];
    }

    private void AddLine(string line)
    {
        _lines.Enqueue(new WorkbenchOutputLine(line, Encoding.UTF8.GetBytes(line)));
        _characters += line.Length;
        _snapshot = null;
        while (_lines.Count > _options.MaximumLines || _characters > _options.MaximumCharacters)
            _characters -= _lines.Dequeue().Text.Length;
    }
}
