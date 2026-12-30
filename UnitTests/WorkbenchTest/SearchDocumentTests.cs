// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Workspace;

/// <summary>Results of a search as a text whose edits go back to the files.</summary>
internal static class SearchDocumentTests
{
    private const string Root = @"C:\Toys";
    private static readonly string Shop = Path.Combine(Root, "Sources", "Shop.cs");
    private static readonly string Other = Path.Combine(Root, "Other.cs");

    public static readonly (string Name, Action Run)[] All =
    [
        ("found lines are shown with those around them, and gaps between them", () =>
        {
            var document = Make();
            Equal("""
                Heading

                Other.cs
                    1: red
                    2  two

                Sources\Shop.cs
                    1  one
                    2: red ball
                    3: red box
                    4  four

                    7  seven
                    8: red car

                """.ReplaceLineEndings("\n"), document.Text);
            Equal("Heading||Other.cs|    1|    2", string.Join('|', document.Additions(document.Text).Take(5).Select(part => document.Text.Substring(part.Start, part.Length))));
            Equal(2, document.Additions(document.Text).Count(static part => part.IsTitle));
            Equal((Shop, 8), document.PlaceAt(document.Text, 13));
            Equal(null, document.PlaceAt(document.Text, 0));
        }),
        ("edited lines are written where they are from", () =>
        {
            var document = Make();
            Equal(0, document.Read(document.Text, TextOf).Changes.Length);
            var edited = document.Text.Replace("red ball", "blue ball").Replace("    4  four", "    4  4").Replace("red car", "red car\nand more");
            // A line that is taken away stays in the file.
            edited = edited.Replace("    3: red box\n", string.Empty);
            var (changes, changed) = document.Read(edited, TextOf);
            Equal(0, changed.Length);
            Equal("one\nblue ball\nred box\n4\nfive\nsix\nseven\nred car\nand more", Apply(TextOf(Shop)!, changes.Single(change => change.Path == Shop)));

            // Of the lines that were put in the numbers go on from there.
            edited = edited.Replace("blue ball", "blue ball\nwith a string");
            (changes, _) = document.Read(edited, TextOf);
            var written = Apply(TextOf(Shop)!, changes.Single());
            Equal("one\nblue ball\nwith a string\nred box\n4\nfive\nsix\nseven\nred car\nand more", written);
            var renumbered = document.Accept(edited, []);
            Equal(true, renumbered.Contains("    2: blue ball\n    3  with a string\n    5  4\n\n    8  seven\n    9: red car\n   10  and more\n", StringComparison.Ordinal));
            Equal(0, document.Read(renumbered, path => path == Shop ? written : TextOf(path)).Changes.Length);
            Equal("7", document.Read(renumbered.Replace("8  seven", "8  7"), path => path == Shop ? written : TextOf(path)).Changes.Single().Edits.Single().Text);
        }),
        ("what is typed while a save is written is an edit of its own", () =>
        {
            var document = Make();
            var saved = document.Text.Replace("red ball", "blue ball");
            var written = Apply(TextOf(Shop)!, document.Read(saved, TextOf).Changes.Single());
            document.Accept(saved, [], mayRenumber: false);
            var edit = document.Read(saved.Replace("red box", "green box"), path => path == Shop ? written : TextOf(path)).Changes.Single().Edits.Single();
            Equal("green box", edit.Text);

            // Numbers that would have to change cannot, as the text is another one: then nothing is written over.
            saved = saved.Replace("blue ball", "blue ball\nwith a string");
            written = Apply(written, document.Read(saved, path => path == Shop ? written : TextOf(path)).Changes.Single());
            Equal(saved, document.Accept(saved, [], mayRenumber: false));
            Equal(Shop, document.Read(saved, path => path == Shop ? written.Replace("blue ball", "white ball") : TextOf(path)).Changed.Single());
        }),
        ("a file whose lines are others by now is left as it is", () =>
        {
            var document = Make();
            var edited = document.Text.Replace("red ball", "blue ball").Replace("    1: red", "    1: green");
            var (changes, changed) = document.Read(edited, path => path == Shop ? "zero\n" + TextOf(path) : TextOf(path));
            Equal(Other, changes.Single().Path);
            Equal(Shop, changed.Single());
            // A line whose number was written over is nobody's.
            Equal(0, document.Read(document.Text.Replace("    2: red ball", "   77: blue ball"), TextOf).Changes.Length);
        }),
    ];

    private static SearchDocument Make() => SearchDocument.Make(Root,
        [new FileMatches(Other, [new LineMatch(1, 1, 3, "red")]), new FileMatches(Shop, [new LineMatch(2, 1, 3, ""), new LineMatch(3, 1, 3, ""), new LineMatch(8, 1, 3, "")])], "Heading", TextOf, around: 1);

    private static string? TextOf(string path) => path == Shop ? "one\nred ball\nred box\nfour\nfive\nsix\nseven\nred car" : "red\ntwo\n";

    private static string Apply(string text, Fluxion.Code.Tooling.Contracts.FileChange change)
    {
        foreach (var edit in change.Edits.Reverse()) text = string.Concat(text.AsSpan(0, edit.Start), edit.Text, text.AsSpan(edit.Start + edit.Length));
        return text;
    }

    private static void Equal<T>(T wanted, T found)
    {
        if (!EqualityComparer<T>.Default.Equals(wanted, found)) throw new InvalidOperationException($"Wanted {wanted}, found {found}.");
    }
}
