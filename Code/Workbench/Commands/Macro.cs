// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Text;
using Fluxion.Code.Workbench.Configuration;

namespace Fluxion.Code.Workbench.Commands;

/// <summary>One thing a macro does.</summary>
public sealed record MacroStep
{
    /// <summary>A command's id.</summary>
    public string? Run { get; init; }
    /// <summary>Text that is typed, so that a bracket brings its other half.</summary>
    public string? Type { get; init; }
    /// <summary>Text that is put in as it is.</summary>
    public string? Insert { get; init; }
}

/// <param name="Keys">What plays it, as "Ctrl+K 1", or null.</param>
public sealed record Macro(string Name, string? Keys, MacroStep[] Steps)
{
    public const string CommandPrefix = "macro:";

    public string Command => CommandPrefix + Name;
}

/// <summary>Writes down what is done to the code. What is undone goes from it again.</summary>
public sealed class MacroRecorder
{
    private const string TextCommands = "text.", Undo = "text.undo", Redo = "text.redo", Backspace = "text.backspace", Delete = "text.delete";

    /// <summary>Each step with the state it left its text in. Those from the count on are undone.</summary>
    private readonly List<(MacroStep Step, EditorBuffer Buffer, long State)> _steps = [];
    private int _count;

    /// <summary>Whether a macro can have the command: one that does its work in the code at once.</summary>
    public static bool CanHave(string command) => command is "find.next" or "find.previous" ||
        command.StartsWith(TextCommands, StringComparison.Ordinal) && command is not (Undo or Redo or "text.pasteHistory");

    public void Ran(string command, EditorBuffer buffer)
    {
        if (command is Undo or Redo) Follow(buffer);
        else if (CanHave(command)) Add(new MacroStep { Run = command }, buffer);
    }

    public void Typed(string text, EditorBuffer buffer) => Add(new MacroStep { Type = text }, buffer);

    /// <summary>Text was put in, in place of what was before and after the caret.</summary>
    public void Replaced(int before, int after, string text, EditorBuffer buffer)
    {
        for (var index = 0; index < before; index++) Add(new MacroStep { Run = Backspace }, buffer);
        for (var index = 0; index < after; index++) Add(new MacroStep { Run = Delete }, buffer);
        Add(new MacroStep { Insert = text }, buffer);
    }

    /// <summary>What there is so far, with the letters typed after each other as one.</summary>
    public MacroStep[] Steps
    {
        get
        {
            var steps = new List<MacroStep>();
            foreach (var (step, _, _) in _steps.Take(_count))
            {
                var typed = steps.Count > 0 ? steps[^1].Type : null;
                if (typed is not null && step.Type is { } more) steps[^1] = new MacroStep { Type = typed + more };
                // A letter that was typed and taken back was never there. The first one may have replaced a selection.
                else if (typed is { Length: > 1 } && step.Run == Backspace && NameParts.IsNameLetter(typed[^1])) steps[^1] = new MacroStep { Type = typed[..^1] };
                else steps.Add(step);
            }

            return [.. steps];
        }
    }

    private void Add(MacroStep step, EditorBuffer buffer)
    {
        _steps.RemoveRange(_count, _steps.Count - _count);
        _steps.Add((step, buffer, buffer.State));
        _count++;
    }

    /// <summary>The text went back to an earlier state, or on to a later one: the steps up to it count.</summary>
    private void Follow(EditorBuffer buffer)
    {
        var last = _steps.FindLastIndex(step => step.Buffer == buffer && step.State == buffer.State);
        // Before its first step, or a text with none.
        if (last < 0) last = _steps.FindIndex(step => step.Buffer == buffer) is >= 0 and var first ? first - 1 : _count - 1;
        _count = last + 1;
    }
}

/// <summary>The macros a person has given a name.</summary>
public sealed class MacroList
{
    public const string FileName = "macros.json";

    private MacroList(IReadOnlyList<Macro> all) => All = all;

    public IReadOnlyList<Macro> All { get; }
    /// <summary>Why the file could not be read. It is then not to be written over.</summary>
    public string? Problem { get; private init; }

    /// <summary>The keys that play one, with its command.</summary>
    public IEnumerable<KeyValuePair<string, string>> Keys => All.Where(static macro => macro.Keys is not null).Select(static macro => KeyValuePair.Create(macro.Keys!, macro.Command));

    public static MacroList Load(string? path)
    {
        if (path is null || !File.Exists(path)) return new MacroList([]);
        try
        {
            // What was written by hand may lack a part, or name two the same.
            return WorkbenchData.Read(path, DataJson.Default.MacroArray).Where(static macro => macro is { Name.Length: > 0, Steps: not null })
                .Aggregate(new MacroList([]), static (list, macro) => list.With(macro));
        }
        catch (DataException error) { return new MacroList([]) { Problem = error.InnerException!.Message }; }
    }

    public bool Has(string name) => All.Any(macro => macro.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The list with one more, or with it in place of the one of that name.</summary>
    public MacroList With(Macro macro) => new([.. All.Where(other => !other.Name.Equals(macro.Name, StringComparison.OrdinalIgnoreCase)), macro]);

    public void Save(string path) => UserFile.Write(path, [.. All], DataJson.Default.MacroArray);
}
