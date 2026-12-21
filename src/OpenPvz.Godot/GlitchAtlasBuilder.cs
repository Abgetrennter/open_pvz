// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using ProceduralGlitch.Core;

namespace OpenPvz.Godot;

/// <summary>
/// Channel C renderer: materializes pure-data SliceTileOp recipes from ProceduralGlitch.Core
/// into 64x64 RGBA8 stitched glitch icons via Image pixel ops with lazy per-seed caching.
/// </summary>
public sealed class GlitchAtlasBuilder
{
    private const int OutputSize = 64;
    private readonly Dictionary<uint, ImageTexture> _cache = new();

    public ImageTexture GetOrBuild(PresentationSpec spec, IReadOnlyList<Image> sourceImages)
    {
        if (_cache.TryGetValue(spec.Seed, out var existing))
        {
            return existing;
        }

        int grid = Math.Clamp(spec.GridSize, 2, 16);
        int tilePx = Math.Max(1, OutputSize / grid);
        var canvas = Image.CreateEmpty(OutputSize, OutputSize, false, Image.Format.Rgba8);

        if (sourceImages.Count == 0)
        {
            canvas.Fill(new Color(0.85f, 0.25f, 0.92f));
            var fallback = ImageTexture.CreateFromImage(canvas);
            _cache[spec.Seed] = fallback;
            return fallback;
        }

        for (int i = 0; i < spec.TileRecipe.Count; i++)
        {
            var op = spec.TileRecipe[i];
            Image src = sourceImages[Math.Abs(op.SrcAssetIdx) % sourceImages.Count];
            int srcTileW = Math.Max(1, src.GetWidth() / grid);
            int srcTileH = Math.Max(1, src.GetHeight() / grid);
            int sx0 = (op.SrcTileX % grid) * srcTileW;
            int sy0 = (op.SrcTileY % grid) * srcTileH;
            int dx0 = (op.DstTileX % grid) * tilePx;
            int dy0 = (op.DstTileY % grid) * tilePx;
            float tintHue = op.TintHueByte / 255f;

            for (int py = 0; py < tilePx; py++)
            {
                int sy = Math.Clamp(sy0 + (py * srcTileH) / tilePx, 0, src.GetHeight() - 1);
                for (int px = 0; px < tilePx; px++)
                {
                    int sx = Math.Clamp(sx0 + (px * srcTileW) / tilePx, 0, src.GetWidth() - 1);
                    Color c = src.GetPixel(sx, sy);
                    if (c.A < 0.05f) continue;
                    Color styled = ApplyColorMode(c, op.ColorMode, tintHue);
                    canvas.SetPixel(dx0 + px, dy0 + py, styled);
                }
            }
        }

        var tex = ImageTexture.CreateFromImage(canvas);
        _cache[spec.Seed] = tex;
        return tex;
    }

    public void Clear() => _cache.Clear();

    private static Color ApplyColorMode(Color c, SliceColorMode mode, float tintHue) => mode switch
    {
        SliceColorMode.Original => c,
        SliceColorMode.Invert => new Color(1f - c.R, 1f - c.G, 1f - c.B, c.A),
        SliceColorMode.HsvTint => Color.FromHsv((c.H + tintHue) % 1f, MathF.Min(1f, c.S * 1.15f + 0.2f), MathF.Min(1f, c.V * 1.05f), c.A),
        SliceColorMode.HighContrastBleach => new Color(
            c.R > 0.45f ? 1f : c.R * 0.35f,
            c.G > 0.45f ? 1f : c.G * 0.35f,
            c.B > 0.45f ? 1f : c.B * 0.35f,
            c.A),
        _ => c,
    };
}
