// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text;
using Fluxion.Code.EditorCore.Commands;
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Search;
using Fluxion.Code.EditorCore.Tests;
using Fluxion.Code.EditorCore.Text;
using static Fluxion.Code.EditorCore.Tests.Expect;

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
    ("what is copied starts at the left", CopiedPieces),
    ("the words around a place come by how near they are", WordsNearby),
    ("a word is completed from those nearby, and another each time", WordsCompleted),
    ("a save waits for a program that reads the file for a moment", SaveWhileRead),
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
    ("several carets type, delete and undo as one", SeveralCarets),
    ("carets at random places edit what a single one would", RandomCarets),
    ("lines fold by their depth, with the braces around them", Folding),
    ("rows skip folded lines and keep empty ones", RowsOfLines),
    ("an untitled document is saved as a file, and another file is taken over", SaveAs),
    ("changed lines are found, and put back make the old text", ComparedLines),
    ("a reload is an edit, and keeping mine goes over the disk", DiskChanges),
    ("a line opens above and below, as deep as it should be", OpenLines),
    ("words swap with their neighbour, and go on with the caret", SwapWords),
    ("spaces around the caret go, but for one between words", DeleteSpaces),
    ("letters change their case, and names their style", Cases),
    ("lines join with one space, and strings into one", JoinLines),
    ("lines of several carets move together", MoveLinesOfCarets),
    ("words can stop at the parts of a name", PartsOfNames),
    ("the selection grows by word, call, statement and block, and shrinks back", GrowInCode),
    ("the selection grows through data, indented text and plain text", GrowInData),
    ("the selection grows at each caret", GrowAtCarets),
    ("the selection grows to all of any text, and never past its ends", GrowAnywhere),
    ("the caret goes to the start and the end of a block", BlockEnds),
    ("tabs indent where a file has them", TabsAndSpaces),
    ("a file's indentation comes from .editorconfig or its text", FileIndentations),
    ("several edits made together are one step, with the carets there were", Together),
    ("Markdown is read into headings, texts and code", MarkdownTests.Blocks),
    ("Markdown lists and quotes stand in each other", MarkdownTests.Lists),
    ("Markdown tables have rows of cells", MarkdownTests.Tables),
    ("Markdown words are strong, slanted, code or links", MarkdownTests.Runs),
    ("no Markdown takes long to read", MarkdownTests.Hostile),
};
checks.AddRange(ViewTests.All);

static LanguageDefinition CSharp() => new() { Name = "C#", LineComment = "//", BlockCommentStart = "/*", BlockCommentEnd = "*/", Quotes = "\"'", StatementEnd = ";" };

// A bar is where a caret is.
static EditorDocument At(string marked)
{
    var parts = marked.Split('|');
    var document = Generated(string.Concat(parts), 0);
    var carets = new List<CaretRange>();
    var offset = 0;
    foreach (var part in parts.AsSpan(0, parts.Length - 1)) carets.Add(new CaretRange(offset += part.Length, offset));
    document.Buffer.SetCarets(carets[0], carets.Skip(1));
    return document;
}

static string Marked(EditorDocument document)
{
    var text = document.Text;
    foreach (var caret in document.Buffer.OtherCarets.Append(document.Buffer.MainCaret).OrderByDescending(static caret => caret.Caret)) text = text.Insert(caret.Caret, "|");
    return text;
}

// Does a command, and sees that one undo takes it back with the carets.
static void Does(string before, EditorCommand command, string after)
{
    var document = At(before);
    True(document.Perform(command, false, new EditingRules { Language = CSharp() }));
    Equal(after, Marked(document));
    True(document.Buffer.Undo());
    Equal(before, Marked(document));
}

static void DoesNothing(string text, EditorCommand command)
{
    var document = At(text);
    True(!document.Perform(command, false, new EditingRules { Language = CSharp() }));
    Equal(text, Marked(document));
}

static void OpenLines()
{
    Does("  o|ne\ntwo", EditorCommand.LineBelow, "  one\n  |\ntwo");
    Does("  o|ne {\n  }", EditorCommand.LineBelow, "  one {\n      |\n  }");
    Does("  o|ne\ntwo", EditorCommand.LineAbove, "  |\n  one\ntwo");
    Does("a|\nb\nc|", EditorCommand.LineBelow, "a\n|\nb\nc\n|");
    Does("a|\nb\nc|", EditorCommand.LineAbove, "|\na\nb\n|\nc");
}

