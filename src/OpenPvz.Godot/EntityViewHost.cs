// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;
using ProceduralGlitch.Core;

namespace OpenPvz.Godot;

/// <summary>
/// Channels A, C &amp; D visual host:
/// - Channel A: zero-reimport bridge to existing GDScript ReanimActor scenes (classic_original_assets)
/// - Channel C: stitched 8x8 glitch sprites for procedural units
/// - Channel D: SimTime-locked hit flash, explosion rings, status tints, and 40ms deduped SFX cue hook
///   (AudioStreamPlayer voice playback planned for Slice 1)
/// </summary>
public partial class EntityViewHost : Node2D
{
    private sealed class ActorEntry
    {
        public Node2D Root = null!;
        public Node2D? ReanimNode;
        public Sprite2D? GlitchSprite;
        public Control? PlaceholderControl;
        public ProgressBar? HpBar;
        public float HitFlashTimer;
        public string LastState = "";
    }

    private sealed class RingVfx
    {
        public Vector2 Center;
        public float MaxRadius;
        public float Elapsed;
        public float Duration;
        public Color Color;
    }

    private readonly Dictionary<int, ActorEntry> _actors = new();
    private readonly List<RingVfx> _rings = new();
    private readonly Dictionary<string, float> _sfxCooldownSimTime = new(StringComparer.Ordinal);
    private readonly GlitchAtlasBuilder _glitchAtlas = new();
    private float _lastSimTime;

    public VisualAssetCatalog AssetCatalog { get; } = new();
    public Dictionary<string, PresentationSpec> GlitchPresentations { get; } = new(StringComparer.Ordinal);

    public Vector2 LawnOrigin { get; set; } = new(56f, 88f);
    public float SlotWidth { get; set; } = 78f;
    public float LaneHeight { get; set; } = 92f;
    public float HeightPixelsPerUnit { get; set; } = 56f;
    public int SfxCueCount { get; private set; }
    public int ReanimActorsBound { get; private set; }

    public void Initialize(bool forceEnableClassic)
    {
        AssetCatalog.Initialize(forceEnableClassic);
    }

    public ImageTexture BuildGlitchCardIcon(PresentationSpec pres) =>
        _glitchAtlas.GetOrBuild(pres, AssetCatalog.SliceSourceImages);

    public void ClearAllViews()
    {
        foreach (var entry in _actors.Values)
        {
            entry.Root.QueueFree();
        }
        _actors.Clear();
        _rings.Clear();
        _sfxCooldownSimTime.Clear();
        _lastSimTime = 0f;
        ReanimActorsBound = 0;
        QueueRedraw();
    }

    public Vector2 WorldToScreen(float xSlots, int lane, float z = 0f) =>
        new(LawnOrigin.X + xSlots * SlotWidth, LawnOrigin.Y + (lane + 0.5f) * LaneHeight - z * HeightPixelsPerUnit);

