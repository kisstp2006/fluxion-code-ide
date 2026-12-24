// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.EditorCore.Documents;
using Fluxion.Code.RendererCore.EditorView;
using Fluxion.Code.Workbench.Configuration;
using Fluxion.Code.Workbench.Shell;
using Fluxion.Core.Graphics;
using Fluxion.Platform;
using Event = Fluxion.Platform.Event;

/// <summary>What a key costs in a long file whose words are looked through for those that begin with what is typed.</summary>
internal static class Words
{
    private const int Lines = 20_000, SampleCount = 300, Rounds = 3;

    public static void Measure()
    {
        var folder = Directory.CreateTempSubdirectory("fluxion-code-words-bench-");
        try
        {
            var path = Path.Combine(folder.FullName, "long.lua");
            File.WriteAllText(path, string.Concat(Enumerable.Range(0, Lines).Select(static line => $"local value{line} = compute(argument{line}, 'text')\n")));
            Console.WriteLine($"a key after three letters, {Lines} lines");
            // They take turns, so a machine that slows down does so for all of them.
            var (off, none, many) = (new Samples(), new Samples(), new Samples());
            for (var round = 0; round < Rounds; round++)
            {
                Type(path, "xxx", isOn: false, off);
                Type(path, "xxx", isOn: true, none);
                Type(path, "val", isOn: true, many);
            }

            Console.WriteLine($"  with the setting off       {off}");
            Console.WriteLine($"  that no word begins with   {none}");
            Console.WriteLine($"  that thousands begin with  {many}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void Type(string path, string word, bool isOn, Samples samples)
    {
        var user = Path.GetDirectoryName(path)!;
        File.WriteAllText(Path.Combine(user, "settings.json"), isOn ? "{ }" : """{ "editing.completeWords": false }""");
        using var context = Context.Create();
        var window = context.CreateWindow(new WindowOptions { Title = "Fluxion Code Words Bench", Width = 1440, Height = 900, Visible = false });
        var (width, height) = window.FramebufferSize;
        using var graphics = GraphicsDevice.ForWindow((nint)window.NativeHandle, width, height, capture: true);
        var data = WorkbenchData.Load(userDirectory: user);
        using var fonts = InterfaceFonts.Load(data.Fonts.Text, data.Fonts.Strong, data.Fonts.Code, data.Fonts.Slanted, data.IconFontFile);
        using var editor = new EditorView(graphics, fonts, EditorDocument.Open(path));
        using var workbench = new Workbench(context, window, graphics, editor, data);
        editor.GoTo(Lines / 2, 1);
        foreach (var letter in word[..^1]) Type(letter);
        for (var index = -SampleCount / 4; index < SampleCount; index++)
        {
            if (index < 0) Type(word[^1]);
            else samples.Take(() => Type(word[^1]));
            // The list is closed, so that the next letter has the words looked for again.
            if (workbench.HasOffers) Press(Key.Escape);
            Press(Key.Backspace);
        }

        void Type(char letter) => Frame(new Event { Kind = EventKind.Char, Window = window.Id, Character = new CharData { Codepoint = letter } });

        void Press(Key key) => Frame(new Event { Kind = EventKind.Key, Window = window.Id, Key = new KeyData { Key = key, Action = KeyAction.Press } });

        void Frame(Event happened)
        {
            workbench.Handle(happened);
            workbench.DrawPendingFrame();
        }
    }
}