static void SwapWords()
{
    Does("call(fi|rst, second)", EditorCommand.SwapWords, "call(second, first|)");
    Does("one two th|ree", EditorCommand.SwapWords, "one three two|");
    Does("one  |  two", EditorCommand.SwapWords, "two    one|");
    Does("|a b\nc| d", EditorCommand.SwapWords, "b a|\nd c|");
    DoesNothing("one|\ntwo", EditorCommand.SwapWords);
}

static void DeleteSpaces()
{
    Does("a   |  b", EditorCommand.DeleteSpaces, "a |b");
    Does("(  |b)", EditorCommand.DeleteSpaces, "(|b)");
    Does("x\n    |y  \nz", EditorCommand.DeleteSpaces, "x\n|y  \nz");
    Does("x  |\ny | z  ;", EditorCommand.DeleteSpaces, "x|\ny |z  ;");
    DoesNothing("a |b", EditorCommand.DeleteSpaces);
    DoesNothing("a|b", EditorCommand.DeleteSpaces);
    var document = Generated("a   b  (  c", 0);
    document.Buffer.SelectAll();
    True(document.Perform(EditorCommand.DeleteSpaces, false, new EditingRules()));
    Equal("a b(c", document.Text);
}

static void Cases()
{
    Does("one t|wo", EditorCommand.UpperCase, "one T|WO");
    Does("ONE T|WO", EditorCommand.LowerCase, "ONE t|wo");
    Does("_max|LineWidth", EditorCommand.SnakeCase, "_max|_line_width");
    Does("XMLReader2|", EditorCommand.CamelCase, "xmlReader2|");
    Does("max_line|_width", EditorCommand.PascalCase, "MaxLineW|idth");
    Does("on|e tw|o", EditorCommand.UpperCase, "ON|E TW|O");
    DoesNothing("a + |  b", EditorCommand.UpperCase);
    var document = Generated("first_name, last_name", 0);
    document.Buffer.Select(document.Buffer.Length, 0);
    True(document.Perform(EditorCommand.PascalCase, false, new EditingRules()));
    Equal("FirstName, LastName", document.Text);
    Equal(new CaretRange(document.Buffer.Length, 0), document.Buffer.MainCaret);
}

static void JoinLines()
{
    Does("on|e  \n    two", EditorCommand.JoinLines, "one| two");
    Does("call(|\n    one)", EditorCommand.JoinLines, "call(|one)");
    Does("|items\n    .First()", EditorCommand.JoinLines, "items|.First()");
    Does("|one\n\nthree", EditorCommand.JoinLines, "one|\nthree");
    Does("  // o|ne\n  // two", EditorCommand.JoinLines, "  // one| two");
    Does("var text = \"o|ne \" +\n    \"two\";", EditorCommand.JoinLines, "var text = \"one |two\";");
    Does("Say($\"{o|ne}\"\n    + $\"two\");", EditorCommand.JoinLines, "Say($\"{one}|two\");");
    Does("Say(\"o|ne\" +\n    $\"{two}\");", EditorCommand.JoinLines, "Say(\"one\" +| $\"{two}\");");
    Does("a|\nb\nc|\nd", EditorCommand.JoinLines, "a| b\nc| d");
    DoesNothing("one|", EditorCommand.JoinLines);
    var document = Generated("a\nb\nc\nd", 0);
    document.Buffer.Select(0, 5);
    True(document.Perform(EditorCommand.JoinLines, false, new EditingRules()));
    Equal("a b c\nd", document.Text);
}

static void MoveLinesOfCarets()
{
    Does("a|\nb\nc|\nd", EditorCommand.MoveLinesDown, "b\na|\nd\nc|");
    Does("a\nb|\nc|\nd", EditorCommand.MoveLinesUp, "b|\nc|\na\nd");
    Does("a\n|b|b\nc", EditorCommand.MoveLinesDown, "a\nc\n|b|b");
    DoesNothing("a|\nb|", EditorCommand.MoveLinesDown);
}

