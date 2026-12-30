// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.EditorCore.Languages;
using Fluxion.Code.EditorCore.Text;
using static Fluxion.Code.EditorCore.Tests.Expect;

namespace Fluxion.Code.EditorCore.Tests;

/// <summary>Places in a text: lines that are kept through edits, and the members one can go to.</summary>
internal static class PlaceTests
{
    public static readonly (string Name, Action Run)[] All =
    [
        ("a marked line stays with its text through edits", LinesFollowEdits),
        ("members are found by how deep they stand, without a compiler", MembersAreFound),
        ("the member around a line is found, and then what is around that", MembersAround),
    ];

    private static readonly LanguageDefinition CSharp = new()
    {
        Name = "C#", LineComment = "//", StatementEnd = ";", Containers = ["namespace", "class", "struct", "record", "interface", "enum"], BodylessTypes = ["class", "struct", "record", "interface"],
    };

    private static void LinesFollowEdits()
    {
        const string text = "a\nb\n    c\nd\ne";
        // Lines come and go above it, below it and in it.
        Equal(3, After(text, 2, 0, 0, "x\n"));
        Equal(2, After(text, 2, 11, 0, "\nx"));
        Equal(2, After(text, 2, 9, 0, "\nx"));
        Equal(1, After(text, 2, 1, 2, ""));
        // Enter before the text of the line takes the text along, wherever in the indentation it is.
        Equal(3, After(text, 2, 4, 0, "\n"));
        Equal(3, After(text, 2, 6, 0, "\n"));
        // What is left of a line whose start went is in the line before it.
        Equal(1, After(text, 2, 3, 4, ""));
        // A line that went leaves its mark where it was.
        Equal(2, After(text, 2, 4, 6, ""));
        // A text that is written anew keeps the number of the line, as far as it goes.
        Equal(2, After(text, 2, 0, text.Length, "1\n2\n3\n4\n5\n6"));
        Equal(1, After(text, 2, 0, text.Length, "1\n2"));

        // A file that another program changed is no other text: only what differs is taken over.
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, text);
            var document = EditorDocument.Open(path);
            var (kept, known) = (3, document.LineCount);
            document.Buffer.Changed += change => (kept, known) = (LineAnchor.Follow(document.Buffer, change, known, kept), document.LineCount);
            document.Buffer.MoveTo(text.IndexOf('d'));
            File.WriteAllText(path, "a\nnew\nb\n    c\nd\ne");
            document.Reload();
            Equal(4, kept);
            Equal('d', document.Buffer[document.Buffer.Caret]);
            document.Buffer.Undo();
            Equal(text, document.Text);
        }
        finally
        {
            File.Delete(path);
        }

        static int After(string text, int line, int start, int removed, string inserted)
        {
            var buffer = new EditorBuffer(text);
            var lines = buffer.LineCount;
            buffer.Changed += change =>
            {
                line = LineAnchor.Follow(buffer, change, lines, line);
                lines = buffer.LineCount;
            };
            buffer.Replace(start, removed, inserted, start, start);
            return line;
        }
    }

    private const string Code = """
        using System;

        namespace Shop;

        /// <summary>Text.</summary>
        [Serializable]
        public sealed class Till : IDisposable
        {
            private readonly List<int> _coins = [];   // of today
            public event Action<int>? Paid;

            public (int Count, string Name) Look()
            {
                if (_coins.Count > 0)
                {
                    Paid(1);
                }

                return default;
            }

            [Obsolete]
            public int[] Coins<T>(T first,
                int second) => [];

            public int this[int index] => index;

            private enum Kind
            {
                Small,
                Large,
            }
        }

        file record struct Coin(int Value);

        internal static class Coins
        {
            public static int Sum;
        }
        """;

    private static void MembersAreFound()
    {
        var buffer = new EditorBuffer(Code.ReplaceLineEndings("\n"));
        var found = Members.Read(buffer, CSharp, 4);
        Equal("Till _coins Paid Look Coins this Kind Small Large Coin Coins Sum", string.Join(' ', found.Select(member => NameAt(buffer, member.Name))));
        Equal("Look", NameAt(buffer, Members.Next(found, LineOf(buffer, "Paid;"))!.Value.Name));
        Equal("Paid", NameAt(buffer, Members.Previous(found, LineOf(buffer, "Look()"))!.Value.Name));
        // From inside a member the one before is the member itself.
        Equal("Look", NameAt(buffer, Members.Previous(found, LineOf(buffer, "return default"))!.Value.Name));
        Equal(null, Members.Next(found, LineOf(buffer, "Sum;")));
        Equal(0, Members.Read(new EditorBuffer("one\ntwo"), null, 4).Count);
    }

    private static void MembersAround()
    {
        var buffer = new EditorBuffer(Code.ReplaceLineEndings("\n"));
        var found = Members.Read(buffer, CSharp, 4);
        Equal("Look", Around("Paid(1)"));
        Equal("Till", Around("Look()"));
        Equal("Kind", Around("Large"));
        Equal("Till", Around("enum Kind"));
        Equal(null, Around("class Till"));

        string? Around(string text) => Members.Around(found, LineOf(buffer, text)) is { } member ? NameAt(buffer, member.Name) : null;
    }

    private static int LineOf(EditorBuffer buffer, string text) => buffer.LineAt(buffer.Text.IndexOf(text, StringComparison.Ordinal));

    private static string NameAt(EditorBuffer buffer, int offset)
    {
        var end = offset;
        while (end < buffer.Length && NameParts.IsNameLetter(buffer[end])) end++;
        return buffer.TextIn(offset, end - offset);
    }
}
