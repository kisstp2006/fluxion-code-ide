// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Numerics;

namespace Fluxion.Code.RendererCore.EditorView;

/// <summary>Scrolling by the middle button: the text moves the way the pointer is from where it was pressed, the faster the further.</summary>
public sealed partial class CodeView
{
    /// <summary>So near to where it was pressed the text rests.</summary>
    private const float GlideRest = 8;
    private const float GlideMark = 22, GlideDot = 4;
    /// <summary>The rows a second at a row's distance, and how much faster it is further away.</summary>
    private const float GlideRows = 4, GlidePower = 1.5f;

    /// <summary>Where the button was pressed, and whether it stays on without it: a click that did not move has it do so.</summary>
    private readonly record struct Glide(Vector2 Origin, Vector2 Pointer, bool HasMoved);

    private Glide? _glide;

    public bool IsGliding => _glide is not null;

    public void StartGlide(float x, float y) => _glide = new Glide(new Vector2(x, y), new Vector2(x, y), false);

    public void GlideTo(float x, float y)
    {
        if (_glide is not { } glide) return;
        var pointer = new Vector2(x, y);
        _glide = glide with { Pointer = pointer, HasMoved = glide.HasMoved || Vector2.Distance(pointer, glide.Origin) > Scaled(GlideRest) };
    }

    /// <summary>The button went up. After a click the text goes on moving until the next one.</summary>
    public void ReleaseGlide()
    {
        if (_glide is { HasMoved: true }) EndGlide();
    }

    public void EndGlide() => _glide = null;

    private void GlideForFrame()
    {
        if (_glide is not { } glide || LineHeight <= 0) return;
        var way = glide.Pointer - glide.Origin;
        var (across, down) = (Speed(way.X), Speed(way.Y));
        if (across == 0 && down == 0) return;
        _view.Top += down * FrameTime;
        _view.Left += across * FrameTime * CharacterWidth;
        NeedsFrame = true;

        float Speed(float distance)
        {
            var rows = (MathF.Abs(distance) - Scaled(GlideRest)) / LineHeight;
            return rows <= 0 ? 0 : MathF.CopySign(MathF.Pow(rows, GlidePower) * GlideRows, distance);
        }
    }

    private void DrawGlide()
    {
        if (_glide is not { Origin: var origin }) return;
        var (side, dot, edge) = (Scaled(GlideMark), Scaled(GlideDot), Math.Max(1, Scaled(1)));
        Rectangle(origin.X - side / 2 - edge, origin.Y - side / 2 - edge, side + edge * 2, side + edge * 2, _colors.CurrentLineNumber, side / 2 + edge);
        Rectangle(origin.X - side / 2, origin.Y - side / 2, side, side, _groundColor, side / 2);
        Rectangle(origin.X - dot / 2, origin.Y - dot / 2, dot, dot, _colors.CurrentLineNumber, dot / 2);
    }
}