static void PartsOfNames()
{
    var rules = new EditingRules { StopsInNames = true };
    var document = At("|_maxXMLWidth2_new  end");
    var stops = new List<int>();
    while (document.Buffer.Caret < document.Buffer.Length)
    {
        document.Perform(EditorCommand.WordRight, false, rules);
        stops.Add(document.Buffer.Caret);
    }

    Equal("1 4 7 14 19 22", string.Join(' ', stops));
    var back = new List<int>();
    while (document.Buffer.Caret > 0)
    {
        document.Perform(EditorCommand.WordLeft, false, rules);
        back.Add(document.Buffer.Caret);
    }

    Equal("19 14 7 4 1 0", string.Join(' ', back));
    document = At("oneTwo|Three fourFive|");
    document.Perform(EditorCommand.DeleteWordLeft, false, rules);
    Equal("one|Three four|", Marked(document));
    document.Perform(EditorCommand.DeleteWordLeft, false, new EditingRules());
    Equal("|Three |", Marked(document));
}

static void Together()
{
    var document = At("a|b|");
    var buffer = document.Buffer;
    document.Insert("x", typed: true);
    True(buffer.Together(() => document.Insert("y", typed: true) && document.Perform(EditorCommand.LineEnd, false, new EditingRules()) && document.Insert("z")));
    Equal("axybxyz|", Marked(document));
    True(buffer.Undo());
    Equal("ax|bx|", Marked(document));
    True(buffer.Redo());
    Equal("axybxyz|", Marked(document));
    True(buffer.Undo() && buffer.Undo());
    Equal("a|b|", Marked(document));
}

// Grows the selection step by step, and shrinks it back the same way.
static void Grows(LanguageDefinition? language, string marked, params string[] steps)
{
    var rules = new EditingRules { Language = language };
    var document = At(marked);
    var buffer = document.Buffer;
    var start = buffer.MainCaret;
    foreach (var step in steps)
    {
        True(document.Perform(EditorCommand.GrowSelection, false, rules));
        Equal(step, buffer.SelectedText);
    }

    True(!document.Perform(EditorCommand.GrowSelection, false, rules));
    foreach (var step in steps.Reverse().Skip(1))
    {
        True(document.Perform(EditorCommand.ShrinkSelection, false, rules));
        Equal(step, buffer.SelectedText);
    }

    True(document.Perform(EditorCommand.ShrinkSelection, false, rules));
    Equal(start, buffer.MainCaret);
    True(!document.Perform(EditorCommand.ShrinkSelection, false, rules));
}

static void GrowInCode()
{
    const string If = "if (a > 1)\n        {\n            Say(b.Trim(), \"one (two\", a + 1);\n        }\n        else { }";
    const string Method = "void M(int a, Map<int, int> b)\n    {\n        " + If + "\n        // a note\n    }";
    const string Class = "class A\n{\n    int x = 1;\n\n    " + Method + "\n}";
    const string File = "using N;\n#nullable enable\n" + Class;
    Grows(CSharp(), File.Replace("Trim", "Tr|im"), "Trim", "b.Trim()", "b.Trim(), \"one (two\", a + 1", "(b.Trim(), \"one (two\", a + 1)", "Say(b.Trim(), \"one (two\", a + 1)",
        "Say(b.Trim(), \"one (two\", a + 1);", "{\n            Say(b.Trim(), \"one (two\", a + 1);\n        }", If, If + "\n        // a note", Method["void M(int a, Map<int, int> b)\n    ".Length..], Method,
        "int x = 1;\n\n    " + Method, Class["class A\n".Length..], Class, File);
    Grows(CSharp(), "Say(\"one t|wo\");", "two", "one two", "\"one two\"", "(\"one two\")", "Say(\"one two\")", "Say(\"one two\");");
    Grows(CSharp(), "void M(int a, Map<int, i|nt> b) { }", "int", "Map<int, int> b", "int a, Map<int, int> b", "(int a, Map<int, int> b)", "M(int a, Map<int, int> b)", "void M(int a, Map<int, int> b) { }");
    Grows(CSharp(), "items\n    .Where(x)\n    .Fi|rst();", "First", "items\n    .Where(x)\n    .First()", "items\n    .Where(x)\n    .First();");
    Grows(CSharp(), "a();\n// one no|te\nb();", "note", "one note", "// one note", "// one note\nb();", "a();\n// one note\nb();");
    Grows(CSharp(), "do { a|(); } while (b);\nc();", "a", "a()", "a();", "{ a(); }", "do { a(); } while (b);", "do { a(); } while (b);\nc();");
}

