// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using ProceduralGlitch.Core;

namespace OpenPvz.Core;

public sealed record GlitchActorBundle(
    string DefId,
    ProceduralSpec LogicSpec,
    PresentationSpec Presentation,
    ActorDef ActorDef);

/// <summary>
/// Isomorphic glitch tree synthesizer:
/// Combines ProceduralGlitch.Core (split Logic/Visual RNG, score budget + ~5% chaos bypass, 8x8 slice recipe)
/// with recursive EffectNode slot assembly + ΣΔv dynamics + dynamic scanning of ALL merged packs.
/// Produces standard ActorDefs that run identically to hand-authored Pack JSON and edit live in ChainInspectorPanel.
/// </summary>
public static class GlitchTreeGenerator
{
    public static ProceduralGenerationPolicy CreateUnifiedPolicy(GlitchSafetyTier tier = GlitchSafetyTier.Standard) => new()
    {
        SafetyTier = tier,
        MaxRules = 4,
        ChaosBypassMod = 20, // ~5% chaos bypass
        BaseTargetScore = 24f,
        CostToScoreFactor = 0.14f,
        Conditions = new[]
        {
            new ProceduralConditionDef(EventNames.Periodically, "周期", weight: 2.5f, baseChance: 1.0f, scoreMultiplier: 1.8f),
            new ProceduralConditionDef(EventNames.OnPlace, "登场", weight: 1.2f, baseChance: 1.0f, scoreMultiplier: 1.0f),
            new ProceduralConditionDef(EventNames.WhenDamaged, "受伤", weight: 1.3f, baseChance: 0.45f, scoreMultiplier: 1.5f),
            new ProceduralConditionDef(EventNames.OnDeath, "死亡", weight: 1.2f, baseChance: 1.0f, scoreMultiplier: 0.9f),
            new ProceduralConditionDef(EventNames.ProjectileHit, "全场弹幕命中", weight: 1.1f, baseChance: 0.12f, scoreMultiplier: 5.5f),
            new ProceduralConditionDef(EventNames.EntityDied, "全场单位死亡", weight: 1.1f, baseChance: 0.35f, scoreMultiplier: 2.4f),
        },
        Actions = new[]
        {
            new ProceduralActionDef("projectile_chain", "载荷弹幕链", weight: 3.2f, baseScore: 9f, GlitchSafetyTier.SafeOnly, 1.0f, 2.2f, new[] { "载荷弹" }),
            new ProceduralActionDef("batch_convert", "全图批转换", weight: 1.5f, baseScore: 22f, GlitchSafetyTier.Standard, 1.0f, 1.8f, new[] { "全图变" }),
            new ProceduralActionDef("gravity_zone", "引力/冰面场", weight: 1.8f, baseScore: 13f, GlitchSafetyTier.SafeOnly, 0.9f, 1.8f, new[] { "场域" }),
            new ProceduralActionDef("area_burst", "范围冲击", weight: 1.8f, baseScore: 14f, GlitchSafetyTier.SafeOnly, 0.9f, 2.0f, new[] { "范围" }),
            new ProceduralActionDef("strip_and_eject", "剥离护甲弹射", weight: 1.0f, baseScore: 12f, GlitchSafetyTier.SafeOnly, 1.0f, 1.5f, new[] { "剥甲" }),
            new ProceduralActionDef("summon_dynamic", "跨包随机召唤", weight: 1.2f, baseScore: 20f, GlitchSafetyTier.Standard, 1.0f, 1.5f, new[] { "召唤" }),
        },
        Stats = new[]
        {
            new ProceduralStatDef("max_hp_mul", -0.30f, 0.85f),
            new ProceduralStatDef("attack_interval_mul", -0.35f, 0.45f),
            new ProceduralStatDef("damage_mul", -0.20f, 0.90f),
        },
        NameFragments = new[] { "NOITA", "GLCH", "CHAIN", "ORB", "FLUX", "VOID", "ARC", "0xFF", "SYN", "PEA" },
        SfxPool = new[] { "pea_fire", "explosion", "glitch_zap" },
    };

