// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Text;

var checks = new List<(string Name, Action Run)>
{
    ("typing groups by identifier and undo/redo restores text", TypingUndoRedo),
    ("selection replacement and cursor restoration", SelectionUndo),
    ("backspace and delete respect Unicode text elements", UnicodeDelete),
    ("external view synchronization preserves the current content", ViewSynchronization),
    ("undo memory and entry limits are enforced", BoundedHistory),
    ("document save preserves UTF-8 BOM and CRLF", SaveRoundTrip),
    ("save preserves an external edit and the unsaved buffer", SaveConflict),
    ("line and column mapping uses UTF-16 offsets", PositionMapping),
    ("Tab indentation advances and removes to named stops", IndentationStops),
    ("the line index matches the text after any edit", LineIndexFollowsEdits),
    ("undoing back to the saved text clears the modified mark", SavedState),
    ("words, double clicks and word deletion", Words),
};

static void SaveConflict()
{
    var file = Path.GetTempFileName();
    try
    {
        File.WriteAllText(file, "original");
        var document = EditorDocument.Open(file);
        document.ReplaceText("editor change");
        File.WriteAllText(file, "external change");
        try
        {
            document.Save();
            throw new InvalidOperationException("The save accepted an external modification.");
        }
        catch (IOException)
        {
            Equal("external change", File.ReadAllText(file));
            True(document.IsModified);
            Equal("editor change", document.Text);
        }
    }
    finally { File.Delete(file); }
}

foreach (var (name, run) in checks)
{
    run();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"{checks.Count} editor core checks passed.");

static void TypingUndoRedo()
{
    var buffer = new EditorBuffer();
    foreach (var character in "hello") buffer.Insert(character.ToString(), typed: true);
    buffer.Insert(" ", typed: true);
    foreach (var character in "world") buffer.Insert(character.ToString(), typed: true);
    Equal("hello world", buffer.Text);
    True(buffer.Undo());
    Equal("hello ", buffer.Text);
    True(buffer.Undo());
    Equal("hello", buffer.Text);
    True(buffer.Redo());
    Equal("hello ", buffer.Text);
    True(buffer.Redo());
    Equal("hello world", buffer.Text);
}

static void SelectionUndo()
{
    var buffer = new EditorBuffer("fluxion");
    buffer.Select(0, 7);
    buffer.Insert("Fluxion");
    Equal("Fluxion", buffer.Text);
    Equal(7, buffer.Caret);
    True(buffer.Undo());
    Equal("fluxion", buffer.Text);
    Equal(0, buffer.Anchor);
    Equal(7, buffer.Caret);
}

static void UnicodeDelete()
{
    var buffer = new EditorBuffer("a👩‍💻e\u0301z");
    buffer.Select(buffer.Length, buffer.Length);
    True(buffer.Backspace());
    Equal("a👩‍💻e\u0301", buffer.Text);
    True(buffer.Backspace());
    Equal("a👩‍💻", buffer.Text);
    True(buffer.Backspace());
    Equal("a", buffer.Text);
    buffer.Select(0, 0);
    True(buffer.Delete());
    Equal(string.Empty, buffer.Text);

    var flag = new EditorBuffer("🇭🇺x");
    flag.Select(flag.Length, flag.Length);
    True(flag.Backspace());
    Equal("🇭🇺", flag.Text);
    True(flag.Backspace());
    Equal(string.Empty, flag.Text);
}

static void ViewSynchronization()
{
    var buffer = new EditorBuffer("one\ntwo");
    True(buffer.SynchronizeText("one\nthree"));
    Equal("one\nthree", buffer.Text);
    True(ReferenceEquals(buffer.Text, "one\nthree"));
    True(!buffer.CanUndo);
    True(!buffer.SynchronizeText("one\nthree"));
}

static void BoundedHistory()
{
    var buffer = new EditorBuffer(options: new EditorBufferOptions
    {
        InitialGapCapacity = 8,
        MaximumHistoryEntries = 2,
        MaximumHistoryBytes = 256,
        TypingCoalesceInterval = TimeSpan.Zero,
    });
    buffer.Insert("a");
    buffer.Insert("b");
    buffer.Insert("c");
    True(buffer.HistoryBytes <= 256);
    True(buffer.Undo());
    True(buffer.Undo());
    True(!buffer.Undo());
}