static void GrowInData()
{
    var json = new LanguageDefinition { Name = "JSON", Quotes = "\"", QuotedNames = true };
    Grows(json, "{ \"a\": 1, \"b\": [1, 2|2, 3] }", "22", "1, 22, 3", "[1, 22, 3]", "\"b\": [1, 22, 3]", "\"a\": 1, \"b\": [1, 22, 3]", "{ \"a\": 1, \"b\": [1, 22, 3] }");
    var python = new LanguageDefinition { Name = "Python", LineComment = "#", Quotes = "\"'", LongQuotes = ["\"\"\""] };
    Grows(python, "def f(a):\n    if a:\n        s|ay(a)\n    done()\nend()", "say", "say(a)", "if a:\n        say(a)", "def f(a):\n    if a:\n        say(a)\n    done()", "def f(a):\n    if a:\n        say(a)\n    done()\nend()");
    Grows(null, "One line.\nAnother o|ne.", "one", "Another one.", "One line.\nAnother one.");
}

static void GrowAtCarets()
{
    var document = At("a(on|e, 2);\nb(tw|o, 3);");
    var rules = new EditingRules { Language = CSharp() };
    True(document.Perform(EditorCommand.GrowSelection, false, rules));
    Equal("one\ntwo", document.Buffer.SelectedText);
    True(document.Perform(EditorCommand.GrowSelection, false, rules));
    Equal("one, 2\ntwo, 3", document.Buffer.SelectedText);
    True(document.Perform(EditorCommand.ShrinkSelection, false, rules));
    Equal("one\ntwo", document.Buffer.SelectedText);
    document.Insert("x");
    Equal("a(x, 2);\nb(x, 3);", document.Text);
    // What it grew from is not there any more.
    True(!document.Perform(EditorCommand.ShrinkSelection, false, rules));
}

static void GrowAnywhere()
{
    const string Letters = "ab \n(){}[]<>,;.\"'/*#";
    var random = new Random(3);
    for (var round = 0; round < 3000; round++)
    {
        var text = string.Concat(Enumerable.Range(0, random.Next(1, 80)).Select(_ => Letters[random.Next(Letters.Length)]));
        var document = EditorDocument.CreateUntitled("Untitled");
        document.Insert(text);
        var rules = new EditingRules { Language = random.Next(3) == 0 ? null : CSharp() };
        var at = random.Next(text.Length + 1);
        document.Buffer.Select(at, at);
        var length = 0;
        while (document.Perform(EditorCommand.GrowSelection, false, rules))
        {
            var grown = document.Buffer.MainCaret;
            True(grown.Start <= at && grown.End >= at && grown.End - grown.Start > length);
            length = grown.End - grown.Start;
        }

        Equal(text.Length, length);
        document.Perform(EditorCommand.BlockStart, false, rules);
        document.Perform(EditorCommand.BlockEnd, false, rules);
    }

    // A long text without any depth is not looked through again for each of its lines.
    var flat = At(string.Concat(Enumerable.Repeat("line\n", 100_000)) + "|end");
    var watch = System.Diagnostics.Stopwatch.StartNew();
    while (flat.Perform(EditorCommand.GrowSelection, false, new EditingRules())) { }
    True(watch.Elapsed < TimeSpan.FromSeconds(2));
}

