// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;

namespace OpenPvz.Godot;

/// <summary>
/// Presentation-side asset resolver driven strictly by MergedContentCatalog.Visuals (unified Asset Library merge).
/// Zero hardcoded private pack paths: any public/local pack merged into catalog.Visuals is resolved uniformly.
/// </summary>
public sealed class VisualAssetCatalog
{
    private readonly Dictionary<string, PackedScene> _reanimScenes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Texture2D> _textures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VisualEntrySpec> _entries = new(StringComparer.Ordinal);
    private readonly List<Image> _sliceSourceImages = new();

    public bool HasPrivateVisualsLoaded { get; private set; }
    public int LoadedReanimCount => _reanimScenes.Count;
    public IReadOnlyList<Image> SliceSourceImages => _sliceSourceImages;

    public void InitializeFromCatalog(MergedContentCatalog catalog)
    {
        _reanimScenes.Clear();
        _textures.Clear();
        _entries.Clear();
        _sliceSourceImages.Clear();
        HasPrivateVisualsLoaded = false;

        foreach (var kv in catalog.Visuals)
        {
            var entry = kv.Value;
            _entries[kv.Key] = entry;

            if (string.Equals(entry.Kind, "reanim", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(entry.ResolvedResPath) &&
                ResourceLoader.Exists(entry.ResolvedResPath))
            {
                if (ResourceLoader.Load<PackedScene>(entry.ResolvedResPath) is { } packed)
                {
                    _reanimScenes[kv.Key] = packed;
                    HasPrivateVisualsLoaded = true;
                }
            }
            else if (string.Equals(entry.Kind, "texture", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(entry.Kind, "sprite", StringComparison.OrdinalIgnoreCase))
            {
                var tex = TryLoadTextureOrBattlefieldResource(entry.ResolvedResPath, entry.ResolvedAbsolutePath);
                if (tex != null)
                {
                    _textures[kv.Key] = tex;
                    if (!string.Equals(entry.SourcePackId, "pvz1_core", StringComparison.Ordinal))
                    {
                        HasPrivateVisualsLoaded = true;
                    }
                }
            }
        }

        SampleCrossPackSliceSources(catalog);
        if (_sliceSourceImages.Count < 4)
        {
            BuildProceduralSliceSources();
        }
    }

    public VisualEntrySpec? TryGetEntry(string visualId) =>
        _entries.TryGetValue(visualId, out var e) ? e : null;

    public PackedScene? TryGetReanimScene(string visualId) =>
        _reanimScenes.TryGetValue(visualId, out var s) ? s : null;

    public Texture2D? TryGetTexture(string visualId) =>
        _textures.TryGetValue(visualId, out var t) ? t : null;

    private static Texture2D? TryLoadTextureOrBattlefieldResource(string resPath, string absPath)
    {
        if (!string.IsNullOrWhiteSpace(resPath) && ResourceLoader.Exists(resPath))
        {
            var loaded = ResourceLoader.Load(resPath);
            if (loaded is Texture2D directTex) return directTex;
            // Support legacy battlefield_visuals .tres containing a background texture property.
            if (loaded != null)
            {
                foreach (string prop in new[] { "background_texture", "texture", "day_texture", "image_texture" })
                {
                    Variant v = loaded.Get(prop);
                    if (v.VariantType == Variant.Type.Object && v.AsGodotObject() is Texture2D propTex)
                    {
                        return propTex;
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(absPath) && File.Exists(absPath) &&
            (absPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
             absPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
             absPath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)))
        {
            var img = Image.LoadFromFile(absPath);
            if (img != null && !img.IsEmpty()) return ImageTexture.CreateFromImage(img);
        }

        return null;
    }

    private void SampleCrossPackSliceSources(MergedContentCatalog catalog)
    {
        // Deterministically sample opaque PNG textures from all loaded packs (sorted by pack & filename)
        // so cross-generation packs (PvZ1 + PvZ2 + custom) automatically blend in 8x8 glitch sprites!
        foreach (var pack in catalog.LoadedPacks)
        {
            if (_sliceSourceImages.Count >= 6) break;
            string[] subDirs =
            {
                Path.Combine(pack.RootDirectory, "visuals"),
                Path.Combine(pack.RootDirectory, "sources", "images"),
                Path.Combine(pack.RootDirectory, "sources", "reanim"),
            };

            foreach (string dir in subDirs)
            {
                if (_sliceSourceImages.Count >= 6) break;
                if (!Directory.Exists(dir)) continue;
                var pngs = Directory.GetFiles(dir, "*.png", SearchOption.TopDirectoryOnly);
                Array.Sort(pngs, StringComparer.Ordinal);

                foreach (string png in pngs)
                {
                    if (_sliceSourceImages.Count >= 6) break;
                    var img = Image.LoadFromFile(png);
                    if (img == null || img.IsEmpty() || img.GetWidth() < 32 || img.GetHeight() < 32) continue;
                    img.Convert(Image.Format.Rgba8);
                    img.Resize(64, 64, Image.Interpolation.Nearest);

                    int opaque = 0;
                    for (int y = 0; y < 64; y += 2)
                    {
                        for (int x = 0; x < 64; x += 2)
                        {
                            if (img.GetPixel(x, y).A > 0.35f) opaque++;
                        }
                    }
                    if (opaque >= 360) _sliceSourceImages.Add(img);
                }
            }
        }
    }

    private void BuildProceduralSliceSources()
    {
        Color[][] palettes =
        {
            new[] { new Color(0.22f, 0.80f, 0.30f), new Color(0.10f, 0.44f, 0.14f), new Color(0.86f, 0.98f, 0.42f) },
            new[] { new Color(0.98f, 0.80f, 0.18f), new Color(0.55f, 0.30f, 0.08f), new Color(1.00f, 0.96f, 0.65f) },
            new[] { new Color(0.95f, 0.36f, 0.12f), new Color(0.45f, 0.22f, 0.10f), new Color(1.00f, 0.85f, 0.30f) },
            new[] { new Color(0.58f, 0.36f, 0.92f), new Color(0.18f, 0.86f, 0.95f), new Color(0.96f, 0.24f, 0.72f) },
        };

        for (int p = _sliceSourceImages.Count; p < palettes.Length; p++)
        {
            var img = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
            var pal = palettes[p];
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    float dx = (x - 32f) / 26f;
                    float dy = (y - 32f) / 26f;
                    float d2 = dx * dx + dy * dy;
                    if (d2 > 1.05f) img.SetPixel(x, y, Colors.Transparent);
                    else if (d2 > 0.82f) img.SetPixel(x, y, pal[1]);
                    else if (((x / 8) + (y / 8) + p) % 3 == 0) img.SetPixel(x, y, pal[2]);
                    else img.SetPixel(x, y, pal[0]);
                }
            }
            _sliceSourceImages.Add(img);
        }
    }
}
