// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;

namespace OpenPvz.Core;

public struct EffectEvalContext
{
    public EntityId OwnerId;
    public EntityId SourceId;
    public EntityId TargetEntityId;
    public EntityId TargetProjectileId;
    public Team Team;
    public Vec3 Origin;
    public float DirectionDeg;
    public int PayloadDepth;
    public float DamageOverride;
    public float ScaleMul;
    public float SpeedMul;
    public EntityTags ExtraTags;
}

public sealed class ScheduledEffect
{
    public int ExecuteAtTick;
    public EffectNode Node = null!;
    public EffectEvalContext Context;
}

/// <summary>
/// Unified recursive EffectNode tree evaluator enforcing four anti-avalanche guardrails:
/// 1) Static/payload depth cap (&lt;= MaxPayloadDepth)
/// 2) Synchronous recursion depth lock (&lt;= MaxSyncRecursionDepth)
/// 3) Per-tick global evaluation quota (&lt;= MaxNodeEvaluationsPerTick)
/// 4) Entity/Projectile hard caps &amp; ProtectedFromGlitch enforcement
/// Emits NodeTraceEvent for every node execution so ChainInspectorPanel lights up live.
/// </summary>
public sealed class EffectExecutor
{
    public int MaxSyncRecursionDepth { get; set; } = 4;
    public int MaxPayloadDepth { get; set; } = 3;
    public int MaxNodeEvaluationsPerTick { get; set; } = 256;

    public int SyncDepth { get; private set; }
    public int EvaluationsThisTick { get; private set; }
    public int SuppressedByDepthCount { get; private set; }
    public int SuppressedByQuotaCount { get; private set; }

    public void BeginTick() => EvaluationsThisTick = 0;

    public bool Evaluate(World world, EffectNode? node, in EffectEvalContext ctx)
    {
        if (node == null) return false;
        if (ctx.PayloadDepth > MaxPayloadDepth || SyncDepth >= MaxSyncRecursionDepth)
        {
            SuppressedByDepthCount++;
            return false;
        }
        if (EvaluationsThisTick >= MaxNodeEvaluationsPerTick)
        {
            SuppressedByQuotaCount++;
            return false;
        }

        EvaluationsThisTick++;
        SyncDepth++;
        Vec3 traceTarget = ctx.Origin;
        bool succeeded = false;
        try
        {
            succeeded = EvaluateInner(world, node, ctx, out traceTarget);
            world.EmitNodeTrace(new NodeTraceEvent(
                tick: world.TickIndex,
                ownerEntity: ctx.OwnerId,
                nodeId: node.NodeId,
                nodeType: node.TypeName,
                origin: ctx.Origin,
                targetPos: traceTarget,
                succeeded: succeeded,
                depth: ctx.PayloadDepth,
                label: node.ShortLabel()));
            return succeeded;
        }
        finally
        {
            SyncDepth--;
        }
    }