static void BlockEnds()
{
    var rules = new EditingRules { Language = CSharp() };
    var document = At("a { b(\"}\"); { c| } d } e");
    Goes(EditorCommand.BlockStart, "a { b(\"}\"); |{ c } d } e");
    Goes(EditorCommand.BlockStart, "a |{ b(\"}\"); { c } d } e");
    True(!document.Perform(EditorCommand.BlockStart, false, rules));
    document = At("{ a| }\n{ b| }");
    Goes(EditorCommand.BlockEnd, "{ a }|\n{ b }|");
    document = At("one\n  t|wo\n  three\nfour");
    rules = new EditingRules();
    Goes(EditorCommand.BlockEnd, "one\n  two\n  three|\nfour");
    Goes(EditorCommand.BlockStart, "|one\n  two\n  three\nfour");
    document = At("{ a| }");
    True(document.Perform(EditorCommand.BlockEnd, extendSelection: true, rules));
    Equal(" }", document.Buffer.SelectedText);

    void Goes(EditorCommand command, string to)
    {
        True(document.Perform(command, false, rules));
        Equal(to, Marked(document));
    }
}

static void TabsAndSpaces()
{
    var rules = new EditingRules { UsesTabs = true, Language = CSharp() };
    var document = At("\tif (a) {|\n\t}");
    document.Perform(EditorCommand.NewLine, false, rules);
    Equal("\tif (a) {\n\t\t|\n\t}", Marked(document));
    document.Perform(EditorCommand.Indent, false, rules);
    Equal("\tif (a) {\n\t\t\t|\n\t}", Marked(document));
    document.Buffer.SelectAll();
    document.Perform(EditorCommand.Indent, false, rules);
    Equal("\t\tif (a) {\n\t\t\t\t\n\t\t}", document.Text);
    document.Perform(EditorCommand.Unindent, false, rules);
    Equal("\tif (a) {\n\t\t\t\n\t}", document.Text);
}

static void FileIndentations()
{
    Equal(new FileIndentation(true, null), FileIndentation.Detect("a\n\tb\n\t\tc\n  d"));
    Equal(new FileIndentation(false, 2), FileIndentation.Detect("a\n  b\n    c\n  d\n      e\n"));
    Equal(new FileIndentation(false, 4), FileIndentation.Detect("/*\n * a\n * b\n */\nclass A\n{\n    b(c,\n      d);\n\n    e\n    {\n        f\n    }\n}\n"));
    Equal(default, FileIndentation.Detect("a\nb\n c"));

    var root = Directory.CreateTempSubdirectory("fluxion-code-test-").FullName;
    try
    {
        Directory.CreateDirectory(Path.Combine(root, "sub", "deep"));
        File.WriteAllText(Path.Combine(root, ".editorconfig"), "[*]\nindent_style = tab\n");
        File.WriteAllText(Path.Combine(root, "sub", ".editorconfig"), """
            # The one above does not count.
            root = true
            [*]
            Indent_Style = Space
            indent_size = 4
            [*.{json,yml}]
            indent_size = 2 
            [Make[Ff]ile]
            indent_style = tab
            indent_size = tab
            tab_width = 8
            [deep/**.txt]
            indent_size = 3
            [part{1..3}.c]
            indent_size = 6
            [*.md]
            indent_size = unset
            """);
        File.WriteAllText(Path.Combine(root, "sub", "deep", ".editorconfig"), "[*.cs]\nindent_size = 5\n");
        Equal(new FileIndentation(true, null), Of("a.cs"));
        Equal(new FileIndentation(false, 4), Of("sub/a.cs"));
        Equal(new FileIndentation(false, 5), Of("sub/deep/a.cs"));
        Equal(new FileIndentation(false, 2), Of("sub/deep/a.yml"));
        Equal(new FileIndentation(true, 8), Of("sub/Makefile"));
        Equal(new FileIndentation(false, 3), Of("sub/deep/a.txt"));
        Equal(new FileIndentation(false, 4), Of("sub/a.txt"));
        Equal(new FileIndentation(false, 6), Of("sub/part2.c"));
        Equal(new FileIndentation(false, 4), Of("sub/part4.c"));
        Equal(new FileIndentation(false, null), Of("sub/a.md"));

        FileIndentation Of(string path) => FileIndentation.Of(EditorConfig.Read(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))));
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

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
    var rules = new EditingRules { Language = CSharp() };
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
    var raw = new SourceLexer(language with { LongQuotes = ["\"\"\""] }).Read("\"\"\"a \"b\"\nif\"\"\" if");
    Equal((14, SourceLexer.Text), (raw[0].Length, raw[0].Name));
    Equal((15, SourceLexer.Keyword), (raw[1].Start, raw[1].Name));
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

