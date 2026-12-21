// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

public sealed class UnitDef
{
    public string DefId { get; }
    public EntityKind Kind { get; }
    public Team DefaultTeam { get; }
    public GridSlotLayer SlotLayer { get; }
    public EntityTags BaseTags { get; }
    public float BaseMaxHp { get; }
    public float BaseMoveSpeedMin { get; }
    public float BaseMoveSpeedMax { get; }
    public float BaseAttackInterval { get; }
    public float BaseDamage { get; }
    public float BaseProjectileSpeed { get; }
    public ProjectileKind DefaultProjectileKind { get; }
    public float BaseSunProduction { get; }
    public float BaseBiteDps { get; }
    public float BaseDetectionRange { get; }
    public float WidthSlots { get; }
    public float HeightMin { get; }
    public float HeightMax { get; }
    public int SunCost { get; }
    public float CooldownSeconds { get; }
    public string VisualProfileKey { get; }
    public uint GlitchSeed { get; }
    public Func<Entity, List<HealthLayer>>? CreateArmorLayers { get; init; }
    public Action<World, Entity>? OnSpawnSetup { get; init; }
    /// <summary>
    /// Optional unit-specific tick handler (e.g. Dolphin leap, LawnMower sweep).
    /// Returns true if it handled this tick's default movement/behavior.
    /// </summary>
    public Func<World, Entity, bool>? CustomTick { get; init; }

    public UnitDef(
        string defId,
        EntityKind kind,
        Team defaultTeam,
        float baseMaxHp,
        GridSlotLayer slotLayer = GridSlotLayer.Main,
        EntityTags baseTags = EntityTags.None,
        float moveSpeedMin = 0f,
        float moveSpeedMax = 0f,
        float attackInterval = 1.4f,
        float damage = 20f,
        float projectileSpeed = 4.2f,
        ProjectileKind defaultProjectileKind = ProjectileKind.Pea,
        float sunProduction = 0f,
        float biteDps = 100f,
        float detectionRange = 9.5f,
        float widthSlots = 0.65f,
        float heightMin = 0f,
        float heightMax = 1.0f,
        int sunCost = 100,
        float cooldownSeconds = 7.5f,
        string? visualProfileKey = null,
        uint glitchSeed = 0u)
    {
        DefId = defId;
        Kind = kind;
        DefaultTeam = defaultTeam;
        SlotLayer = slotLayer;
        BaseTags = baseTags;
        BaseMaxHp = baseMaxHp;
        BaseMoveSpeedMin = moveSpeedMin;
        BaseMoveSpeedMax = moveSpeedMax > 0f ? moveSpeedMax : moveSpeedMin;
        BaseAttackInterval = attackInterval;
        BaseDamage = damage;
        BaseProjectileSpeed = projectileSpeed;
        DefaultProjectileKind = defaultProjectileKind;
        BaseSunProduction = sunProduction;
        BaseBiteDps = biteDps;
        BaseDetectionRange = detectionRange;
        WidthSlots = widthSlots;
        HeightMin = heightMin;
        HeightMax = heightMax;
        SunCost = sunCost;
        CooldownSeconds = cooldownSeconds;
        VisualProfileKey = visualProfileKey ?? defId;
        GlitchSeed = glitchSeed;
    }
}

/// <summary>
/// Unified simulation entity for Plants, Zombies, GridItems, Collectibles, Mechanisms, and Zones.
/// Pure C# data object with zero Godot Node dependency.
/// </summary>
public sealed class Entity
{
    private int _nextBuffToken = 1;

    public EntityId Id { get; }
    public string DefId { get; }
    public EntityKind Kind { get; }
    public Team Team { get; set; }
    public int Lane { get; set; }
    public int Col { get; set; }
    public GridSlotLayer SlotLayer { get; set; }
    public float X { get; set; }
    public float Z { get; set; }
    public float Vz { get; set; }
    public float WidthSlots { get; set; }
    public float HeightMin { get; set; }
    public float HeightMax { get; set; }
    public ExposureState Exposure { get; set; } = ExposureState.Ground;
    public bool Alive { get; set; } = true;
    public int SpawnTick { get; }

