// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;

namespace OpenPvz.Core;

/// <summary>
/// Pure-.NET deterministic PackLoader:
/// Scans public "packs/" plus optional private "local_packs/" &amp; legacy mount "local_extensions/".
/// Merges all actors, overlays, stages, visual entries, and audio entries by (LoadOrder, PackId).
/// </summary>
public static class PackLoader
{
    public static MergedContentCatalog LoadFromProjectRoot(string projectRoot, bool includeLocalPrivate = false)
    {
        var catalog = new MergedContentCatalog();
        var discovered = new List<PackManifest>();

        ScanRoot(Path.Combine(projectRoot, "packs"), "res://packs", allowPrivate: false, discovered, catalog.Diagnostics);

        if (includeLocalPrivate)
        {
            ScanRoot(Path.Combine(projectRoot, "local_packs"), "res://local_packs", allowPrivate: true, discovered, catalog.Diagnostics);
            ScanRoot(Path.Combine(projectRoot, "local_extensions"), "res://local_extensions", allowPrivate: true, discovered, catalog.Diagnostics);
        }

        // Strict deterministic merge order: LoadOrder ascending, then PackId ordinal.
        discovered.Sort(static (a, b) =>
        {
            int cmp = a.LoadOrder.CompareTo(b.LoadOrder);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.PackId, b.PackId);
        });

        for (int i = 0; i < discovered.Count; i++)
        {
            LoadPackContent(discovered[i], catalog);
        }