static void CopiedPieces()
{
    Equal("if (a)\n{\n    b();\n}", Copied("|    if (a)\n    {\n        b();\n    }|"));
    Equal("if (a)\n{\n    b();\n}", Copied("    |if (a)\n    {\n        b();\n    }|"));
    Equal("(a,\n    b)", Copied("    call|(a,\n        b)|;"));
    Equal("a;\n\nb;\n", Copied("|\ta;\n\n\tb;\n|"));
    Equal("\n\n  b;", Copied("  a;|\n\n    b;|"));
    // Tabs and spaces are not taken for each other.
    Equal("\ta;\n    b;", Copied("|\ta;\n    b;|"));
    Equal("    a;\n  b;\nc;", Copied("|    a;\n  b;\nc;|"));
    Equal("  ", Copied("  |  |"));
    Equal("b", Copied("    a = |b| + c;"));
    // Without a selection it is the whole line.
    Equal("a;\n", Copied("    a;|\n    b;"));
    Equal("    a;\n", Copied("    a;|\n    b;", trims: false));
    Equal("        b();\n    }", Copied("|        b();\n    }|", trims: false));
    Equal("    b();\n}", Copied("|        b();\n    }|"));

    // Several carets are a line each, as they are.
    var each = At("|a = 1;\n|b = 2;");
    each.Buffer.SetCarets(new CaretRange(0, 1), [new CaretRange(7, 8)]);
    Equal("a\nb", CopiedText.Join(each.Buffer, CopiedText.Pieces(each.Buffer, trims: true)));

    string Copied(string marked, bool trims = true)
    {
        var parts = marked.Split('|');
        var buffer = new EditorBuffer(string.Concat(parts));
        buffer.Select(parts[0].Length, parts[0].Length + (parts.Length > 2 ? parts[1].Length : 0));
        return CopiedText.Join(buffer, CopiedText.Pieces(buffer, trims));
    }
}

static void WordsNearby()
{
    Equal("counter,const,count,total,contact", Nearby("total count\ncounter |co|\nconst counter 12 x 3d contact"));
    Equal("b_2,größe", Nearby("größe b_2 ||"));
    Equal("", Nearby("||"));

    // A long text is looked at only so far around.
    var buffer = new EditorBuffer("first " + string.Concat(Enumerable.Range(0, 200_000).Select(static number => $"word{number}\n")));
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var words = NearbyWords.Around(buffer, 0, 0);
    True(words[0] == "first" && words[1] == "word0" && words.Count is > 100 and < 100_000 && words.All(static word => word == "first" || word.StartsWith("word")));
    True(watch.ElapsedMilliseconds < 200);

    static string Nearby(string marked)
    {
        var parts = marked.Split('|');
        return string.Join(',', NearbyWords.Around(new EditorBuffer(string.Concat(parts)), parts[0].Length, parts[0].Length + parts[1].Length));
    }
}

static void WordsCompleted()
{
    var document = At("count const\nco|\nCounter");
    foreach (var expected in (string[])["const", "count", "Counter", "co", "const", "count"])
    {
        True(Complete(document));
        Equal($"count const\n{expected}|\nCounter", Marked(document));
    }

    // However often it was asked again, it is one step.
    True(document.Buffer.Undo());
    Equal("count const\nco|\nCounter", Marked(document));

    // What was typed since begins another word.
    document = At("alpha beta a|");
    True(Complete(document) && document.Insert(" b", typed: true) && Complete(document));
    Equal("alpha beta alpha beta|", Marked(document));

    // Each caret completes its own word.
    document = At("alpha beta\na| b|");
    True(Complete(document));
    Equal("alpha beta\nalpha| beta|", Marked(document));
    True(Complete(document));
    Equal("alpha beta\na| b|", Marked(document));

    document = At("alpha z|");
    True(!Complete(document));
    document = At("alpha |");
    True(!Complete(document));

    static bool Complete(EditorDocument document) => document.Perform(EditorCommand.CompleteWord, false, new EditingRules());
}

