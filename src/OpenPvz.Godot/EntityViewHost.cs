// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;
using ProceduralGlitch.Core;

namespace OpenPvz.Godot;

/// <summary>
/// Channels A, C &amp; D continuous-2.5D visual host:
/// - Channel A: zero-reimport ReanimActor bridge + crisp custom vector actor/armor silhouettes (no blocky text boxes)
/// - Channel C: cross-pack 8x8 stitched glitch sprites
/// - Channel D: SimTime-locked hit flash, persistent Zones (black hole/ice/haste), causal arcs, floating burst labels,
///   selected-actor halo, and 40ms deduped SFX cue counter hook
/// </summary>
public partial class EntityViewHost : Node2D
{
    private sealed class ActorEntry
    {
        public Node2D Root = null!;
        public Node2D? ReanimNode;
        public Sprite2D? GlitchSprite;
        public VectorActorGlyph? VectorGlyph;
        public ProgressBar? HpBar;
        public float HitFlashTimer;
        public float TriggerPulseTimer;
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

    private sealed class ArcVfx
    {
        public Vector2 From;
        public Vector2 To;
        public float Elapsed;
        public float Duration;
        public Color Color;
    }

    private sealed class FloatTextVfx
    {
        public Vector2 Pos;
        public string Text = "";
        public float Elapsed;
        public float Duration;
        public Color Color;
    }

    private readonly Dictionary<int, ActorEntry> _actors = new();
    private readonly List<RingVfx> _rings = new();
    private readonly List<ArcVfx> _arcs = new();
    private readonly List<FloatTextVfx> _floatTexts = new();
    private readonly Dictionary<string, float> _sfxCooldownSimTime = new(StringComparer.Ordinal);
    private readonly GlitchAtlasBuilder _glitchAtlas = new();
    private float _lastSimTime;
    private World? _lastWorld;

    public VisualAssetCatalog AssetCatalog { get; } = new();
    public Dictionary<string, PresentationSpec> GlitchPresentations { get; } = new(StringComparer.Ordinal);

    public Vector2 StageOrigin { get; set; } = new(55f, 126f);
    public float SlotWidth { get; set; } = 81f;
    public float SlotHeight { get; set; } = 93f;
    public float HeightPixelsPerUnit { get; set; } = 56f;

    public EntityId SelectedEntityId { get; set; } = EntityId.None;
    public int SfxCueCount { get; private set; }
    public int ReanimActorsBound { get; private set; }

    public void InitializeFromCatalog(MergedContentCatalog catalog) =>
        AssetCatalog.InitializeFromCatalog(catalog);

    public ImageTexture BuildGlitchCardIcon(PresentationSpec pres) =>
        _glitchAtlas.GetOrBuild(pres, AssetCatalog.SliceSourceImages);

    public void ClearAllViews()
    {
        foreach (var entry in _actors.Values) entry.Root.QueueFree();
        _actors.Clear();
        _rings.Clear();
        _arcs.Clear();
        _floatTexts.Clear();
        _sfxCooldownSimTime.Clear();
        _glitchAtlas.Clear();
        _lastSimTime = 0f;
        ReanimActorsBound = 0;
        QueueRedraw();
    }

    public Vector2 WorldToScreen(Vec3 pos) =>
        new(StageOrigin.X + pos.X * SlotWidth, StageOrigin.Y + pos.Y * SlotHeight - pos.Z * HeightPixelsPerUnit);

    public Vec3 ScreenToWorld(Vector2 screen) =>
        new((screen.X - StageOrigin.X) / SlotWidth, (screen.Y - StageOrigin.Y) / SlotHeight, 0f);

