// SPDX-License-Identifier: GPL-3.0-or-later
using ProceduralGlitch.Core;

namespace OpenPvz.Core;

public static class EventNames
{
    public const string OnPlace = "on_place";
    public const string Periodically = "periodically";
    public const string WhenDamaged = "when_damaged";
    public const string WhenLayerDestroyed = "when_layer_destroyed";
    public const string OnDeath = "on_death";
    public const string AnyZombieSpawned = "any_zombie_spawned";
    public const string AnyEntityDied = "any_entity_died";
    public const string AnyProjectileHit = "any_projectile_hit";
    public const string ProjectileFired = "projectile_fired";
}

/// <summary>Mutable Before-phase event allowing overlays/buffs/torchwood to rewrite or cancel shots.</summary>
public struct BeforeFireProjectileEvent
{
    public EntityId Source;
    public Team Team;
    public int Lane;
    public float X;
    public float Z;
    public ProjectileKind Kind;
    public float Damage;
    public float Speed;
    public float Scale;
    public int BurstCount;
    public int PierceCount;
    public float SpreadYPerShot;
    public EntityTags ExtraTags;
    public bool Cancelled;
}

/// <summary>Mutable Before-phase event fired when a projectile crosses into a GridCell (e.g. Torchwood).</summary>
public struct BeforeProjectilePassCellEvent
{
    public EntityId ProjectileId;
    public int Lane;
    public int Col;
    public ProjectileKind Kind;
    public float Damage;
    public float Scale;
    public EntityTags Tags;
    public bool Cancelled;
}

/// <summary>Mutable Before-phase event before damage is applied to an entity.</summary>
public struct BeforeDealDamageEvent
{
    public EntityId Source;
    public EntityId Target;
    public float Amount;
    public bool BypassArmor;
    public EntityTags DamageTags;
    public bool Cancelled;
}

/// <summary>Immutable After-phase fact broadcast into unified RuleRuntime.</summary>
public readonly struct AfterEvent
{
    public string EventName { get; }
    public EntityId Source { get; }
    public EntityId Target { get; }
    public int Lane { get; }
    public float X { get; }
    public float Z { get; }
    public ProjectileKind ProjectileKind { get; }
    public EntityTags Tags { get; }
    public float Value { get; }

    public AfterEvent(
        string eventName,
        EntityId source,
        EntityId target,
        int lane,
        float x,
        float z,
        ProjectileKind projectileKind = ProjectileKind.Pea,
        EntityTags tags = EntityTags.None,
        float value = 0f)
    {
        EventName = eventName;
        Source = source;
        Target = target;
        Lane = lane;
        X = x;
        Z = z;
        ProjectileKind = projectileKind;
        Tags = tags;
        Value = value;
    }
}

public delegate void BeforeFireHandler(World world, Entity? owner, ref BeforeFireProjectileEvent ev);
public delegate void BeforePassCellHandler(World world, Entity? owner, ref BeforeProjectilePassCellEvent ev);
public delegate void BeforeDamageHandler(World world, Entity? owner, ref BeforeDealDamageEvent ev);
public delegate bool AfterRuleHandler(World world, Entity? owner, in AfterEvent ev);

/// <summary>
/// Unified rule unit attached via BuffInstance (on Entity, GridCell, or World).
/// Supports Before-phase interception, single After-phase handlers, and TMTRAINER ProceduralRule chains.
/// </summary>
public sealed class RuleBinding
{
    public string RuleId { get; }
    public int Priority { get; }
    public BeforeFireHandler? OnBeforeFire { get; init; }
    public BeforePassCellHandler? OnBeforePassCell { get; init; }
    public BeforeDamageHandler? OnBeforeDamage { get; init; }
    public string? AfterEventName { get; init; }
    public AfterRuleHandler? OnAfterEvent { get; init; }
    public IReadOnlyList<ProceduralRule>? ProceduralRules { get; init; }
    public Func<World, Entity?, ProceduralRule, AfterEvent, bool>? ProceduralExecutor { get; init; }

    public RuleBinding(string ruleId, int priority = 0)
    {
        RuleId = ruleId;
        Priority = priority;
    }
}