    public PropertySet Stats { get; } = new();
    public List<HealthLayer> ArmorLayers { get; } = new();
    public float CurrentHp { get; set; }
    public EntityTags BaseTags { get; set; }
    public List<BuffInstance> Buffs { get; } = new();
    public List<AuraDef> Auras { get; } = new();
    public Func<World, Entity, bool>? CustomTick { get; set; }

    public string VisualProfileKey { get; set; }
    public string VisualState { get; set; } = "idle";
    public uint GlitchSeed { get; set; }

    // Per-entity separated timers & phase state (no shared timer collisions).
    public float ActionTimer { get; set; }
    public float SunTimer { get; set; }
    public float PeriodicGlitchTimer { get; set; }
    public int LifetimeTicksRemaining { get; set; } = -1;
    public int PhaseStep { get; set; }
    public float PhaseTimer { get; set; }
    public float CollectibleValue { get; set; }
    public ProjectileKind DefaultProjectileKind { get; set; }
    public bool AttacksEnemies { get; set; }
    public bool ProducesSun { get; set; }

    public Entity(EntityId id, UnitDef def, int lane, int col, float x, int spawnTick)
    {
        Id = id;
        DefId = def.DefId;
        Kind = def.Kind;
        Team = def.DefaultTeam;
        Lane = lane;
        Col = col;
        SlotLayer = def.SlotLayer;
        X = x;
        WidthSlots = def.WidthSlots;
        HeightMin = def.HeightMin;
        HeightMax = def.HeightMax;
        SpawnTick = spawnTick;
        BaseTags = def.BaseTags;
        VisualProfileKey = def.VisualProfileKey;
        GlitchSeed = def.GlitchSeed;
        DefaultProjectileKind = def.DefaultProjectileKind;
        CustomTick = def.CustomTick;

        Stats.SetBase(StatId.MaxHp, def.BaseMaxHp);
        Stats.SetBase(StatId.AttackInterval, def.BaseAttackInterval);
        Stats.SetBase(StatId.Damage, def.BaseDamage);
        Stats.SetBase(StatId.ProjectileSpeed, def.BaseProjectileSpeed);
        Stats.SetBase(StatId.SunProduction, def.BaseSunProduction);
        Stats.SetBase(StatId.BiteDps, def.BaseBiteDps);
        Stats.SetBase(StatId.DetectionRange, def.BaseDetectionRange);
        CurrentHp = def.BaseMaxHp;

        if (def.CreateArmorLayers != null)
        {
            ArmorLayers.AddRange(def.CreateArmorLayers(this));
        }
    }

    public EntityTags EffectiveTags
    {
        get
        {
            EntityTags tags = BaseTags;
            for (int i = 0; i < Buffs.Count; i++)
            {
                tags |= Buffs[i].AddedTags;
            }
            return tags;
        }
    }

    public LivenessAxes EffectiveLiveness
    {
        get
        {
            LivenessAxes disabled = LivenessAxes.None;
            for (int i = 0; i < Buffs.Count; i++)
            {
                disabled |= Buffs[i].DisabledAxes;
            }
            return LivenessAxes.All & ~disabled;
        }
    }

    public bool HasAxis(LivenessAxes axis) => (EffectiveLiveness & axis) == axis;

    public bool HasTag(EntityTags tag) => (EffectiveTags & tag) == tag;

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
            if (b.RemainingTicks <= 0)
            {
                RemoveBuffAt(i);
            }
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
/// Compact pooled projectile record stored in World.Projectiles (zero Godot Node2D allocation).
/// Supports 3D height projection, piercing, Torchwood cell-pass rewrite, and MultiMesh rendering.
/// </summary>
public sealed class ProjectileRecord
{
    public EntityId Id;
    public EntityId Source;
    public Team Team;
    public ProjectileKind Kind;
    public EntityTags Tags;
    public int Lane;
    public int LastCellLane;
    public int LastCellCol;
    public float X;
    public float YOffsetSlots; // Lateral offset for angled split shots
    public float Z;
    public float Vx;
    public float Vy;
    public float Vz;
    public float Gravity;
    public float Damage;
    public float Scale;
    public int PierceRemaining;
    public int RemainingTicks;
    public bool Alive;
    public uint GlitchSeed;
    public HashSet<int>? HitEntityIds;
}
