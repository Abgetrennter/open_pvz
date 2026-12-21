// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json.Serialization;

namespace OpenPvz.Core;

public sealed class ArmorLayerSpec
{
    [JsonPropertyName("id")] public string Id { get; set; } = "armor";
    [JsonPropertyName("hp")] public float Hp { get; set; } = 370f;
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();
    [JsonPropertyName("absorbs_non_piercing")] public bool AbsorbsNonPiercing { get; set; } = true;

    public ArmorLayerSpec Clone() => new()
    {
        Id = Id,
        Hp = Hp,
        Tags = new List<string>(Tags),
        AbsorbsNonPiercing = AbsorbsNonPiercing,
    };
}

/// <summary>
/// Pure-data actor definition loaded from Pack JSON (or generated dynamically by GlitchTreeGenerator).
/// Completely replaces hardcoded ClassicUnitCatalog species classes.
/// </summary>
public sealed class ActorDef
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("display_name")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("kind")] public string KindName { get; set; } = "plant";
    [JsonPropertyName("team")] public string TeamName { get; set; } = "plant";
    [JsonPropertyName("slot_layer")] public string SlotLayerName { get; set; } = "main";
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();
    [JsonPropertyName("visual_id")] public string VisualId { get; set; } = "";
    [JsonPropertyName("sfx_id")] public string? SfxId { get; set; }
    [JsonPropertyName("radius")] public float RadiusSlots { get; set; } = 0.36f;
    [JsonPropertyName("sun_cost")] public int SunCost { get; set; } = 100;
    [JsonPropertyName("cooldown")] public float CooldownSeconds { get; set; } = 7.5f;
    [JsonPropertyName("stats")] public Dictionary<string, float> Stats { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("armor_layers")] public List<ArmorLayerSpec> ArmorLayers { get; set; } = new();
    [JsonPropertyName("behaviors")] public List<BehaviorSpec> Behaviors { get; set; } = new();
    [JsonPropertyName("triggers")] public List<TriggerSpec> Triggers { get; set; } = new();
    [JsonPropertyName("phases")] public List<PhaseRuleSpec> Phases { get; set; } = new();

    [JsonIgnore] public uint GlitchSeed { get; set; }
    [JsonIgnore] public string SourcePackId { get; set; } = "";

    public EntityKind ParseKind() => KindName.ToLowerInvariant() switch
    {
        "plant" => EntityKind.Plant,
        "zombie" => EntityKind.Zombie,
        "projectile" => EntityKind.Projectile,
        "grid_item" => EntityKind.GridItem,
        "collectible" => EntityKind.Collectible,
        "mechanism" => EntityKind.Mechanism,
        "zone" => EntityKind.Zone,
        "attachment" => EntityKind.Attachment,
        _ => EntityKind.Plant,
    };

    public Team ParseTeam() => TeamName.ToLowerInvariant() switch
    {
        "plant" => Team.Plant,
        "zombie" => Team.Zombie,
        _ => Team.Neutral,
    };

    public GridSlotLayer ParseSlotLayer() => SlotLayerName.ToLowerInvariant() switch
    {
        "base" => GridSlotLayer.Base,
        "shell" => GridSlotLayer.Shell,
        "top" => GridSlotLayer.Top,
        _ => GridSlotLayer.Main,
    };

    public void EnsureAllNodeIds()
    {
        int seq = 1;
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Triggers.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Triggers[i].Id)) Triggers[i].Id = $"t{i + 1}";
            Triggers[i].Root?.EnsureNodeIds($"{Id}.{Triggers[i].Id}", ref seq, used);
        }
        for (int i = 0; i < Phases.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Phases[i].Id)) Phases[i].Id = $"p{i + 1}";
            for (int s = 0; s < Phases[i].Steps.Count; s++)
            {
                Phases[i].Steps[s].EnsureNodeIds($"{Id}.{Phases[i].Id}", ref seq, used);
            }
        }
    }

    public ActorDef Clone() => new()
    {
        Id = Id,
        DisplayName = DisplayName,
        KindName = KindName,
        TeamName = TeamName,
        SlotLayerName = SlotLayerName,
        Tags = new List<string>(Tags),
        VisualId = VisualId,
        SfxId = SfxId,
        RadiusSlots = RadiusSlots,
        SunCost = SunCost,
        CooldownSeconds = CooldownSeconds,
        Stats = new Dictionary<string, float>(Stats, StringComparer.OrdinalIgnoreCase),
        ArmorLayers = ArmorLayers.Select(a => a.Clone()).ToList(),
        Behaviors = Behaviors.Select(b => b.Clone()).ToList(),
        Triggers = Triggers.Select(t => t.Clone()).ToList(),
        Phases = Phases.Select(p => p.Clone()).ToList(),
        GlitchSeed = GlitchSeed,
        SourcePackId = SourcePackId,
    };
}