static void SaveRoundTrip()
{
    var folder = Path.Combine(AppContext.BaseDirectory, "editor-document-check");
    Directory.CreateDirectory(folder);
    var path = Path.Combine(folder, "BOM.cs");
    try
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        File.WriteAllBytes(path, encoding.GetPreamble().Concat(encoding.GetBytes("first\r\nsecond\r\n")).ToArray());
        var document = EditorDocument.Open(path);
        Equal("first\nsecond\n", document.Text);
        document.ReplaceText("first\nchanged\n");
        document.Save();
        var saved = File.ReadAllBytes(path);
        True(saved.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Equal("first\r\nchanged\r\n", encoding.GetString(saved, Encoding.UTF8.Preamble.Length, saved.Length - Encoding.UTF8.Preamble.Length));
        True(!EditorDocument.Open(path).IsModified);
    }
    finally
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}

static void PositionMapping()
{
    var path = Path.Combine(AppContext.BaseDirectory, "position-check.cs");
    File.WriteAllText(path, "a👩‍💻\nxyz");
    try
    {
        var document = EditorDocument.Open(path);
        var position = document.PositionAt("a👩‍💻".Length);
        Equal(1, position.Line);
        Equal(5, position.Column);
    }
    finally
    {
        File.Delete(path);
    }
}

static void IndentationStops()
{
    Equal(4, EditorIndentation.SpacesToNextStop(0, 4));
    Equal(1, EditorIndentation.SpacesToNextStop(3, 4));
    Equal(4, EditorIndentation.SpacesToNextStop(4, 4));
    Equal(3, EditorIndentation.SpacesToNextStop(5, 4));
    Equal(4, EditorIndentation.LeadingCharactersToRemove("        ", 4));
    Equal(1, EditorIndentation.LeadingCharactersToRemove("\t  ", 4));
    Equal(0, EditorIndentation.LeadingCharactersToRemove("text", 4));
}

static void LineIndexFollowsEdits()
{
    var random = new Random(7);
    var buffer = new EditorBuffer("one\ntwo\n\nfour");
    string[] pieces = ["", "x", "\n", "a\nb", "\n\n\n", "words in a row"];
    for (var step = 0; step < 4000; step++)
    {
        switch (random.Next(8))
        {
            case 0: buffer.Undo(); break;
            case 1: buffer.Redo(); break;
            default:
                var start = random.Next(buffer.Length + 1);
                buffer.Select(start, Math.Min(buffer.Length, start + random.Next(12)));
                buffer.Insert(pieces[random.Next(pieces.Length)]);
                break;
        }

        var lines = buffer.Text.Split('\n');
        Equal(lines.Length, buffer.LineCount);
        Equal(lines.Max(line => line.Length), buffer.LongestLine);
        var offset = 0;
        for (var line = 0; line < lines.Length; line++)
        {
            Equal(offset, buffer.LineStart(line));
            Equal(offset + lines[line].Length, buffer.LineEnd(line));
            Equal(line, buffer.LineAt(offset + lines[line].Length));
            offset += lines[line].Length + 1;
        }
    }
}

static void SavedState()
{
    var path = Path.Combine(AppContext.BaseDirectory, "saved-state-check.cs");
    File.WriteAllText(path, "text");
    try
    {
        var document = EditorDocument.Open(path);
        document.Insert("a", typed: true);
        True(document.IsModified);
        document.Save();
        document.Insert("b", typed: true);
        True(document.IsModified);
        document.Save();
        True(!document.IsModified);
        document.Insert(" more");
        True(document.IsModified);
        True(document.Buffer.Undo());
        True(!document.IsModified);
        True(document.Buffer.Undo());
        Equal("text", document.Text);
        True(document.IsModified);
        True(document.Buffer.Redo());
        True(!document.IsModified);
    }
    finally
    {
        File.Delete(path);
    }
}

static void Words()
{
    var buffer = new EditorBuffer("var  name.First();\n  next");
    Equal(5, buffer.WordBoundary(0, forward: true));
    Equal(9, buffer.WordBoundary(5, forward: true));
    Equal(5, buffer.WordBoundary(9, forward: false));
    Equal(0, buffer.WordBoundary(5, forward: false));
    Equal(18, buffer.WordBoundary(19, forward: false));
    Equal((5, 9), buffer.WordAt(7));
    Equal((5, 9), buffer.WordAt(9));
    buffer.Select(9, 9);
    True(buffer.DeleteWord(forward: false));
    Equal("var  .First();\n  next", buffer.Text);
    True(buffer.Undo());
    Equal(9, buffer.Caret);
}

static void True(bool value)
{
    if (!value) throw new InvalidOperationException("Expected condition to be true.");
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected <{expected}> but received <{actual}>.");
}
