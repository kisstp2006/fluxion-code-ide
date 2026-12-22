// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.EditorCore.Text;

var checks = new List<(string Name, Action Run)>
{
    ("typing groups by identifier and undo/redo restores text", TypingUndoRedo),
    ("selection replacement and cursor restoration", SelectionUndo),
    ("several edits are one step to undo and to do again", EditsTogether),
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
    ("lines are duplicated, moved, deleted and commented", LineCommands),
    ("Enter keeps the indentation and deepens it in braces", NewLines),
    ("brackets and quotes close themselves and find each other", Pairs),
    ("search by text, whole word and pattern", Searching),
    ("the lexer knows comments, strings, numbers and words", Lexing),
    ("changed lines are found, and put back make the old text", ComparedLines),
    ("a reload is an edit, and keeping mine goes over the disk", DiskChanges),
};

static EditorDocument Generated(string text, int caret)
{
    var path = Path.GetTempFileName();
    File.WriteAllText(path, text);
    var document = EditorDocument.Open(path);
    File.Delete(path);
    document.Buffer.Select(caret, caret);
    return document;
}

static void LineCommands()
{
    var rules = new EditingRules { LineComment = "//" };
    var document = Generated("one\ntwo\nthree", 5);
    document.Perform(EditorCommand.MoveLinesUp, false, rules);
    Equal("two\none\nthree", document.Text);
    Equal(1, document.Buffer.Caret);
    document.Perform(EditorCommand.MoveLinesDown, false, rules);
    document.Perform(EditorCommand.MoveLinesDown, false, rules);
    Equal("one\nthree\ntwo", document.Text);
    document.Perform(EditorCommand.DuplicateLines, false, rules);
    Equal("one\nthree\ntwo\ntwo", document.Text);
    document.Perform(EditorCommand.DeleteLines, false, rules);
    Equal("one\nthree\ntwo", document.Text);
    document.Buffer.Select(0, document.Buffer.Length);
    document.Perform(EditorCommand.ToggleComment, false, rules);
    Equal("// one\n// three\n// two", document.Text);
    document.Perform(EditorCommand.ToggleComment, false, rules);
    Equal("one\nthree\ntwo", document.Text);
    document.Buffer.Select(0, document.Buffer.Length);
    document.Perform(EditorCommand.Indent, false, rules);
    Equal("    one\n    three\n    two", document.Text);
    document.Perform(EditorCommand.Unindent, false, rules);
    Equal("one\nthree\ntwo", document.Text);
}

static void NewLines()
{
    var document = Generated("    if (x) {}", 12);
    document.Perform(EditorCommand.NewLine, false, new EditingRules());
    Equal("    if (x) {\n        \n    }", document.Text);
    document.Type("y", new EditingRules());
    document.Perform(EditorCommand.NewLine, false, new EditingRules());
    Equal("    if (x) {\n        y\n        \n    }", document.Text);
    var plain = Generated("  x", 3);
    plain.Perform(EditorCommand.NewLine, false, new EditingRules { KeepIndentation = false });
    Equal("  x\n", plain.Text);
}

static void Pairs()
{
    var rules = new EditingRules();
    var document = Generated(string.Empty, 0);
    document.Type("(", rules);
    Equal("()", document.Text);
    document.Type("\"", rules);
    document.Type("a", rules);
    document.Type("\"", rules);
    document.Type(")", rules);
    Equal("(\"a\")", document.Text);
    Equal(5, document.Buffer.Caret);
    Equal((4, 0), TypedPairs.FindMatch(document.Buffer, 5) ?? default);
    document.Type("[", rules);
    document.Perform(EditorCommand.Backspace, false, rules);
    Equal("(\"a\")", document.Text);
    document.Buffer.Select(0, document.Buffer.Length);
    document.Type("{", rules);
    Equal("{(\"a\")}", document.Text);
    // An apostrophe in a word is no quote.
    var word = Generated("don", 3);
    word.Type("'", rules);
    Equal("don'", word.Text);
}

static void Searching()
{
    const string Text = "Cat cat concat\ncat";
    Equal(4, TextSearch.Create(new SearchQuery("cat"), out _)!.FindAll(Text, 100).Count);
    Equal(3, TextSearch.Create(new SearchQuery("cat", MatchCase: true), out _)!.FindAll(Text, 100).Count);
    Equal(3, TextSearch.Create(new SearchQuery("cat", WholeWord: true), out _)!.FindAll(Text, 100).Count);
    Equal(2, TextSearch.Create(new SearchQuery("cat"), out _)!.FindAll(Text, 2).Count);
    var pattern = TextSearch.Create(new SearchQuery("(c)at", IsPattern: true, MatchCase: true), out _)!;
    Equal("Cat cow concow\ncow", pattern.ReplaceAll(Text, "$1ow", out var count));
    Equal(3, count);
    // Without a pattern the replacement is taken as it stands.
    Equal("$1", TextSearch.Create(new SearchQuery("x"), out _)!.ReplaceAll("x", "$1", out _));
    True(TextSearch.Create(new SearchQuery("(", IsPattern: true), out var problem) is null && problem is not null);
    True(TextSearch.Create(new SearchQuery(string.Empty), out problem) is null && problem is null);
}

