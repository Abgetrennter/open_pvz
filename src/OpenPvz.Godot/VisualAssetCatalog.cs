// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using Godot;

namespace OpenPvz.Godot;

/// <summary>
/// Optional read-only bridge to locally mounted classic_original_assets (via asset_index.json).
/// Strictly degrades to clean procedural placeholders when mount=none (public repo guardrail).
/// </summary>
public sealed class VisualAssetCatalog
{
    private const string ClassicRoot = "res://local_extensions/classic_original_assets";
    private const string ClassicEnableSetting = "openpvz/debug/enable_classic_original_assets";

    private readonly Dictionary<string, PackedScene> _actorScenes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Image> _sliceSourceImages = new();

    public bool ClassicAssetsActive { get; private set; }
    public int LoadedReanimActorCount => _actorScenes.Count;
    public IReadOnlyList<Image> SliceSourceImages => _sliceSourceImages;

    public void Initialize(bool forceEnableClassic = false)
    {
        _actorScenes.Clear();
        _sliceSourceImages.Clear();
        ClassicAssetsActive = false;

        bool settingEnabled = ProjectSettings.HasSetting(ClassicEnableSetting) &&
                              ProjectSettings.GetSetting(ClassicEnableSetting).AsBool();

        if (forceEnableClassic || settingEnabled)
        {
            TryLoadClassicAssetIndex();
        }

        if (_sliceSourceImages.Count < 4)
        {
            BuildProceduralSliceSources();
        }
    }

    public PackedScene? TryGetReanimActorScene(string visualProfileKey)
    {
        if (!ClassicAssetsActive) return null;
        return _actorScenes.TryGetValue(visualProfileKey, out var scene) ? scene : null;
    }

    private void TryLoadClassicAssetIndex()
    {
        string indexPath = $"{ClassicRoot}/asset_index.json";
        if (!global::Godot.FileAccess.FileExists(indexPath)) return;

        using var file = global::Godot.FileAccess.Open(indexPath, global::Godot.FileAccess.ModeFlags.Read);
        if (file == null) return;

        try
        {
            using var doc = JsonDocument.Parse(file.GetAsText());
            if (!doc.RootElement.TryGetProperty("assets", out var assetsObj)) return;

            foreach (var prop in assetsObj.EnumerateObject())
            {
                if (!prop.Value.TryGetProperty("actor_scene", out var sceneProp)) continue;
                string? relScene = sceneProp.GetString();
                if (string.IsNullOrWhiteSpace(relScene)) continue;

                // Extract short key e.g. "classic_original.entity.plant.peashooter.visual" -> "peashooter"
                string[] parts = prop.Name.Split('.');
                string shortKey = parts.Length >= 4 ? parts[3] : prop.Name;

                string fullScenePath = $"{ClassicRoot}/{relScene.Replace('\\', '/')}";
                if (!ResourceLoader.Exists(fullScenePath)) continue;

                if (ResourceLoader.Load<PackedScene>(fullScenePath) is { } packed)
                {
                    _actorScenes[shortKey] = packed;
                }
            }

            if (_actorScenes.Count > 0)
            {
                ClassicAssetsActive = true;
                TrySampleClassicTexturesForSlices();
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[VisualAssetCatalog] Failed reading optional classic asset_index.json: {ex.Message}");
        }
    }

    private void TrySampleClassicTexturesForSlices()
    {
        // Sample a few reanim PNGs if present under sources/reanim or generated for authentic glitch stitching.
        string[] candidateDirs =
        {
            $"{ClassicRoot}/sources/images",
            $"{ClassicRoot}/sources/reanim",
            $"{ClassicRoot}/generated/reanim_data",
        };

        foreach (string dirPath in candidateDirs)
        {
            if (_sliceSourceImages.Count >= 4) break;
            using var dir = DirAccess.Open(dirPath);
            if (dir == null) continue;
            var pngNames = new List<string>();
            dir.ListDirBegin();
            while (true)
            {
                string name = dir.GetNext();
                if (string.IsNullOrEmpty(name)) break;
                if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    pngNames.Add(name);
                }
            }
            dir.ListDirEnd();
            pngNames.Sort(StringComparer.Ordinal);

            foreach (string name in pngNames)
            {
                if (_sliceSourceImages.Count >= 4) break;
                string full = $"{dirPath}/{name}";
                var img = Image.LoadFromFile(ProjectSettings.GlobalizePath(full));
                if (img != null && !img.IsEmpty() && img.GetWidth() >= 32 && img.GetHeight() >= 32)
                {
                    img.Convert(Image.Format.Rgba8);
                    img.Resize(64, 64, Image.Interpolation.Nearest);
                    // Skip mostly-transparent tiny limb fragments so stitched glitch icons keep crisp silhouettes.
                    int opaque = 0;
                    for (int y = 0; y < 64; y += 2)
                    {
                        for (int x = 0; x < 64; x += 2)
                        {
                            if (img.GetPixel(x, y).A > 0.35f) opaque++;
                        }
                    }
                    if (opaque >= 360) // >= 35% solid coverage
                    {
                        _sliceSourceImages.Add(img);
                    }
                }
            }
        }
    }

    private void BuildProceduralSliceSources()
    {
        // Clean, distinct 64x64 procedural sprites used when mount=none (and as fallback source sheets).
        Color[][] palettes =
        {
            new[] { new Color(0.22f, 0.78f, 0.28f), new Color(0.10f, 0.45f, 0.14f), new Color(0.85f, 0.98f, 0.40f) }, // Pea green
            new[] { new Color(0.98f, 0.80f, 0.18f), new Color(0.55f, 0.30f, 0.08f), new Color(1.00f, 0.96f, 0.65f) }, // Sunflower gold
            new[] { new Color(0.95f, 0.36f, 0.12f), new Color(0.45f, 0.22f, 0.10f), new Color(1.00f, 0.85f, 0.30f) }, // Torch fire
            new[] { new Color(0.58f, 0.38f, 0.86f), new Color(0.18f, 0.84f, 0.92f), new Color(0.95f, 0.25f, 0.68f) }, // Glitch neon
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
                    if (d2 > 1.05f)
                    {
                        img.SetPixel(x, y, Colors.Transparent);
                    }
                    else if (d2 > 0.82f)
                    {
                        img.SetPixel(x, y, pal[1]);
                    }
                    else if (((x / 8) + (y / 8) + p) % 3 == 0)
                    {
                        img.SetPixel(x, y, pal[2]);
                    }
                    else
                    {
                        img.SetPixel(x, y, pal[0]);
                    }
                }
            }
            _sliceSourceImages.Add(img);
        }
    }
}
