// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.RendererCore.UI;
using Fluxion.Rhi;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>The pictures the interface draws, by their numbers: red, green, blue and alpha, eight bits each, the top row first.</summary>
internal sealed class PictureStore(Device device, Batcher batcher) : IDisposable
{
    private readonly List<Texture> _pictures = [];

    public uint Add(ReadOnlySpan<byte> pixels, int width, int height)
    {
        _pictures.Add(Create(pixels, width, height));
        Tell();
        return (uint)_pictures.Count - 1;
    }

    /// <summary>Makes a picture without anything in it, in the place of another one if there is one.</summary>
    public uint Resize(uint? number, int width, int height)
    {
        var nothing = new byte[width * height * 4];
        if (number is not { } known) return Add(nothing, width, height);
        device.Destroy(_pictures[(int)known]);
        _pictures[(int)known] = Create(nothing, width, height);
        Tell();
        return known;
    }

    /// <summary>Changes some rows of a picture, all of their width.</summary>
    public void Write(uint number, ReadOnlySpan<byte> pixels, int row, int width, int rows) =>
        device.WriteTexture(_pictures[(int)number], pixels, new TextureRegion(0, 0, (uint)row, 0, (uint)width, (uint)rows, 1));

    private Texture Create(ReadOnlySpan<byte> pixels, int width, int height) =>
        device.CreateTexture(new TextureDesc { Width = (uint)width, Height = (uint)height, Format = Format.Rgba8Unorm, Usage = Usage.Sampled }, pixels, "interface picture");

    private void Tell() => batcher.SetTextures([.. _pictures.Select(static picture => picture.Bits)]);

    public void Dispose()
    {
        foreach (var picture in _pictures) device.Destroy(picture);
    }
}