    public void SyncFromWorld(World world, IReadOnlyList<PresentationEvent> drainedEvents)
    {
        float simDelta = MathF.Max(0f, world.SimTime - _lastSimTime);
        _lastSimTime = world.SimTime;

        // Keep SimClockBridge locked to deterministic 100Hz World.SimTime so ReanimPlayer stays phase-exact.
        var clockBridge = GetTree().Root.GetNodeOrNull("SimClockBridge");
        clockBridge?.Call("set_sim_time", world.SimTime);

        var aliveIds = new HashSet<int>();
        foreach (var e in world.Entities)
        {
            aliveIds.Add(e.Id.Value);
            if (!_actors.TryGetValue(e.Id.Value, out var entry))
            {
                entry = CreateActorEntry(e);
                _actors[e.Id.Value] = entry;
            }

            Vector2 pos = WorldToScreen(e.X, e.Lane, e.Z);
            if (e.HasTag(EntityTags.Glitched))
            {
                // Subtle deterministic visual jitter driven by SimTime (purely cosmetic).
                float jitterX = MathF.Sin(world.SimTime * 28f + e.GlitchSeed) * 1.6f;
                pos.X += jitterX;
            }
            entry.Root.Position = pos;
            entry.Root.ZIndex = e.Lane * 2 + (e.Kind == EntityKind.Zombie ? 1 : 0);

            if (entry.ReanimNode != null && !string.Equals(entry.LastState, e.VisualState, StringComparison.Ordinal))
            {
                entry.LastState = e.VisualState;
                entry.ReanimNode.Call("play_state", e.VisualState);
            }

            if (entry.HitFlashTimer > 0f)
            {
                entry.HitFlashTimer = MathF.Max(0f, entry.HitFlashTimer - simDelta);
            }

            entry.Root.Modulate = ComputeModulate(e, entry.HitFlashTimer > 0f);

            if (entry.HpBar != null)
            {
                float maxHp = MathF.Max(1f, e.Stats.Get(StatId.MaxHp));
                float ratio = Math.Clamp(e.CurrentHp / maxHp, 0f, 1f);
                entry.HpBar.Value = ratio * 100f;
                entry.HpBar.Visible = ratio < 0.999f;
            }
        }

        // Prune removed entities.
        var toRemove = new List<int>();
        foreach (int id in _actors.Keys)
        {
            if (!aliveIds.Contains(id)) toRemove.Add(id);
        }
        foreach (int id in toRemove)
        {
            _actors[id].Root.QueueFree();
            _actors.Remove(id);
        }

        // Consume all drained PresentationEvents accumulated across 100Hz simulation ticks since last render frame.
        for (int i = 0; i < drainedEvents.Count; i++)
        {
            var pev = drainedEvents[i];
            switch (pev.Kind)
            {
                case PresentationEventKind.HitFlash:
                    if (_actors.TryGetValue(pev.Entity.Value, out var flashed))
                    {
                        flashed.HitFlashTimer = 0.08f;
                    }
                    break;
                case PresentationEventKind.ActionTriggered:
                    if (_actors.TryGetValue(pev.Entity.Value, out var acting) && acting.ReanimNode != null)
                    {
                        acting.ReanimNode.Call("play_action", pev.Tag);
                    }
                    break;
                case PresentationEventKind.ExplosionVfx:
                    _rings.Add(new RingVfx
                    {
                        Center = WorldToScreen(pev.X, pev.Lane, pev.Z),
                        MaxRadius = MathF.Max(48f, pev.Value * SlotWidth),
                        Elapsed = 0f,
                        Duration = 0.35f,
                        Color = new Color(1.0f, 0.48f, 0.12f, 0.85f),
                    });
                    break;
                case PresentationEventKind.GlitchFired:
                    _rings.Add(new RingVfx
                    {
                        Center = WorldToScreen(pev.X, pev.Lane, pev.Z),
                        MaxRadius = 46f,
                        Elapsed = 0f,
                        Duration = 0.25f,
                        Color = new Color(0.86f, 0.25f, 1.0f, 0.78f),
                    });
                    break;
                case PresentationEventKind.SfxCue:
                    RecordSfxCue(pev.Tag, world.SimTime);
                    break;
            }
        }

        for (int i = _rings.Count - 1; i >= 0; i--)
        {
            _rings[i].Elapsed += simDelta;
            if (_rings[i].Elapsed >= _rings[i].Duration) _rings.RemoveAt(i);
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        for (int i = 0; i < _rings.Count; i++)
        {
            var r = _rings[i];
            float t = Math.Clamp(r.Elapsed / r.Duration, 0f, 1f);
            float radius = Mathf.Lerp(10f, r.MaxRadius, t);
            var col = new Color(r.Color.R, r.Color.G, r.Color.B, r.Color.A * (1f - t));
            DrawArc(r.Center, radius, 0f, Mathf.Tau, 32, col, 4.0f * (1f - t) + 1.5f);
        }
    }

    private void RecordSfxCue(string cueId, float simTime)
    {
        if (_sfxCooldownSimTime.TryGetValue(cueId, out float lastSimTime) && simTime - lastSimTime < 0.04f)
        {
            return; // 40ms SimTime dedupe guard (deterministic under --write-movie)
        }
        _sfxCooldownSimTime[cueId] = simTime;
        SfxCueCount++;
    }

    private ActorEntry CreateActorEntry(Entity e)
    {
        var root = new Node2D { Name = $"E_{e.Id.Value}_{e.DefId.Replace(':', '_')}" };
        AddChild(root);

        var entry = new ActorEntry { Root = root };

        if (e.HasTag(EntityTags.Glitched) && GlitchPresentations.TryGetValue(e.DefId, out var pres))
        {
            var sprite = new Sprite2D
            {
                Texture = _glitchAtlas.GetOrBuild(pres, AssetCatalog.SliceSourceImages),
                Scale = new Vector2(1.05f, 1.05f),
            };
            root.AddChild(sprite);
            entry.GlitchSprite = sprite;
        }
        else if (AssetCatalog.TryGetReanimActorScene(e.VisualProfileKey) is { } reanimScene)
        {
            var reanimNode = reanimScene.Instantiate<Node2D>();
            reanimNode.Scale = new Vector2(0.85f, 0.85f);
            root.AddChild(reanimNode);
            entry.ReanimNode = reanimNode;
            ReanimActorsBound++;
        }
        else
        {
            var placeholder = BuildCleanPlaceholder(e);
            root.AddChild(placeholder);
            entry.PlaceholderControl = placeholder;
        }

        if (e.Kind is EntityKind.Plant or EntityKind.Zombie or EntityKind.GridItem)
        {
            var hpBar = new ProgressBar
            {
                ShowPercentage = false,
                Size = new Vector2(46f, 6f),
                Position = new Vector2(-23f, -42f),
                MaxValue = 100,
                Value = 100,
                Visible = false,
            };
            root.AddChild(hpBar);
            entry.HpBar = hpBar;
        }

        return entry;
    }

    private static Control BuildCleanPlaceholder(Entity e)
    {
        Color fill = e.DefId switch
        {
            "sunflower" => new Color(0.98f, 0.82f, 0.16f),
            "peashooter" => new Color(0.24f, 0.82f, 0.28f),
            "snow_pea" => new Color(0.32f, 0.80f, 0.98f),
            "wallnut" => new Color(0.68f, 0.45f, 0.22f),
            "torchwood" => new Color(0.96f, 0.36f, 0.10f),
            "basic_zombie" => new Color(0.45f, 0.58f, 0.42f),
            "conehead_zombie" => new Color(0.92f, 0.54f, 0.16f),
            "dolphin_rider" => new Color(0.26f, 0.62f, 0.82f),
            "lawn_mower" => new Color(0.85f, 0.18f, 0.18f),
            "sun_drop" => new Color(1.0f, 0.92f, 0.25f),
            "grave" => new Color(0.42f, 0.44f, 0.48f),
            _ => new Color(0.85f, 0.28f, 0.92f),
        };

        Vector2 size = e.Kind switch
        {
            EntityKind.Collectible => new Vector2(26f, 26f),
            EntityKind.Mechanism => new Vector2(42f, 30f),
            EntityKind.Zombie => new Vector2(36f, 56f),
            _ => new Vector2(44f, 44f),
        };

        var box = new ColorRect
        {
            Color = fill,
            Size = size,
            Position = -size * 0.5f,
        };

        var label = new Label
        {
            Text = e.DefId.Length > 7 ? e.DefId[..7] : e.DefId,
            Position = new Vector2(2f, size.Y * 0.5f - 10f),
            Scale = new Vector2(0.72f, 0.72f),
        };
        box.AddChild(label);
        return box;
    }

    private static Color ComputeModulate(Entity e, bool flashing)
    {
        Color c = Colors.White;
        if (e.HasTag(EntityTags.Frozen)) c = new Color(0.45f, 0.72f, 1.0f);
        else if (e.HasTag(EntityTags.Slowed)) c = new Color(0.62f, 0.82f, 1.0f);
        else if (e.HasTag(EntityTags.Hypno)) c = new Color(1.0f, 0.55f, 0.85f);

        if (flashing) c = c.Lerp(new Color(1.8f, 1.8f, 1.8f), 0.65f);
        return c;
    }
}
