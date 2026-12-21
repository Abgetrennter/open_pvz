// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

public readonly record struct EntityId(int Value)
{
    public static readonly EntityId None = new(0);
    public bool IsValid => Value > 0;
    public override string ToString() => $"#{Value}";
}

/// <summary>
/// Continuous 2.5D stage coordinates in slot units:
/// X = horizontal (left -&gt; right), Y = vertical stage axis (top -&gt; bottom), Z = elevation above ground.
/// </summary>
public readonly struct Vec3 : IEquatable<Vec3>
{
    public readonly float X;
    public readonly float Y;
    public readonly float Z;

    public static readonly Vec3 Zero = new(0f, 0f, 0f);

    public Vec3(float x, float y, float z = 0f)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public float Length2DSq => X * X + Y * Y;
    public float Length2D => MathF.Sqrt(Length2DSq);

    public Vec3 Normalized2D()
    {
        float len = Length2D;
        return len > 1e-5f ? new Vec3(X / len, Y / len, 0f) : new Vec3(1f, 0f, 0f);
    }

    public static float Distance2DSq(Vec3 a, Vec3 b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    public static float Distance2D(Vec3 a, Vec3 b) => MathF.Sqrt(Distance2DSq(a, b));

    public static Vec3 FromAngleDeg(float deg, float magnitude = 1f)
    {
        float rad = deg * (MathF.PI / 180f);
        return new Vec3(MathF.Cos(rad) * magnitude, MathF.Sin(rad) * magnitude, 0f);
    }

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);

    public bool Equals(Vec3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
    public override bool Equals(object? obj) => obj is Vec3 other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public override string ToString() => $"({X:0.##}, {Y:0.##}, {Z:0.##})";
}

public enum Team : byte
{
    Neutral = 0,
    Plant = 1,
    Zombie = 2,
}

/// <summary>Unified 8-kind entity universe covering classic PvZ and emergent cross-pack interactions.</summary>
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

public static class EntityKindCodec
{
    public static string ToWireName(EntityKind kind) => kind switch
    {
        EntityKind.Plant => "plant",
        EntityKind.Zombie => "zombie",
        EntityKind.Projectile => "projectile",
        EntityKind.GridItem => "grid_item",
        EntityKind.Collectible => "collectible",
        EntityKind.Mechanism => "mechanism",
        EntityKind.Zone => "zone",
        EntityKind.Attachment => "attachment",
        _ => "plant",
    };
}

public enum GridSlotLayer : byte
{
    Base = 0,
    Main = 1,
    Shell = 2,
    Top = 3,
}

public enum TerrainKind : byte
{
    Grass = 0,
    Pool = 1,
    Roof = 2,
    OpenStage = 3,
}

public enum ExposureState : byte
{
    Ground = 0,
    Submerged = 1,
    Underground = 2,
    Airborne = 3,
    Flying = 4,
}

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
    Metal = 1UL << 18,
    Burning = 1UL << 19,
    Hasted = 1UL << 20,
    Electric = 1UL << 21,
}

public static class TagCodec
{
    private static readonly Dictionary<string, EntityTags> NameToFlag = new(StringComparer.OrdinalIgnoreCase)
    {
        ["plant"] = EntityTags.Plant,
        ["zombie"] = EntityTags.Zombie,
        ["pea"] = EntityTags.Pea,
        ["fire"] = EntityTags.Fire,
        ["ice"] = EntityTags.Ice,
        ["vehicle"] = EntityTags.Vehicle,
        ["aquatic"] = EntityTags.Aquatic,
        ["flying"] = EntityTags.Flying,
        ["explosive"] = EntityTags.Explosive,
        ["sun"] = EntityTags.Sun,
        ["mechanism"] = EntityTags.Mechanism,
        ["protected_from_glitch"] = EntityTags.ProtectedFromGlitch,
        ["glitched"] = EntityTags.Glitched,
        ["split_child"] = EntityTags.SplitChild,
        ["slowed"] = EntityTags.Slowed,
        ["frozen"] = EntityTags.Frozen,
        ["hypno"] = EntityTags.Hypno,
        ["knockback"] = EntityTags.Knockback,
        ["metal"] = EntityTags.Metal,
        ["burning"] = EntityTags.Burning,
        ["hasted"] = EntityTags.Hasted,
        ["electric"] = EntityTags.Electric,
    };

    public static EntityTags ParseFlag(string? name) =>
        !string.IsNullOrWhiteSpace(name) && NameToFlag.TryGetValue(name.Trim(), out var flag)
            ? flag
            : EntityTags.None;