    public static GlitchActorBundle GenerateAndRegister(
        World world,
        uint seed,
        GlitchSafetyTier tier = GlitchSafetyTier.Standard,
        ProceduralGenerationPolicy? customPolicy = null)
    {
        var policy = customPolicy ?? CreateUnifiedPolicy(tier);
        var logicSpec = ProceduralGlitchGenerator.GenerateLogicSpec(seed, "actor", policy);
        var presSpec = ProceduralGlitchGenerator.GeneratePresentationSpec(logicSpec, policy);
        var rng = DeterministicRng.CreateLogicStream(DeterministicRng.DeriveSeed(seed, 0x77112233u));

        string defId = $"glitch:{seed:X8}";
        float maxHp = 300f;
        float interval = 1.65f;
        float damage = 24f;
        if (logicSpec.StatDeltas.TryGetValue("max_hp_mul", out float hpDelta)) maxHp = MathF.Max(100f, maxHp * (1f + hpDelta));
        if (logicSpec.StatDeltas.TryGetValue("attack_interval_mul", out float ivDelta)) interval = Math.Clamp(interval * (1f + ivDelta), 0.55f, 4.0f);
        if (logicSpec.StatDeltas.TryGetValue("damage_mul", out float dmgDelta)) damage = MathF.Max(8f, damage * (1f + dmgDelta));

        var actor = new ActorDef
        {
            Id = defId,
            DisplayName = presSpec.GlitchedName,
            KindName = "plant",
            TeamName = "plant",
            Tags = new List<string> { "plant", "glitched" },
            VisualId = defId,
            SunCost = logicSpec.Cost,
            CooldownSeconds = logicSpec.CooldownSeconds,
            GlitchSeed = seed,
            SourcePackId = "procedural_glitch",
            Stats = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
            {
                ["max_hp"] = MathF.Round(maxHp),
                ["attack_interval"] = MathF.Round(interval, 2),
                ["damage"] = MathF.Round(damage, 1),
            },
        };

        // Group procedural rules into concrete Triggers:
        // Leading non-chain rule opens a TriggerSpec; consecutive CHAIN rules become SequenceNode(chain_mode=true) steps!
        TriggerSpec? currentTrigger = null;
        SequenceNode? currentSeq = null;

        for (int i = 0; i < logicSpec.Rules.Count; i++)
        {
            var r = logicSpec.Rules[i];
            EffectNode built = BuildNodeTreeForRule(r, ref rng, depth: 0);

            if (!r.IsChain || currentTrigger == null)
            {
                currentSeq = new SequenceNode { ChainMode = true };
                currentSeq.Steps.Add(built);

                bool isGlobal = r.ConditionId is EventNames.ProjectileHit or EventNames.EntityDied or EventNames.ZombieSpawned;
                currentTrigger = new TriggerSpec
                {
                    Id = $"gt{actor.Triggers.Count + 1}",
                    On = isGlobal ? "on_global_event" : r.ConditionId,
                    EventName = isGlobal ? r.ConditionId : null,
                    When = new ConditionFilterSpec { Chance = r.BaseChance },
                    Root = currentSeq,
                };
                actor.Triggers.Add(currentTrigger);
            }
            else
            {
                currentSeq!.Steps.Add(built);
            }
        }

        // Simplify single-step sequences so the inspector tree stays crisp and clean.
        for (int i = 0; i < actor.Triggers.Count; i++)
        {
            if (actor.Triggers[i].Root is SequenceNode s && s.Steps.Count == 1)
            {
                actor.Triggers[i].Root = s.Steps[0];
            }
        }

        actor.EnsureAllNodeIds();
        world.RegisterDynamicActorDef(actor);
        return new GlitchActorBundle(defId, logicSpec, presSpec, actor);
    }