    public void SyncFromWorld(
        World world,
        IReadOnlyList<PresentationEvent> drainedEvents,
        IReadOnlyList<NodeTraceEvent> drainedTraces)
    {
        _lastWorld = world;
        float simDelta = MathF.Max(0f, world.SimTime - _lastSimTime);
        _lastSimTime = world.SimTime;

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

            Vector2 pos = WorldToScreen(e.Pos);
            if (e.HasTag(EntityTags.Glitched))
            {
                pos.X += MathF.Sin(world.SimTime * 28f + e.GlitchSeed) * 1.5f;
            }
            entry.Root.Position = pos;
            entry.Root.ZIndex = (int)(e.Pos.Y * 4f) + (e.Kind == EntityKind.Zombie ? 2 : 0);

            if (entry.VectorGlyph != null)
            {
                bool hasArmor = e.ArmorLayers.Any(a => !a.IsDestroyed);
                entry.VectorGlyph.SyncState(hasArmor, e.Pos.Z, e.Exposure == ExposureState.Airborne, entry.TriggerPulseTimer > 0f);
            }

            if (entry.ReanimNode != null && !string.Equals(entry.LastState, e.VisualState, StringComparison.Ordinal))
            {
                entry.LastState = e.VisualState;
                if (entry.ReanimNode.HasMethod("play_state"))
                {
                    entry.ReanimNode.Call("play_state", e.VisualState);
                }
            }

            if (entry.HitFlashTimer > 0f) entry.HitFlashTimer = MathF.Max(0f, entry.HitFlashTimer - simDelta);
            if (entry.TriggerPulseTimer > 0f) entry.TriggerPulseTimer = MathF.Max(0f, entry.TriggerPulseTimer - simDelta);

            entry.Root.Modulate = ComputeModulate(e, entry.HitFlashTimer > 0f);

            if (entry.HpBar != null)
            {
                float maxHp = MathF.Max(1f, e.Stats.Get(StatId.MaxHp));
                float ratio = Math.Clamp(e.CurrentHp / maxHp, 0f, 1f);
                entry.HpBar.Value = ratio * 100f;
                entry.HpBar.Visible = ratio < 0.999f;
            }
        }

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

        // Highlight triggering source actors directly from NodeTraceEvent
        for (int i = 0; i < drainedTraces.Count; i++)
        {
            var tr = drainedTraces[i];
            if (tr.Succeeded && _actors.TryGetValue(tr.OwnerEntity.Value, out var srcEntry))
            {
                srcEntry.TriggerPulseTimer = 0.22f;
            }
        }

        // Consume drained presentation events
        for (int i = 0; i < drainedEvents.Count; i++)
        {
            var pev = drainedEvents[i];
            switch (pev.Kind)
            {
                case PresentationEventKind.HitFlash:
                    if (_actors.TryGetValue(pev.Entity.Value, out var flashed)) flashed.HitFlashTimer = 0.08f;
                    break;
                case PresentationEventKind.ActionTriggered:
                    if (_actors.TryGetValue(pev.Entity.Value, out var acting) && acting.ReanimNode != null && acting.ReanimNode.HasMethod("play_action"))
                    {
                        acting.ReanimNode.Call("play_action", pev.Tag);
                    }
                    break;
                case PresentationEventKind.AreaVfx:
                    _rings.Add(new RingVfx
                    {
                        Center = WorldToScreen(pev.Origin),
                        MaxRadius = MathF.Max(42f, pev.Value * SlotWidth),
                        Elapsed = 0f,
                        Duration = 0.35f,
                        Color = pev.Tag.Contains("blackhole", StringComparison.OrdinalIgnoreCase)
                            ? new Color(0.78f, 0.28f, 1.0f, 0.85f)
                            : new Color(1.0f, 0.56f, 0.16f, 0.80f),
                    });
                    break;
                case PresentationEventKind.CausalArc:
                    if (_arcs.Count < 48)
                    {
                        _arcs.Add(new ArcVfx
                        {
                            From = WorldToScreen(pev.Origin),
                            To = WorldToScreen(pev.TargetPos),
                            Elapsed = 0f,
                            Duration = 0.24f,
                            Color = pev.Tag == "batch"
                                ? new Color(0.95f, 0.32f, 1.0f, 0.92f)
                                : new Color(0.28f, 0.95f, 0.96f, 0.92f),
                        });
                    }
                    break;
                case PresentationEventKind.FloatingText:
                    if (_floatTexts.Count < 32)
                    {
                        _floatTexts.Add(new FloatTextVfx
                        {
                            Pos = WorldToScreen(pev.Origin) + new Vector2(-18f, -34f),
                            Text = pev.Tag,
                            Elapsed = 0f,
                            Duration = 0.72f,
                            Color = new Color(1.0f, 0.94f, 0.42f),
                        });
                    }
                    break;
                case PresentationEventKind.SfxCue:
                    RecordSfxCue(pev.Tag, world.SimTime);
                    break;
            }
        }

        for (int i = _rings.Count - 1; i >= 0; i--) { _rings[i].Elapsed += simDelta; if (_rings[i].Elapsed >= _rings[i].Duration) _rings.RemoveAt(i); }
        for (int i = _arcs.Count - 1; i >= 0; i--) { _arcs[i].Elapsed += simDelta; if (_arcs[i].Elapsed >= _arcs[i].Duration) _arcs.RemoveAt(i); }
        for (int i = _floatTexts.Count - 1; i >= 0; i--) { _floatTexts[i].Elapsed += simDelta; if (_floatTexts[i].Elapsed >= _floatTexts[i].Duration) _floatTexts.RemoveAt(i); }

