// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

public enum BuffStackPolicy : byte
{
    Refresh = 0,
    Stack = 1,
    Independent = 2,
}

/// <summary>
/// Unified modifier/behavior carrier attachable to Entities, GridCells, or the World.
/// Carries PropertyModifiers, Liveness axis overrides, EntityTags, and Before/After Rules.
/// </summary>
public sealed class BuffInstance
{
    public string BuffId { get; }
    public string SourceId { get; }
    /// <summary>Unique per-attachment token assigned by Entity so modifier removal never collides.</summary>
    internal int InstanceToken { get; set; }
    /// <summary>-1 means permanent until explicitly removed (e.g. Aura, World overlay, Glitch passive).</summary>
    public int RemainingTicks { get; set; }
    public BuffStackPolicy StackPolicy { get; }
    public List<PropertyModifier> Modifiers { get; } = new();
    public LivenessAxes DisabledAxes { get; set; } = LivenessAxes.None;
    public EntityTags AddedTags { get; set; } = EntityTags.None;
    public EntityTags ExcludedTargetTags { get; set; } = EntityTags.None;
    public List<RuleBinding> Rules { get; } = new();

    public BuffInstance(
        string buffId,
        string sourceId,
        int durationTicks = -1,
        BuffStackPolicy stackPolicy = BuffStackPolicy.Refresh)
    {
        BuffId = buffId;
        SourceId = sourceId;
        RemainingTicks = durationTicks;
        StackPolicy = stackPolicy;
    }

    public bool IsPermanent => RemainingTicks < 0;
    public bool IsExpired => RemainingTicks == 0;
}

/// <summary>
/// Declarative spatial aura that synchronizes a Buff onto all matching entities in range
/// and automatically cleans it up when targets leave range or the source dies.
/// Receives the authoritative buffSourceId so custom auras cannot drift from cleanup keys.
/// </summary>
public sealed class AuraDef
{
    public string AuraId { get; }
    public float RadiusSlots { get; }
    public bool SameLaneOnly { get; }
    public Team? TargetTeam { get; }
    public EntityKind? TargetKind { get; }
    public EntityTags RequiredTags { get; }
    public EntityTags ExcludedTags { get; }
    public bool IncludeSelf { get; }
    public Func<Entity, string, BuffInstance> CreateBuff { get; }

    public AuraDef(
        string auraId,
        float radiusSlots,
        Func<Entity, string, BuffInstance> createBuff,
        bool sameLaneOnly = false,
        Team? targetTeam = null,
        EntityKind? targetKind = null,
        EntityTags requiredTags = EntityTags.None,
        EntityTags excludedTags = EntityTags.None,
        bool includeSelf = false)
    {
        AuraId = auraId;
        RadiusSlots = radiusSlots;
        CreateBuff = createBuff;
        SameLaneOnly = sameLaneOnly;
        TargetTeam = targetTeam;
        TargetKind = targetKind;
        RequiredTags = requiredTags;
        ExcludedTags = excludedTags;
        IncludeSelf = includeSelf;
    }
}