    public static EntityTags ParseFlags(IEnumerable<string>? names, out HashSet<string>? customTags)
    {
        customTags = null;
        EntityTags bits = EntityTags.None;
        if (names == null) return bits;
        foreach (string raw in names)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            if (NameToFlag.TryGetValue(trimmed, out var flag))
            {
                bits |= flag;
            }
            else
            {
                customTags ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                customTags.Add(trimmed);
            }
        }
        return bits;
    }

    public static bool Matches(EntityTags bits, IReadOnlySet<string>? customTags, string tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName)) return true;
        var flag = ParseFlag(tagName);
        if (flag != EntityTags.None) return (bits & flag) == flag;
        return customTags != null && customTags.Contains(tagName.Trim());
    }

    public static List<string> ToTagNames(EntityTags bits, IReadOnlySet<string>? customTags)
    {
        var result = new List<string>();
        foreach (var kv in NameToFlag)
        {
            if ((bits & kv.Value) == kv.Value)
            {
                result.Add(kv.Key);
            }
        }
        if (customTags != null)
        {
            foreach (string c in customTags)
            {
                if (!string.IsNullOrWhiteSpace(c)) result.Add(c);
            }
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }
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

public static class StatCodec
{
    public static bool TryParse(string? name, out StatId stat)
    {
        stat = default;
        if (string.IsNullOrWhiteSpace(name)) return false;
        switch (name.Trim().ToLowerInvariant())
        {
            case "max_hp": stat = StatId.MaxHp; return true;
            case "move_speed": stat = StatId.MoveSpeed; return true;
            case "attack_interval": stat = StatId.AttackInterval; return true;
            case "damage": stat = StatId.Damage; return true;
            case "burst_count": stat = StatId.BurstCount; return true;
            case "projectile_speed": stat = StatId.ProjectileSpeed; return true;
            case "projectile_scale": stat = StatId.ProjectileScale; return true;
            case "sun_production": stat = StatId.SunProduction; return true;
            case "detection_range": stat = StatId.DetectionRange; return true;
            case "bite_dps": stat = StatId.BiteDps; return true;
            default: return false;
        }
    }
}

public sealed class HealthLayer
{
    public string LayerId { get; }
    public float MaxHp { get; }
    public float CurrentHp { get; set; }
    public bool AbsorbsNonPiercing { get; }
    public EntityTags Tags { get; }

    public HealthLayer(string layerId, float maxHp, bool absorbsNonPiercing = true, EntityTags tags = EntityTags.None)
    {
        LayerId = layerId;
        MaxHp = maxHp;
        CurrentHp = maxHp;
        AbsorbsNonPiercing = absorbsNonPiercing;
        Tags = tags;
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
    AreaVfx = 5,
    CausalArc = 6,
    FloatingText = 7,
    SfxCue = 8,
}

/// <summary>Read-only visual/audio cue emitted by OpenPvz.Core for the presentation shell.</summary>
public readonly struct PresentationEvent
{
    public PresentationEventKind Kind { get; }
    public EntityId Entity { get; }
    public Vec3 Origin { get; }
    public Vec3 TargetPos { get; }
    public string Tag { get; }
    public float Value { get; }

    public PresentationEvent(
        PresentationEventKind kind,
        EntityId entity,
        Vec3 origin,
        string tag,
        float value = 0f,
        Vec3 targetPos = default)
    {
        Kind = kind;
        Entity = entity;
        Origin = origin;
        TargetPos = targetPos;
        Tag = tag;
        Value = value;
    }
}

/// <summary>
/// Read-only runtime node execution trace used by the standalone ChainInspectorPanel
/// to highlight active nodes live and by the stage to draw causal pulses.
/// </summary>
public readonly struct NodeTraceEvent
{
    public int Tick { get; }
    public EntityId OwnerEntity { get; }
    public string NodeId { get; }
    public string NodeType { get; }
    public Vec3 Origin { get; }
    public Vec3 TargetPos { get; }
    public bool Succeeded { get; }
    public int Depth { get; }
    public string Label { get; }

    public NodeTraceEvent(
        int tick,
        EntityId ownerEntity,
        string nodeId,
        string nodeType,
        Vec3 origin,
        Vec3 targetPos,
        bool succeeded,
        int depth,
        string label)
    {
        Tick = tick;
        OwnerEntity = ownerEntity;
        NodeId = nodeId;
        NodeType = nodeType;
        Origin = origin;
        TargetPos = targetPos;
        Succeeded = succeeded;
        Depth = depth;
        Label = label;
    }
}
