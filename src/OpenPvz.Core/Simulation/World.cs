// SPDX-License-Identifier: GPL-3.0-or-later
using ProceduralGlitch.Core;

namespace OpenPvz.Core;

/// <summary>
/// Explicit, self-contained 100Hz deterministic PvZ simulation world.
/// Zero entity-DefId hardcoding; unit-specific state machines attach via UnitDef.CustomTick.
/// </summary>
public sealed class World
{
    public const int TicksPerSecond = 100;
    public const float Dt = 0.01f;
    private const int MaxBufferedPresentationEvents = 4096;

    public uint RootSeed { get; }
    public int TickIndex { get; private set; }
    public float SimTime => TickIndex * Dt;
    public int SunBank { get; set; } = 500;
    public bool HouseBreached { get; private set; }

    public int MaxEntities { get; set; } = 300;
    public int MaxProjectiles { get; set; } = 2500;

    public LawnBoard Board { get; }
    public ProceduralRuleDispatcher RuleDispatcher { get; }

    private DeterministicRng _logicRng;
    private int _nextEntityId = 1;

    private readonly Dictionary<string, UnitDef> _staticDefs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UnitDef> _dynamicDefs = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Entity> _entitiesById = new();
    private readonly List<Entity> _entities = new(64);
    private readonly List<ProjectileRecord> _projectiles = new(128);
    private readonly List<BuffInstance> _worldBuffs = new(8);
    private readonly List<PresentationEvent> _pendingPresentationEvents = new(128);
    private readonly List<PropertyModifier> _cellModifierScratch = new(8);
    private readonly List<(Entity? Owner, RuleBinding Rule)> _sortedRuleScratch = new(16);

    public IReadOnlyList<Entity> Entities => _entities;
    public IReadOnlyList<ProjectileRecord> Projectiles => _projectiles;
    public IReadOnlyList<BuffInstance> WorldBuffs => _worldBuffs;
    public IReadOnlyList<PresentationEvent> PendingPresentationEvents => _pendingPresentationEvents;

    public World(
        uint rootSeed = 20261221u,
        int lanes = 5,
        int columns = 9,
        int maxRecursionDepth = 1,
        int maxTriggersPerTick = 32)
    {
        RootSeed = rootSeed;
        _logicRng = DeterministicRng.CreateLogicStream(rootSeed);
        Board = new LawnBoard(lanes, columns);
        RuleDispatcher = new ProceduralRuleDispatcher(maxRecursionDepth, maxTriggersPerTick);
    }

    public ref DeterministicRng LogicRng => ref _logicRng;

    public void RegisterStaticDef(UnitDef def) => _staticDefs[def.DefId] = def;

    public void RegisterDynamicDef(UnitDef def) => _dynamicDefs[def.DefId] = def;

    public void ClearDynamicDefs() => _dynamicDefs.Clear();

    public UnitDef? GetDef(string defId)
    {
        if (_dynamicDefs.TryGetValue(defId, out var dyn)) return dyn;
        return _staticDefs.TryGetValue(defId, out var stat) ? stat : null;
    }