    private bool EvaluateInner(World world, EffectNode node, EffectEvalContext ctx, out Vec3 traceTarget)
    {
        traceTarget = ctx.Origin;
        var owner = world.TryGetEntityIncludingDying(ctx.OwnerId);

        switch (node)
        {
            case SequenceNode seq:
            {
                bool any = false;
                for (int i = 0; i < seq.Steps.Count; i++)
                {
                    bool stepOk = Evaluate(world, seq.Steps[i], ctx);
                    if (stepOk) any = true;
                    else if (seq.ChainMode) break; // TMTRAINER CHAIN short-circuit
                }
                return any;
            }

            case ScatterNode scatter:
            {
                if (scatter.Child == null) return false;
                int count = Math.Clamp(scatter.Count, 1, 16);
                bool any = false;
                for (int i = 0; i < count; i++)
                {
                    float offsetDeg = scatter.RingMode
                        ? (360f * i / count)
                        : (count > 1 ? (i - (count - 1) * 0.5f) * (scatter.SpreadDeg / Math.Max(1, count - 1)) : 0f);
                    var sub = ctx;
                    sub.DirectionDeg = ctx.DirectionDeg + offsetDeg;
                    if (Evaluate(world, scatter.Child, sub)) any = true;
                }
                return any;
            }

            case DelayNode delay:
            {
                if (delay.Child == null) return false;
                int delayTicks = Math.Max(1, (int)MathF.Round(delay.DelaySeconds * World.TicksPerSecond));
                world.ScheduleDelayedEffect(world.TickIndex + delayTicks, delay.Child, ctx);
                return true;
            }

            case ModifyContextNode:
                // Standalone ModifyContext is evaluated inside Before-phase pipelines.
                return true;

            case SpawnProjectileNode sp:
            {
                float dmg = string.Equals(sp.DamageExpr?.Trim(), "@projectile.damage", StringComparison.OrdinalIgnoreCase) && ctx.DamageOverride > 0f
                    ? ctx.DamageOverride
                    : ResolveExpression(sp.DamageExpr, owner, fallback: 20f);
                var proj = world.SpawnProjectileFromNode(sp, ctx, dmg);
                if (proj != null)
                {
                    traceTarget = proj.Pos;
                    return true;
                }
                return false;
            }

            case AreaNode area:
            {
                var targets = world.QueryAreaEntities(ctx.Origin, ctx.DirectionDeg, ctx.Team, area);
                world.EmitPresentation(new PresentationEvent(
                    PresentationEventKind.AreaVfx,
                    ctx.OwnerId,
                    ctx.Origin,
                    area.Shape,
                    area.Shape == "global" ? 6.0f : area.Radius));

                bool any = false;
                if (area.Slots.ForEach != null)
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        var t = targets[i];
                        if (!t.Alive) continue;
                        var sub = ctx;
                        sub.TargetEntityId = t.Id;
                        sub.Origin = t.Pos;
                        if (Evaluate(world, area.Slots.ForEach, sub))
                        {
                            any = true;
                            traceTarget = t.Pos;
                        }
                    }
                }
                if (area.Slots.After != null)
                {
                    if (Evaluate(world, area.Slots.After, ctx)) any = true;
                }
                return any || targets.Count > 0;
            }

            case BatchSelectNode batch:
            {
                if (batch.Slots.ForEach == null) return false;
                int maxTargets = Math.Clamp(batch.MaxTargets, 1, 32);
                bool any = false;

                if (string.Equals(batch.Target, "all_projectiles", StringComparison.OrdinalIgnoreCase))
                {
                    var snapshot = world.Projectiles.ToArray();
                    int count = 0;
                    for (int i = 0; i < snapshot.Length && count < maxTargets; i++)
                    {
                        var p = snapshot[i];
                        if (!p.Alive) continue;
                        if (!string.IsNullOrWhiteSpace(batch.RequiredTag) && !TagCodec.Matches(p.Tags, p.CustomTags, batch.RequiredTag)) continue;
                        var sub = ctx;
                        sub.TargetProjectileId = p.Id;
                        sub.TargetEntityId = EntityId.None;
                        sub.Origin = p.Pos;
                        if (Evaluate(world, batch.Slots.ForEach, sub))
                        {
                            any = true;
                            traceTarget = p.Pos;
                            world.EmitPresentation(new PresentationEvent(PresentationEventKind.CausalArc, ctx.OwnerId, ctx.Origin, "batch", 0f, p.Pos));
                        }
                        count++;
                    }
                    return any;
                }

                var entities = world.QueryBatchEntities(ctx.OwnerId, ctx.Team, batch.Target, batch.RequiredTag, maxTargets);
                for (int i = 0; i < entities.Count; i++)
                {
                    var e = entities[i];
                    if (!e.Alive) continue;
                    var sub = ctx;
                    sub.TargetEntityId = e.Id;
                    sub.TargetProjectileId = EntityId.None;
                    sub.Origin = e.Pos;
                    if (Evaluate(world, batch.Slots.ForEach, sub))
                    {
                        any = true;
                        traceTarget = e.Pos;
                        world.EmitPresentation(new PresentationEvent(PresentationEventKind.CausalArc, ctx.OwnerId, ctx.Origin, "batch", 0f, e.Pos));
                    }
                }
                return any;
            }

