// SPDX-License-Identifier: MIT OR Apache-2.0
using FontFace = Fluxion.RendererCore.Fonts.Font;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>The faces of the window. A text style names one by its slot.</summary>
public sealed class InterfaceFonts(FontFace text, FontFace strong, FontFace icons, FontFace code, FontFace slanted) : IDisposable
{
    public const ushort TextSlot = 0, StrongSlot = 1, IconSlot = 2, CodeSlot = 3, SlantedSlot = 4;

    internal FontFace[] Faces { get; } = [text, strong, icons, code, slanted];

    public FontFace Code => Faces[CodeSlot];

    /// <summary>Reads each face of words from the first of its files that the system has.</summary>
    /// <param name="icons">The program's own font of icons, with its folder.</param>
    public static InterfaceFonts Load(string[] text, string[] strong, string[] code, string[] slanted, string icons)
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        return new InterfaceFonts(First(text), First(strong), new FontFace(File.ReadAllBytes(icons)), First(code), First(slanted));

        FontFace First(string[] files)
        {
            var file = files.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists) ??
                throw new FileNotFoundException($"None of these fonts is installed: {string.Join(", ", files)}.");
            return new FontFace(File.ReadAllBytes(file));
        }
    }

    public void Dispose()
    {
        foreach (var face in Faces) face.Dispose();
    }
}