    /// <summary>
    /// Mutates a live actor on the stage by injecting/replacing a slot payload or stacking a new dynamics module.
    /// Demonstrates true interoperability between hand-authored Pack actors and procedural glitch synthesis!
    /// </summary>
    public static string MutateActorInPlace(Entity entity, uint mutationSeed)
    {
        if (entity.IsProtectedFromGlitch || entity.Kind == EntityKind.Mechanism)
        {
            return "受保护机制不可变异";
        }
        var rng = DeterministicRng.CreateLogicStream(mutationSeed);
        entity.BaseTags |= EntityTags.Glitched;

        // If entity has a SpawnProjectileNode in any trigger, either stack a new ΣΔv dynamic or inject an on_timer/on_hit payload!
        for (int i = 0; i < entity.Triggers.Count; i++)
        {
            var sp = FindFirstProjectileNode(entity.Triggers[i].Root);
            if (sp != null)
            {
                int roll = rng.NextInt(0, 3);
                if (roll == 0)
                {
                    var extraDyn = PickRandomExtraDynamics(ref rng);
                    sp.Dynamics.Add(extraDyn);
                    entity.EnsureInstanceNodeIds();
                    return $"追加动力学: {extraDyn.Summary()}";
                }
                if (roll == 1)
                {
                    var payload = BuildRandomPayloadLeaf(ref rng, depth: 1);
                    sp.Slots.OnTimer = new TimerSlotSpec { Delay = MathF.Round(rng.NextRange(0.25f, 0.55f), 2), Effect = payload };
                    entity.EnsureInstanceNodeIds();
                    return $"注入定时载荷: {payload.ShortLabel()}";
                }
                var scatter = new ScatterNode { Count = rng.NextInt(2, 5), SpreadDeg = 38f, Child = sp.Clone() };
                entity.Triggers[i].Root = scatter;
                entity.EnsureInstanceNodeIds();
                return $"包裹散射: {scatter.ShortLabel()}";
            }
        }

        // Otherwise append a fresh periodic glitch trigger directly onto the actor!
        var fresh = BuildNodeTreeForRule(new ProceduralRule(EventNames.Periodically, 1f, 1f, "projectile_chain", 1.3f, rng.NextInt(0, 1024), 10f, false), ref rng, depth: 0);
        entity.Triggers.Add(new TriggerSpec
        {
            Id = $"mut{entity.Triggers.Count + 1}",
            On = EventNames.Periodically,
            IntervalOverride = 2.0f,
            Root = fresh,
        });
        entity.EnsureInstanceNodeIds();
        return $"追加触发链: {fresh.ShortLabel()}";
    }

    public static string ExportEntityAsActorJson(Entity entity)
    {
        var snapshot = new ActorDef
        {
            Id = entity.DefId,
            DisplayName = entity.DisplayName,
            KindName = EntityKindCodec.ToWireName(entity.Kind),
            TeamName = entity.Team.ToString().ToLowerInvariant(),
            SlotLayerName = entity.SlotLayer.ToString().ToLowerInvariant(),
            RadiusSlots = entity.RadiusSlots,
            Tags = TagCodec.ToTagNames(entity.BaseTags, entity.CustomTags),
            VisualId = entity.VisualId,
            Stats = new Dictionary<string, float>
            {
                ["max_hp"] = entity.Stats.GetBase(StatId.MaxHp),
                ["attack_interval"] = entity.Stats.GetBase(StatId.AttackInterval),
                ["damage"] = entity.Stats.GetBase(StatId.Damage),
            },
            ArmorLayers = entity.ArmorLayers.Select(a => new ArmorLayerSpec
            {
                Id = a.LayerId,
                Hp = a.MaxHp,
                Tags = TagCodec.ToTagNames(a.Tags, null),
                AbsorbsNonPiercing = a.AbsorbsNonPiercing,
            }).ToList(),
            Behaviors = entity.Behaviors.Select(b => b.Clone()).ToList(),
            Triggers = entity.Triggers.Select(t => t.Clone()).ToList(),
            Phases = entity.Phases.Select(p => p.Clone()).ToList(),
        };
        return JsonSerializer.Serialize(snapshot, PackJsonOptions.Default);
    }