            case SpawnZoneNode sz:
            {
                var zone = world.SpawnZone(sz, ctx);
                if (zone != null)
                {
                    traceTarget = zone.Center;
                    return true;
                }
                return false;
            }

            case DamageNode dmgNode:
            {
                var target = world.TryGetEntity(ctx.TargetEntityId);
                if (target == null) return false;
                string expr = (dmgNode.AmountExpr ?? "").Trim();
                float amount;
                if (ctx.DamageOverride > 0f &&
                    (string.Equals(expr, "@projectile.damage", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(expr, "@stat.damage", StringComparison.OrdinalIgnoreCase)))
                {
                    amount = ctx.DamageOverride;
                }
                else if (string.Equals(expr, "@projectile.damage", StringComparison.OrdinalIgnoreCase))
                {
                    amount = ResolveExpression("@stat.damage", owner, fallback: 20f);
                }
                else
                {
                    amount = ResolveExpression(expr, owner, fallback: 20f);
                }
                var tags = ctx.ExtraTags | TagCodec.ParseFlags(dmgNode.Tags, out _);
                traceTarget = target.Pos;
                return world.DealDamage(ctx.SourceId, target, amount, dmgNode.BypassArmor, tags);
            }

            case ApplyStatusNode statusNode:
            {
                if (!string.IsNullOrWhiteSpace(statusNode.RequiredContextTag) &&
                    !TagCodec.Matches(ctx.ExtraTags, null, statusNode.RequiredContextTag))
                {
                    return false;
                }
                var target = ctx.TargetEntityId.IsValid
                    ? world.TryGetEntity(ctx.TargetEntityId)
                    : world.FindNearestHostile(ctx.Origin, ctx.Team, 4.5f, null);
                if (target == null || target.IsProtectedFromGlitch || target.Kind == EntityKind.Mechanism) return false;
                traceTarget = target.Pos;
                int ticks = Math.Max(1, (int)MathF.Round(statusNode.DurationSeconds * World.TicksPerSecond));
                bool applied = World.ApplyNamedStatus(target, statusNode.Status, ticks, statusNode.Magnitude);
                if (applied)
                {
                    world.EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, target.Id, target.Pos, EffectTreeNarrator.TranslateStatus(statusNode.Status) + "!"));
                    if (Vec3.Distance2DSq(ctx.Origin, target.Pos) > 0.6f)
                    {
                        world.EmitPresentation(new PresentationEvent(PresentationEventKind.CausalArc, ctx.OwnerId, ctx.Origin, statusNode.Status, 0f, target.Pos));
                    }
                }
                return applied;
            }

            case PushPullNode pp:
            {
                var target = ctx.TargetEntityId.IsValid
                    ? world.TryGetEntity(ctx.TargetEntityId)
                    : world.FindNearestHostile(ctx.Origin, ctx.Team, 5.0f, null);
                if (target == null || target.IsProtectedFromGlitch || target.Kind == EntityKind.Mechanism) return false;
                traceTarget = target.Pos;
                return world.ApplyPushPull(owner, target, ctx.Origin, pp.Mode, pp.Force);
            }

            case SpawnEntityNode se:
            {
                Vec3 spawnPos = new(
                    Math.Clamp(ctx.Origin.X + se.OffsetX, 0.25f, world.Stage.WidthSlots - 0.25f),
                    Math.Clamp(ctx.Origin.Y + se.OffsetY, 0.25f, world.Stage.HeightSlots - 0.25f),
                    0f);

                string? defId = !string.IsNullOrWhiteSpace(se.DefId)
                    ? se.DefId
                    : (string.Equals(se.FromPool, "sun", StringComparison.OrdinalIgnoreCase)
                        ? world.FindDefaultSunDefId()
                        : world.PickDynamicActorIdFromPool(se.FromPool));

                if (string.Equals(se.FromPool, "sun", StringComparison.OrdinalIgnoreCase))
                {
                    world.SpawnCollectible(defId, spawnPos, se.SunValue);
                    traceTarget = spawnPos;
                    return true;
                }

                if (string.IsNullOrWhiteSpace(defId)) return false;
                var targetDef = world.GetActorDef(defId);
                if (targetDef?.ParseKind() == EntityKind.Collectible)
                {
                    world.SpawnCollectible(defId, spawnPos, se.SunValue);
                    traceTarget = spawnPos;
                    return true;
                }

                var spawned = world.SpawnActorAtPos(defId, spawnPos, emitEvents: true);
                if (spawned != null)
                {
                    traceTarget = spawned.Pos;
                    world.EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, spawned.Id, spawned.Pos, "+召唤"));
                    return true;
                }
                return false;
            }

            case ConvertNode conv:
            {
                // Case 1: Convert a flying projectile in place -> into another projectile OR into an entity!
                if (ctx.TargetProjectileId.IsValid)
                {
                    var proj = world.TryGetProjectile(ctx.TargetProjectileId);
                    if (proj == null) return false;
                    traceTarget = proj.Pos;
                    return world.SafeConvertProjectile(proj, conv);
                }

                // Case 2: Convert an entity (non-ProtectedFromGlitch) into another entity or projectile!
                var victim = ctx.TargetEntityId.IsValid
                    ? world.TryGetEntity(ctx.TargetEntityId)
                    : world.FindNearestConvertible(ctx.Origin, ctx.OwnerId, 5.5f);
                if (victim == null || victim.IsProtectedFromGlitch || victim.Kind == EntityKind.Mechanism) return false;
                traceTarget = victim.Pos;
                return world.SafeConvertEntity(victim, conv);
            }

            case ModifyStatNode ms:
            {
                var target = ctx.TargetEntityId.IsValid
                    ? world.TryGetEntity(ctx.TargetEntityId)
                    : owner;
                if (target == null || target.IsProtectedFromGlitch || target.Kind == EntityKind.Mechanism) return false;
                if (!StatCodec.TryParse(ms.Stat, out var statId)) return false;
                var op = ms.Op.ToLowerInvariant() switch
                {
                    "add" => ModifierOp.Add,
                    "override" => ModifierOp.Override,
                    _ => ModifierOp.Mul,
                };
                int durTicks = ms.DurationSeconds > 0f ? Math.Max(1, (int)(ms.DurationSeconds * World.TicksPerSecond)) : -1;
                string srcKey = $"modstat:{ctx.OwnerId.Value}:{ms.NodeId}";
                var buff = new BuffInstance(srcKey, srcKey, durTicks, BuffStackPolicy.Refresh);
                buff.Modifiers.Add(new PropertyModifier(srcKey, statId, op, ms.Value));
                target.AddOrRefreshBuff(buff);
                traceTarget = target.Pos;
                return true;
            }

            case StripLayerNode strip:
            {
                var target = ctx.TargetEntityId.IsValid
                    ? world.TryGetEntity(ctx.TargetEntityId)
                    : world.FindNearestArmoredHostile(ctx.Origin, ctx.Team, 6.0f, strip.RequiredTag);
                if (target == null || target.IsProtectedFromGlitch || target.Kind == EntityKind.Mechanism) return false;
                traceTarget = target.Pos;
                return world.StripArmorLayer(ctx, target, strip);
            }

            default:
                return false;
        }
    }

    public static float ResolveExpression(string? expr, Entity? owner, float fallback)
    {
        if (string.IsNullOrWhiteSpace(expr)) return fallback;
        string trimmed = expr.Trim();
        if (trimmed.StartsWith("@stat.", StringComparison.OrdinalIgnoreCase))
        {
            string statName = trimmed["@stat.".Length..];
            if (owner != null && StatCodec.TryParse(statName, out var statId))
            {
                return owner.Stats.Get(statId);
            }
            return fallback;
        }

        return float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
            ? parsed
            : fallback;
    }
}
