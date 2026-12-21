// SPDX-License-Identifier: MIT
namespace ProceduralGlitch.Core;

/// <summary>
/// Generates a deterministic NxN tile-stitching recipe using VisualRng only.
/// Host renderers (Godot Image.BlitRect / MonoGame Texture2D) execute these ops into an atlas.
/// </summary>
public static class SliceStitcher
{
    public static SliceTileOp[] BuildRecipe(ref DeterministicRng visualRng, int gridSize, int sourceAssetCount)
    {
        int n = Math.Clamp(gridSize, 2, 16);
        int assetCount = Math.Max(1, sourceAssetCount);
        int selectedSources = Math.Min(assetCount, visualRng.NextInt(2, Math.Min(5, assetCount + 1)));

        int[] palette = new int[selectedSources];
        for (int i = 0; i < selectedSources; i++)
        {
            palette[i] = visualRng.NextInt(0, assetCount);
        }

        // Choose 1..2 dominant tint hues so each glitched icon looks cohesively corrupted rather than TV static.
        byte primaryHue = (byte)visualRng.NextInt(0, 256);
        byte secondaryHue = (byte)((primaryHue + visualRng.NextInt(40, 140)) & 0xFF);

        var ops = new SliceTileOp[n * n];
        int idx = 0;
        for (int y = 0; y < n; y++)
        {
            // Row-coherence bias (60% chance to preserve source row band) keeps silhouette recognizable.
            int rowSource = palette[visualRng.NextInt(0, selectedSources)];
            int rowColorRoll = visualRng.NextInt(0, 100);
            SliceColorMode rowMode = rowColorRoll < 55
                ? SliceColorMode.Original
                : rowColorRoll < 78
                    ? SliceColorMode.HsvTint
                    : rowColorRoll < 92
                        ? SliceColorMode.Invert
                        : SliceColorMode.HighContrastBleach;

            for (int x = 0; x < n; x++)
            {
                int srcAsset = visualRng.NextChance(0.65f)
                    ? rowSource
                    : palette[visualRng.NextInt(0, selectedSources)];
                int srcX = visualRng.NextChance(0.55f) ? x : visualRng.NextInt(0, n);
                int srcY = visualRng.NextChance(0.55f) ? y : visualRng.NextInt(0, n);
                SliceColorMode mode = visualRng.NextChance(0.75f)
                    ? rowMode
                    : (SliceColorMode)visualRng.NextInt(0, 4);
                byte hue = visualRng.NextChance(0.7f) ? primaryHue : secondaryHue;

                ops[idx++] = new SliceTileOp(srcAsset, srcX, srcY, x, y, mode, hue);
            }
        }

        return ops;
    }
}
