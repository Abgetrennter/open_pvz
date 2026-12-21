// SPDX-License-Identifier: GPL-3.0-or-later
using ProceduralGlitch.Core;

namespace OpenPvz.Core;

/// <summary>
/// Explicit, self-contained 100Hz continuous-2.5D deterministic stage world.
/// Zero species hardcoding: all actors, behaviors, overlays, and glitch trees run on the same primitives.
/// </summary>
public sealed class World
{
    public const int TicksPerSecond = 100;
    public const float Dt = 0.01f;
    private const int MaxBufferedEvents = 4096;

    public uint RootSeed { get; }
    public int TickIndex { get; private set; }
    public float SimTime => TickIndex * Dt;
    public int SunBank { get; set; } = 500;
    public bool HouseBreached { get; private set; }

    public int MaxEntities { get; set; } = 300;
    public int MaxProjectiles { get; set; } = 2500;
    public int MaxZones { get; set; } = 64;

    public StageGrid Stage { get; }
    public EffectExecutor Executor { get; } = new();

    private DeterministicRng _logicRng;
    private int _nextEntityId = 1;

    private readonly Dictionary<string, ActorDef> _staticDefs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ActorDef> _dynamicDefs = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Entity> _entitiesById = new();
    private readonly List<Entity> _entities = new(64);
    private readonly List<ProjectileRecord> _projectiles = new(128);
    private readonly List<ZoneRecord> _zones = new(16);
    private readonly List<ScheduledEffect> _scheduledEffects = new(32);
    private readonly List<BuffInstance> _worldBuffs = new(8);
    private readonly List<PresentationEvent> _pendingPresentationEvents = new(128);
    private readonly List<NodeTraceEvent> _pendingNodeTraces = new(256);
    private readonly List<PropertyModifier> _zoneModScratch = new(8);
    private readonly List<(Entity? Owner, PhaseRuleSpec Rule)> _phaseScratch = new(16);

    public IReadOnlyList<Entity> Entities => _entities;
    public IReadOnlyList<ProjectileRecord> Projectiles => _projectiles;
    public IReadOnlyList<ZoneRecord> Zones => _zones;
    public IReadOnlyList<BuffInstance> WorldBuffs => _worldBuffs;
    public IReadOnlyList<PresentationEvent> PendingPresentationEvents => _pendingPresentationEvents;
    public IReadOnlyList<NodeTraceEvent> PendingNodeTraces => _pendingNodeTraces;

    public World(uint rootSeed = 20261221u, int rows = 5, int cols = 9)
    {
        RootSeed = rootSeed;
        _logicRng = DeterministicRng.CreateLogicStream(rootSeed);
        Stage = new StageGrid(rows, cols);
    }

    public ref DeterministicRng LogicRng => ref _logicRng;

    public void RegisterActorDef(ActorDef def)
    {
        def.EnsureAllNodeIds();
        _staticDefs[def.Id] = def;
    }

    public void RegisterDynamicActorDef(ActorDef def)
    {
        def.EnsureAllNodeIds();
        _dynamicDefs[def.Id] = def;
    }

    public void ClearDynamicDefs() => _dynamicDefs.Clear();

    public ActorDef? GetActorDef(string defId)
    {
        if (_dynamicDefs.TryGetValue(defId, out var dyn)) return dyn;
        return _staticDefs.TryGetValue(defId, out var stat) ? stat : null;
    }