/// <summary>
/// Pure-data world-level overlay pack item (cross-pack non-destructive Triggers &amp; Phases).
/// </summary>
public sealed class OverlayDef
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("display_name")] public string DisplayName { get; set; } = "";
    [JsonPropertyName("enabled_by_default")] public bool EnabledByDefault { get; set; } = true;
    [JsonPropertyName("triggers")] public List<TriggerSpec> Triggers { get; set; } = new();
    [JsonPropertyName("phases")] public List<PhaseRuleSpec> Phases { get; set; } = new();
    [JsonIgnore] public string SourcePackId { get; set; } = "";

    public void EnsureAllNodeIds()
    {
        int seq = 1;
        for (int i = 0; i < Triggers.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Triggers[i].Id)) Triggers[i].Id = $"ot{i + 1}";
            Triggers[i].Root?.EnsureNodeIds($"{Id}.{Triggers[i].Id}", ref seq);
        }
        for (int i = 0; i < Phases.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Phases[i].Id)) Phases[i].Id = $"op{i + 1}";
            for (int s = 0; s < Phases[i].Steps.Count; s++)
            {
                Phases[i].Steps[s].EnsureNodeIds($"{Id}.{Phases[i].Id}", ref seq);
            }
        }
    }
}

/// <summary>
/// Unified continuous-2.5D simulation entity for Plants, Zombies, GridItems, Collectibles, Mechanisms.
/// Owns mutable cloned Triggers/Phases/Behaviors so ChainInspectorPanel can live-edit or mutate any actor!
/// </summary>
public sealed class Entity
{
    private int _nextBuffToken = 1;
    private int _nextNodeSeq = 1;

    public EntityId Id { get; }
    public string DefId { get; }
    public string DisplayName { get; set; }
    public EntityKind Kind { get; }
    public Team Team { get; set; }
    public Vec3 Pos { get; set; }
    public Vec3 Vel { get; set; }
    public int GridRow { get; set; } = -1;
    public int GridCol { get; set; } = -1;
    public GridSlotLayer SlotLayer { get; set; }
    public float RadiusSlots { get; set; }
    public ExposureState Exposure { get; set; } = ExposureState.Ground;
    public bool Alive { get; set; } = true;
    public int SpawnTick { get; }

    public PropertySet Stats { get; } = new();
    public List<HealthLayer> ArmorLayers { get; } = new();
    public float CurrentHp { get; set; }
    public EntityTags BaseTags { get; set; }
    public HashSet<string>? CustomTags { get; set; }
    public List<BuffInstance> Buffs { get; } = new();
    public List<AuraDef> Auras { get; } = new();

    // Unified data-driven brain: editable live in ChainInspectorPanel & mutated by GlitchTreeGenerator!
    public List<TriggerSpec> Triggers { get; } = new();
    public List<PhaseRuleSpec> Phases { get; } = new();
    public List<BehaviorSpec> Behaviors { get; } = new();

    public string VisualId { get; set; }
    public string VisualState { get; set; } = "idle";
    public uint GlitchSeed { get; set; }