        QueueRedraw();
    }

    public override void _Draw()
    {
        // 1. Draw persistent spatial zones (black holes, ice fields, haste zones)
        if (_lastWorld != null)
        {
            for (int i = 0; i < _lastWorld.Zones.Count; i++)
            {
                var z = _lastWorld.Zones[i];
                if (!z.Alive) continue;
                Vector2 center = WorldToScreen(z.Center);
                float r = z.Radius * SlotWidth;

                if (z.ZoneId.Contains("blackhole", StringComparison.OrdinalIgnoreCase))
                {
                    DrawCircle(center, r, new Color(0.32f, 0.08f, 0.56f, 0.24f));
                    float spin = _lastWorld.SimTime * 3.5f;
                    DrawArc(center, r * 0.85f, spin, spin + Mathf.Pi * 1.4f, 24, new Color(0.84f, 0.34f, 1.0f, 0.85f), 3.0f, true);
                    DrawArc(center, r * 0.45f, -spin * 1.5f, -spin * 1.5f + Mathf.Pi * 1.2f, 20, new Color(0.28f, 0.94f, 0.96f, 0.85f), 2.5f, true);
                    DrawCircle(center, 9f, new Color(0.08f, 0.02f, 0.14f, 0.95f));
                }
                else if (z.ZoneId.Contains("haste", StringComparison.OrdinalIgnoreCase))
                {
                    DrawCircle(center, r, new Color(1.0f, 0.78f, 0.18f, 0.22f));
                    DrawArc(center, r, 0f, Mathf.Tau, 28, new Color(1.0f, 0.85f, 0.25f, 0.72f), 2.2f, true);
                }
                else
                {
                    DrawCircle(center, r, new Color(0.45f, 0.82f, 1.0f, 0.24f));
                    DrawArc(center, r, 0f, Mathf.Tau, 28, new Color(0.65f, 0.92f, 1.0f, 0.72f), 2.2f, true);
                }
            }

            // Selected actor spotlight ring
            if (SelectedEntityId.IsValid && _lastWorld.TryGetEntity(SelectedEntityId) is { } sel)
            {
                Vector2 sc = WorldToScreen(sel.Pos);
                DrawArc(sc, 38f, 0f, Mathf.Tau, 32, new Color(0.22f, 0.98f, 0.92f, 0.95f), 3.2f, true);
            }
        }

        // 2. Area expansion rings
        for (int i = 0; i < _rings.Count; i++)
        {
            var r = _rings[i];
            float t = Math.Clamp(r.Elapsed / r.Duration, 0f, 1f);
            float radius = Mathf.Lerp(12f, r.MaxRadius, t);
            DrawArc(r.Center, radius, 0f, Mathf.Tau, 32, new Color(r.Color.R, r.Color.G, r.Color.B, r.Color.A * (1f - t)), 3.5f * (1f - t) + 1.2f, true);
        }

        // 3. Causal arcs connecting remote trigger sources to affected targets
        for (int i = 0; i < _arcs.Count; i++)
        {
            var a = _arcs[i];
            float t = Math.Clamp(a.Elapsed / a.Duration, 0f, 1f);
            Vector2 mid = (a.From + a.To) * 0.5f + new Vector2(0f, -28f);
            Color col = new(a.Color.R, a.Color.G, a.Color.B, a.Color.A * (1f - t));
            Vector2 prev = a.From;
            for (int seg = 1; seg <= 8; seg++)
            {
                float u = seg / 8f;
                float inv = 1f - u;
                Vector2 pt = inv * inv * a.From + 2f * inv * u * mid + u * u * a.To;
                DrawLine(prev, pt, col, 2.6f * (1f - t) + 0.8f, true);
                prev = pt;
            }
        }

        // 4. In-place short floating labels (CJK-capable SystemFont)
        var font = UiThemeHelper.GetCjkFont();
        for (int i = 0; i < _floatTexts.Count; i++)
        {
            var ft = _floatTexts[i];
            float t = Math.Clamp(ft.Elapsed / ft.Duration, 0f, 1f);
            Vector2 p = ft.Pos + new Vector2(0f, -24f * t);
            DrawString(font, p + new Vector2(1f, 1f), ft.Text, HorizontalAlignment.Left, -1, 13, new Color(0f, 0f, 0f, 0.80f * (1f - t)));
            DrawString(font, p, ft.Text, HorizontalAlignment.Left, -1, 13, new Color(ft.Color.R, ft.Color.G, ft.Color.B, 1f - t));
        }
    }