    public IEnumerable<ActorDef> AllActorDefs()
    {
        var yielded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kv in _dynamicDefs) { yielded.Add(kv.Key); yield return kv.Value; }
        foreach (var kv in _staticDefs) { if (yielded.Add(kv.Key)) yield return kv.Value; }
    }

    public void InstallOverlay(OverlayDef overlay)
    {
        overlay.EnsureAllNodeIds();
        var buff = new BuffInstance($"overlay.{overlay.Id}", $"overlay:{overlay.Id}", durationTicks: -1, BuffStackPolicy.Refresh);
        for (int i = 0; i < overlay.Triggers.Count; i++)
        {
            buff.Rules.Add(new RuleBinding($"{overlay.Id}.t{i}") { Trigger = overlay.Triggers[i].Clone() });
        }
        for (int i = 0; i < overlay.Phases.Count; i++)
        {
            buff.Rules.Add(new RuleBinding($"{overlay.Id}.p{i}") { PhaseRule = overlay.Phases[i].Clone() });
        }
        AddWorldBuff(buff);
    }

    public void AddWorldBuff(BuffInstance buff)
    {
        if (buff.StackPolicy == BuffStackPolicy.Refresh)
        {
            _worldBuffs.RemoveAll(b => string.Equals(b.BuffId, buff.BuffId, StringComparison.Ordinal));
        }
        _worldBuffs.Add(buff);
    }

    public void RemoveWorldBuffsBySource(string sourceId) =>
        _worldBuffs.RemoveAll(b => string.Equals(b.SourceId, sourceId, StringComparison.Ordinal));

    public Entity? TryGetEntity(EntityId id) =>
        id.IsValid && _entitiesById.TryGetValue(id.Value, out var e) && e.Alive ? e : null;

    internal Entity? TryGetEntityIncludingDying(EntityId id) =>
        id.IsValid && _entitiesById.TryGetValue(id.Value, out var e) ? e : null;

    public ProjectileRecord? TryGetProjectile(EntityId id)
    {
        for (int i = 0; i < _projectiles.Count; i++)
        {
            if (_projectiles[i].Alive && _projectiles[i].Id == id) return _projectiles[i];
        }
        return null;
    }

    public void EmitPresentation(in PresentationEvent ev)
    {
        if (_pendingPresentationEvents.Count >= MaxBufferedEvents) _pendingPresentationEvents.RemoveAt(0);
        _pendingPresentationEvents.Add(ev);
    }

    public void EmitNodeTrace(in NodeTraceEvent trace)
    {
        if (_pendingNodeTraces.Count >= MaxBufferedEvents) _pendingNodeTraces.RemoveAt(0);
        _pendingNodeTraces.Add(trace);
    }

    public void DrainPresentationEvents(List<PresentationEvent> dst)
    {
        if (_pendingPresentationEvents.Count == 0) return;
        dst.AddRange(_pendingPresentationEvents);
        _pendingPresentationEvents.Clear();
    }

    public void DrainNodeTraces(List<NodeTraceEvent> dst)
    {
        if (_pendingNodeTraces.Count == 0) return;
        dst.AddRange(_pendingNodeTraces);
        _pendingNodeTraces.Clear();
    }

    public void ClearPresentationBuffers()
    {
        _pendingPresentationEvents.Clear();
        _pendingNodeTraces.Clear();
    }

    public void ScheduleDelayedEffect(int executeAtTick, EffectNode node, in EffectEvalContext ctx)
    {
        if (_scheduledEffects.Count >= 512) return;
        _scheduledEffects.Add(new ScheduledEffect
        {
            ExecuteAtTick = Math.Max(TickIndex + 1, executeAtTick),
            Node = node,
            Context = ctx,
        });
    }

    public Entity? PlaceActorOnGrid(string defId, int row, int col, bool spendSun = false)
    {
        var def = GetActorDef(defId);
        if (def == null || !Stage.InGridBounds(row, col)) return null;
        if (spendSun && SunBank < def.SunCost) return null;

        var placed = SpawnActorAtPos(defId, Stage.CellCenter(row, col), snapRow: row, snapCol: col);
        if (placed != null && spendSun) SunBank -= def.SunCost;
        return placed;
    }

    public Entity? SpawnActorAtPos(string defId, Vec3 pos, int snapRow = -1, int snapCol = -1, Team? teamOverride = null, bool emitEvents = true)
    {
        var def = GetActorDef(defId);
        if (def == null) return null;

        var kind = def.ParseKind();
        if (_entities.Count >= MaxEntities && kind != EntityKind.Mechanism)
        {
            return null;
        }

        int row = snapRow;
        int col = snapCol;
        if (kind is EntityKind.Plant or EntityKind.GridItem)
        {
            if (row < 0 || col < 0) (row, col) = Stage.PosToCell(pos);
            if (!Stage.InGridBounds(row, col)) return null;
            var cell = Stage.GetCell(row, col);
            if (cell.GetOccupant(def.ParseSlotLayer()).IsValid) return null;
            pos = Stage.CellCenter(row, col);
        }

        var id = new EntityId(_nextEntityId++);
        var entity = new Entity(id, def, pos, row, col, TickIndex);
        if (teamOverride.HasValue) entity.Team = teamOverride.Value;

        // Initialize parameterized movement speeds from BehaviorSpecs.
        for (int i = 0; i < entity.Behaviors.Count; i++)
        {
            switch (entity.Behaviors[i])
            {
                case LeapOnceBehavior leap:
                    entity.Stats.SetBase(StatId.MoveSpeed, _logicRng.NextRange(leap.RideSpeedMin, leap.RideSpeedMax));
                    break;
                case WalkAndBiteBehavior walk:
                    if (entity.Stats.GetBase(StatId.MoveSpeed) <= 0.001f)
                    {
                        entity.Stats.SetBase(StatId.MoveSpeed, _logicRng.NextRange(walk.SpeedMin, walk.SpeedMax));
                    }
                    entity.Stats.SetBase(StatId.BiteDps, walk.BiteDps);
                    break;
                case LaneSweepBehavior sweep:
                    entity.Stats.SetBase(StatId.MoveSpeed, sweep.SweepSpeed);
                    break;
            }
        }

        _entities.Add(entity);
        _entitiesById[id.Value] = entity;

        if (kind is EntityKind.Plant or EntityKind.GridItem)
        {
            Stage.GetCell(row, col).SetOccupant(entity.SlotLayer, id);
        }

        EmitPresentation(new PresentationEvent(PresentationEventKind.EntitySpawned, id, entity.Pos, entity.VisualId, entity.GlitchSeed));

        if (emitEvents)
        {
            if (kind == EntityKind.Plant)
            {
                DispatchAfterEvent(new AfterEvent(EventNames.OnPlace, id, id, entity.Pos, entity.EffectiveTags, entity.CustomTags));
            }
            else if (kind == EntityKind.Zombie)
            {
                DispatchAfterEvent(new AfterEvent(EventNames.ZombieSpawned, id, id, entity.Pos, entity.EffectiveTags, entity.CustomTags));
            }
        }

        return entity;
    }

    public string? FindDefaultSunDefId()
    {
        string? best = null;
        foreach (var def in AllActorDefs())
        {
            if (def.ParseKind() != EntityKind.Collectible) continue;
            var tags = TagCodec.ParseFlags(def.Tags, out _);
            if ((tags & EntityTags.Sun) == 0) continue;
            if (best == null || string.CompareOrdinal(def.Id, best) < 0)
            {
                best = def.Id;
            }
        }
        return best;
    }

    public Entity? SpawnCollectible(string? defId, Vec3 pos, float sunValue = 25f)
    {
        string? resolvedId = !string.IsNullOrWhiteSpace(defId) ? defId : FindDefaultSunDefId();
        var sunDef = !string.IsNullOrWhiteSpace(resolvedId) ? GetActorDef(resolvedId) : null;
        if (_entities.Count >= MaxEntities || sunDef == null)
        {
            SunBank += (int)MathF.Round(sunValue);
            return null;
        }

        var sun = SpawnActorAtPos(sunDef.Id, new Vec3(pos.X, pos.Y, 0.25f), emitEvents: false);
        if (sun != null)
        {
            sun.CollectibleValue = sunValue;
            sun.Vel = new Vec3(0f, 0f, 1.6f);
            sun.LifetimeTicksRemaining = 900;
        }
        return sun;
    }

    public Entity? SpawnCollectibleSun(Vec3 pos, float sunValue = 25f) =>
        SpawnCollectible(FindDefaultSunDefId(), pos, sunValue);

    public void CollectSun(EntityId id)
    {
        var e = TryGetEntity(id);
        if (e == null || e.Kind != EntityKind.Collectible) return;
        SunBank += (int)MathF.Round(e.CollectibleValue);
        RemoveEntity(e, emitDeathEvent: false);
        EmitPresentation(new PresentationEvent(PresentationEventKind.SfxCue, id, e.Pos, "sun_collect", e.CollectibleValue));
    }

    public ProjectileRecord? SpawnProjectileFromNode(SpawnProjectileNode node, in EffectEvalContext ctx, float baseDamage)
    {
        if (_projectiles.Count >= MaxProjectiles) return null;

        var tags = ctx.ExtraTags | TagCodec.ParseFlags(node.Tags, out var customTags);
        var beforeCtx = new MutableActionContext
        {
            SourceId = ctx.SourceId,
            Team = ctx.Team,
            Position = ctx.Origin + Vec3.FromAngleDeg(ctx.DirectionDeg + node.AngleOffsetDeg, 0.30f) + new Vec3(0f, 0f, 0.42f - ctx.Origin.Z),
            Damage = baseDamage,
            Scale = node.Scale * (ctx.ScaleMul > 0f ? ctx.ScaleMul : 1f),
            SpeedMul = ctx.SpeedMul > 0f ? ctx.SpeedMul : 1f,
            VisualId = node.VisualId,
            Tags = tags,
            CustomTags = customTags,
            Cancelled = false,
        };

        InvokeBeforePhase("before_fire", ref beforeCtx);
        if (beforeCtx.Cancelled) return null;

        int maxBounces = 0;
        var clonedDynamics = new List<DynamicsSpec>(node.Dynamics.Count);
        for (int i = 0; i < node.Dynamics.Count; i++)
        {
            var d = node.Dynamics[i].Clone();
            clonedDynamics.Add(d);
            if (d is BounceDynamics b) maxBounces = Math.Max(maxBounces, b.MaxBounces);
        }

        var sourceEntity = TryGetEntityIncludingDying(ctx.SourceId);
        var proj = new ProjectileRecord
        {
            Id = new EntityId(_nextEntityId++),
            Source = ctx.SourceId,
            Team = beforeCtx.Team,
            VisualId = beforeCtx.VisualId,
            Tags = beforeCtx.Tags,
            CustomTags = beforeCtx.CustomTags,
            Origin = beforeCtx.Position,
            Pos = beforeCtx.Position,
            Damage = beforeCtx.Damage,
            Scale = Math.Clamp(beforeCtx.Scale, 0.25f, 4.5f),
            PierceRemaining = Math.Max(1, node.Pierce),
            BouncesRemaining = maxBounces,
            RemainingTicks = Math.Max(10, (int)MathF.Round(node.LifetimeSeconds * TicksPerSecond)),
            PayloadDepth = ctx.PayloadDepth,
            GlitchSeed = sourceEntity?.GlitchSeed ?? 0u,
            Dynamics = clonedDynamics,
            Slots = node.Slots.Clone(),
            Alive = true,
        };

        DynamicsEvaluator.InitializeProjectileVelocity(proj, ctx.DirectionDeg + node.AngleOffsetDeg, beforeCtx.SpeedMul);
        proj.PushTrailPoint(proj.Pos);
        _projectiles.Add(proj);

        EmitPresentation(new PresentationEvent(PresentationEventKind.ActionTriggered, ctx.OwnerId, ctx.Origin, "shoot", 1f));
        EmitPresentation(new PresentationEvent(PresentationEventKind.SfxCue, ctx.OwnerId, ctx.Origin, "pea_fire", 1f));
        DispatchAfterEvent(new AfterEvent(EventNames.ProjectileFired, ctx.SourceId, proj.Id, proj.Pos, proj.Tags, proj.CustomTags, proj.Damage, ctx.DirectionDeg));
        return proj;
    }

    public ZoneRecord? SpawnZone(SpawnZoneNode node, in EffectEvalContext ctx)
    {
        if (_zones.Count >= MaxZones) return null;
        var zone = new ZoneRecord
        {
            Id = new EntityId(_nextEntityId++),
            Source = ctx.OwnerId,
            Team = ctx.Team,
            ZoneId = node.ZoneId,
            VisualId = node.VisualId,
            Center = new Vec3(ctx.Origin.X, ctx.Origin.Y, 0f),
            Radius = Math.Clamp(node.Radius, 0.35f, 6.0f),
            RemainingTicks = Math.Max(1, (int)MathF.Round(node.DurationSeconds * TicksPerSecond)),
            TickIntervalSeconds = MathF.Max(0.1f, node.TickIntervalSeconds),
            MoveSpeedMul = Math.Clamp(node.MoveSpeedMul, 0.15f, 3.0f),
            PullForce = node.PullForce,
            PullProjectiles = node.PullProjectiles,
            ExcludeTags = TagCodec.ParseFlags(node.ExcludeTags, out _),
            OnTickEach = node.Slots.OnTickEach?.Clone(),
            PayloadDepth = ctx.PayloadDepth + 1,
            Alive = true,
        };
        _zones.Add(zone);
        EmitPresentation(new PresentationEvent(PresentationEventKind.AreaVfx, zone.Id, zone.Center, zone.ZoneId, zone.Radius));
        return zone;
    }

    public bool DealDamage(EntityId sourceId, Entity target, float amount, bool bypassArmor = false, EntityTags damageTags = EntityTags.None)
    {
        if (!target.Alive || !target.HasAxis(LivenessAxes.Damageable)) return false;

        var beforeCtx = new MutableActionContext
        {
            SourceId = sourceId,
            TargetId = target.Id,
            Team = target.Team,
            Position = target.Pos,
            Damage = amount,
            Tags = damageTags,
            BypassArmor = bypassArmor,
            Cancelled = false,
        };
        InvokeBeforePhase("before_damage", ref beforeCtx);
        if (beforeCtx.Cancelled || beforeCtx.Damage <= 0f) return false;

        float remaining = beforeCtx.Damage;
        if (!beforeCtx.BypassArmor && target.ArmorLayers.Count > 0)
        {
            for (int i = target.ArmorLayers.Count - 1; i >= 0 && remaining > 0f; i--)
            {
                var layer = target.ArmorLayers[i];
                if (layer.IsDestroyed || !layer.AbsorbsNonPiercing) continue;
                float absorbed = MathF.Min(layer.CurrentHp, remaining);
                layer.CurrentHp -= absorbed;
                remaining -= absorbed;
                if (layer.IsDestroyed)
                {
                    DispatchAfterEvent(new AfterEvent(EventNames.WhenLayerDestroyed, sourceId, target.Id, target.Pos, target.EffectiveTags, target.CustomTags, layer.MaxHp));
                }
            }
        }

        if (remaining > 0f) target.CurrentHp -= remaining;

        if ((beforeCtx.Tags & EntityTags.Knockback) != 0 && target.Kind == EntityKind.Zombie && !target.IsProtectedFromGlitch)
        {
            target.Pos = new Vec3(MathF.Min(Stage.WidthSlots + 0.5f, target.Pos.X + 0.35f), target.Pos.Y, target.Pos.Z);
        }

        EmitPresentation(new PresentationEvent(PresentationEventKind.HitFlash, target.Id, target.Pos, "hit", beforeCtx.Damage));
        DispatchAfterEvent(new AfterEvent(EventNames.WhenDamaged, sourceId, target.Id, target.Pos, beforeCtx.Tags, null, beforeCtx.Damage));

        if (target.CurrentHp <= 0f && target.Alive)
        {
            RemoveEntity(target, emitDeathEvent: true, killerId: sourceId);
        }
        return true;
    }

    public static bool ApplyNamedStatus(Entity target, string status, int durationTicks, float magnitude = 1.0f)
    {
        if (target.IsProtectedFromGlitch) return false;
        int ticks = Math.Max(1, durationTicks);
        switch (status.ToLowerInvariant())
        {
            case "slowed":
            {
                var b = new BuffInstance("status.slowed", "status:slowed", ticks, BuffStackPolicy.Refresh) { AddedTags = EntityTags.Slowed };
                b.Modifiers.Add(new PropertyModifier("status:slowed", StatId.MoveSpeed, ModifierOp.Mul, Math.Clamp(0.5f / MathF.Max(0.5f, magnitude), 0.2f, 0.85f)));
                target.AddOrRefreshBuff(b);
                return true;
            }
            case "frozen":
            {
                var b = new BuffInstance("status.frozen", "status:frozen", ticks, BuffStackPolicy.Refresh)
                {
                    AddedTags = EntityTags.Frozen,
                    DisabledAxes = LivenessAxes.Move | LivenessAxes.Attack,
                };
                target.AddOrRefreshBuff(b);
                return true;
            }
            case "burning":
            {
                var b = new BuffInstance("status.burning", "status:burning", ticks, BuffStackPolicy.Refresh) { AddedTags = EntityTags.Burning };
                target.AddOrRefreshBuff(b);
                return true;
            }
            case "hypno":
            {
                if (target.Kind != EntityKind.Zombie) return false;
                target.Team = target.Team == Team.Zombie ? Team.Plant : Team.Zombie;
                target.BaseTags |= EntityTags.Hypno;
                return true;
            }
            case "hasted":
            {
                var b = new BuffInstance("status.hasted", "status:hasted", ticks, BuffStackPolicy.Refresh) { AddedTags = EntityTags.Hasted };
                float mul = Math.Clamp(1.0f + 0.5f * MathF.Max(0.2f, magnitude), 1.1f, 3.0f);
                b.Modifiers.Add(new PropertyModifier("status:hasted", StatId.MoveSpeed, ModifierOp.Mul, mul));
                b.Modifiers.Add(new PropertyModifier("status:hasted", StatId.AttackInterval, ModifierOp.Mul, 1f / mul));
                target.AddOrRefreshBuff(b);
                return true;
            }
            default:
                return false;
        }
    }

    public bool ApplyPushPull(Entity? owner, Entity target, Vec3 origin, string mode, float force)
    {
        if (target.IsProtectedFromGlitch) return false;
        switch (mode.ToLowerInvariant())
        {
            case "pull_to_origin":
            {
                Vec3 delta = origin - target.Pos;
                float dist = delta.Length2D;
                if (dist < 0.08f) return false;
                float step = MathF.Min(dist, MathF.Abs(force) * 0.22f);
                target.Pos = ClampStagePos(target.Pos + delta.Normalized2D() * step);
                EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, target.Id, target.Pos, "吸聚!"));
                return true;
            }
            case "random_relocate":
            {
                float ny = _logicRng.NextRange(0.5f, Stage.HeightSlots - 0.5f);
                float nx = Math.Clamp(target.Pos.X + _logicRng.NextRange(-0.8f, 0.8f), 0.6f, Stage.WidthSlots - 0.2f);
                Vec3 oldPos = target.Pos;
                target.Pos = new Vec3(nx, ny, target.Pos.Z);
                EmitPresentation(new PresentationEvent(PresentationEventKind.CausalArc, target.Id, oldPos, "relocate", 0f, target.Pos));
                EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, target.Id, target.Pos, "换位!"));
                return true;
            }
            case "swap_position":
            {
                if (owner == null || owner.IsProtectedFromGlitch || owner.Id == target.Id) return false;
                if (owner.Kind is EntityKind.Plant or EntityKind.GridItem) return false;
                (owner.Pos, target.Pos) = (target.Pos, owner.Pos);
                EmitPresentation(new PresentationEvent(PresentationEventKind.CausalArc, owner.Id, owner.Pos, "swap", 0f, target.Pos));
                return true;
            }
            default: // knockback
            {
                float dir = target.Team == Team.Zombie ? 1f : -1f;
                target.Pos = ClampStagePos(new Vec3(target.Pos.X + dir * MathF.Max(0.2f, force) * 0.45f, target.Pos.Y, target.Pos.Z));
                EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, target.Id, target.Pos, "击退!"));
                return true;
            }
        }
    }

    public bool SafeConvertProjectile(ProjectileRecord proj, ConvertNode conv)
    {
        if (!proj.Alive) return false;

        // Option A: Convert projectile into another projectile visual/style.
        if (!string.IsNullOrWhiteSpace(conv.ToProjectileVisual) ||
            string.Equals(conv.ToPool, "any_projectile", StringComparison.OrdinalIgnoreCase))
        {
            proj.VisualId = !string.IsNullOrWhiteSpace(conv.ToProjectileVisual)
                ? conv.ToProjectileVisual!
                : "visual:projectile.fire";
            proj.Damage *= 1.4f;
            proj.Scale = MathF.Min(2.5f, proj.Scale * 1.25f);
            proj.Tags |= EntityTags.Fire | EntityTags.Glitched;
            EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, proj.Id, proj.Pos, "弹幕异变!"));
            return true;
        }

        // Option B: Convert flying projectile into an entity or collectible in place!
        string? targetDefId = !string.IsNullOrWhiteSpace(conv.ToDefId)
            ? conv.ToDefId
            : PickDynamicActorIdFromPool(conv.ToPool ?? "any_entity");
        if (string.IsNullOrWhiteSpace(targetDefId)) return false;

        var def = GetActorDef(targetDefId);
        if (def == null) return false;
        var kind = def.ParseKind();
        if (kind == EntityKind.Collectible)
        {
            proj.Alive = false;
            SpawnCollectible(def.Id, proj.Pos, 25f);
            EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, proj.Id, proj.Pos, "弹→阳光!"));
            return true;
        }
        if (kind is EntityKind.Plant or EntityKind.GridItem)
        {
            var (r, c) = Stage.PosToCell(proj.Pos);
            if (!Stage.InGridBounds(r, c) || Stage.GetCell(r, c).GetOccupant(def.ParseSlotLayer()).IsValid)
            {
                return false;
            }
        }

        proj.Alive = false;
        var spawned = SpawnActorAtPos(targetDefId, new Vec3(proj.Pos.X, proj.Pos.Y, 0f), emitEvents: false);
        if (spawned != null)
        {
            EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, spawned.Id, spawned.Pos, $"弹→{spawned.DisplayName}!"));
            return true;
        }
        return false;
    }

    public bool SafeConvertEntity(Entity victim, ConvertNode conv)
    {
        if (!victim.Alive || victim.IsProtectedFromGlitch || victim.Kind == EntityKind.Mechanism) return false;

        string? targetDefId = !string.IsNullOrWhiteSpace(conv.ToDefId)
            ? conv.ToDefId
            : PickDynamicActorIdFromPool(conv.ToPool ?? "any_registered");
        if (string.IsNullOrWhiteSpace(targetDefId)) return false;

        var def = GetActorDef(targetDefId);
        if (def == null) return false;
        var kind = def.ParseKind();
        if (kind == EntityKind.Collectible)
        {
            Vec3 pos = victim.Pos;
            RemoveEntity(victim, emitDeathEvent: false);
            SpawnCollectible(def.Id, pos, 25f);
            EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, EntityId.None, pos, "变阳光!"));
            return true;
        }
        var (row, col) = Stage.PosToCell(victim.Pos);
        if (kind is EntityKind.Plant or EntityKind.GridItem)
        {
            if (!Stage.InGridBounds(row, col)) return false;
            var occ = Stage.GetCell(row, col).GetOccupant(def.ParseSlotLayer());
            if (occ.IsValid && occ != victim.Id) return false;
        }

        Vec3 oldPos = victim.Pos;
        Team? keepTeam = kind == EntityKind.Zombie ? Team.Zombie : def.ParseTeam();
        RemoveEntity(victim, emitDeathEvent: false);
        var created = SpawnActorAtPos(targetDefId, oldPos, row, col, keepTeam, emitEvents: false);
        if (created != null)
        {
            EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, created.Id, created.Pos, $"变{created.DisplayName}!"));
            return true;
        }
        return false;
    }

    public bool StripArmorLayer(in EffectEvalContext ctx, Entity target, StripLayerNode strip)
    {
        if (target.IsProtectedFromGlitch || target.Kind == EntityKind.Mechanism) return false;
        for (int i = target.ArmorLayers.Count - 1; i >= 0; i--)
        {
            var layer = target.ArmorLayers[i];
            if (layer.IsDestroyed) continue;
            if (!string.IsNullOrWhiteSpace(strip.RequiredTag) && !TagCodec.Matches(layer.Tags, null, strip.RequiredTag)) continue;

            layer.CurrentHp = 0f;
            DispatchAfterEvent(new AfterEvent(EventNames.WhenLayerDestroyed, ctx.OwnerId, target.Id, target.Pos, target.EffectiveTags, target.CustomTags, layer.MaxHp, ctx.DirectionDeg, ctx.PayloadDepth + 1));
            EmitPresentation(new PresentationEvent(PresentationEventKind.FloatingText, target.Id, target.Pos, "剥离护甲!"));

            if (strip.EjectAsProjectile && ctx.PayloadDepth < Executor.MaxPayloadDepth)
            {
                var ejectNode = new SpawnProjectileNode
                {
                    VisualId = "visual:projectile.metal",
                    Tags = new List<string> { "metal", "glitched" },
                    DamageExpr = strip.EjectDamage.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                    Scale = 1.25f,
                    Pierce = 2,
                    Dynamics = new List<DynamicsSpec> { new LinearDynamics { Speed = 5.5f }, new BounceDynamics { MaxBounces = 1 } },
                    Slots = new ProjectileSlotsSpec { OnHit = new DamageNode { AmountExpr = "@projectile.damage" } },
                };
                var pCtx = new EffectEvalContext
                {
                    OwnerId = ctx.OwnerId,
                    SourceId = ctx.SourceId,
                    Team = ctx.Team,
                    Origin = target.Pos,
                    DirectionDeg = ctx.DirectionDeg,
                    PayloadDepth = ctx.PayloadDepth + 1,
                };
                Executor.Evaluate(this, ejectNode, pCtx);
            }
            return true;
        }
        return false;
    }

    public string? PickDynamicActorIdFromPool(string? poolName)
    {
        var candidates = new List<string>();
        foreach (var def in AllActorDefs())
        {
            var kind = def.ParseKind();
            if (kind == EntityKind.Mechanism) continue;
            if (TagCodec.Matches(TagCodec.ParseFlags(def.Tags, out var c), c, "protected_from_glitch")) continue;

            bool match = (poolName ?? "any_registered").ToLowerInvariant() switch
            {
                "any_plant" => kind == EntityKind.Plant,
                "any_zombie" => kind == EntityKind.Zombie,
                "sun" => kind == EntityKind.Collectible,
                _ => kind is EntityKind.Plant or EntityKind.Zombie or EntityKind.GridItem or EntityKind.Collectible,
            };
            if (match) candidates.Add(def.Id);
        }

        if (candidates.Count == 0) return null;
        candidates.Sort(StringComparer.Ordinal);
        return _logicRng.Pick(candidates);
    }

    public void RemoveEntity(Entity entity, bool emitDeathEvent, EntityId killerId = default)
    {
        if (!entity.Alive) return;
        entity.Alive = false;

        if (entity.Kind is EntityKind.Plant or EntityKind.GridItem)
        {
            Stage.ClearEntityFromCell(entity);
        }

        string auraPrefix = $"aura:{entity.Id.Value}:";
        for (int i = 0; i < _entities.Count; i++)
        {
            var other = _entities[i];
            if (!other.Alive) continue;
            other.RemoveBuffsBySourcePrefix(auraPrefix);
        }

        EmitPresentation(new PresentationEvent(PresentationEventKind.EntityRemoved, entity.Id, entity.Pos, entity.DefId));

        if (emitDeathEvent)
        {
            DispatchAfterEvent(new AfterEvent(EventNames.OnDeath, killerId, entity.Id, entity.Pos, entity.EffectiveTags, entity.CustomTags));
            DispatchAfterEvent(new AfterEvent(EventNames.EntityDied, killerId, entity.Id, entity.Pos, entity.EffectiveTags, entity.CustomTags));
        }

        _entitiesById.Remove(entity.Id.Value);
        _entities.Remove(entity);
    }

    public float GetEffectiveMoveSpeed(Entity entity)
    {
        _zoneModScratch.Clear();
        for (int i = 0; i < _zones.Count; i++)
        {
            var z = _zones[i];
            if (!z.Alive || MathF.Abs(z.MoveSpeedMul - 1f) < 1e-4f) continue;
            if (z.ExcludeTags != EntityTags.None && (entity.EffectiveTags & z.ExcludeTags) != 0) continue;
            if (Vec3.Distance2DSq(entity.Pos, z.Center) <= z.Radius * z.Radius)
            {
                _zoneModScratch.Add(new PropertyModifier($"zone:{z.Id.Value}", StatId.MoveSpeed, ModifierOp.Mul, z.MoveSpeedMul));
            }
        }
        return entity.Stats.GetWithExternal(StatId.MoveSpeed, _zoneModScratch);
    }

    public void StepTicks(int count)
    {
        for (int i = 0; i < count; i++) StepTick();
    }

    public void StepTick()
    {
        TickIndex++;
        Executor.BeginTick();

        TickWorldBuffs();
        TickScheduledEffects();
        TickZones();
        TickAuras();
        TickEntities();
        TickProjectiles();
    }

    private void TickWorldBuffs()
    {
        for (int i = _worldBuffs.Count - 1; i >= 0; i--)
        {
            var b = _worldBuffs[i];
            if (b.IsPermanent) continue;
            b.RemainingTicks--;
            if (b.RemainingTicks <= 0) _worldBuffs.RemoveAt(i);
        }
    }

    private void TickScheduledEffects()
    {
        if (_scheduledEffects.Count == 0) return;
        List<ScheduledEffect>? due = null;
        for (int i = 0; i < _scheduledEffects.Count; i++)
        {
            if (_scheduledEffects[i].ExecuteAtTick <= TickIndex)
            {
                due ??= new List<ScheduledEffect>(4);
                due.Add(_scheduledEffects[i]);
            }
        }
        if (due == null) return;
        _scheduledEffects.RemoveAll(s => s.ExecuteAtTick <= TickIndex);
        for (int i = 0; i < due.Count; i++)
        {
            Executor.Evaluate(this, due[i].Node, due[i].Context);
        }
    }

    private void TickZones()
    {
        for (int i = _zones.Count - 1; i >= 0; i--)
        {
            var z = _zones[i];
            z.RemainingTicks--;
            if (z.RemainingTicks <= 0)
            {
                z.Alive = false;
                _zones.RemoveAt(i);
                continue;
            }

            float r2 = z.Radius * z.Radius;
            if (MathF.Abs(z.PullForce) > 1e-3f)
            {
                for (int eIdx = 0; eIdx < _entities.Count; eIdx++)
                {
                    var e = _entities[eIdx];
                    if (!e.Alive || e.IsProtectedFromGlitch || e.Kind != EntityKind.Zombie) continue;
                    if (z.ExcludeTags != EntityTags.None && (e.EffectiveTags & z.ExcludeTags) != 0) continue;
                    Vec3 toCenter = z.Center - e.Pos;
                    float d2 = toCenter.Length2DSq;
                    if (d2 > 0.01f && d2 <= r2)
                    {
                        e.Pos = ClampStagePos(e.Pos + toCenter.Normalized2D() * (z.PullForce * Dt));
                    }
                }

                if (z.PullProjectiles)
                {
                    for (int pIdx = 0; pIdx < _projectiles.Count; pIdx++)
                    {
                        var p = _projectiles[pIdx];
                        if (!p.Alive) continue;
                        Vec3 toCenter = z.Center - p.Pos;
                        float d2 = toCenter.Length2DSq;
                        if (d2 > 0.02f && d2 <= r2)
                        {
                            Vec3 accel = toCenter.Normalized2D() * (z.PullForce * 3.5f * Dt);
                            p.Vel = new Vec3(p.Vel.X + accel.X, p.Vel.Y + accel.Y, p.Vel.Z);
                        }
                    }
                }
            }

            if (z.OnTickEach != null)
            {
                z.TickAccum += Dt;
                if (z.TickAccum >= z.TickIntervalSeconds)
                {
                    z.TickAccum -= z.TickIntervalSeconds;
                    var snap = _entities.ToArray();
                    for (int eIdx = 0; eIdx < snap.Length; eIdx++)
                    {
                        var e = snap[eIdx];
                        if (!e.Alive || e.Team == z.Team || e.Team == Team.Neutral) continue;
                        if (e.IsProtectedFromGlitch || e.Kind == EntityKind.Mechanism) continue;
                        if (z.ExcludeTags != EntityTags.None && (e.EffectiveTags & z.ExcludeTags) != 0) continue;
                        if (Vec3.Distance2DSq(e.Pos, z.Center) <= r2)
                        {
                            var zCtx = new EffectEvalContext
                            {
                                OwnerId = z.Source,
                                SourceId = z.Source,
                                TargetEntityId = e.Id,
                                Team = z.Team,
                                Origin = e.Pos,
                                PayloadDepth = z.PayloadDepth,
                            };
                            Executor.Evaluate(this, z.OnTickEach, zCtx);
                        }
                    }
                }
            }
        }
    }

    private void TickAuras()
    {
        for (int i = 0; i < _entities.Count; i++)
        {
            var source = _entities[i];
            if (!source.Alive || source.Auras.Count == 0) continue;

            for (int a = 0; a < source.Auras.Count; a++)
            {
                var aura = source.Auras[a];
                string buffSourceId = $"aura:{source.Id.Value}:{aura.AuraId}";
                float r2 = aura.RadiusSlots * aura.RadiusSlots;

                for (int j = 0; j < _entities.Count; j++)
                {
                    var target = _entities[j];
                    if (!target.Alive) continue;
                    if (!aura.IncludeSelf && target.Id == source.Id) continue;

                    bool eligible = MatchesAura(source, target, aura, r2);
                    if (eligible)
                    {
                        bool has = false;
                        for (int b = 0; b < target.Buffs.Count; b++)
                        {
                            if (string.Equals(target.Buffs[b].SourceId, buffSourceId, StringComparison.Ordinal)) { has = true; break; }
                        }
                        if (!has) target.AddOrRefreshBuff(aura.CreateBuff(source, buffSourceId));
                    }
                    else
                    {
                        target.RemoveBuffBySource(buffSourceId);
                    }
                }
            }
        }
    }

    private static bool MatchesAura(Entity source, Entity target, AuraDef aura, float r2)
    {
        if (aura.SameLaneOnly && MathF.Abs(target.Pos.Y - source.Pos.Y) > 0.5f) return false;
        if (aura.TargetTeam.HasValue && target.Team != aura.TargetTeam.Value) return false;
        if (aura.TargetKind.HasValue && target.Kind != aura.TargetKind.Value) return false;
        if (aura.RequiredTags != EntityTags.None && (target.EffectiveTags & aura.RequiredTags) != aura.RequiredTags) return false;
        if (aura.ExcludedTags != EntityTags.None && (target.EffectiveTags & aura.ExcludedTags) != 0) return false;
        return Vec3.Distance2DSq(source.Pos, target.Pos) <= r2;
    }

    private void TickEntities()
    {
        var snapshot = _entities.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            var e = snapshot[i];
            if (!e.Alive) continue;

            e.TickBuffs();

            // Burning DoT
            if (e.HasTag(EntityTags.Burning) && e.HasAxis(LivenessAxes.Damageable))
            {
                e.BurningTickTimer += Dt;
                if (e.BurningTickTimer >= 0.5f)
                {
                    e.BurningTickTimer -= 0.5f;
                    DealDamage(EntityId.None, e, 15f, bypassArmor: true, damageTags: EntityTags.Fire);
                    if (!e.Alive) continue;
                }
            }

            if (e.LifetimeTicksRemaining > 0)
            {
                e.LifetimeTicksRemaining--;
                if (e.LifetimeTicksRemaining == 0)
                {
                    RemoveEntity(e, emitDeathEvent: false);
                    continue;
                }
            }

            // 1. Periodic Triggers (unified for plants, zombies, glitch units, everything!)
            if (e.HasAxis(LivenessAxes.Trigger) && e.Triggers.Count > 0)
            {
                for (int t = 0; t < e.Triggers.Count; t++)
                {
                    var trig = e.Triggers[t];
                    if (!string.Equals(trig.On, EventNames.Periodically, StringComparison.OrdinalIgnoreCase)) continue;
                    trig.PeriodicTimer += Dt;
                    float interval = trig.IntervalOverride > 0f ? trig.IntervalOverride : e.Stats.Get(StatId.AttackInterval);
                    if (trig.PeriodicTimer >= MathF.Max(0.15f, interval))
                    {
                        var selfEv = new AfterEvent(EventNames.Periodically, e.Id, e.Id, e.Pos, e.EffectiveTags, e.CustomTags);
                        if (!EvaluateTriggerCondition(e, trig.When, selfEv)) continue;
                        trig.PeriodicTimer = 0f;
                        var evalCtx = new EffectEvalContext
                        {
                            OwnerId = e.Id,
                            SourceId = e.Id,
                            Team = e.Team,
                            Origin = e.Pos,
                            DirectionDeg = e.Team == Team.Plant ? 0f : 180f,
                            PayloadDepth = 0,
                            ScaleMul = e.Stats.Get(StatId.ProjectileScale),
                            SpeedMul = 1f,
                        };
                        Executor.Evaluate(this, trig.Root, evalCtx);
                        if (!e.Alive) break;
                    }
                }
                if (!e.Alive) continue;
            }

            // 2. Parameterized continuous behaviors (walk_and_bite / leap_once_over_blocker / lane_sweep_mechanism)
            bool handledMovement = false;
            for (int b = 0; b < e.Behaviors.Count && !handledMovement && e.Alive; b++)
            {
                handledMovement = TickBehavior(e, e.Behaviors[b]);
            }

            // 3. Collectible bounce physics
            if (e.Kind == EntityKind.Collectible && (e.Pos.Z > 0f || e.Vel.Z > 0f))
            {
                float nz = e.Pos.Z + e.Vel.Z * Dt;
                float nvz = e.Vel.Z - 5.2f * Dt;
                if (nz <= 0f) { nz = 0f; nvz = 0f; }
                e.Pos = new Vec3(e.Pos.X, e.Pos.Y, nz);
                e.Vel = new Vec3(e.Vel.X, e.Vel.Y, nvz);
            }
        }
    }

    private bool TickBehavior(Entity e, BehaviorSpec behavior)
    {
        switch (behavior)
        {
            case LeapOnceBehavior leap:
            {
                bool movingRight = e.Team == Team.Plant;
                float dir = movingRight ? 1f : -1f;
                if (e.PhaseStep == 1)
                {
                    if (!e.HasAxis(LivenessAxes.Move)) return true;
                    e.PhaseTimer -= Dt;
                    float t = Math.Clamp(1f - e.PhaseTimer / MathF.Max(0.1f, leap.LeapDuration), 0f, 1f);
                    e.Pos = new Vec3(e.Pos.X + dir * leap.LeapSpeed * Dt, e.Pos.Y, MathF.Sin(t * MathF.PI) * leap.LeapHeight);
                    if (e.PhaseTimer <= 0f)
                    {
                        e.PhaseStep = 2;
                        e.Pos = new Vec3(e.Pos.X, e.Pos.Y, 0f);
                        e.Exposure = ExposureState.Ground;
                        e.Stats.SetBase(StatId.MoveSpeed, _logicRng.NextRange(leap.LandSpeedMin, leap.LandSpeedMax));
                        SetVisualState(e, "moving");
                    }
                    return true;
                }
                if (e.PhaseStep == 0 && e.HasAxis(LivenessAxes.Move))
                {
                    var blocker = FindBlockingTarget(e, movingRight);
                    if (blocker != null)
                    {
                        e.PhaseStep = 1;
                        e.PhaseTimer = leap.LeapDuration;
                        e.Exposure = ExposureState.Airborne;
                        SetVisualState(e, "leaping");
                        EmitPresentation(new PresentationEvent(PresentationEventKind.ActionTriggered, e.Id, e.Pos, "leap"));
                        return true;
                    }
                }
                return false;
            }

            case WalkAndBiteBehavior:
            {
                bool movingRight = e.Team == Team.Plant;
                float dir = movingRight ? 1f : -1f;
                var blocker = FindBlockingTarget(e, movingRight);
                if (blocker != null)
                {
                    if (e.HasAxis(LivenessAxes.Attack))
                    {
                        SetVisualState(e, "attacking");
                        DealDamage(e.Id, blocker, e.Stats.Get(StatId.BiteDps) * Dt);
                    }
                    return true;
                }
                if (e.HasAxis(LivenessAxes.Move))
                {
                    SetVisualState(e, "moving");
                    float speed = GetEffectiveMoveSpeed(e);
                    e.Pos = new Vec3(e.Pos.X + dir * speed * Dt, e.Pos.Y, e.Pos.Z);
                    if (!movingRight && e.Pos.X < -0.55f) HouseBreached = true;
                    else if (movingRight && e.Pos.X > Stage.WidthSlots + 1.2f) RemoveEntity(e, emitDeathEvent: false);
                }
                return true;
            }

            case LaneSweepBehavior sweep:
            {
                if (e.PhaseStep == 0)
                {
                    float r2 = sweep.TriggerRadius * sweep.TriggerRadius;
                    for (int i = 0; i < _entities.Count; i++)
                    {
                        var z = _entities[i];
                        if (!z.Alive || z.Kind != EntityKind.Zombie || z.Team != Team.Zombie) continue;
                        if (Vec3.Distance2DSq(z.Pos, e.Pos) <= r2)
                        {
                            e.PhaseStep = 1;
                            SetVisualState(e, "moving");
                            EmitPresentation(new PresentationEvent(PresentationEventKind.SfxCue, e.Id, e.Pos, "lawnmower"));
                            break;
                        }
                    }
                    return true;
                }

                e.Pos = new Vec3(e.Pos.X + e.Stats.Get(StatId.MoveSpeed) * Dt, e.Pos.Y, e.Pos.Z);
                float kr2 = sweep.KillRadius * sweep.KillRadius;
                var snap = _entities.ToArray();
                for (int i = 0; i < snap.Length; i++)
                {
                    var z = snap[i];
                    if (!z.Alive || z.Kind != EntityKind.Zombie || z.Team != Team.Zombie) continue;
                    if (Vec3.Distance2DSq(z.Pos, e.Pos) <= kr2)
                    {
                        RemoveEntity(z, emitDeathEvent: true, killerId: e.Id);
                    }
                }
                if (e.Pos.X > Stage.WidthSlots + 1.0f) RemoveEntity(e, emitDeathEvent: false);
                return true;
            }

            default:
                return false;
        }
    }

    private void TickProjectiles()
    {
        for (int i = _projectiles.Count - 1; i >= 0; i--)
        {
            var p = _projectiles[i];
            if (!p.Alive) { _projectiles.RemoveAt(i); continue; }

            p.RemainingTicks--;
            DynamicsEvaluator.StepProjectile(this, p, Dt);
            if (TickIndex % 2 == 0) p.PushTrailPoint(p.Pos);

            // 1. Lazy on_timer spatial payload delivery (Noita With Timer)
            if (p.Slots?.OnTimer?.Effect != null && !p.OnTimerFired && p.AgeSeconds >= p.Slots.OnTimer.Delay)
            {
                p.OnTimerFired = true;
                var subCtx = BuildProjectilePayloadContext(p, EntityId.None);
                Executor.Evaluate(this, p.Slots.OnTimer.Effect, subCtx);
            }

            // 2. Lazy while_flying payload delivery (Noita trail drip)
            if (p.Alive && p.Slots?.WhileFlying?.Effect != null)
            {
                p.WhileFlyingAccum += Dt;
                float interval = MathF.Max(0.12f, p.Slots.WhileFlying.Interval);
                if (p.WhileFlyingAccum >= interval)
                {
                    p.WhileFlyingAccum -= interval;
                    var subCtx = BuildProjectilePayloadContext(p, EntityId.None);
                    Executor.Evaluate(this, p.Slots.WhileFlying.Effect, subCtx);
                }
            }

            if (!p.Alive) { _projectiles.RemoveAt(i); continue; }

            // 3. Continuous 2.5D before_projectile_pass_near phase (e.g. Torchwood ignite anywhere in radius!)
            EvaluatePassNearPhases(p);
            if (!p.Alive) { _projectiles.RemoveAt(i); continue; }

            // 4. Out-of-stage / expiration check + on_expire payload
            bool outOfStage = p.RemainingTicks <= 0 ||
                              p.Pos.X < -1.0f || p.Pos.X > Stage.WidthSlots + 1.4f ||
                              p.Pos.Y < -0.6f || p.Pos.Y > Stage.HeightSlots + 0.6f;
            if (outOfStage)
            {
                if (p.Slots?.OnExpire != null)
                {
                    Executor.Evaluate(this, p.Slots.OnExpire, BuildProjectilePayloadContext(p, EntityId.None));
                }
                p.Alive = false;
                _projectiles.RemoveAt(i);
                continue;
            }

            // 5. Continuous 2.5D collision check
            var hit = FindProjectileHitTarget(p);
            if (hit != null)
            {
                p.HitEntityIds ??= new HashSet<int>();
                p.HitEntityIds.Add(hit.Id.Value);

                if (p.Slots?.OnHit != null)
                {
                    var hitCtx = BuildProjectilePayloadContext(p, hit.Id);
                    hitCtx.DamageOverride = p.Damage;
                    Executor.Evaluate(this, p.Slots.OnHit, hitCtx);
                }
                else
                {
                    DealDamage(p.Source, hit, p.Damage, damageTags: p.Tags);
                }

                DispatchAfterEvent(new AfterEvent(
                    EventNames.ProjectileHit,
                    p.Source,
                    hit.Id,
                    p.Pos,
                    p.Tags,
                    p.CustomTags,
                    p.Damage,
                    MathF.Atan2(p.Vel.Y, p.Vel.X) * (180f / MathF.PI),
                    payloadDepth: p.PayloadDepth + 1));

                if (!p.Alive)
                {
                    _projectiles.RemoveAt(i);
                    continue;
                }

                if (p.BouncesRemaining > 0 && DynamicsEvaluator.HasTargetBounce(p))
                {
                    p.BouncesRemaining--;
                    p.Vel = new Vec3(-p.Vel.X, -p.Vel.Y + _logicRng.NextRange(-1.8f, 1.8f), p.Vel.Z);
                    p.HeadingRad = MathF.Atan2(p.Vel.Y, p.Vel.X);
                }
                else
                {
                    p.PierceRemaining--;
                    if (p.PierceRemaining <= 0)
                    {
                        if (p.Slots?.OnExpire != null)
                        {
                            Executor.Evaluate(this, p.Slots.OnExpire, BuildProjectilePayloadContext(p, hit.Id));
                        }
                        p.Alive = false;
                        _projectiles.RemoveAt(i);
                    }
                }
            }
        }
    }

    private EffectEvalContext BuildProjectilePayloadContext(ProjectileRecord p, EntityId targetId) => new()
    {
        OwnerId = p.Source,
        SourceId = p.Source,
        TargetEntityId = targetId,
        Team = p.Team,
        Origin = p.Pos,
        DirectionDeg = MathF.Atan2(p.Vel.Y, p.Vel.X) * (180f / MathF.PI),
        PayloadDepth = p.PayloadDepth + 1,
        ScaleMul = 1f,
        SpeedMul = 1f,
        ExtraTags = p.Tags,
    };

    private void EvaluatePassNearPhases(ProjectileRecord p)
    {
        _phaseScratch.Clear();
        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Phases.Count == 0) continue;
            if (p.PassedNearEntityIds != null && p.PassedNearEntityIds.Contains(e.Id.Value)) continue;

            for (int r = 0; r < e.Phases.Count; r++)
            {
                var ph = e.Phases[r];
                if (!string.Equals(ph.Phase, "before_projectile_pass_near", StringComparison.OrdinalIgnoreCase)) continue;
                float radius = ph.When.Radius > 0f ? ph.When.Radius : 0.50f;
                if (Vec3.Distance2DSq(p.Pos, e.Pos) <= radius * radius)
                {
                    _phaseScratch.Add((e, ph));
                }
            }
        }

        if (_phaseScratch.Count == 0) return;

        StableSortPhasesAscending(_phaseScratch);
        var ctx = new MutableActionContext
        {
            SourceId = p.Source,
            ProjectileId = p.Id,
            Team = p.Team,
            Position = p.Pos,
            Damage = p.Damage,
            Scale = p.Scale,
            SpeedMul = 1f,
            VisualId = p.VisualId,
            Tags = p.Tags,
            CustomTags = p.CustomTags,
            Cancelled = false,
        };

        for (int i = 0; i < _phaseScratch.Count; i++)
        {
            var (owner, rule) = _phaseScratch[i];
            if (!MatchesMutableFilter(ctx, rule.When)) continue;
            if (owner != null)
            {
                p.PassedNearEntityIds ??= new HashSet<int>();
                p.PassedNearEntityIds.Add(owner.Id.Value);
            }
            for (int s = 0; s < rule.Steps.Count; s++)
            {
                ctx.ApplyModify(rule.Steps[s]);
                EmitNodeTrace(new NodeTraceEvent(TickIndex, owner?.Id ?? EntityId.None, rule.Steps[s].NodeId, "modify_context", owner?.Pos ?? p.Pos, p.Pos, !ctx.Cancelled, 0, rule.Steps[s].ShortLabel()));
                if (ctx.Cancelled) break;
            }
            if (ctx.Cancelled) break;
        }

        if (ctx.Cancelled) { p.Alive = false; return; }
        p.Damage = ctx.Damage;
        p.Scale = Math.Clamp(ctx.Scale, 0.25f, 4.5f);
        if (MathF.Abs(ctx.SpeedMul - 1f) > 1e-4f)
        {
            p.Vel = new Vec3(p.Vel.X * ctx.SpeedMul, p.Vel.Y * ctx.SpeedMul, p.Vel.Z);
        }
        p.VisualId = ctx.VisualId;
        p.Tags = ctx.Tags;
        p.CustomTags = ctx.CustomTags;
    }

    private void InvokeBeforePhase(string phaseName, ref MutableActionContext ctx)
    {
        _phaseScratch.Clear();

        void CollectEntityPhases(Entity? entity)
        {
            if (entity == null) return;
            for (int r = 0; r < entity.Phases.Count; r++)
            {
                if (string.Equals(entity.Phases[r].Phase, phaseName, StringComparison.OrdinalIgnoreCase))
                {
                    _phaseScratch.Add((entity, entity.Phases[r]));
                }
            }
            for (int b = 0; b < entity.Buffs.Count; b++)
            {
                var rules = entity.Buffs[b].Rules;
                for (int r = 0; r < rules.Count; r++)
                {
                    if (rules[r].PhaseRule is { } pr && string.Equals(pr.Phase, phaseName, StringComparison.OrdinalIgnoreCase))
                    {
                        _phaseScratch.Add((entity, pr));
                    }
                }
            }
        }

        if (string.Equals(phaseName, "before_damage", StringComparison.OrdinalIgnoreCase))
        {
            var src = TryGetEntityIncludingDying(ctx.SourceId);
            var dst = TryGetEntity(ctx.TargetId);
            CollectEntityPhases(src);
            if (dst != null && dst.Id != ctx.SourceId) CollectEntityPhases(dst);
        }
        else
        {
            CollectEntityPhases(TryGetEntityIncludingDying(ctx.SourceId));
        }

        for (int b = 0; b < _worldBuffs.Count; b++)
        {
            var rules = _worldBuffs[b].Rules;
            for (int r = 0; r < rules.Count; r++)
            {
                if (rules[r].PhaseRule is { } pr && string.Equals(pr.Phase, phaseName, StringComparison.OrdinalIgnoreCase))
                {
                    _phaseScratch.Add((null, pr));
                }
            }
        }

        if (_phaseScratch.Count == 0) return;

        // Explicit ascending order: order 10 runs strictly before order 20 (order is data!).
        StableSortPhasesAscending(_phaseScratch);
        for (int i = 0; i < _phaseScratch.Count; i++)
        {
            var (owner, rule) = _phaseScratch[i];
            if (!MatchesMutableFilter(ctx, rule.When)) continue;
            for (int s = 0; s < rule.Steps.Count; s++)
            {
                ctx.ApplyModify(rule.Steps[s]);
                EmitNodeTrace(new NodeTraceEvent(TickIndex, owner?.Id ?? ctx.SourceId, rule.Steps[s].NodeId, "modify_context", ctx.Position, ctx.Position, !ctx.Cancelled, 0, rule.Steps[s].ShortLabel()));
                if (ctx.Cancelled) return;
            }
        }
    }

    private static void StableSortPhasesAscending(List<(Entity? Owner, PhaseRuleSpec Rule)> list)
    {
        for (int i = 1; i < list.Count; i++)
        {
            var key = list[i];
            int j = i - 1;
            while (j >= 0 && list[j].Rule.Order > key.Rule.Order)
            {
                list[j + 1] = list[j];
                j--;
            }
            list[j + 1] = key;
        }
    }

    private bool MatchesMutableFilter(in MutableActionContext ctx, ConditionFilterSpec when)
    {
        if (!string.IsNullOrWhiteSpace(when.HasTag) && !ctx.HasTag(when.HasTag)) return false;
        if (!string.IsNullOrWhiteSpace(when.NotTag))
        {
            foreach (var part in when.NotTag.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (ctx.HasTag(part)) return false;
            }
        }
        if (when.Chance < 1f && !_logicRng.NextChance(when.Chance)) return false;
        return true;
    }

    public void DispatchAfterEvent(in AfterEvent ev)
    {
        // 1. World overlay triggers
        for (int b = 0; b < _worldBuffs.Count; b++)
        {
            var rules = _worldBuffs[b].Rules;
            for (int r = 0; r < rules.Count; r++)
            {
                var trig = rules[r].Trigger;
                if (trig == null || !MatchesTriggerEvent(trig, null, ev)) continue;
                if (!EvaluateTriggerCondition(null, trig.When, ev)) continue;
                var ctx = new EffectEvalContext
                {
                    OwnerId = ev.Source,
                    SourceId = ev.Source,
                    TargetEntityId = ev.Target,
                    Team = TryGetEntityIncludingDying(ev.Source)?.Team ?? Team.Plant,
                    Origin = ev.Position,
                    DirectionDeg = ev.HeadingDeg,
                    PayloadDepth = ev.PayloadDepth,
                    ScaleMul = 1f,
                    SpeedMul = 1f,
                    ExtraTags = ev.Tags,
                };
                Executor.Evaluate(this, trig.Root, ctx);
            }
        }

        // 2. Entity-owned triggers (allow dying target to run its own OnDeath triggers!)
        bool isOnDeath = string.Equals(ev.EventName, EventNames.OnDeath, StringComparison.OrdinalIgnoreCase);
        var snap = _entities.ToArray();
        for (int i = 0; i < snap.Length; i++)
        {
            var e = snap[i];
            bool allowedDyingSelf = isOnDeath && e.Id == ev.Target;
            if ((!e.Alive && !allowedDyingSelf) || !e.HasAxis(LivenessAxes.Trigger)) continue;

            for (int t = 0; t < e.Triggers.Count; t++)
            {
                var trig = e.Triggers[t];
                if (!MatchesTriggerEvent(trig, e, ev)) continue;
                if (!EvaluateTriggerCondition(e, trig.When, ev)) continue;
                var ctx = new EffectEvalContext
                {
                    OwnerId = e.Id,
                    SourceId = e.Id,
                    TargetEntityId = ev.Target == e.Id ? ev.Source : ev.Target,
                    Team = e.Team,
                    Origin = e.Pos,
                    DirectionDeg = e.Team == Team.Plant ? 0f : 180f,
                    PayloadDepth = ev.PayloadDepth,
                    ScaleMul = e.Stats.Get(StatId.ProjectileScale),
                    SpeedMul = 1f,
                    ExtraTags = ev.Tags,
                };
                Executor.Evaluate(this, trig.Root, ctx);
            }

            // Also execute trigger rules attached via entity-scoped Buffs!
            for (int b = 0; b < e.Buffs.Count; b++)
            {
                var rules = e.Buffs[b].Rules;
                for (int r = 0; r < rules.Count; r++)
                {
                    var trig = rules[r].Trigger;
                    if (trig == null || !MatchesTriggerEvent(trig, e, ev)) continue;
                    if (!EvaluateTriggerCondition(e, trig.When, ev)) continue;
                    var ctx = new EffectEvalContext
                    {
                        OwnerId = e.Id,
                        SourceId = e.Id,
                        TargetEntityId = ev.Target == e.Id ? ev.Source : ev.Target,
                        Team = e.Team,
                        Origin = e.Pos,
                        DirectionDeg = e.Team == Team.Plant ? 0f : 180f,
                        PayloadDepth = ev.PayloadDepth,
                        ScaleMul = e.Stats.Get(StatId.ProjectileScale),
                        SpeedMul = 1f,
                        ExtraTags = ev.Tags,
                    };
                    Executor.Evaluate(this, trig.Root, ctx);
                }
            }
        }
    }

    private static bool MatchesTriggerEvent(TriggerSpec trig, Entity? owner, in AfterEvent ev)
    {
        if (string.Equals(trig.On, "on_global_event", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(trig.EventName, ev.EventName, StringComparison.OrdinalIgnoreCase);
        }
        if (!string.Equals(trig.On, ev.EventName, StringComparison.OrdinalIgnoreCase)) return false;
        if (owner == null) return true;
        return ev.Target == owner.Id;
    }

    private bool EvaluateTriggerCondition(Entity? owner, ConditionFilterSpec when, in AfterEvent ev)
    {
        if (when.HasTargetAheadRange > 0f && owner != null)
        {
            if (!HasEnemyAheadInRowBand(owner.Pos, when.HasTargetAheadRange, owner.Team)) return false;
        }
        if (!string.IsNullOrWhiteSpace(when.HasTag) && !ev.HasTag(when.HasTag)) return false;
        if (!string.IsNullOrWhiteSpace(when.NotTag))
        {
            foreach (var part in when.NotTag.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (ev.HasTag(part)) return false;
            }
        }
        if (when.Chance < 1f && !_logicRng.NextChance(when.Chance)) return false;
        return true;
    }

    // ── Continuous 2.5D Spatial Queries ────────────────────────────────

    public Entity? FindNearestHostile(Vec3 origin, Team myTeam, float maxRange, HashSet<int>? excludeIds)
    {
        Entity? best = null;
        float bestD2 = maxRange * maxRange;
        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Team == myTeam || e.Team == Team.Neutral || e.Kind == EntityKind.Mechanism) continue;
            if (!e.HasAxis(LivenessAxes.Targetable) || !e.HasAxis(LivenessAxes.Damageable)) continue;
            if (e.Exposure is ExposureState.Submerged or ExposureState.Underground) continue;
            if (excludeIds != null && excludeIds.Contains(e.Id.Value)) continue;

            float d2 = Vec3.Distance2DSq(origin, e.Pos);
            if (d2 <= bestD2) { bestD2 = d2; best = e; }
        }
        return best;
    }

    public Entity? FindNearestArmoredHostile(Vec3 origin, Team myTeam, float maxRange, string? requiredTag)
    {
        Entity? best = null;
        float bestD2 = maxRange * maxRange;
        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Team == myTeam || e.Team == Team.Neutral || e.ArmorLayers.Count == 0) continue;
            bool hasMatchingLayer = false;
            for (int a = 0; a < e.ArmorLayers.Count; a++)
            {
                var l = e.ArmorLayers[a];
                if (!l.IsDestroyed && (string.IsNullOrWhiteSpace(requiredTag) || TagCodec.Matches(l.Tags, null, requiredTag)))
                {
                    hasMatchingLayer = true; break;
                }
            }
            if (!hasMatchingLayer) continue;
            float d2 = Vec3.Distance2DSq(origin, e.Pos);
            if (d2 <= bestD2) { bestD2 = d2; best = e; }
        }
        return best;
    }

    public Entity? FindNearestConvertible(Vec3 origin, EntityId excludeSelf, float maxRange)
    {
        Entity? best = null;
        float bestD2 = maxRange * maxRange;
        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Id == excludeSelf || e.IsProtectedFromGlitch) continue;
            if (e.Kind is not (EntityKind.Zombie or EntityKind.GridItem or EntityKind.Collectible)) continue;
            float d2 = Vec3.Distance2DSq(origin, e.Pos);
            if (d2 <= bestD2) { bestD2 = d2; best = e; }
        }
        return best;
    }

    public List<Entity> QueryAreaEntities(Vec3 origin, float dirDeg, Team casterTeam, AreaNode area)
    {
        var list = new List<Entity>(8);
        Vec3 forward = Vec3.FromAngleDeg(dirDeg, 1f);
        float cosHalf = MathF.Cos(area.AngleDeg * 0.5f * (MathF.PI / 180f));
        float r2 = area.Radius * area.Radius;

        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.IsProtectedFromGlitch) continue;
            if (e.Kind is not (EntityKind.Zombie or EntityKind.Plant or EntityKind.GridItem)) continue;

            bool teamOk = area.TeamFilter.ToLowerInvariant() switch
            {
                "ally" => e.Team == casterTeam,
                "any" => true,
                _ => e.Team != casterTeam && e.Team != Team.Neutral,
            };
            if (!teamOk) continue;
            if (!e.HasTagName(area.RequiredTag)) continue;

            bool inShape = area.Shape.ToLowerInvariant() switch
            {
                "global" => true,
                "line" => MathF.Abs(e.Pos.Y - origin.Y) <= MathF.Max(0.45f, area.Width * 0.5f),
                "cone" => Vec3.Distance2DSq(origin, e.Pos) <= r2 &&
                          (Vec3.Distance2DSq(origin, e.Pos) <= 1e-4f ||
                           ((e.Pos - origin).Normalized2D().X * forward.X + (e.Pos - origin).Normalized2D().Y * forward.Y) >= cosHalf),
                _ => Vec3.Distance2DSq(origin, e.Pos) <= r2,
            };
            if (inShape) list.Add(e);
        }
        return list;
    }

    public List<Entity> QueryBatchEntities(EntityId excludeSelf, Team casterTeam, string targetMode, string? requiredTag, int maxTargets)
    {
        var list = new List<Entity>(maxTargets);
        for (int i = 0; i < _entities.Count && list.Count < maxTargets; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Id == excludeSelf || e.IsProtectedFromGlitch || e.Kind == EntityKind.Mechanism) continue;
            if (!e.HasTagName(requiredTag)) continue;

            bool match = targetMode.ToLowerInvariant() switch
            {
                "all_enemies" => e.Team != casterTeam && e.Team != Team.Neutral && e.Kind is EntityKind.Zombie or EntityKind.Plant,
                "all_allies" => e.Team == casterTeam && e.Kind is EntityKind.Zombie or EntityKind.Plant,
                "all_collectibles" => e.Kind == EntityKind.Collectible,
                _ => e.Kind is EntityKind.Zombie or EntityKind.Plant or EntityKind.GridItem or EntityKind.Collectible,
            };
            if (match) list.Add(e);
        }
        return list;
    }

    private Entity? FindProjectileHitTarget(ProjectileRecord p)
    {
        float pRadius = 0.24f * MathF.Max(0.7f, p.Scale);
        Entity? best = null;
        float bestD2 = float.MaxValue;

        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Team == p.Team || e.Team == Team.Neutral || e.Kind == EntityKind.Mechanism) continue;
            if (!e.HasAxis(LivenessAxes.Targetable) || !e.HasAxis(LivenessAxes.Damageable)) continue;
            if (e.Exposure is ExposureState.Submerged or ExposureState.Underground) continue;
            if (p.HitEntityIds != null && p.HitEntityIds.Contains(e.Id.Value)) continue;

            float sumR = pRadius + e.RadiusSlots;
            float d2 = Vec3.Distance2DSq(p.Pos, e.Pos);
            if (d2 <= sumR * sumR && d2 < bestD2)
            {
                bestD2 = d2;
                best = e;
            }
        }
        return best;
    }

    private bool HasEnemyAheadInRowBand(Vec3 origin, float rangeSlots, Team myTeam)
    {
        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Team == myTeam || e.Team == Team.Neutral) continue;
            if (!e.HasAxis(LivenessAxes.Targetable)) continue;
            if (e.Exposure is ExposureState.Submerged or ExposureState.Underground) continue;
            if (MathF.Abs(e.Pos.Y - origin.Y) > 0.58f) continue;
            float dx = myTeam == Team.Plant ? (e.Pos.X - origin.X) : (origin.X - e.Pos.X);
            if (dx >= -0.15f && dx <= rangeSlots) return true;
        }
        return false;
    }

    private Entity? FindBlockingTarget(Entity mover, bool movingRight)
    {
        Entity? best = null;
        float bestDist = float.MaxValue;
        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Id == mover.Id || e.Team == mover.Team || e.Team == Team.Neutral) continue;
            if (e.Kind is not (EntityKind.Plant or EntityKind.Zombie)) continue;
            if (!e.HasAxis(LivenessAxes.Damageable)) continue;
            if (MathF.Abs(e.Pos.Y - mover.Pos.Y) > 0.48f) continue;

            float delta = movingRight ? (e.Pos.X - mover.Pos.X) : (mover.Pos.X - e.Pos.X);
            if (delta >= -0.15f && delta <= 0.45f && delta < bestDist)
            {
                bestDist = delta;
                best = e;
            }
        }
        return best;
    }

    private Vec3 ClampStagePos(Vec3 pos) => new(
        Math.Clamp(pos.X, -0.4f, Stage.WidthSlots + 0.6f),
        Math.Clamp(pos.Y, 0.25f, Stage.HeightSlots - 0.25f),
        MathF.Max(0f, pos.Z));

    private void SetVisualState(Entity e, string state)
    {
        if (string.Equals(e.VisualState, state, StringComparison.Ordinal)) return;
        e.VisualState = state;
        EmitPresentation(new PresentationEvent(PresentationEventKind.StateChanged, e.Id, e.Pos, state));
    }

    public ulong ComputeDeterministicHash()
    {
        ulong hash = 14695981039346656037UL;
        void Mix(ulong v) { hash ^= v; hash *= 1099511628211UL; }
        void MixFloat(float v, int digits)
        {
            float norm = MathF.Round(v, digits) + 0.0f;
            Mix((ulong)(uint)BitConverter.SingleToInt32Bits(norm));
        }

        Mix((ulong)TickIndex);
        Mix((ulong)SunBank);
        Mix(HouseBreached ? 1UL : 0UL);
        Mix(_logicRng.State);
        Mix((ulong)_entities.Count);
        Mix((ulong)_projectiles.Count);
        Mix((ulong)_zones.Count);
        Mix((ulong)_scheduledEffects.Count);

        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            Mix((ulong)e.Id.Value);
            Mix((ulong)e.Team);
            Mix((ulong)e.Exposure);
            MixFloat(e.Pos.X, 4);
            MixFloat(e.Pos.Y, 4);
            MixFloat(e.Pos.Z, 4);
            MixFloat(e.CurrentHp, 2);
            Mix((ulong)e.EffectiveTags);
            Mix((ulong)e.PhaseStep);
            for (int a = 0; a < e.ArmorLayers.Count; a++) MixFloat(e.ArmorLayers[a].CurrentHp, 2);
        }

        for (int i = 0; i < _projectiles.Count; i++)
        {
            var p = _projectiles[i];
            Mix((ulong)p.Id.Value);
            MixFloat(p.Pos.X, 4);
            MixFloat(p.Pos.Y, 4);
            MixFloat(p.Pos.Z, 4);
            MixFloat(p.Vel.X, 3);
            MixFloat(p.Vel.Y, 3);
            MixFloat(p.Damage, 2);
            Mix((ulong)p.Tags);
            Mix((ulong)p.PierceRemaining);
            Mix((ulong)p.PayloadDepth);
        }

        for (int i = 0; i < _zones.Count; i++)
        {
            var z = _zones[i];
            Mix((ulong)z.Id.Value);
            MixFloat(z.Center.X, 3);
            MixFloat(z.Center.Y, 3);
            MixFloat(z.Radius, 2);
            Mix((ulong)z.RemainingTicks);
        }

        return hash;
    }
}
