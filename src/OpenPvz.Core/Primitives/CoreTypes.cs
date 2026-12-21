// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

public readonly record struct EntityId(int Value)
{
    public static readonly EntityId None = new(0);
    public bool IsValid => Value > 0;
    public override string ToString() => $"#{Value}";
}

public enum Team : byte
{
    Neutral = 0,
    Plant = 1,
    Zombie = 2,
}

/// <summary>
/// Unified 8-kind entity universe covering classic PvZ 1 and emergent glitch interactions.
/// </summary>
public enum EntityKind : byte
{
    Plant = 0,
    Zombie = 1,
    Projectile = 2,
    GridItem = 3,
    Collectible = 4,
    Mechanism = 5,
    Zone = 6,
    Attachment = 7,
}

public enum GridSlotLayer : byte
{
    Base = 0,   // LilyPad / FlowerPot
    Main = 1,   // Standard plants / Graves
    Shell = 2,  // Pumpkin
    Top = 3,    // CoffeeBean / Ladder
}

public enum TerrainKind : byte
{
    Grass = 0,
    Pool = 1,
    Roof = 2,
}

public enum ExposureState : byte
{
    Ground = 0,
    Submerged = 1,
    Underground = 2,
    Airborne = 3,
    Flying = 4,
}

/// <summary>
/// 7-axis capability mask preserved from classic PvZ liveness semantics.
/// </summary>
[Flags]
public enum LivenessAxes : byte
{
    None = 0,
    Move = 1 << 0,
    Attack = 1 << 1,
    Trigger = 1 << 2,
    Damageable = 1 << 3,
    Targetable = 1 << 4,
    Animate = 1 << 5,
    Lifecycle = 1 << 6,
    All = Move | Attack | Trigger | Damageable | Targetable | Animate | Lifecycle,
}

[Flags]
public enum EntityTags : ulong
{
    None = 0,
    Plant = 1UL << 0,
    Zombie = 1UL << 1,
    Pea = 1UL << 2,
    Fire = 1UL << 3,
    Ice = 1UL << 4,
    Vehicle = 1UL << 5,
    Aquatic = 1UL << 6,
    Flying = 1UL << 7,
    Explosive = 1UL << 8,
    Sun = 1UL << 9,
    Mechanism = 1UL << 10,
    ProtectedFromGlitch = 1UL << 11,
    Glitched = 1UL << 12,
    SplitChild = 1UL << 13,
    Slowed = 1UL << 14,
    Frozen = 1UL << 15,
    Hypno = 1UL << 16,
    Knockback = 1UL << 17,
}

public enum ProjectileKind : byte
{
    Pea = 0,
    SnowPea = 1,
    FirePea = 2,
    Melon = 3,
    GlitchOrb = 4,
}

public enum StatId : byte
{
    MaxHp = 0,
    MoveSpeed = 1,          // slots per second
    AttackInterval = 2,     // seconds
    Damage = 3,
    BurstCount = 4,
    ProjectileSpeed = 5,    // slots per second
    ProjectileScale = 6,
    SunProduction = 7,
    DetectionRange = 8,     // slots
    BiteDps = 9,
    Count = 10,
}

public sealed class HealthLayer
{
    public string LayerId { get; }
    public float MaxHp { get; }
    public float CurrentHp { get; set; }
    public bool AbsorbsNonPiercing { get; }

    public HealthLayer(string layerId, float maxHp, bool absorbsNonPiercing = true)
    {
        LayerId = layerId;
        MaxHp = maxHp;
        CurrentHp = maxHp;
        AbsorbsNonPiercing = absorbsNonPiercing;
    }

    public bool IsDestroyed => CurrentHp <= 0f;
}

public enum PresentationEventKind : byte
{
    EntitySpawned = 0,
    EntityRemoved = 1,
    StateChanged = 2,
    ActionTriggered = 3,
    HitFlash = 4,
    ExplosionVfx = 5,
    SfxCue = 6,
    GlitchFired = 7,
}

/// <summary>
/// Read-only visual/audio cue emitted by OpenPvz.Core for the Godot presentation shell.
/// Logic never reads this back.
/// </summary>
public readonly struct PresentationEvent
{
    public PresentationEventKind Kind { get; }
    public EntityId Entity { get; }
    public int Lane { get; }
    public float X { get; }
    public float Z { get; }
    public string Tag { get; }
    public float Value { get; }

    public PresentationEvent(
        PresentationEventKind kind,
        EntityId entity,
        int lane,
        float x,
        float z,
        string tag,
        float value = 0f)
    {
        Kind = kind;
        Entity = entity;
        Lane = lane;
        X = x;
        Z = z;
        Tag = tag;
        Value = value;
    }
}