    private void RecordSfxCue(string cueId, float simTime)
    {
        if (_sfxCooldownSimTime.TryGetValue(cueId, out float lastSim) && simTime - lastSim < 0.04f) return;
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
            var sprite = new Sprite2D { Texture = _glitchAtlas.GetOrBuild(pres, AssetCatalog.SliceSourceImages), Scale = new Vector2(1.05f, 1.05f) };
            root.AddChild(sprite);
            entry.GlitchSprite = sprite;
        }
        else if (AssetCatalog.TryGetReanimScene(e.VisualId) is { } reanimScene)
        {
            var visualSpec = AssetCatalog.TryGetEntry(e.VisualId);
            float scale = visualSpec?.Scale > 0.05f ? visualSpec.Scale : 0.82f;
            var reanimNode = reanimScene.Instantiate<Node2D>();
            reanimNode.Scale = new Vector2(scale, scale);
            root.AddChild(reanimNode);
            entry.ReanimNode = reanimNode;
            ReanimActorsBound++;
        }
        else if (AssetCatalog.TryGetTexture(e.VisualId) is { } spriteTex)
        {
            var sp = new Sprite2D { Texture = spriteTex, Scale = new Vector2(0.85f, 0.85f) };
            root.AddChild(sp);
        }
        else
        {
            var spec = AssetCatalog.TryGetEntry(e.VisualId);
            var glyph = new VectorActorGlyph(spec?.Shape ?? e.Kind.ToString().ToLowerInvariant(),
                ParseColor(spec?.ColorHex, new Color(0.55f, 0.65f, 0.55f)),
                ParseColor(spec?.AccentHex, Colors.White),
                e.DisplayName);
            root.AddChild(glyph);
            entry.VectorGlyph = glyph;
        }

        if (e.Kind is EntityKind.Plant or EntityKind.Zombie or EntityKind.GridItem)
        {
            var hpBar = new ProgressBar
            {
                ShowPercentage = false,
                Size = new Vector2(46f, 6f),
                Position = new Vector2(-23f, -44f),
                MaxValue = 100,
                Value = 100,
                Visible = false,
            };
            root.AddChild(hpBar);
            entry.HpBar = hpBar;
        }