    public IEnumerable<UnitDef> AllDefs()
    {
        var yielded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kv in _dynamicDefs)
        {
            yielded.Add(kv.Key);
            yield return kv.Value;
        }
        foreach (var kv in _staticDefs)
        {
            if (yielded.Add(kv.Key)) yield return kv.Value;
        }
    }

    public void AddWorldBuff(BuffInstance buff)
    {
        if (buff.StackPolicy == BuffStackPolicy.Refresh)
        {
            _worldBuffs.RemoveAll(b => string.Equals(b.BuffId, buff.BuffId, StringComparison.Ordinal));
        }
        _worldBuffs.Add(buff);
    }

    public void RemoveWorldBuffsBySource(string sourceId)
    {
        _worldBuffs.RemoveAll(b => string.Equals(b.SourceId, sourceId, StringComparison.Ordinal));
    }

    public Entity? TryGetEntity(EntityId id) =>
        id.IsValid && _entitiesById.TryGetValue(id.Value, out var e) && e.Alive ? e : null;

    public void EmitPresentation(in PresentationEvent ev)
    {
        if (_pendingPresentationEvents.Count >= MaxBufferedPresentationEvents)
        {
            // Prevent unbounded growth in pure headless loops that never drain visual cues.
            _pendingPresentationEvents.RemoveAt(0);
        }
        _pendingPresentationEvents.Add(ev);
    }

    public void DrainPresentationEvents(List<PresentationEvent> destination)
    {
        if (_pendingPresentationEvents.Count == 0) return;
        destination.AddRange(_pendingPresentationEvents);
        _pendingPresentationEvents.Clear();
    }

    public void ClearPresentationEvents() => _pendingPresentationEvents.Clear();

    public Entity? SpawnUnit(string defId, int lane, float x, int col = -1, Team? teamOverride = null, bool emitEvents = true)
    {
        var def = GetDef(defId);
        if (def == null) return null;

        // Hard entity cap (only fixed lane Mechanisms like LawnMowers are exempt).
        if (_entities.Count >= MaxEntities && def.Kind != EntityKind.Mechanism)
        {
            SunBank += 25;
            return null;
        }

        int resolvedCol = col >= 0 ? col : Board.XToCol(x);
        int clampedLane;

        if (def.Kind is EntityKind.Plant or EntityKind.GridItem)
        {
            // Strict bounds check on original lane/col (never silently clamp out-of-bounds placement).
            if (!Board.InBounds(lane, resolvedCol)) return null;
            clampedLane = lane;
            var cell = Board.GetCell(clampedLane, resolvedCol);
            if (cell.GetOccupant(def.SlotLayer).IsValid) return null;
            x = Board.ColCenterX(resolvedCol);
        }
        else
        {
            clampedLane = Math.Clamp(lane, 0, Board.Lanes - 1);
            resolvedCol = Math.Clamp(resolvedCol, 0, Board.Columns - 1);
        }

        var id = new EntityId(_nextEntityId++);
        var entity = new Entity(id, def, clampedLane, resolvedCol, x, TickIndex);
        if (teamOverride.HasValue)
        {
            entity.Team = teamOverride.Value;
        }

        float sampledSpeed = def.BaseMoveSpeedMin;
        if (def.BaseMoveSpeedMax > def.BaseMoveSpeedMin)
        {
            sampledSpeed = _logicRng.NextRange(def.BaseMoveSpeedMin, def.BaseMoveSpeedMax);
        }
        entity.Stats.SetBase(StatId.MoveSpeed, sampledSpeed);

        _entities.Add(entity);
        _entitiesById[id.Value] = entity;

        if (def.Kind is EntityKind.Plant or EntityKind.GridItem)
        {
            Board.GetCell(clampedLane, resolvedCol).SetOccupant(def.SlotLayer, id);
        }

        def.OnSpawnSetup?.Invoke(this, entity);

        EmitPresentation(new PresentationEvent(
            PresentationEventKind.EntitySpawned,
            id,
            clampedLane,
            entity.X,
            entity.Z,
            entity.VisualProfileKey,
            entity.GlitchSeed));

        if (emitEvents)
        {
            if (entity.Kind == EntityKind.Plant)
            {
                DispatchAfterEvent(new AfterEvent(EventNames.OnPlace, id, id, clampedLane, entity.X, entity.Z, tags: entity.EffectiveTags));
            }
            else if (entity.Kind == EntityKind.Zombie)
            {
                DispatchAfterEvent(new AfterEvent(EventNames.AnyZombieSpawned, id, id, clampedLane, entity.X, entity.Z, tags: entity.EffectiveTags));
            }
        }

        return entity;
    }

    public Entity? PlacePlant(string defId, int lane, int col, bool spendSun = false)
    {
        var def = GetDef(defId);
        if (def == null) return null;
        if (spendSun && SunBank < def.SunCost) return null;

        var placed = SpawnUnit(defId, lane, Board.ColCenterX(col), col);
        if (placed != null && spendSun)
        {
            SunBank -= def.SunCost;
        }
        return placed;
    }

    public Entity? SpawnCollectibleSun(int lane, float x, float sunValue = 25f)
    {
        // Respect MaxEntities strictly: if full (or no sun_drop def), credit SunBank directly.
        if (_entities.Count >= MaxEntities || GetDef("sun_drop") == null)
        {
            SunBank += (int)MathF.Round(sunValue);
            return null;
        }

        var sun = SpawnUnit("sun_drop", lane, x, emitEvents: false);
        if (sun != null)
        {
            sun.CollectibleValue = sunValue;
            sun.Z = 0.25f;
            sun.Vz = 1.6f;
            sun.LifetimeTicksRemaining = 900; // 9 seconds
        }
        return sun;
    }

    public void CollectSun(EntityId id)
    {
        var e = TryGetEntity(id);
        if (e == null || e.Kind != EntityKind.Collectible) return;
        SunBank += (int)MathF.Round(e.CollectibleValue);
        RemoveEntity(e, emitDeathEvent: false);
        EmitPresentation(new PresentationEvent(PresentationEventKind.SfxCue, id, e.Lane, e.X, e.Z, "sun_collect", e.CollectibleValue));
    }

    public bool FireProjectile(
        Entity source,
        ProjectileKind kind,
        float damage,
        float speed,
        int burstCount = 1,
        float scale = 1.0f,
        int pierceCount = 1,
        float spreadYPerShot = 0f,
        EntityTags extraTags = EntityTags.None)
    {
        EntityTags kindTags = GetDefaultTagsForProjectile(kind);
        var ev = new BeforeFireProjectileEvent
        {
            Source = source.Id,
            Team = source.Team,
            Lane = source.Lane,
            X = source.X + (source.Team == Team.Plant ? 0.35f : -0.35f),
            Z = 0.45f,
            Kind = kind,
            Damage = damage,
            Speed = speed,
            Scale = scale,
            BurstCount = Math.Max(1, burstCount),
            PierceCount = Math.Max(1, pierceCount),
            SpreadYPerShot = spreadYPerShot,
            ExtraTags = extraTags | kindTags,
            Cancelled = false,
        };

        InvokeBeforeFire(ref ev);
        if (ev.Cancelled) return false;

        int spawned = 0;
        float dir = ev.Team == Team.Plant ? 1f : -1f;
        for (int i = 0; i < ev.BurstCount; i++)
        {
            if (_projectiles.Count >= MaxProjectiles) break;

            float lateralVelocity = ev.BurstCount > 1
                ? (i - (ev.BurstCount - 1) * 0.5f) * ev.SpreadYPerShot
                : 0f;

            var proj = new ProjectileRecord
            {
                Id = new EntityId(_nextEntityId++),
                Source = ev.Source,
                Team = ev.Team,
                Kind = ev.Kind,
                Tags = ev.ExtraTags,
                Lane = ev.Lane,
                LastCellLane = ev.Lane,
                LastCellCol = Board.XToCol(ev.X),
                X = ev.X - dir * (i * 0.14f),
                YOffsetSlots = 0f,
                Z = ev.Z,
                Vx = dir * ev.Speed,
                Vy = lateralVelocity,
                Vz = ev.Kind == ProjectileKind.Melon ? 2.4f : 0f,
                Gravity = ev.Kind == ProjectileKind.Melon ? -4.8f : 0f,
                Damage = ev.Damage,
                Scale = ev.Scale,
                PierceRemaining = ev.PierceCount,
                RemainingTicks = 600,
                Alive = true,
                GlitchSeed = source.GlitchSeed,
            };
            _projectiles.Add(proj);
            spawned++;
        }

        if (spawned > 0)
        {
            EmitPresentation(new PresentationEvent(PresentationEventKind.ActionTriggered, source.Id, source.Lane, source.X, source.Z, "shoot", spawned));
            EmitPresentation(new PresentationEvent(PresentationEventKind.SfxCue, source.Id, source.Lane, source.X, source.Z, "pea_fire", spawned));
            DispatchAfterEvent(new AfterEvent(EventNames.ProjectileFired, source.Id, EntityId.None, ev.Lane, ev.X, ev.Z, ev.Kind, ev.ExtraTags, spawned));
        }

        return spawned > 0;
    }

    public void SpawnDirectProjectile(
        EntityId sourceId,
        Team team,
        int lane,
        float x,
        float z,
        ProjectileKind kind,
        float vx,
        float vy,
        float damage,
        float scale = 1.0f,
        EntityTags tags = EntityTags.None,
        int pierce = 1)
    {
        if (_projectiles.Count >= MaxProjectiles) return;
        int clampedLane = Math.Clamp(lane, 0, Board.Lanes - 1);
        _projectiles.Add(new ProjectileRecord
        {
            Id = new EntityId(_nextEntityId++),
            Source = sourceId,
            Team = team,
            Kind = kind,
            Tags = tags | GetDefaultTagsForProjectile(kind),
            Lane = clampedLane,
            LastCellLane = clampedLane,
            LastCellCol = Board.XToCol(x),
            X = x,
            Z = z,
            Vx = vx,
            Vy = vy,
            Vz = kind == ProjectileKind.Melon ? 2.2f : 0f,
            Gravity = kind == ProjectileKind.Melon ? -4.5f : 0f,
            Damage = damage,
            Scale = scale,
            PierceRemaining = Math.Max(1, pierce),
            RemainingTicks = 500,
            Alive = true,
        });
    }

    public bool DealDamage(EntityId sourceId, Entity target, float amount, bool bypassArmor = false, EntityTags damageTags = EntityTags.None)
    {
        if (!target.Alive || !target.HasAxis(LivenessAxes.Damageable)) return false;

        var ev = new BeforeDealDamageEvent
        {
            Source = sourceId,
            Target = target.Id,
            Amount = amount,
            BypassArmor = bypassArmor,
            DamageTags = damageTags,
            Cancelled = false,
        };
        InvokeBeforeDamage(ref ev);
        if (ev.Cancelled || ev.Amount <= 0f) return false;

        float remaining = ev.Amount;
        if (!ev.BypassArmor && target.ArmorLayers.Count > 0)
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
                    DispatchAfterEvent(new AfterEvent(EventNames.WhenLayerDestroyed, sourceId, target.Id, target.Lane, target.X, target.Z, value: layer.MaxHp));
                }
            }
        }

        if (remaining > 0f)
        {
            target.CurrentHp -= remaining;
        }

        if ((ev.DamageTags & EntityTags.Knockback) != 0 && target.Kind == EntityKind.Zombie && !target.IsProtectedFromGlitch)
        {
            target.X = MathF.Min(Board.Columns + 0.5f, target.X + 0.35f);
        }

        EmitPresentation(new PresentationEvent(PresentationEventKind.HitFlash, target.Id, target.Lane, target.X, target.Z, "hit", ev.Amount));
        DispatchAfterEvent(new AfterEvent(EventNames.WhenDamaged, sourceId, target.Id, target.Lane, target.X, target.Z, tags: ev.DamageTags, value: ev.Amount));

        if (target.CurrentHp <= 0f && target.Alive)
        {
            RemoveEntity(target, emitDeathEvent: true, killerId: sourceId);
        }

        return true;
    }

    public int Explode(EntityId sourceId, Team attackerTeam, int centerLane, float centerX, float radiusSlots, float damage)
    {
        EmitPresentation(new PresentationEvent(PresentationEventKind.ExplosionVfx, sourceId, centerLane, centerX, 0.2f, "explode", radiusSlots));
        EmitPresentation(new PresentationEvent(PresentationEventKind.SfxCue, sourceId, centerLane, centerX, 0.2f, "explosion", radiusSlots));

        int hits = 0;
        var snapshot = _entities.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            var e = snapshot[i];
            if (!e.Alive || e.IsProtectedFromGlitch) continue;
            if (e.Kind is not (EntityKind.Zombie or EntityKind.Plant or EntityKind.GridItem)) continue;
            if (attackerTeam != Team.Neutral && e.Team == attackerTeam) continue;

            float dx = e.X - centerX;
            float dy = e.Lane - centerLane;
            if (dx * dx + dy * dy <= radiusSlots * radiusSlots)
            {
                if (DealDamage(sourceId, e, damage, bypassArmor: true, damageTags: EntityTags.Explosive))
                {
                    hits++;
                }
            }
        }
        return hits;
    }

    /// <summary>
    /// Safe TMTRAINER convert_entities primitive:
    /// - Resolves current column from live X
    /// - Pre-checks board slot occupancy before removing target (prevents silent evaporation)
    /// - Delegates sun_drop conversions to SpawnCollectibleSun
    /// - Refuses ProtectedFromGlitch entities (e.g. LawnMowers)
    /// </summary>
    public Entity? SafeConvertEntity(Entity target, string newDefId)
    {
        if (!target.Alive || target.IsProtectedFromGlitch) return null;
        var def = GetDef(newDefId);
        if (def == null) return null;

        int lane = Math.Clamp(target.Lane, 0, Board.Lanes - 1);
        float x = target.X;
        int liveCol = Math.Clamp(Board.XToCol(x), 0, Board.Columns - 1);

        if (def.Kind is EntityKind.Plant or EntityKind.GridItem)
        {
            var occupant = Board.GetCell(lane, liveCol).GetOccupant(def.SlotLayer);
            if (occupant.IsValid && occupant != target.Id)
            {
                return null; // Target slot already occupied; abort without deleting target.
            }
        }

        if (string.Equals(newDefId, "sun_drop", StringComparison.Ordinal))
        {
            RemoveEntity(target, emitDeathEvent: false);
            return SpawnCollectibleSun(lane, Math.Clamp(x, 0.3f, Board.Columns - 0.3f), 25f);
        }

        Team? keepTeam = def.Kind == EntityKind.Zombie ? Team.Zombie : def.DefaultTeam;
        RemoveEntity(target, emitDeathEvent: false);
        return SpawnUnit(newDefId, lane, x, liveCol, teamOverride: keepTeam, emitEvents: false);
    }

    public void RemoveEntity(Entity entity, bool emitDeathEvent, EntityId killerId = default)
    {
        if (!entity.Alive) return;
        entity.Alive = false;

        if (entity.Kind is EntityKind.Plant or EntityKind.GridItem)
        {
            Board.ClearEntityFromBoard(entity);
        }

        // Clean up any aura buffs sourced from this entity using safe single-pass prefix removal.
        string auraPrefix = $"aura:{entity.Id.Value}:";
        for (int i = 0; i < _entities.Count; i++)
        {
            var other = _entities[i];
            if (!other.Alive) continue;
            other.RemoveBuffsBySourcePrefix(auraPrefix);
        }

        EmitPresentation(new PresentationEvent(PresentationEventKind.EntityRemoved, entity.Id, entity.Lane, entity.X, entity.Z, entity.DefId));

        if (emitDeathEvent)
        {
            // Dispatch OnDeath while entity is still in _entities (with Alive=false preventing reentrant removal).
            DispatchAfterEvent(new AfterEvent(EventNames.OnDeath, killerId, entity.Id, entity.Lane, entity.X, entity.Z, tags: entity.EffectiveTags));
            DispatchAfterEvent(new AfterEvent(EventNames.AnyEntityDied, killerId, entity.Id, entity.Lane, entity.X, entity.Z, tags: entity.EffectiveTags));
        }

        _entitiesById.Remove(entity.Id.Value);
        _entities.Remove(entity);
    }

    public float GetEffectiveMoveSpeed(Entity entity)
    {
        _cellModifierScratch.Clear();
        var cell = Board.TryGetCell(entity.Lane, Math.Clamp(Board.XToCol(entity.X), 0, Board.Columns - 1));
        if (cell != null)
        {
            for (int i = 0; i < cell.Buffs.Count; i++)
            {
                var b = cell.Buffs[i];
                if (b.ExcludedTargetTags != EntityTags.None && (entity.EffectiveTags & b.ExcludedTargetTags) != 0)
                {
                    continue;
                }
                _cellModifierScratch.AddRange(b.Modifiers);
            }
        }
        return entity.Stats.GetWithExternal(StatId.MoveSpeed, _cellModifierScratch);
    }

    public Entity? FindBlockingTargetForZombie(Entity zombie, bool movingRight)
    {
        Entity? best = null;
        float bestDist = float.MaxValue;

        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Id == zombie.Id || e.Lane != zombie.Lane) continue;
            if (e.Team == zombie.Team || e.Team == Team.Neutral) continue;
            if (e.Kind is not (EntityKind.Plant or EntityKind.Zombie)) continue;
            if (!e.HasAxis(LivenessAxes.Damageable)) continue;

            float delta = movingRight ? (e.X - zombie.X) : (zombie.X - e.X);
            if (delta >= -0.15f && delta <= 0.45f && delta < bestDist)
            {
                bestDist = delta;
                best = e;
            }
        }
        return best;
    }

    public void SetVisualState(Entity e, string state)
    {
        if (string.Equals(e.VisualState, state, StringComparison.Ordinal)) return;
        e.VisualState = state;
        EmitPresentation(new PresentationEvent(PresentationEventKind.StateChanged, e.Id, e.Lane, e.X, e.Z, state));
    }

    public void StepTicks(int count)
    {
        for (int i = 0; i < count; i++)
        {
            StepTick();
        }
    }

    public void StepTick()
    {
        TickIndex++;
        RuleDispatcher.BeginTick();

        TickWorldAndCellBuffs();
        TickAuras();
        TickEntities();
        TickProjectiles();
    }

    private void TickWorldAndCellBuffs()
    {
        for (int i = _worldBuffs.Count - 1; i >= 0; i--)
        {
            var b = _worldBuffs[i];
            if (b.IsPermanent) continue;
            b.RemainingTicks--;
            if (b.RemainingTicks <= 0) _worldBuffs.RemoveAt(i);
        }

        for (int l = 0; l < Board.Lanes; l++)
        {
            for (int c = 0; c < Board.Columns; c++)
            {
                Board.GetCell(l, c).TickBuffs();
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
                        bool alreadyHas = false;
                        for (int b = 0; b < target.Buffs.Count; b++)
                        {
                            if (string.Equals(target.Buffs[b].SourceId, buffSourceId, StringComparison.Ordinal))
                            {
                                alreadyHas = true;
                                break;
                            }
                        }

                        if (!alreadyHas)
                        {
                            var buff = aura.CreateBuff(source, buffSourceId);
                            target.AddOrRefreshBuff(buff);
                        }
                    }
                    else
                    {
                        target.RemoveBuffBySource(buffSourceId);
                    }
                }
            }
        }
    }

    private static bool MatchesAura(Entity source, Entity target, AuraDef aura, float radiusSq)
    {
        if (aura.SameLaneOnly && target.Lane != source.Lane) return false;
        if (aura.TargetTeam.HasValue && target.Team != aura.TargetTeam.Value) return false;
        if (aura.TargetKind.HasValue && target.Kind != aura.TargetKind.Value) return false;
        if (aura.RequiredTags != EntityTags.None && (target.EffectiveTags & aura.RequiredTags) != aura.RequiredTags) return false;
        if (aura.ExcludedTags != EntityTags.None && (target.EffectiveTags & aura.ExcludedTags) != 0) return false;

        float dx = target.X - source.X;
        float dy = target.Lane - source.Lane;
        return dx * dx + dy * dy <= radiusSq;
    }

    private void TickEntities()
    {
        var snapshot = _entities.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            var e = snapshot[i];
            if (!e.Alive) continue;

            e.TickBuffs();

            if (e.LifetimeTicksRemaining > 0)
            {
                e.LifetimeTicksRemaining--;
                if (e.LifetimeTicksRemaining == 0)
                {
                    RemoveEntity(e, emitDeathEvent: false);
                    continue;
                }
            }

            switch (e.Kind)
            {
                case EntityKind.Plant:
                    TickPlant(e);
                    break;
                case EntityKind.Zombie:
                    TickZombie(e);
                    break;
                case EntityKind.Mechanism:
                    e.CustomTick?.Invoke(this, e);
                    break;
                case EntityKind.Collectible:
                    TickCollectible(e);
                    break;
            }
        }
    }

    private void TickPlant(Entity plant)
    {
        if (plant.CustomTick != null && plant.CustomTick(this, plant))
        {
            return;
        }

        if (plant.HasTag(EntityTags.Glitched) && plant.HasAxis(LivenessAxes.Trigger))
        {
            plant.PeriodicGlitchTimer += Dt;
            float interval = MathF.Max(0.4f, plant.Stats.Get(StatId.AttackInterval));
            if (plant.PeriodicGlitchTimer >= interval)
            {
                plant.PeriodicGlitchTimer -= interval;
                DispatchAfterEvent(new AfterEvent(EventNames.Periodically, plant.Id, plant.Id, plant.Lane, plant.X, plant.Z, tags: plant.EffectiveTags));
            }
        }

        if (!plant.HasAxis(LivenessAxes.Attack)) return;

        if (plant.ProducesSun)
        {
            plant.SunTimer += Dt;
            float interval = plant.Stats.Get(StatId.AttackInterval);
            if (plant.SunTimer >= interval)
            {
                plant.SunTimer -= interval;
                SpawnCollectibleSun(plant.Lane, plant.X + _logicRng.NextRange(-0.18f, 0.18f), plant.Stats.Get(StatId.SunProduction));
                EmitPresentation(new PresentationEvent(PresentationEventKind.ActionTriggered, plant.Id, plant.Lane, plant.X, plant.Z, "produce_sun"));
            }
        }

        if (plant.AttacksEnemies)
        {
            plant.ActionTimer += Dt;
            float interval = plant.Stats.Get(StatId.AttackInterval);
            if (plant.ActionTimer >= interval)
            {
                float range = plant.Stats.Get(StatId.DetectionRange);
                if (HasEnemyInLaneForward(plant.Lane, plant.X, range, plant.Team))
                {
                    plant.ActionTimer = 0f;
                    FireProjectile(
                        plant,
                        plant.DefaultProjectileKind,
                        plant.Stats.Get(StatId.Damage),
                        plant.Stats.Get(StatId.ProjectileSpeed),
                        burstCount: (int)MathF.Round(plant.Stats.Get(StatId.BurstCount)),
                        scale: plant.Stats.Get(StatId.ProjectileScale));
                }
            }
        }
    }

    private void TickZombie(Entity zombie)
    {
        if (zombie.CustomTick != null && zombie.CustomTick(this, zombie))
        {
            return;
        }

        bool movingRight = zombie.Team == Team.Plant;
        float dir = movingRight ? 1f : -1f;

        var blocker = FindBlockingTargetForZombie(zombie, movingRight);
        if (blocker != null)
        {
            if (zombie.HasAxis(LivenessAxes.Attack))
            {
                SetVisualState(zombie, "attacking");
                float biteDamage = zombie.Stats.Get(StatId.BiteDps) * Dt;
                DealDamage(zombie.Id, blocker, biteDamage);
            }
            return;
        }

        if (zombie.HasAxis(LivenessAxes.Move))
        {
            SetVisualState(zombie, "moving");
            float speed = GetEffectiveMoveSpeed(zombie);
            zombie.X += dir * speed * Dt;
            zombie.Col = Math.Clamp(Board.XToCol(zombie.X), 0, Board.Columns - 1);

            if (!movingRight && zombie.X < -0.55f)
            {
                HouseBreached = true;
            }
            else if (movingRight && zombie.X > Board.Columns + 1.2f)
            {
                RemoveEntity(zombie, emitDeathEvent: false);
            }
        }
    }

    private void TickCollectible(Entity sun)
    {
        if (sun.Z > 0f || sun.Vz > 0f)
        {
            sun.Z += sun.Vz * Dt;
            sun.Vz -= 5.2f * Dt;
            if (sun.Z <= 0f)
            {
                sun.Z = 0f;
                sun.Vz = 0f;
            }
        }
    }

    private void TickProjectiles()
    {
        for (int i = _projectiles.Count - 1; i >= 0; i--)
        {
            var p = _projectiles[i];
            if (!p.Alive)
            {
                _projectiles.RemoveAt(i);
                continue;
            }

            p.RemainingTicks--;
            p.X += p.Vx * Dt;
            p.YOffsetSlots += p.Vy * Dt;
            if (p.Gravity != 0f || p.Vz != 0f)
            {
                p.Z = MathF.Max(0f, p.Z + p.Vz * Dt);
                p.Vz += p.Gravity * Dt;
            }

            int rawLane = p.Lane + (int)MathF.Round(p.YOffsetSlots);
            if (p.RemainingTicks <= 0 || p.X < -1.0f || p.X > Board.Columns + 1.5f ||
                rawLane < 0 || rawLane >= Board.Lanes)
            {
                p.Alive = false;
                _projectiles.RemoveAt(i);
                continue;
            }

            // Detect crossing into a new board cell (column OR lane for angled split shots).
            int curCol = Board.XToCol(p.X);
            if (curCol != p.LastCellCol || rawLane != p.LastCellLane)
            {
                p.LastCellCol = curCol;
                p.LastCellLane = rawLane;
                if (Board.InBounds(rawLane, curCol))
                {
                    var passEv = new BeforeProjectilePassCellEvent
                    {
                        ProjectileId = p.Id,
                        Lane = rawLane,
                        Col = curCol,
                        Kind = p.Kind,
                        Damage = p.Damage,
                        Scale = p.Scale,
                        Tags = p.Tags,
                        Cancelled = false,
                    };
                    InvokeBeforePassCell(ref passEv);
                    if (passEv.Cancelled)
                    {
                        p.Alive = false;
                        _projectiles.RemoveAt(i);
                        continue;
                    }
                    p.Kind = passEv.Kind;
                    p.Damage = passEv.Damage;
                    p.Scale = passEv.Scale;
                    p.Tags = passEv.Tags;
                }
            }

            Entity? hitTarget = FindProjectileHitTarget(p, rawLane);
            if (hitTarget != null)
            {
                p.HitEntityIds ??= new HashSet<int>();
                p.HitEntityIds.Add(hitTarget.Id.Value);

                DealDamage(p.Source, hitTarget, p.Damage, damageTags: p.Tags);
                if (p.Kind == ProjectileKind.SnowPea && hitTarget.Alive)
                {
                    ApplySlowStatus(hitTarget, durationTicks: 400);
                }

                DispatchAfterEvent(new AfterEvent(
                    EventNames.AnyProjectileHit,
                    p.Source,
                    hitTarget.Id,
                    rawLane,
                    p.X,
                    p.Z,
                    p.Kind,
                    p.Tags,
                    p.Damage));

                p.PierceRemaining--;
                if (p.PierceRemaining <= 0)
                {
                    p.Alive = false;
                    _projectiles.RemoveAt(i);
                }
            }
        }
    }

    public static void ApplySlowStatus(Entity target, int durationTicks = 400)
    {
        int clamped = Math.Max(1, durationTicks);
        var buff = new BuffInstance("status.slowed", "status:slowed", clamped, BuffStackPolicy.Refresh)
        {
            AddedTags = EntityTags.Slowed,
        };
        buff.Modifiers.Add(new PropertyModifier("status:slowed", StatId.MoveSpeed, ModifierOp.Mul, 0.5f));
        target.AddOrRefreshBuff(buff);
    }

    public static void ApplyFreezeStatus(Entity target, int durationTicks = 250)
    {
        int clamped = Math.Max(1, durationTicks);
        var buff = new BuffInstance("status.frozen", "status:frozen", clamped, BuffStackPolicy.Refresh)
        {
            AddedTags = EntityTags.Frozen,
            DisabledAxes = LivenessAxes.Move | LivenessAxes.Attack,
        };
        target.AddOrRefreshBuff(buff);
    }

    private static EntityTags GetDefaultTagsForProjectile(ProjectileKind kind) => kind switch
    {
        ProjectileKind.Pea => EntityTags.Pea,
        ProjectileKind.SnowPea => EntityTags.Pea | EntityTags.Ice,
        ProjectileKind.FirePea => EntityTags.Pea | EntityTags.Fire,
        _ => EntityTags.None,
    };

    private Entity? FindProjectileHitTarget(ProjectileRecord p, int lane)
    {
        float hitRadius = 0.35f * MathF.Max(0.75f, p.Scale);
        Entity? closest = null;
        float bestDist = float.MaxValue;

        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Lane != lane || e.Team == p.Team || e.Team == Team.Neutral) continue;
            if (!e.HasAxis(LivenessAxes.Targetable) || !e.HasAxis(LivenessAxes.Damageable)) continue;
            if (e.Exposure is ExposureState.Submerged or ExposureState.Underground) continue;
            if (p.HitEntityIds != null && p.HitEntityIds.Contains(e.Id.Value)) continue;

            float dist = MathF.Abs(e.X - p.X);
            if (dist <= hitRadius + e.WidthSlots * 0.5f && dist < bestDist)
            {
                bestDist = dist;
                closest = e;
            }
        }
        return closest;
    }

    private bool HasEnemyInLaneForward(int lane, float originX, float rangeSlots, Team shooterTeam)
    {
        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            if (!e.Alive || e.Lane != lane || e.Team == shooterTeam || e.Team == Team.Neutral) continue;
            if (!e.HasAxis(LivenessAxes.Targetable)) continue;
            if (e.Exposure is ExposureState.Submerged or ExposureState.Underground) continue;
            float dx = shooterTeam == Team.Plant ? (e.X - originX) : (originX - e.X);
            if (dx >= -0.1f && dx <= rangeSlots) return true;
        }
        return false;
    }

    private void InvokeBeforeFire(ref BeforeFireProjectileEvent ev)
    {
        _sortedRuleScratch.Clear();
        var source = TryGetEntity(ev.Source);
        if (source != null)
        {
            for (int b = 0; b < source.Buffs.Count; b++)
            {
                var rules = source.Buffs[b].Rules;
                for (int r = 0; r < rules.Count; r++)
                {
                    if (rules[r].OnBeforeFire != null) _sortedRuleScratch.Add((source, rules[r]));
                }
            }
        }
        for (int b = 0; b < _worldBuffs.Count; b++)
        {
            var rules = _worldBuffs[b].Rules;
            for (int r = 0; r < rules.Count; r++)
            {
                if (rules[r].OnBeforeFire != null) _sortedRuleScratch.Add((null, rules[r]));
            }
        }

        StableSortRulesByPriorityDescending(_sortedRuleScratch);
        for (int i = 0; i < _sortedRuleScratch.Count; i++)
        {
            _sortedRuleScratch[i].Rule.OnBeforeFire!.Invoke(this, _sortedRuleScratch[i].Owner, ref ev);
        }
    }

    private void InvokeBeforePassCell(ref BeforeProjectilePassCellEvent ev)
    {
        _sortedRuleScratch.Clear();
        var cell = Board.TryGetCell(ev.Lane, ev.Col);
        if (cell != null)
        {
            for (int b = 0; b < cell.Buffs.Count; b++)
            {
                var rules = cell.Buffs[b].Rules;
                for (int r = 0; r < rules.Count; r++)
                {
                    if (rules[r].OnBeforePassCell != null) _sortedRuleScratch.Add((null, rules[r]));
                }
            }
        }
        for (int b = 0; b < _worldBuffs.Count; b++)
        {
            var rules = _worldBuffs[b].Rules;
            for (int r = 0; r < rules.Count; r++)
            {
                if (rules[r].OnBeforePassCell != null) _sortedRuleScratch.Add((null, rules[r]));
            }
        }

        StableSortRulesByPriorityDescending(_sortedRuleScratch);
        for (int i = 0; i < _sortedRuleScratch.Count; i++)
        {
            _sortedRuleScratch[i].Rule.OnBeforePassCell!.Invoke(this, _sortedRuleScratch[i].Owner, ref ev);
        }
    }

    private void InvokeBeforeDamage(ref BeforeDealDamageEvent ev)
    {
        _sortedRuleScratch.Clear();
        var target = TryGetEntity(ev.Target);
        if (target != null)
        {
            for (int b = 0; b < target.Buffs.Count; b++)
            {
                var rules = target.Buffs[b].Rules;
                for (int r = 0; r < rules.Count; r++)
                {
                    if (rules[r].OnBeforeDamage != null) _sortedRuleScratch.Add((target, rules[r]));
                }
            }
        }
        for (int b = 0; b < _worldBuffs.Count; b++)
        {
            var rules = _worldBuffs[b].Rules;
            for (int r = 0; r < rules.Count; r++)
            {
                if (rules[r].OnBeforeDamage != null) _sortedRuleScratch.Add((null, rules[r]));
            }
        }

        StableSortRulesByPriorityDescending(_sortedRuleScratch);
        for (int i = 0; i < _sortedRuleScratch.Count; i++)
        {
            _sortedRuleScratch[i].Rule.OnBeforeDamage!.Invoke(this, _sortedRuleScratch[i].Owner, ref ev);
        }
    }

    private static void StableSortRulesByPriorityDescending(List<(Entity? Owner, RuleBinding Rule)> list)
    {
        // Insertion sort is deterministic, stable, allocation-free, and O(N) on small rule sets.
        for (int i = 1; i < list.Count; i++)
        {
            var key = list[i];
            int j = i - 1;
            while (j >= 0 && list[j].Rule.Priority < key.Rule.Priority)
            {
                list[j + 1] = list[j];
                j--;
            }
            list[j + 1] = key;
        }
    }

    public void DispatchAfterEvent(in AfterEvent ev)
    {
        // 1. World-level overlay/extension rules.
        for (int b = 0; b < _worldBuffs.Count; b++)
        {
            ExecuteRulesOnBuff(_worldBuffs[b], owner: null, ev);
        }

        // 2. Entity-level rules. Allow the dying entity itself to receive EventNames.OnDeath.
        bool isOnDeath = string.Equals(ev.EventName, EventNames.OnDeath, StringComparison.Ordinal);
        bool anyListener = false;
        for (int i = 0; i < _entities.Count; i++)
        {
            if (_entities[i].Buffs.Count > 0)
            {
                anyListener = true;
                break;
            }
        }
        if (!anyListener) return;

        var snapshot = _entities.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            var entity = snapshot[i];
            bool allowedDeadTarget = isOnDeath && entity.Id == ev.Target;
            if ((!entity.Alive && !allowedDeadTarget) || !entity.HasAxis(LivenessAxes.Trigger)) continue;
            if (entity.Buffs.Count == 0) continue;

            for (int b = 0; b < entity.Buffs.Count; b++)
            {
                ExecuteRulesOnBuff(entity.Buffs[b], entity, ev);
            }
        }
    }

    private void ExecuteRulesOnBuff(BuffInstance buff, Entity? owner, in AfterEvent ev)
    {
        for (int r = 0; r < buff.Rules.Count; r++)
        {
            var binding = buff.Rules[r];
            if (binding.OnAfterEvent != null &&
                string.Equals(binding.AfterEventName, ev.EventName, StringComparison.Ordinal))
            {
                var localEv = ev;
                RuleDispatcher.Dispatch(
                    "hook",
                    SingleHookRuleCache,
                    localEv,
                    ref _logicRng,
                    (_, _) => true,
                    (_, ctx) => binding.OnAfterEvent(this, owner, in ctx));
            }

            if (binding.ProceduralRules != null && binding.ProceduralExecutor != null)
            {
                var localEv = ev;
                RuleDispatcher.Dispatch(
                    localEv.EventName,
                    binding.ProceduralRules,
                    localEv,
                    ref _logicRng,
                    (rule, ctx) => MatchesProceduralScope(rule, owner, ctx),
                    (rule, ctx) => binding.ProceduralExecutor(this, owner, rule, ctx));
            }
        }
    }

    private static bool MatchesProceduralScope(ProceduralRule rule, Entity? owner, in AfterEvent ev)
    {
        if (owner == null) return true;
        return rule.ConditionId switch
        {
            EventNames.OnPlace => ev.Target == owner.Id,
            EventNames.Periodically => ev.Source == owner.Id,
            EventNames.WhenDamaged => ev.Target == owner.Id,
            EventNames.WhenLayerDestroyed => ev.Target == owner.Id,
            EventNames.OnDeath => ev.Target == owner.Id,
            EventNames.AnyZombieSpawned => true,
            EventNames.AnyEntityDied => true,
            EventNames.AnyProjectileHit => true,
            EventNames.ProjectileFired => true,
            _ => true,
        };
    }

    private static readonly ProceduralRule[] SingleHookRuleCache =
    {
        new("hook", 1f, 1f, "hook", 1f, 0, 0f, false),
    };

    /// <summary>
    /// FNV-1a 64-bit state digest for bit-exact determinism assertions across headless &amp; Godot movie capture.
    /// </summary>
    public ulong ComputeDeterministicHash()
    {
        ulong hash = 14695981039346656037UL;
        void Mix(ulong v)
        {
            hash ^= v;
            hash *= 1099511628211UL;
        }
        void MixFloat(float value, int digits)
        {
            float normalized = MathF.Round(value, digits) + 0.0f; // normalize -0.0f -> +0.0f
            Mix((ulong)(uint)BitConverter.SingleToInt32Bits(normalized));
        }

        Mix((ulong)TickIndex);
        Mix((ulong)SunBank);
        Mix(HouseBreached ? 1UL : 0UL);
        Mix(_logicRng.State);
        Mix((ulong)_entities.Count);
        Mix((ulong)_projectiles.Count);

        for (int i = 0; i < _entities.Count; i++)
        {
            var e = _entities[i];
            Mix((ulong)e.Id.Value);
            Mix((ulong)e.Team);
            Mix((ulong)e.Lane);
            Mix((ulong)e.Exposure);
            MixFloat(e.X, 4);
            MixFloat(e.Z, 4);
            MixFloat(e.CurrentHp, 2);
            Mix((ulong)e.EffectiveTags);
            Mix((ulong)e.PhaseStep);
            for (int a = 0; a < e.ArmorLayers.Count; a++)
            {
                MixFloat(e.ArmorLayers[a].CurrentHp, 2);
            }
        }

        for (int i = 0; i < _projectiles.Count; i++)
        {
            var p = _projectiles[i];
            Mix((ulong)p.Id.Value);
            Mix((ulong)p.Kind);
            Mix((ulong)p.Lane);
            MixFloat(p.X, 4);
            MixFloat(p.YOffsetSlots, 4);
            MixFloat(p.Z, 4);
            MixFloat(p.Damage, 2);
        }

        return hash;
    }
}