    public int LifetimeTicksRemaining { get; set; } = -1;
    public int PhaseStep { get; set; }
    public float PhaseTimer { get; set; }
    public float CollectibleValue { get; set; }
    public float BurningTickTimer { get; set; }

    public Entity(EntityId id, ActorDef def, Vec3 pos, int gridRow, int gridCol, int spawnTick)
    {
        Id = id;
        DefId = def.Id;
        DisplayName = string.IsNullOrWhiteSpace(def.DisplayName) ? def.Id : def.DisplayName;
        Kind = def.ParseKind();
        Team = def.ParseTeam();
        Pos = pos;
        GridRow = gridRow;
        GridCol = gridCol;
        SlotLayer = def.ParseSlotLayer();
        RadiusSlots = MathF.Max(0.15f, def.RadiusSlots);
        SpawnTick = spawnTick;
        VisualId = string.IsNullOrWhiteSpace(def.VisualId) ? def.Id : def.VisualId;
        GlitchSeed = def.GlitchSeed;

        BaseTags = TagCodec.ParseFlags(def.Tags, out var custom);
        CustomTags = custom;

        foreach (var kv in def.Stats)
        {
            if (StatCodec.TryParse(kv.Key, out var statId))
            {
                Stats.SetBase(statId, kv.Value);
            }
        }
        CurrentHp = Stats.Get(StatId.MaxHp);

        for (int i = 0; i < def.ArmorLayers.Count; i++)
        {
            var a = def.ArmorLayers[i];
            var layerTags = TagCodec.ParseFlags(a.Tags, out _);
            ArmorLayers.Add(new HealthLayer(a.Id, a.Hp, a.AbsorbsNonPiercing, layerTags));
        }

        for (int i = 0; i < def.Behaviors.Count; i++)
        {
            Behaviors.Add(def.Behaviors[i].Clone());
        }

        for (int i = 0; i < def.Triggers.Count; i++)
        {
            Triggers.Add(def.Triggers[i].Clone());
        }

        for (int i = 0; i < def.Phases.Count; i++)
        {
            Phases.Add(def.Phases[i].Clone());
        }

        EnsureInstanceNodeIds();
    }

    public void EnsureInstanceNodeIds()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Triggers.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Triggers[i].Id)) Triggers[i].Id = $"t{i + 1}";
            Triggers[i].Root?.EnsureNodeIds($"e{Id.Value}.{Triggers[i].Id}", ref _nextNodeSeq, used);
        }
        for (int i = 0; i < Phases.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Phases[i].Id)) Phases[i].Id = $"p{i + 1}";
            for (int s = 0; s < Phases[i].Steps.Count; s++)
            {
                Phases[i].Steps[s].EnsureNodeIds($"e{Id.Value}.{Phases[i].Id}", ref _nextNodeSeq, used);
            }
        }
    }

    public EntityTags EffectiveTags
    {
        get
        {
            EntityTags tags = BaseTags;
            for (int i = 0; i < Buffs.Count; i++) tags |= Buffs[i].AddedTags;
            return tags;
        }
    }

    public LivenessAxes EffectiveLiveness
    {
        get
        {
            LivenessAxes disabled = LivenessAxes.None;
            for (int i = 0; i < Buffs.Count; i++) disabled |= Buffs[i].DisabledAxes;
            return LivenessAxes.All & ~disabled;
        }
    }

    public bool HasAxis(LivenessAxes axis) => (EffectiveLiveness & axis) == axis;
    public bool HasTag(EntityTags tag) => (EffectiveTags & tag) == tag;
    public bool HasTagName(string? tagName) => string.IsNullOrWhiteSpace(tagName) || TagCodec.Matches(EffectiveTags, CustomTags, tagName);
    public bool IsProtectedFromGlitch => HasTag(EntityTags.ProtectedFromGlitch);

    public void AddOrRefreshBuff(BuffInstance buff)
    {
        if (buff.ExcludedTargetTags != EntityTags.None && (EffectiveTags & buff.ExcludedTargetTags) != 0)
        {
            return;
        }
        if (buff.StackPolicy == BuffStackPolicy.Refresh)
        {
            for (int i = 0; i < Buffs.Count; i++)
            {
                if (string.Equals(Buffs[i].BuffId, buff.BuffId, StringComparison.Ordinal))
                {
                    RemoveBuffAt(i);
                    break;
                }
            }
        }
        int token = _nextBuffToken++;
        buff.InstanceToken = token;
        Buffs.Add(buff);
        for (int i = 0; i < buff.Modifiers.Count; i++)
        {
            Stats.AddModifier(buff.Modifiers[i], ownerToken: token);
        }
    }

    public bool RemoveBuffBySource(string sourceId)
    {
        bool any = false;
        for (int i = Buffs.Count - 1; i >= 0; i--)
        {
            if (string.Equals(Buffs[i].SourceId, sourceId, StringComparison.Ordinal))
            {
                RemoveBuffAt(i);
                any = true;
            }
        }
        return any;
    }

    public bool RemoveBuffsBySourcePrefix(string prefix)
    {
        bool any = false;
        for (int i = Buffs.Count - 1; i >= 0; i--)
        {
            if (Buffs[i].SourceId.StartsWith(prefix, StringComparison.Ordinal))
            {
                RemoveBuffAt(i);
                any = true;
            }
        }
        return any;
    }

    public void TickBuffs()
    {
        for (int i = Buffs.Count - 1; i >= 0; i--)
        {
            var b = Buffs[i];
            if (b.IsPermanent) continue;
            b.RemainingTicks--;
            if (b.RemainingTicks <= 0) RemoveBuffAt(i);
        }
    }

    private void RemoveBuffAt(int index)
    {
        var b = Buffs[index];
        Buffs.RemoveAt(index);
        Stats.RemoveModifiersByToken(b.InstanceToken);
    }
}