        return entry;
    }

    private static Color ParseColor(string? hex, Color fallback) =>
        !string.IsNullOrWhiteSpace(hex) && Color.HtmlIsValid(hex) ? Color.FromHtml(hex) : fallback;

    private static Color ComputeModulate(Entity e, bool flashing)
    {
        Color c = Colors.White;
        if (e.HasTag(EntityTags.Frozen)) c = new Color(0.45f, 0.72f, 1.0f);
        else if (e.HasTag(EntityTags.Slowed)) c = new Color(0.65f, 0.84f, 1.0f);
        else if (e.HasTag(EntityTags.Burning)) c = new Color(1.0f, 0.65f, 0.45f);
        else if (e.HasTag(EntityTags.Hypno)) c = new Color(1.0f, 0.55f, 0.86f);
        if (flashing) c = c.Lerp(new Color(1.8f, 1.8f, 1.8f), 0.62f);
        return c;
    }

    /// <summary>Crisp stylized silhouette glyph (replaces ugly raw ColorRect boxes for zombies/mowers/custom actors).</summary>
    private sealed partial class VectorActorGlyph : Node2D
    {
        private readonly string _shape;
        private readonly Color _main;
        private readonly Color _accent;
        private bool _hasArmor;
        private float _elevation;
        private bool _airborne;
        private bool _pulsing;

        public VectorActorGlyph(string shape, Color main, Color accent, string _)
        {
            _shape = shape;
            _main = main;
            _accent = accent;
        }

        public void SyncState(bool hasArmor, float elevation, bool airborne, bool pulsing)
        {
            if (_hasArmor == hasArmor && MathF.Abs(_elevation - elevation) < 0.01f && _airborne == airborne && _pulsing == pulsing) return;
            _hasArmor = hasArmor;
            _elevation = elevation;
            _airborne = airborne;
            _pulsing = pulsing;
            QueueRedraw();
        }

        public override void _Draw()
        {
            // Ground shadow projected beneath elevated actors (e.g. leaping Dolphin Rider)
            float shadowY = 24f + _elevation * 56f;
            DrawSetTransform(new Vector2(0f, shadowY), 0f, new Vector2(1.0f, 0.36f));
            DrawCircle(Vector2.Zero, 20f, new Color(0f, 0f, 0f, 0.28f));
            DrawSetTransform(Vector2.Zero, 0f, Vector2.One);

            if (_pulsing)
            {
                DrawArc(Vector2.Zero, 30f, 0f, Mathf.Tau, 24, new Color(0.30f, 0.96f, 0.98f, 0.75f), 2.5f, true);
            }

            switch (_shape)
            {
                case "zombie_basic":
                case "zombie_cone":
                case "zombie_dolphin":
                    DrawZombieSilhouette();
                    break;
                case "mower":
                    DrawMowerSilhouette();
                    break;
                case "plant_void":
                    DrawVoidFlower();
                    break;
                case "sun":
                    DrawCircle(Vector2.Zero, 14f, _accent);
                    DrawCircle(Vector2.Zero, 10f, _main);
                    break;
                case "grave":
                    DrawRect(new Rect2(-18f, -20f, 36f, 40f), _main);
                    DrawArc(new Vector2(0f, -20f), 18f, Mathf.Pi, Mathf.Tau, 16, _main, 12f, true);
                    DrawLine(new Vector2(0f, -14f), new Vector2(0f, 8f), _accent, 3f);
                    DrawLine(new Vector2(-8f, -5f), new Vector2(8f, -5f), _accent, 3f);
                    break;
                default:
                    DrawCircle(Vector2.Zero, 20f, _accent);
                    DrawCircle(Vector2.Zero, 16f, _main);
                    break;
            }
        }

        private void DrawZombieSilhouette()
        {
            // Torso & legs
            DrawRect(new Rect2(-11f, -6f, 22f, 24f), new Color(0.32f, 0.26f, 0.22f));
            DrawRect(new Rect2(-9f, 16f, 7f, 12f), new Color(0.22f, 0.25f, 0.34f));
            DrawRect(new Rect2(2f, 16f, 7f, 12f), new Color(0.22f, 0.25f, 0.34f));
            // Outstretched zombie arm facing left
            DrawLine(new Vector2(-8f, 2f), new Vector2(-24f, -2f), _main, 5f, true);
            // Head + eyes
            DrawCircle(new Vector2(0f, -17f), 13f, _main);
            DrawCircle(new Vector2(-5f, -19f), 3.2f, Colors.White);
            DrawCircle(new Vector2(-6f, -19f), 1.4f, Colors.Black);

            if (_shape == "zombie_cone" && _hasArmor)
            {
                // Distinct traffic cone helmet (vanishes immediately when armor layer is stripped/destroyed!)
                DrawPolygon(new[] { new Vector2(-13f, -24f), new Vector2(13f, -24f), new Vector2(2f, -45f) }, new[] { _accent });
                DrawLine(new Vector2(-14f, -24f), new Vector2(14f, -24f), new Color(0.85f, 0.38f, 0.06f), 3.5f);
            }
            else if (_shape == "zombie_dolphin")
            {
                // Sleek dolphin silhouette carried below/beside rider
                DrawPolygon(new[] { new Vector2(-26f, 8f), new Vector2(20f, 2f), new Vector2(26f, 12f), new Vector2(-18f, 16f) }, new[] { _main });
                DrawPolygon(new[] { new Vector2(-2f, 4f), new Vector2(6f, -6f), new Vector2(10f, 5f) }, new[] { _accent });
            }
        }

        private void DrawMowerSilhouette()
        {
            DrawRect(new Rect2(-20f, -10f, 38f, 22f), _main);
            DrawLine(new Vector2(-18f, -10f), new Vector2(-26f, -24f), _accent, 3.5f, true);
            DrawCircle(new Vector2(-11f, 13f), 7f, new Color(0.16f, 0.16f, 0.18f));
            DrawCircle(new Vector2(11f, 13f), 7f, new Color(0.16f, 0.16f, 0.18f));
            DrawCircle(new Vector2(-11f, 13f), 3f, _accent);
            DrawCircle(new Vector2(11f, 13f), 3f, _accent);
        }

        private void DrawVoidFlower()
        {
            for (int k = 0; k < 6; k++)
            {
                float a = k * Mathf.Tau / 6f;
                Vector2 petal = new(MathF.Cos(a) * 14f, MathF.Sin(a) * 14f);
                DrawCircle(petal, 10f, _main);
            }
            DrawCircle(Vector2.Zero, 11f, new Color(0.12f, 0.04f, 0.22f));
            DrawArc(Vector2.Zero, 12f, 0f, Mathf.Tau, 24, _accent, 2.5f, true);
        }
    }
}
