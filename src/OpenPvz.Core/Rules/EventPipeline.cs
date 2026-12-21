// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

public static class EventNames
{
    public const string OnPlace = "on_place";
    public const string Periodically = "periodically";
    public const string WhenDamaged = "when_damaged";
    public const string WhenLayerDestroyed = "when_layer_destroyed";
    public const string OnDeath = "on_death";
    public const string ZombieSpawned = "zombie_spawned";
    public const string EntityDied = "entity_died";
    public const string ProjectileHit = "projectile_hit";
    public const string ProjectileFired = "projectile_fired";
}

/// <summary>Mutable Before-phase event supporting explicit-order pipeline transforms (e.g. damage +5 vs x2).</summary>
public struct MutableActionContext
{
    public EntityId SourceId;
    public EntityId TargetId;
    public EntityId ProjectileId;
    public Team Team;
    public Vec3 Position;
    public float Damage;
    public float Scale;
    public float SpeedMul;
    public string VisualId;
    public EntityTags Tags;
    public HashSet<string>? CustomTags;
    public bool BypassArmor;
    public bool Cancelled;

    public bool HasTag(string? tagName) =>
        string.IsNullOrWhiteSpace(tagName) || TagCodec.Matches(Tags, CustomTags, tagName);

    public void ApplyModify(ModifyContextNode mod)
    {
        if (mod.Cancel)
        {
            Cancelled = true;
            return;
        }
        if (mod.DamageAdd != 0f) Damage += mod.DamageAdd;
        if (MathF.Abs(mod.DamageMul - 1f) > 1e-4f) Damage *= mod.DamageMul;
        if (MathF.Abs(mod.ScaleMul - 1f) > 1e-4f) Scale *= mod.ScaleMul;
        if (MathF.Abs(mod.SpeedMul - 1f) > 1e-4f) SpeedMul *= mod.SpeedMul;
        if (!string.IsNullOrWhiteSpace(mod.SetVisualId)) VisualId = mod.SetVisualId!;

        if (mod.AddTags.Count > 0)
        {
            Tags |= TagCodec.ParseFlags(mod.AddTags, out var extra);
            if (extra != null)
            {
                CustomTags ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in extra) CustomTags.Add(t);
            }
        }
        if (mod.RemoveTags.Count > 0)
        {
            Tags &= ~TagCodec.ParseFlags(mod.RemoveTags, out var remCustom);
            if (remCustom != null && CustomTags != null)
            {
                foreach (var t in remCustom) CustomTags.Remove(t);
            }
        }
    }
}

/// <summary>Immutable After-phase fact broadcast into unified Trigger/EffectNode execution.</summary>
public readonly struct AfterEvent
{
    public string EventName { get; }
    public EntityId Source { get; }
    public EntityId Target { get; }
    public Vec3 Position { get; }
    public EntityTags Tags { get; }
    public IReadOnlySet<string>? CustomTags { get; }
    public float Value { get; }
    public float HeadingDeg { get; }
    public int PayloadDepth { get; }

    public AfterEvent(
        string eventName,
        EntityId source,
        EntityId target,
        Vec3 position,
        EntityTags tags = EntityTags.None,
        IReadOnlySet<string>? customTags = null,
        float value = 0f,
        float headingDeg = 0f,
        int payloadDepth = 0)
    {
        EventName = eventName;
        Source = source;
        Target = target;
        Position = position;
        Tags = tags;
        CustomTags = customTags;
        Value = value;
        HeadingDeg = headingDeg;
        PayloadDepth = payloadDepth;
    }

    public bool HasTag(string? tagName) =>
        string.IsNullOrWhiteSpace(tagName) || TagCodec.Matches(Tags, CustomTags, tagName);
}

/// <summary>
/// Runtime rule binding attached via BuffInstance (World overlay or Entity passive).
/// Unifies data-driven TriggerSpec &amp; PhaseRuleSpec with zero dual-track hacks.
/// </summary>
public sealed class RuleBinding
{
    public string RuleId { get; }
    public TriggerSpec? Trigger { get; init; }
    public PhaseRuleSpec? PhaseRule { get; init; }

    public RuleBinding(string ruleId)
    {
        RuleId = ruleId;
    }
}