        return catalog;
    }

    private static void ScanRoot(
        string rootDir,
        string resPrefix,
        bool allowPrivate,
        List<PackManifest> discovered,
        List<string> diagnostics)
    {
        if (!Directory.Exists(rootDir)) return;

        string[] subDirs = Directory.GetDirectories(rootDir);
        Array.Sort(subDirs, StringComparer.Ordinal);

        for (int i = 0; i < subDirs.Length; i++)
        {
            string dir = subDirs[i];
            string dirName = Path.GetFileName(dir);
            if (string.IsNullOrEmpty(dirName) || dirName.StartsWith('.')) continue;

            string packJson = Path.Combine(dir, "pack.json");
            string legacyExtJson = Path.Combine(dir, "extension.json");
            PackManifest? manifest = null;

            if (File.Exists(packJson))
            {
                manifest = TryParseStandardManifest(packJson, dir, $"{resPrefix}/{dirName}", diagnostics);
            }
            else if (File.Exists(legacyExtJson))
            {
                manifest = TryParseLegacyAssetManifest(legacyExtJson, dir, $"{resPrefix}/{dirName}", diagnostics);
            }

            if (manifest == null) continue;
            if (!allowPrivate && !string.Equals(manifest.PublishPolicy, "public", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            discovered.Add(manifest);
        }
    }

    private static PackManifest? TryParseStandardManifest(string jsonPath, string dir, string resRoot, List<string> diagnostics)
    {
        try
        {
            var m = JsonSerializer.Deserialize<PackManifest>(File.ReadAllText(jsonPath), PackJsonOptions.Default);
            if (m == null) return null;
            if (string.IsNullOrWhiteSpace(m.PackId)) m.PackId = Path.GetFileName(dir);
            m.RootDirectory = dir;
            m.RelativeResRoot = resRoot;
            return m;
        }
        catch (Exception ex)
        {
            diagnostics.Add($"Failed to parse {jsonPath}: {ex.Message}");
            return null;
        }
    }

    private static PackManifest? TryParseLegacyAssetManifest(string jsonPath, string dir, string resRoot, List<string> diagnostics)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;
            string packId = root.TryGetProperty("pack_id", out var p) ? (p.GetString() ?? Path.GetFileName(dir)) : Path.GetFileName(dir);
            int loadOrder = root.TryGetProperty("load_priority", out var lp) ? lp.GetInt32() : 100;
            string policy = root.TryGetProperty("publish_policy", out var pp) ? (pp.GetString() ?? "local_private") : "local_private";

            return new PackManifest
            {
                PackId = packId,
                DisplayName = root.TryGetProperty("display_name", out var dn) ? (dn.GetString() ?? packId) : packId,
                LoadOrder = loadOrder,
                PublishPolicy = policy,
                ContainsOriginalAssets = root.TryGetProperty("contains_original_assets", out var coa) && coa.GetBoolean(),
                RootDirectory = dir,
                RelativeResRoot = resRoot,
            };
        }
        catch (Exception ex)
        {
            diagnostics.Add($"Failed to parse legacy manifest {jsonPath}: {ex.Message}");
            return null;
        }
    }

    private static void LoadPackContent(PackManifest manifest, MergedContentCatalog catalog)
    {
        catalog.LoadedPacks.Add(manifest);

        // 1. Actors
        string actorsDir = Path.Combine(manifest.RootDirectory, manifest.ActorsDir);
        if (Directory.Exists(actorsDir))
        {
            var files = Directory.GetFiles(actorsDir, "*.json", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal);
            foreach (string f in files)
            {
                try
                {
                    var def = JsonSerializer.Deserialize<ActorDef>(File.ReadAllText(f), PackJsonOptions.Default);
                    if (def == null || string.IsNullOrWhiteSpace(def.Id)) continue;
                    def.SourcePackId = manifest.PackId;
                    def.EnsureAllNodeIds();
                    catalog.Actors[def.Id] = def;
                }
                catch (Exception ex)
                {
                    catalog.Diagnostics.Add($"Actor parse failed ({f}): {ex.Message}");
                }
            }
        }

        // 2. Overlays
        string overlaysDir = Path.Combine(manifest.RootDirectory, manifest.OverlaysDir);
        if (Directory.Exists(overlaysDir))
        {
            var files = Directory.GetFiles(overlaysDir, "*.json", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal);
            foreach (string f in files)
            {
                try
                {
                    var ov = JsonSerializer.Deserialize<OverlayDef>(File.ReadAllText(f), PackJsonOptions.Default);
                    if (ov == null || string.IsNullOrWhiteSpace(ov.Id)) continue;
                    ov.SourcePackId = manifest.PackId;
                    ov.EnsureAllNodeIds();
                    catalog.Overlays[ov.Id] = ov;
                }
                catch (Exception ex)
                {
                    catalog.Diagnostics.Add($"Overlay parse failed ({f}): {ex.Message}");
                }
            }
        }

        // 3. Stages
        string stagesDir = Path.Combine(manifest.RootDirectory, manifest.StagesDir);
        if (Directory.Exists(stagesDir))
        {
            var files = Directory.GetFiles(stagesDir, "*.json", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal);
            foreach (string f in files)
            {
                try
                {
                    var st = JsonSerializer.Deserialize<StageDef>(File.ReadAllText(f), PackJsonOptions.Default);
                    if (st == null || string.IsNullOrWhiteSpace(st.Id)) continue;
                    st.SourcePackId = manifest.PackId;
                    catalog.Stages[st.Id] = st;
                }
                catch (Exception ex)
                {
                    catalog.Diagnostics.Add($"Stage parse failed ({f}): {ex.Message}");
                }
            }
        }

        // 4. Standard Visual Map (entries merge)
        string visualMapPath = Path.Combine(manifest.RootDirectory, manifest.VisualMapPath);
        if (File.Exists(visualMapPath))
        {
            try
            {
                var vm = JsonSerializer.Deserialize<VisualMapFile>(File.ReadAllText(visualMapPath), PackJsonOptions.Default);
                if (vm?.Entries != null)
                {
                    foreach (var kv in vm.Entries)
                    {
                        var entry = kv.Value;
                        entry.SourcePackId = manifest.PackId;
                        string? rel = entry.ScenePath ?? entry.AssetPath;
                        if (!string.IsNullOrWhiteSpace(rel))
                        {
                            string norm = rel.Replace('\\', '/');
                            entry.ResolvedResPath = norm.StartsWith("res://", StringComparison.Ordinal)
                                ? norm
                                : $"{manifest.RelativeResRoot}/{norm}";
                            entry.ResolvedAbsolutePath = Path.GetFullPath(Path.Combine(manifest.RootDirectory, rel));
                        }
                        catalog.Visuals[kv.Key] = entry;
                    }
                }
            }
            catch (Exception ex)
            {
                catalog.Diagnostics.Add($"VisualMap parse failed ({visualMapPath}): {ex.Message}");
            }
        }

        // 5. Legacy asset_index.json adapter (zero-touch compatibility for classic_original_assets)
        string legacyIndexPath = Path.Combine(manifest.RootDirectory, "asset_index.json");
        if (File.Exists(legacyIndexPath))
        {
            ImportLegacyAssetIndex(legacyIndexPath, manifest, catalog);
        }

        // 6. Standard Audio Map (entries merge)
        string audioMapPath = Path.Combine(manifest.RootDirectory, manifest.AudioMapPath);
        if (File.Exists(audioMapPath))
        {
            try
            {
                var am = JsonSerializer.Deserialize<AudioMapFile>(File.ReadAllText(audioMapPath), PackJsonOptions.Default);
                if (am?.Entries != null)
                {
                    foreach (var kv in am.Entries)
                    {
                        string norm = kv.Value.Replace('\\', '/');
                        catalog.Audio[kv.Key] = norm.StartsWith("res://", StringComparison.Ordinal)
                            ? norm
                            : $"{manifest.RelativeResRoot}/{norm}";
                    }
                }
            }
            catch (Exception ex)
            {
                catalog.Diagnostics.Add($"AudioMap parse failed ({audioMapPath}): {ex.Message}");
            }
        }
    }

    private static void ImportLegacyAssetIndex(string indexPath, PackManifest manifest, MergedContentCatalog catalog)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(indexPath));
            if (doc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var prop in assets.EnumerateObject())
                {
                    if (!prop.Value.TryGetProperty("actor_scene", out var sceneProp)) continue;
                    string? relScene = sceneProp.GetString();
                    if (string.IsNullOrWhiteSpace(relScene)) continue;

                    string[] parts = prop.Name.Split('.');
                    string shortKey = parts.Length >= 4 ? parts[3] : prop.Name;
                    string visualId = $"visual:pvz1.{shortKey}";
                    string norm = relScene.Replace('\\', '/');
                    catalog.Visuals[visualId] = new VisualEntrySpec
                    {
                        Kind = "reanim",
                        ScenePath = norm,
                        Scale = 0.82f,
                        SourcePackId = manifest.PackId,
                        ResolvedResPath = $"{manifest.RelativeResRoot}/{norm}",
                        ResolvedAbsolutePath = Path.GetFullPath(Path.Combine(manifest.RootDirectory, norm)),
                    };
                }
            }

            // Also merge classic lawn backdrop image if present in this pack (prefer direct jpg over v1 .tres).
            string[] bgCandidates =
            {
                "sources/images/background1.jpg",
                "data/combat/battlefield_visuals/grass_day.tres",
            };
            foreach (string bgRel in bgCandidates)
            {
                string bgAbs = Path.Combine(manifest.RootDirectory, bgRel);
                if (!File.Exists(bgAbs)) continue;
                catalog.Visuals["visual:pvz1.stage_day"] = new VisualEntrySpec
                {
                    Kind = "texture",
                    AssetPath = bgRel,
                    SourcePackId = manifest.PackId,
                    ResolvedResPath = $"{manifest.RelativeResRoot}/{bgRel}",
                    ResolvedAbsolutePath = Path.GetFullPath(bgAbs),
                };
                break;
            }
        }
        catch (Exception ex)
        {
            catalog.Diagnostics.Add($"Legacy asset_index import failed ({indexPath}): {ex.Message}");
        }
    }
}