static void Lexing()
{
    var language = new LanguageDefinition
    {
        Name = "Test", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/", Quotes = "\"", Keywords = ["if"], Types = ["int"],
    };
    const string Text = "if 42 \"if\" // if\nint /* if\nif */ iffy";
    var found = new SourceLexer(language).Read(Text).Select(run => (Text.Substring(run.Start, run.Length), run.Name)).ToArray();
    Equal(6, found.Length);
    Equal(("if", SourceLexer.Keyword), found[0]);
    Equal(("42", SourceLexer.Number), found[1]);
    Equal(("\"if\"", SourceLexer.Text), found[2]);
    Equal(("// if", SourceLexer.Comment), found[3]);
    Equal(("int", SourceLexer.Type), found[4]);
    Equal(("/* if\nif */", SourceLexer.Comment), found[5]);
}

static void DiskChanges()
{
    var file = Path.GetTempFileName();
    try
    {
        File.WriteAllText(file, "mine");
        var document = EditorDocument.Open(file);
        True(!document.HasChangedOnDisk());
        File.WriteAllText(file, "theirs");
        True(document.HasChangedOnDisk());
        document.Reload();
        Equal("theirs", document.Text);
        True(!document.IsModified && !document.HasChangedOnDisk());
        True(document.Buffer.Undo());
        Equal("mine", document.Text);
        True(document.IsModified);
        File.WriteAllText(file, "theirs again");
        document.KeepOverDisk();
        document.Save();
        Equal("mine", File.ReadAllText(file));
    }
    finally { File.Delete(file); }
}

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

static void EditsTogether()
{
    var buffer = new EditorBuffer("\nvar list = Lis;");
    buffer.MoveTo(15);
    buffer.ReplaceAll([(12, 3, "List"), (0, 0, "using System;\n")], 30);
    Equal("using System;\n\nvar list = List;", buffer.Text);
    Equal(30, buffer.Caret);
    True(buffer.Undo());
    Equal("\nvar list = Lis;", buffer.Text);
    Equal(15, buffer.Caret);
    True(!buffer.CanUndo);
    True(buffer.Redo());
    Equal("using System;\n\nvar list = List;", buffer.Text);
    Equal(30, buffer.Caret);
    True(!buffer.CanRedo);

    var top = new EditorBuffer("Lis");
    top.ReplaceAll([(0, 0, "using System;\n"), (0, 3, "List")], 18);
    Equal("using System;\nList", top.Text);
    Equal(18, top.Caret);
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

static void ComparedLines()
{
    Equal("1,1>1,1", Changes("a\nb\nc", "a\nX\nc"));
    Equal("1,0>1,2", Changes("a\nd", "a\nb\nc\nd"));
    Equal("3,0>3,3", Changes("a()\n{\n}", "a()\n{\n}\nb()\n{\n}"));
    Equal("0,1>0,0 3,0>2,1", Changes("x\ny\nz\nw", "y\nz\nq\nw"));
    Equal("", Changes("", ""));
    var random = new Random(5);
    for (var round = 0; round < 3000; round++)
    {
        // Few different lines make many that are equal, and many different ones hold each other.
        var kinds = random.Next(1, 30);
        var before = string.Join('\n', Enumerable.Range(0, random.Next(0, 25)).Select(_ => random.Next(kinds).ToString()));
        var after = string.Join('\n', before.Split('\n').SelectMany(line => random.Next(6) switch { 0 => [], 1 => [line, random.Next(kinds).ToString()], _ => new[] { line } }));
        var made = after;
        foreach (var change in Enumerable.Reverse(LineDiff.Compare(before, after)))
        {
            var (from, count) = LineDiff.RangeOf(before, change.OldStart, change.OldCount);
            var (start, length) = LineDiff.RangeOf(made, change.NewStart, change.NewCount);
            made = made.Remove(start, length).Insert(start, before.Substring(from, count));
        }

        Equal(before, made);
    }

    // Nothing in common, and nothing to hold on to.
    True(LineDiff.Compare(string.Concat(Enumerable.Range(0, 20_000).Select(static line => line % 2 + "\n")), string.Concat(Enumerable.Range(0, 20_000).Select(static line => line % 3 + 5 + "\n"))).Count > 0);

    static string Changes(string before, string after) =>
        string.Join(' ', LineDiff.Compare(before, after).Select(static change => $"{change.OldStart},{change.OldCount}>{change.NewStart},{change.NewCount}"));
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
