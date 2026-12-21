// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPvz.Core;

public static class PackJsonOptions
{
    public static readonly JsonSerializerOptions Default = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

public sealed class PackManifest
{
    [JsonPropertyName("pack_id")] public string PackId { get; set; } = "";
    [JsonPropertyName("display_name")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "0.1.0";
    [JsonPropertyName("load_order")] public int LoadOrder { get; set; } = 10;
    /// <summary>"public" or "local_private"</summary>
    [JsonPropertyName("publish_policy")] public string PublishPolicy { get; set; } = "public";
    [JsonPropertyName("contains_original_assets")] public bool ContainsOriginalAssets { get; set; }
    [JsonPropertyName("generated_from_private_source")] public bool GeneratedFromPrivateSource { get; set; }
    [JsonPropertyName("actors_dir")] public string ActorsDir { get; set; } = "actors";
    [JsonPropertyName("overlays_dir")] public string OverlaysDir { get; set; } = "overlays";
    [JsonPropertyName("stages_dir")] public string StagesDir { get; set; } = "stages";
    [JsonPropertyName("visual_map")] public string VisualMapPath { get; set; } = "visuals/visual_map.json";
    [JsonPropertyName("audio_map")] public string AudioMapPath { get; set; } = "audio/audio_map.json";

    [JsonIgnore] public string RootDirectory { get; set; } = "";
    [JsonIgnore] public string RelativeResRoot { get; set; } = "";
}

public sealed class VisualEntrySpec
{
    /// <summary>placeholder | reanim | sprite | texture</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "placeholder";
    [JsonPropertyName("scene")] public string? ScenePath { get; set; }
    [JsonPropertyName("path")] public string? AssetPath { get; set; }
    [JsonPropertyName("shape")] public string? Shape { get; set; }
    [JsonPropertyName("color")] public string? ColorHex { get; set; }
    [JsonPropertyName("accent")] public string? AccentHex { get; set; }
    [JsonPropertyName("scale")] public float Scale { get; set; } = 1.0f;

    [JsonIgnore] public string SourcePackId { get; set; } = "";
    [JsonIgnore] public string ResolvedResPath { get; set; } = "";
    [JsonIgnore] public string ResolvedAbsolutePath { get; set; } = "";
}

public sealed class VisualMapFile
{
    [JsonPropertyName("entries")] public Dictionary<string, VisualEntrySpec> Entries { get; set; } = new(StringComparer.Ordinal);
}

public sealed class AudioMapFile
{
    [JsonPropertyName("entries")] public Dictionary<string, string> Entries { get; set; } = new(StringComparer.Ordinal);
}

public sealed class StagePlacementSpec
{
    [JsonPropertyName("def_id")] public string DefId { get; set; } = "";
    [JsonPropertyName("row")] public int Row { get; set; }
    [JsonPropertyName("col")] public int Col { get; set; } = -1;
    [JsonPropertyName("x")] public float X { get; set; } = -1f;
    [JsonPropertyName("y")] public float Y { get; set; } = -1f;
}

public sealed class StageWaveSpec
{
    [JsonPropertyName("interval_ticks")] public int IntervalTicks { get; set; } = 95;
    [JsonPropertyName("max_spawns")] public int MaxSpawns { get; set; } = 18;
    [JsonPropertyName("spawn_x")] public float SpawnX { get; set; } = 8.65f;
    [JsonPropertyName("pool")] public List<string> Pool { get; set; } = new();
}

public sealed class StageDef
{
    [JsonPropertyName("id")] public string Id { get; set; } = "stage:default";
    [JsonPropertyName("display_name")] public string DisplayName { get; set; } = "Default 5x9 Stage";
    [JsonPropertyName("rows")] public int Rows { get; set; } = 5;
    [JsonPropertyName("cols")] public int Cols { get; set; } = 9;
    [JsonPropertyName("show_reference_grid")] public bool ShowReferenceGrid { get; set; } = true;
    [JsonPropertyName("background_visual_id")] public string BackgroundVisualId { get; set; } = "visual:stage.default";
    [JsonPropertyName("spawn_lane_mechanisms")] public string? LaneMechanismDefId { get; set; }
    [JsonPropertyName("initial_placements")] public List<StagePlacementSpec> InitialPlacements { get; set; } = new();
    [JsonPropertyName("initial_zones")] public List<SpawnZoneNode> InitialZones { get; set; } = new();
    [JsonPropertyName("initial_zone_positions")] public List<float[]> InitialZonePositions { get; set; } = new();
    [JsonPropertyName("wave")] public StageWaveSpec Wave { get; set; } = new();

    [JsonIgnore] public string SourcePackId { get; set; } = "";
}

/// <summary>
/// Deterministic merged content and asset catalog built from all enabled public &amp; local packs.
/// New IDs extend the library; colliding IDs resolve cleanly to higher LoadOrder.
/// </summary>
public sealed class MergedContentCatalog
{
    public List<PackManifest> LoadedPacks { get; } = new();
    public Dictionary<string, ActorDef> Actors { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, OverlayDef> Overlays { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, StageDef> Stages { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, VisualEntrySpec> Visuals { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Audio { get; } = new(StringComparer.Ordinal);
    public List<string> Diagnostics { get; } = new();

    public void ApplyToWorld(World world, bool installDefaultOverlays = true)
    {
        foreach (var kv in Actors.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            world.RegisterActorDef(kv.Value.Clone());
        }

        if (installDefaultOverlays)
        {
            foreach (var kv in Overlays.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (kv.Value.EnabledByDefault)
                {
                    world.InstallOverlay(kv.Value);
                }
            }
        }
    }
}