    private static EffectNode BuildNodeTreeForRule(ProceduralRule rule, ref DeterministicRng rng, int depth)
    {
        switch (rule.ActionId)
        {
            case "projectile_chain":
            {
                var proj = new SpawnProjectileNode
                {
                    VisualId = PickProjectileVisual(ref rng),
                    Tags = new List<string> { "pea", "glitched" },
                    DamageExpr = "@stat.damage",
                    Scale = MathF.Round(0.9f + 0.25f * rule.Magnitude, 2),
                    Pierce = rng.NextChance(0.35f) ? 2 : 1,
                    Dynamics = BuildStackedDynamics(ref rng),
                    Slots = new ProjectileSlotsSpec
                    {
                        OnHit = BuildRandomPayloadLeaf(ref rng, depth + 1),
                    },
                };

                // 55% chance to also attach a Noita-style spatial on_timer or while_flying delivery!
                if (depth < 2 && rng.NextChance(0.55f))
                {
                    proj.Slots.OnTimer = new TimerSlotSpec
                    {
                        Delay = MathF.Round(rng.NextRange(0.28f, 0.60f), 2),
                        Effect = BuildRandomPayloadLeaf(ref rng, depth + 1),
                    };
                }

                if (rule.Magnitude >= 1.4f || rng.NextChance(0.45f))
                {
                    bool ring = rng.NextChance(0.25f);
                    return new ScatterNode
                    {
                        Count = ring ? rng.NextInt(4, 7) : rng.NextInt(2, 4),
                        SpreadDeg = 42f,
                        RingMode = ring,
                        Child = proj,
                    };
                }
                return proj;
            }

            case "batch_convert":
            {
                string[] scopes = { "all_projectiles", "all_enemies", "all_collectibles" };
                string scope = scopes[rule.VariantRoll % scopes.Length];
                string toPool = scope == "all_projectiles"
                    ? (rng.NextChance(0.6f) ? "any_projectile" : "any_entity")
                    : "any_registered";

                return new BatchSelectNode
                {
                    Target = scope,
                    MaxTargets = Math.Clamp((int)MathF.Round(6 * rule.Magnitude), 3, 14),
                    Slots = new BatchSelectSlotsSpec
                    {
                        ForEach = new ConvertNode { ToPool = toPool },
                    },
                };
            }

            case "gravity_zone":
            {
                bool blackHole = rng.NextChance(0.6f);
                return new SpawnZoneNode
                {
                    ZoneId = blackHole ? "zone.blackhole" : "zone.ice",
                    VisualId = blackHole ? "visual:zone.blackhole" : "visual:zone.ice",
                    Radius = MathF.Round(1.2f + 0.5f * rule.Magnitude, 2),
                    DurationSeconds = 3.5f,
                    MoveSpeedMul = blackHole ? 0.7f : 0.45f,
                    PullForce = blackHole ? 2.4f * rule.Magnitude : 0f,
                    PullProjectiles = blackHole,
                    Slots = new ZoneSlotsSpec
                    {
                        OnTickEach = new DamageNode { AmountExpr = "12" },
                    },
                };
            }

            case "area_burst":
            {
                string[] shapes = { "circle", "line", "cone" };
                return new AreaNode
                {
                    Shape = shapes[rule.VariantRoll % shapes.Length],
                    Radius = MathF.Round(1.4f * rule.Magnitude, 2),
                    Slots = new AreaSlotsSpec
                    {
                        ForEach = new SequenceNode
                        {
                            ChainMode = false,
                            Steps = new List<EffectNode>
                            {
                                new DamageNode { AmountExpr = $"{MathF.Round(35f * rule.Magnitude)}", BypassArmor = false },
                                BuildRandomStatusOrPush(ref rng),
                            },
                        },
                    },
                };
            }

            case "strip_and_eject":
                return new StripLayerNode { EjectAsProjectile = true, EjectDamage = MathF.Round(45f * rule.Magnitude) };

            case "summon_dynamic":
            default:
                return new SpawnEntityNode
                {
                    FromPool = rng.NextChance(0.4f) ? "sun" : "any_registered",
                    OffsetX = MathF.Round(rng.NextRange(-0.5f, 1.2f), 2),
                    OffsetY = MathF.Round(rng.NextRange(-0.6f, 0.6f), 2),
                };
        }
    }

