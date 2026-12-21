// SPDX-License-Identifier: GPL-3.0-or-later
using ProceduralGlitch.Core;

namespace OpenPvz.Core;

public sealed record GlitchCardRecord(
    string DefId,
    ProceduralSpec Spec,
    PresentationSpec Presentation,
    UnitDef UnitDef);

/// <summary>
/// Native adapter bridging game-agnostic ProceduralGlitch.Core into OpenPvz.Core
/// without any special branches in World: every glitch seed becomes a standard dynamic UnitDef + Buff.
/// </summary>
public static class ProceduralGlitchAdapter
{
    private static readonly string[] StandardSpawnPool = { "peashooter", "wallnut", "sunflower", "basic_zombie", "grave" };
    private static readonly string[] SurpriseSpawnPool = { "torchwood", "snow_pea", "dolphin_rider", "conehead_zombie" };
    private static readonly string[] ConvertTargetPool = { "sun_drop", "basic_zombie", "wallnut", "grave", "peashooter" };

    public static readonly IReadOnlyDictionary<string, string> ConditionLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [EventNames.OnPlace] = "种下时",
        [EventNames.Periodically] = "周期脉冲",
        [EventNames.WhenDamaged] = "受伤时",
        [EventNames.OnDeath] = "死亡时",
        [EventNames.AnyZombieSpawned] = "全场僵尸出生",
        [EventNames.AnyEntityDied] = "全场单位死亡",
        [EventNames.AnyProjectileHit] = "全场弹幕命中",
    };

    public static readonly IReadOnlyDictionary<string, string> ActionLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["spawn_projectile"] = "喷射故障弹幕",
        ["explode"] = "范围爆破",
        ["produce_sun"] = "生成阳光",
        ["apply_status"] = "施加冰冻/减速/击退",
        ["spawn_entity"] = "召唤单位",
        ["convert_entities"] = "安全实体转换",
        ["team_switch"] = "魅惑僵尸",
        ["lane_reroute"] = "强制换道",
        ["consume_self"] = "自毁献祭",
    };

    public static ProceduralGenerationPolicy CreatePvzPolicy(GlitchSafetyTier tier = GlitchSafetyTier.Standard) => new()
    {
        SafetyTier = tier,
        MaxRules = 6,
        ChaosBypassMod = 20, // ~5% chaos bypass
        BaseTargetScore = 24f,
        CostToScoreFactor = 0.14f,
        InheritableRefs = new[] { "peashooter", "sunflower", "wallnut", "torchwood", "snow_pea" },
        Conditions = new[]
        {
            new ProceduralConditionDef(EventNames.OnPlace, "种下", weight: 1.4f, baseChance: 1.0f, scoreMultiplier: 1.0f),
            new ProceduralConditionDef(EventNames.Periodically, "周期", weight: 2.2f, baseChance: 1.0f, scoreMultiplier: 2.0f),
            new ProceduralConditionDef(EventNames.WhenDamaged, "受伤", weight: 1.4f, baseChance: 0.35f, scoreMultiplier: 1.5f),
            new ProceduralConditionDef(EventNames.OnDeath, "死亡", weight: 1.4f, baseChance: 1.0f, scoreMultiplier: 0.9f),
            new ProceduralConditionDef(EventNames.AnyZombieSpawned, "僵尸出生", weight: 1.1f, baseChance: 0.18f, scoreMultiplier: 4.0f),
            new ProceduralConditionDef(EventNames.AnyEntityDied, "单位死亡", weight: 1.1f, baseChance: 0.30f, scoreMultiplier: 2.6f),
            new ProceduralConditionDef(EventNames.AnyProjectileHit, "弹幕命中", weight: 0.9f, baseChance: 0.06f, scoreMultiplier: 7.5f),
        },
        Actions = new[]
        {
            new ProceduralActionDef("spawn_projectile", "喷射故障弹幕", weight: 3.2f, baseScore: 7.5f, GlitchSafetyTier.SafeOnly, 1.0f, 3.0f, new[] { "弹幕" }),
            new ProceduralActionDef("produce_sun", "生成阳光", weight: 2.0f, baseScore: 9.0f, GlitchSafetyTier.SafeOnly, 1.0f, 2.5f, new[] { "阳光" }),
            new ProceduralActionDef("apply_status", "施加控制", weight: 2.2f, baseScore: 8.5f, GlitchSafetyTier.SafeOnly, 0.8f, 2.0f, new[] { "控制" }),
            new ProceduralActionDef("explode", "范围爆破", weight: 1.3f, baseScore: 20.0f, GlitchSafetyTier.Standard, 0.8f, 1.8f, new[] { "爆炸" }),
            new ProceduralActionDef("spawn_entity", "召唤单位", weight: 1.1f, baseScore: 22.0f, GlitchSafetyTier.Standard, 1.0f, 1.8f, new[] { "召唤" }),
            new ProceduralActionDef("convert_entities", "转换实体", weight: 0.9f, baseScore: 24.0f, GlitchSafetyTier.Standard, 1.0f, 1.5f, new[] { "转换" }),
            new ProceduralActionDef("team_switch", "魅惑僵尸", weight: 1.0f, baseScore: 18.0f, GlitchSafetyTier.Standard, 1.0f, 1.0f, new[] { "魅惑" }),
            new ProceduralActionDef("lane_reroute", "强制换道", weight: 1.1f, baseScore: 10.0f, GlitchSafetyTier.SafeOnly, 1.0f, 1.0f, new[] { "换道" }),
            new ProceduralActionDef("consume_self", "自毁献祭", weight: 0.5f, baseScore: 5.0f, GlitchSafetyTier.Chaos, 1.0f, 1.0f, new[] { "献祭" }),
        },
        Stats = new[]
        {
            new ProceduralStatDef("max_hp_mul", -0.35f, 0.90f),
            new ProceduralStatDef("attack_interval_mul", -0.35f, 0.50f),
            new ProceduralStatDef("damage_mul", -0.25f, 1.00f),
            new ProceduralStatDef("projectile_scale_mul", -0.20f, 0.85f),
        },
        NameFragments = new[] { "PEA", "SUN", "ZOM", "NUT", "ICE", "GLCH", "0x", "ERR", "MOW", "TORCH", "DOLPH", "LAWN" },
        SfxPool = new[] { "pea_fire", "sun_collect", "explosion", "glitch_zap" },
    };

    public static GlitchCardRecord RegisterGlitchUnit(
        World world,
        uint seed,
        GlitchSafetyTier tier = GlitchSafetyTier.Standard,
        ProceduralGenerationPolicy? customPolicy = null)
    {
        var policy = customPolicy ?? CreatePvzPolicy(tier);
        var spec = ProceduralGlitchGenerator.GenerateLogicSpec(seed, "card", policy);
        var pres = ProceduralGlitchGenerator.GeneratePresentationSpec(spec, policy);

        string defId = $"glitch:{seed:X8}";
        UnitDef? inherited = !string.IsNullOrEmpty(spec.InheritedRef) ? world.GetDef(spec.InheritedRef) : null;

        float baseHp = inherited?.BaseMaxHp ?? 300f;
        float baseInterval = inherited?.BaseAttackInterval ?? 1.8f;
        float baseDamage = inherited?.BaseDamage ?? 22f;
        var baseProj = inherited?.DefaultProjectileKind ?? ProjectileKind.GlitchOrb;

        var def = new UnitDef(
            defId: defId,
            kind: EntityKind.Plant,
            defaultTeam: Team.Plant,
            baseMaxHp: baseHp,
            baseTags: EntityTags.Plant | EntityTags.Glitched,
            attackInterval: baseInterval,
            damage: baseDamage,
            projectileSpeed: 4.5f,
            defaultProjectileKind: baseProj,
            sunProduction: inherited?.BaseSunProduction ?? 0f,
            sunCost: spec.Cost,
            cooldownSeconds: spec.CooldownSeconds,
            visualProfileKey: defId,
            glitchSeed: seed)
        {
            OnSpawnSetup = (w, e) =>
            {
                inherited?.OnSpawnSetup?.Invoke(w, e);

                var glitchBuff = new BuffInstance($"glitch.seed.{seed:X8}", $"glitch:{e.Id.Value}", durationTicks: -1)
                {
                    AddedTags = EntityTags.Glitched,
                };

                ApplyStatDeltasToBuff(glitchBuff, spec.StatDeltas, $"glitch:{e.Id.Value}");

                glitchBuff.Rules.Add(new RuleBinding($"glitch.rules.{seed:X8}", priority: 0)
                {
                    ProceduralRules = spec.Rules,
                    ProceduralExecutor = ExecuteGlitchAction,
                });

                e.AddOrRefreshBuff(glitchBuff);
                e.CurrentHp = e.Stats.Get(StatId.MaxHp);
            },
        };

        world.RegisterDynamicDef(def);
        return new GlitchCardRecord(defId, spec, pres, def);
    }

    public static string FormatCardTooltip(GlitchCardRecord card, GlitchTransparencyMode mode) =>
        FakeCorruptText.FormatDisplaySummary(card.Spec, card.Presentation, mode, ConditionLabels, ActionLabels);

    private static void ApplyStatDeltasToBuff(
        BuffInstance buff,
        IReadOnlyDictionary<string, float> statDeltas,
        string sourceId)
    {
        foreach (var kv in statDeltas)
        {
            float mul = MathF.Max(0.25f, 1.0f + kv.Value);
            switch (kv.Key)
            {
                case "max_hp_mul":
                    buff.Modifiers.Add(new PropertyModifier(sourceId, StatId.MaxHp, ModifierOp.Mul, mul));
                    break;
                case "attack_interval_mul":
                    buff.Modifiers.Add(new PropertyModifier(sourceId, StatId.AttackInterval, ModifierOp.Mul, mul));
                    break;
                case "damage_mul":
                    buff.Modifiers.Add(new PropertyModifier(sourceId, StatId.Damage, ModifierOp.Mul, mul));
                    break;
                case "projectile_scale_mul":
                    buff.Modifiers.Add(new PropertyModifier(sourceId, StatId.ProjectileScale, ModifierOp.Mul, mul));
                    break;
            }
        }
    }

    private static bool ExecuteGlitchAction(World world, Entity? owner, ProceduralRule rule, AfterEvent ev)
    {
        bool isDyingSelf = owner != null &&
                           string.Equals(ev.EventName, EventNames.OnDeath, StringComparison.Ordinal) &&
                           ev.Target == owner.Id;
        if (owner == null || (!owner.Alive && !isDyingSelf)) return false;

        bool succeeded = rule.ActionId switch
        {
            "spawn_projectile" => ExecuteSpawnProjectile(world, owner, rule),
            "produce_sun" => ExecuteProduceSun(world, owner, rule),
            "apply_status" => ExecuteApplyStatus(world, owner, rule),
            "explode" => ExecuteExplode(world, owner, rule),
            "spawn_entity" => ExecuteSpawnEntity(world, owner, rule),
            "convert_entities" => ExecuteConvertEntity(world, owner, rule),
            "team_switch" => ExecuteTeamSwitch(world, owner),
            "lane_reroute" => ExecuteLaneReroute(world, owner, rule),
            "consume_self" => ExecuteConsumeSelf(world, owner),
            _ => false,
        };

        if (succeeded)
        {
            world.EmitPresentation(new PresentationEvent(
                PresentationEventKind.GlitchFired,
                owner.Id,
                owner.Lane,
                owner.X,
                owner.Z,
                rule.ActionId,
                rule.Magnitude));
        }

        return succeeded;
    }

    private static bool ExecuteSpawnProjectile(World world, Entity owner, ProceduralRule rule)
    {
        var projKind = (ProjectileKind)(rule.VariantRoll % 5);
        int burst = Math.Clamp((int)MathF.Round(rule.Magnitude), 1, 5);
        float dmg = owner.Stats.Get(StatId.Damage) * (0.75f + 0.35f * rule.Magnitude);
        float spread = burst > 1 ? 0.65f : 0f;
        return world.FireProjectile(
            owner,
            projKind,
            dmg,
            speed: 4.5f,
            burstCount: burst,
            scale: owner.Stats.Get(StatId.ProjectileScale) * (0.9f + 0.15f * rule.Magnitude),
            spreadYPerShot: spread,
            extraTags: EntityTags.Glitched);
    }

    private static bool ExecuteProduceSun(World world, Entity owner, ProceduralRule rule)
    {
        float sunAmount = MathF.Round(25f * MathF.Max(0.25f, rule.Magnitude));
        world.SpawnCollectibleSun(owner.Lane, Math.Clamp(owner.X + world.LogicRng.NextRange(-0.3f, 0.3f), 0.3f, world.Board.Columns - 0.3f), sunAmount);
        return true;
    }

    private static bool ExecuteApplyStatus(World world, Entity owner, ProceduralRule rule)
    {
        var target = FindNearestHostile(world, owner, maxRadius: 4.5f);
        if (target == null) return false;
        float mag = MathF.Max(0.25f, rule.Magnitude);
        int mode = rule.VariantRoll % 3;
        if (mode == 0) World.ApplySlowStatus(target, Math.Max(1, (int)(300 * mag)));
        else if (mode == 1) World.ApplyFreezeStatus(target, Math.Max(1, (int)(160 * mag)));
        else target.X = MathF.Min(world.Board.Columns + 0.5f, target.X + 0.8f * mag);
        return true;
    }

    private static bool ExecuteExplode(World world, Entity owner, ProceduralRule rule)
    {
        float mag = MathF.Max(0.25f, rule.Magnitude);
        float radius = Math.Clamp(1.1f * mag, 0.9f, 2.6f);
        float dmg = 180f * mag;
        world.Explode(owner.Id, owner.Team, owner.Lane, owner.X, radius, dmg);
        return true;
    }

    private static bool ExecuteSpawnEntity(World world, Entity owner, ProceduralRule rule)
    {
        // 7/8 standard roster, 1/8 surprise roster (shift >> 3 avoids modulo alignment with & 7 == 0).
        string chosen = (rule.VariantRoll & 7) == 0
            ? SurpriseSpawnPool[(rule.VariantRoll >> 3) % SurpriseSpawnPool.Length]
            : StandardSpawnPool[rule.VariantRoll % StandardSpawnPool.Length];

        int lane = Math.Clamp(owner.Lane + world.LogicRng.NextInt(-1, 2), 0, world.Board.Lanes - 1);
        int col = Math.Clamp(owner.Col + world.LogicRng.NextInt(-1, 3), 0, world.Board.Columns - 1);
        float x = world.Board.ColCenterX(col);
        return world.SpawnUnit(chosen, lane, x, col, emitEvents: true) != null;
    }

    private static bool ExecuteConvertEntity(World world, Entity owner, ProceduralRule rule)
    {
        var victim = FindNearestConvertible(world, owner, maxRadius: 5.5f);
        if (victim == null) return false;
        string newDef = ConvertTargetPool[rule.VariantRoll % ConvertTargetPool.Length];
        return world.SafeConvertEntity(victim, newDef) != null;
    }

    private static bool ExecuteTeamSwitch(World world, Entity owner)
    {
        var zombie = FindNearestHostile(world, owner, maxRadius: 5.5f);
        if (zombie == null) return false;
        zombie.Team = Team.Plant;
        zombie.BaseTags |= EntityTags.Hypno;
        return true;
    }

    private static bool ExecuteLaneReroute(World world, Entity owner, ProceduralRule rule)
    {
        var zombie = FindNearestHostile(world, owner, maxRadius: 6.0f);
        if (zombie == null || world.Board.Lanes <= 1) return false;
        int offset = (rule.VariantRoll & 1) == 0 ? 1 : -1;
        int nextLane = zombie.Lane + offset;
        if (nextLane < 0 || nextLane >= world.Board.Lanes) nextLane = zombie.Lane - offset;
        zombie.Lane = Math.Clamp(nextLane, 0, world.Board.Lanes - 1);
        return true;
    }

    private static bool ExecuteConsumeSelf(World world, Entity owner)
    {
        if (!owner.Alive) return false;
        world.Explode(owner.Id, owner.Team, owner.Lane, owner.X, 1.5f, 300f);
        world.RemoveEntity(owner, emitDeathEvent: true, killerId: owner.Id);
        return true;
    }

    private static Entity? FindNearestHostile(World world, Entity owner, float maxRadius)
    {
        Entity? best = null;
        float bestD2 = maxRadius * maxRadius;
        for (int i = 0; i < world.Entities.Count; i++)
        {
            var e = world.Entities[i];
            if (!e.Alive || e.IsProtectedFromGlitch || e.Kind != EntityKind.Zombie || e.Team == owner.Team) continue;
            float dx = e.X - owner.X;
            float dy = e.Lane - owner.Lane;
            float d2 = dx * dx + dy * dy;
            if (d2 <= bestD2)
            {
                bestD2 = d2;
                best = e;
            }
        }
        return best;
    }

    private static Entity? FindNearestConvertible(World world, Entity owner, float maxRadius)
    {
        Entity? best = null;
        float bestD2 = maxRadius * maxRadius;
        for (int i = 0; i < world.Entities.Count; i++)
        {
            var e = world.Entities[i];
            if (!e.Alive || e.Id == owner.Id || e.IsProtectedFromGlitch) continue;
            if (e.Kind is not (EntityKind.Zombie or EntityKind.GridItem or EntityKind.Collectible)) continue;
            float dx = e.X - owner.X;
            float dy = e.Lane - owner.Lane;
            float d2 = dx * dx + dy * dy;
            if (d2 <= bestD2)
            {
                bestD2 = d2;
                best = e;
            }
        }
        return best;
    }
}
