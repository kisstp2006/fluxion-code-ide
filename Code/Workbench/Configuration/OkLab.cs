// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.RendererCore.UI;

namespace Fluxion.Code.Workbench.Configuration;

/// <summary>A color as the eye orders it: how light it is, how strong, and its hue in radians. The numbers are Björn Ottosson's OKLab.</summary>
internal readonly record struct OkLab(float Lightness, float Chroma, float Hue)
{
    // The sRGB transfer curve.
    private const float LinearEnd = 0.0031308f, LinearSlope = 12.92f, CurveScale = 1.055f, CurveOffset = 0.055f, CurvePower = 2.4f;

    public static OkLab Of(Color color)
    {
        var (red, green, blue) = (Decode(color.R), Decode(color.G), Decode(color.B));
        var longCone = MathF.Cbrt(0.4122214708f * red + 0.5363325363f * green + 0.0514459929f * blue);
        var mediumCone = MathF.Cbrt(0.2119034982f * red + 0.6806995451f * green + 0.1073969566f * blue);
        var shortCone = MathF.Cbrt(0.0883024619f * red + 0.2817188376f * green + 0.6299787005f * blue);
        var greenRed = 1.9779984951f * longCone - 2.4285922050f * mediumCone + 0.4505937099f * shortCone;
        var blueYellow = 0.0259040371f * longCone + 0.7827717662f * mediumCone - 0.8086757660f * shortCone;
        return new(0.2104542553f * longCone + 0.7936177850f * mediumCone - 0.0040720468f * shortCone,
            MathF.Sqrt(greenRed * greenRed + blueYellow * blueYellow), MathF.Atan2(blueYellow, greenRed));
    }

    public Color ToColor(float alpha)
    {
        var (blueYellow, greenRed) = MathF.SinCos(Hue);
        (blueYellow, greenRed) = (blueYellow * Chroma, greenRed * Chroma);
        var longCone = Cube(Lightness + 0.3963377774f * greenRed + 0.2158037573f * blueYellow);
        var mediumCone = Cube(Lightness - 0.1055613458f * greenRed - 0.0638541728f * blueYellow);
        var shortCone = Cube(Lightness - 0.0894841775f * greenRed - 1.2914855480f * blueYellow);
        return new Color
        {
            R = Encode(4.0767416621f * longCone - 3.3077115913f * mediumCone + 0.2309699292f * shortCone),
            G = Encode(-1.2684380046f * longCone + 2.6097574011f * mediumCone - 0.3413193965f * shortCone),
            B = Encode(-0.0041960863f * longCone - 0.7034186147f * mediumCone + 1.7076147010f * shortCone), A = alpha,
        };
    }

    /// <summary>How well one color is read on another, from 1 to 21, as WCAG counts it: words want 4.5.</summary>
    public static float Contrast(Color one, Color other)
    {
        const float Glare = 0.05f;
        var (first, second) = (Luminance(one) + Glare, Luminance(other) + Glare);
        return MathF.Max(first, second) / MathF.Min(first, second);
    }

    private static float Luminance(Color color) => 0.2126f * Decode(color.R) + 0.7152f * Decode(color.G) + 0.0722f * Decode(color.B);
    private static float Cube(float value) => value * value * value;

    private static float Encode(float linear)
    {
        var amount = Math.Clamp(linear, 0, 1);
        return amount <= LinearEnd ? LinearSlope * amount : CurveScale * MathF.Pow(amount, 1 / CurvePower) - CurveOffset;
    }

    private static float Decode(float encoded) =>
        encoded <= LinearEnd * LinearSlope ? encoded / LinearSlope : MathF.Pow((encoded + CurveOffset) / CurveScale, CurvePower);
}