/// <summary>
/// Compact pooled continuous-2.5D projectile carrying additive DynamicsSpec[] and lazy EffectNode payload slots.
/// </summary>
public sealed class ProjectileRecord
{
    public EntityId Id;
    public EntityId Source;
    public Team Team;
    public string VisualId = "visual:projectile.default";
    public EntityTags Tags;
    public HashSet<string>? CustomTags;
    public Vec3 Origin;
    public Vec3 Pos;
    public Vec3 Vel;
    public float HeadingRad;
    public float GravityZ;
    public float Damage;
    public float Scale = 1.0f;
    public int PierceRemaining = 1;
    public int BouncesRemaining;
    public int RemainingTicks = 450;
    public float AgeSeconds;
    public int PayloadDepth;
    public bool Alive = true;
    public uint GlitchSeed;

    public List<DynamicsSpec>? Dynamics;
    public ProjectileSlotsSpec? Slots;
    public bool OnTimerFired;
    public float WhileFlyingAccum;

    public HashSet<int>? HitEntityIds;
    public HashSet<int>? PassedNearEntityIds;

    // Compact ring buffer of recent 2.5D positions for crisp visual trail rendering (read-only by view).
    public readonly Vec3[] Trail = new Vec3[18];
    public int TrailCount;
    public int TrailHead;

    public void PushTrailPoint(Vec3 pos)
    {
        Trail[TrailHead] = pos;
        TrailHead = (TrailHead + 1) % Trail.Length;
        if (TrailCount < Trail.Length) TrailCount++;
    }
}

/// <summary>
/// Continuous-2.5D persistent spatial zone (ice field, gravity black hole, fire zone, haste pad).
/// </summary>
public sealed class ZoneRecord
{
    public EntityId Id;
    public EntityId Source;
    public Team Team;
    public string ZoneId = "";
    public string VisualId = "";
    public Vec3 Center;
    public float Radius;
    public int RemainingTicks;
    public float TickIntervalSeconds;
    public float TickAccum;
    public float MoveSpeedMul = 1.0f;
    public float PullForce;
    public bool PullProjectiles;
    public EntityTags ExcludeTags;
    public EffectNode? OnTickEach;
    public int PayloadDepth;
    public bool Alive = true;
}