static void SaveWhileRead()
{
    var path = Path.GetTempFileName();
    try
    {
        var document = EditorDocument.Open(path);
        document.Insert("new");
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var closing = Task.Delay(100).ContinueWith(_ => reader.Dispose());
        document.Save();
        closing.Wait();
        Equal("new", File.ReadAllText(path));
        True(!document.IsModified);
    }
    finally
    {
        File.Delete(path);
    }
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

static void SeveralCarets()
{
    var rules = new EditingRules();
    var document = EditorDocument.CreateUntitled("Untitled");
    document.Insert("int a;\nint b;\nint c;\n");
    var buffer = document.Buffer;
    buffer.Select(1, 1);
    True(document.Perform(EditorCommand.SelectNextOccurrence, false, rules));
    Equal("int", buffer.SelectedText);
    True(document.Perform(EditorCommand.SelectNextOccurrence, false, rules));
    Equal("int\nint", buffer.SelectedText);
    True(document.Perform(EditorCommand.SelectAllOccurrences, false, rules));
    Equal(2, buffer.OtherCarets.Count);
    True(!document.Perform(EditorCommand.SelectNextOccurrence, false, rules));
    foreach (var letter in "var") document.Type(letter.ToString(), rules);
    Equal("var a;\nvar b;\nvar c;\n", document.Text);
    True(buffer.Undo());
    Equal("int a;\nint b;\nint c;\n", document.Text);
    Equal("int\nint\nint", buffer.SelectedText);
    True(buffer.Redo());
    Equal("var a;\nvar b;\nvar c;\n", document.Text);
    Equal(2, buffer.OtherCarets.Count);
    document.Perform(EditorCommand.LineEnd, false, rules);
    document.Perform(EditorCommand.Backspace, false, rules);
    document.Type("(", rules);
    Equal("var a()\nvar b()\nvar c()\n", document.Text);
    document.Type(")", rules);
    document.Insert("1\n2\n3\n");
    Equal("var a()1\nvar b()2\nvar c()3\n", document.Text);
    document.Perform(EditorCommand.ToggleComment, false, rules with { Language = CSharp() });
    Equal("// var a()1\n// var b()2\n// var c()3\n", document.Text);
    document.Perform(EditorCommand.LineStart, false, rules);
    document.Perform(EditorCommand.DeleteWordRight, false, rules);
    Equal("var a()1\nvar b()2\nvar c()3\n", document.Text);

    // Carets on one line are one for what is done to lines.
    buffer.SetCarets(new CaretRange(0, 0), [new CaretRange(3, 3), new CaretRange(10, 10)]);
    document.Perform(EditorCommand.DuplicateLines, false, rules);
    Equal("var a()1\nvar a()1\nvar b()2\nvar b()2\nvar c()3\n", document.Text);
    document.Perform(EditorCommand.DeleteLines, false, rules);
    Equal("var a()1\nvar b()2\nvar c()3\n", document.Text);

    // Those that meet become one, and a plain click leaves one.
    buffer.SetCarets(new CaretRange(4, 4), [new CaretRange(5, 5)]);
    document.Perform(EditorCommand.Backspace, false, rules);
    Equal((3, false), (buffer.Caret, buffer.HasSeveralCarets));
    buffer.SetCarets(new CaretRange(4, 4), [new CaretRange(1, 1)]);
    buffer.MoveTo(2);
    True(!buffer.HasSeveralCarets);
}

static void RandomCarets()
{
    var random = new Random(11);
    var rules = new EditingRules { ClosePairs = false };
    for (var round = 0; round < 2000; round++)
    {
        var document = EditorDocument.CreateUntitled("Untitled");
        document.Insert(string.Concat(Enumerable.Range(0, random.Next(1, 60)).Select(_ => random.Next(6) == 0 ? "\n" : ((char)('a' + random.Next(26))).ToString())));
        var buffer = document.Buffer;
        CaretRange Any() => random.Next(3) == 0 ? new CaretRange(random.Next(buffer.Length + 1), random.Next(buffer.Length + 1)) : random.Next(buffer.Length + 1) is var at ? new CaretRange(at, at) : default;
        buffer.SetCarets(Any(), Enumerable.Range(0, random.Next(1, 6)).Select(_ => Any()).ToArray());
        var before = document.Text;
        CaretRange[] carets = [buffer.MainCaret, .. buffer.OtherCarets];
        var expected = before;
        foreach (var caret in carets.OrderByDescending(static caret => caret.Start)) expected = expected.Remove(caret.Start, caret.End - caret.Start).Insert(caret.Start, "XY");
        document.Insert("XY");
        Equal(expected, document.Text);
        Equal(carets.Length, buffer.OtherCarets.Count + 1);
        foreach (var caret in buffer.OtherCarets.Append(buffer.MainCaret)) Equal("XY", document.Text.Substring(caret.Caret - 2, 2));
        var made = document.Text;
        document.Perform((EditorCommand)random.Next((int)EditorCommand.Backspace, (int)EditorCommand.Undo), false, rules);
        var changed = document.Text != made;
        if (changed) True(buffer.Undo());
        Equal(made, document.Text);
        True(buffer.Undo());
        Equal(before, document.Text);
        True(carets.SequenceEqual([buffer.MainCaret, .. buffer.OtherCarets]));
        True(buffer.Redo());
        Equal(made, document.Text);
    }
}

static void Folding()
{
    //                      0          1  2            3      4       5  6  7        8         9    10
    var buffer = new EditorBuffer("class A\n{\n    void B() {\n        x;\n\n        y;\n    }\n\n}\nif (a)\n    b;");
    var regions = new FoldRegions(buffer, 4);
    Equal("0-8 2-5 9-10", string.Join(" ", regions.All().Select(static region => $"{region.First}-{region.Last}")));
    Equal((2, 5), regions.Around(3)!.Value);
    Equal((0, 8), regions.Around(7)!.Value);
    Equal((0, 8), regions.Around(8)!.Value);
    True(new FoldRegions(new EditorBuffer("a\nb\n\n"), 4).All().Any() == false);
    True(new FoldRegions(new EditorBuffer(string.Empty), 4).Around(0) is null);
}

static void RowsOfLines()
{
    var rows = new RowMap();
    rows.Build(10, [(5, 6), (1, 3), (2, 3)], [], null);
    Equal(7, rows.RowCount);
    Equal("0 1 4 5 7 8 9", string.Join(" ", Enumerable.Range(0, 7).Select(row => rows.LineAt(row))));
    Equal((1, 1, 2, 3), (rows.RowOf(2), rows.RowOf(3), rows.RowOf(4), rows.RowOf(6)));
    True(!rows.IsShown(3) && rows.IsShown(4));
    rows.Build(3, [], [(0, 2), (2, 1), (3, 1)], null);
    Equal("- - 0 1 - 2 -", string.Join(" ", Enumerable.Range(0, 7).Select(row => rows.LineAt(row)?.ToString() ?? "-")));
    Equal((2, 3, 5), (rows.RowOf(0), rows.RowOf(1), rows.RowOf(2)));
    Equal((0, 1, 2, 2), (rows.NearestLineAt(1), rows.NearestLineAt(4), rows.NearestLineAt(6), rows.NearestLineAt(99)));
}

static void SaveAs()
{
    var folder = Directory.CreateTempSubdirectory("fluxion-code-core-");
    try
    {
        var (first, second) = (Path.Combine(folder.FullName, "a.txt"), Path.Combine(folder.FullName, "b.txt"));
        File.WriteAllText(second, "theirs");
        var document = EditorDocument.CreateUntitled("Untitled-1");
        True(document.IsUntitled && !document.IsModified);
        document.Insert("mine");
        document.SaveAsAsync(first).GetAwaiter().GetResult();
        Equal((first, false, false, "mine"), (document.Path, document.IsUntitled, document.IsModified, File.ReadAllText(first)));
        document.Insert(" too");
        document.SaveAsAsync(second).GetAwaiter().GetResult();
        Equal(("mine", "mine too"), (File.ReadAllText(first), File.ReadAllText(second)));
        document.Insert("!");
        document.Save();
        Equal("mine too!", File.ReadAllText(second));
    }
    finally
    {
        folder.Delete(recursive: true);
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