    private static EffectNode BuildRandomPayloadLeaf(ref DeterministicRng rng, int depth)
    {
        int roll = rng.NextInt(0, depth < 2 ? 6 : 4);
        return roll switch
        {
            0 => new SequenceNode
            {
                Steps = new List<EffectNode>
                {
                    new DamageNode { AmountExpr = "@stat.damage" },
                    BuildRandomStatusOrPush(ref rng),
                },
            },
            1 => new AreaNode
            {
                Shape = "circle",
                Radius = 1.4f,
                Slots = new AreaSlotsSpec { ForEach = new DamageNode { AmountExpr = "30" } },
            },
            2 => new SpawnZoneNode
            {
                ZoneId = "zone.blackhole",
                VisualId = "visual:zone.blackhole",
                Radius = 1.4f,
                DurationSeconds = 2.2f,
                PullForce = 2.6f,
                PullProjectiles = true,
            },
            3 => new PushPullNode { Mode = rng.NextChance(0.5f) ? "pull_to_origin" : "random_relocate", Force = 1.6f },
            4 => new ScatterNode
            {
                Count = 3,
                SpreadDeg = 55f,
                Child = new SpawnProjectileNode
                {
                    VisualId = "visual:projectile.fire",
                    Tags = new List<string> { "pea", "split_child", "fire" },
                    DamageExpr = "14",
                    Scale = 0.8f,
                    LifetimeSeconds = 2.2f,
                    Dynamics = new List<DynamicsSpec> { new LinearDynamics { Speed = 4.6f }, PickRandomExtraDynamics(ref rng) },
                    Slots = new ProjectileSlotsSpec { OnHit = new DamageNode { AmountExpr = "@projectile.damage" } },
                },
            },
            _ => new BatchSelectNode
            {
                Target = "all_projectiles",
                MaxTargets = 6,
                Slots = new BatchSelectSlotsSpec { ForEach = new ConvertNode { ToPool = "any_projectile" } },
            },
        };
    }

    private static List<DynamicsSpec> BuildStackedDynamics(ref DeterministicRng rng)
    {
        var list = new List<DynamicsSpec> { new LinearDynamics { Speed = MathF.Round(rng.NextRange(3.6f, 5.6f), 2) } };
        if (rng.NextChance(0.70f))
        {
            list.Add(PickRandomExtraDynamics(ref rng));
        }
        if (rng.NextChance(0.25f))
        {
            list.Add(new BounceDynamics { MaxBounces = 2, BounceBounds = true, BounceTargets = false });
        }
        return list;
    }

    private static DynamicsSpec PickRandomExtraDynamics(ref DeterministicRng rng) => rng.NextInt(0, 4) switch
    {
        0 => new SineWaveDynamics { Amplitude = MathF.Round(rng.NextRange(0.9f, 1.8f), 2), Frequency = MathF.Round(rng.NextRange(6f, 10f), 1) },
        1 => new HomingDynamics { TurnRate = 5.2f, Range = 4.5f, SpeedCap = 7.2f },
        2 => new GravityWellDynamics { Strength = 6.0f, Radius = 4.0f, Repel = false },
        _ => new BounceDynamics { MaxBounces = 2, BounceBounds = true, BounceTargets = true },
    };

    private static EffectNode BuildRandomStatusOrPush(ref DeterministicRng rng) => rng.NextInt(0, 5) switch
    {
        0 => new ApplyStatusNode { Status = "slowed", DurationSeconds = 3.0f },
        1 => new ApplyStatusNode { Status = "frozen", DurationSeconds = 1.6f },
        2 => new ApplyStatusNode { Status = "burning", DurationSeconds = 3.0f },
        3 => new ApplyStatusNode { Status = "hypno", DurationSeconds = 1.0f },
        _ => new PushPullNode { Mode = "knockback", Force = 1.2f },
    };

    private static string PickProjectileVisual(ref DeterministicRng rng) => rng.NextInt(0, 4) switch
    {
        0 => "visual:projectile.default",
        1 => "visual:projectile.ice",
        2 => "visual:projectile.fire",
        _ => "visual:glitch.orb",
    };

    private static SpawnProjectileNode? FindFirstProjectileNode(EffectNode? root)
    {
        if (root == null) return null;
        if (root is SpawnProjectileNode sp) return sp;
        foreach (var (_, child) in root.EnumerateSlots())
        {
            var found = FindFirstProjectileNode(child);
            if (found != null) return found;
        }
        return null;
    }
}
