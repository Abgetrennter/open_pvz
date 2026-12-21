// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

/// <summary>
/// Slice 0.2 benchmark classic unit &amp; terrain catalog aligned with de-pvz 1051 errata (#1 &amp; #19),
/// plus non-destructive cross-pack overlay demonstrations.
/// All entity-specific state machines live here via UnitDef.CustomTick — zero DefId hardcoding in World.
/// </summary>
public static class ClassicUnitCatalog
{
    public static void RegisterAll(World world)
    {
        world.RegisterStaticDef(new UnitDef(
            defId: "sunflower",
            kind: EntityKind.Plant,
            defaultTeam: Team.Plant,
            baseMaxHp: 300f,
            baseTags: EntityTags.Plant,
            attackInterval: 7.0f, // accelerated studio pace
            sunProduction: 25f,
            sunCost: 50,
            cooldownSeconds: 7.5f,
            visualProfileKey: "sunflower")
        {
            OnSpawnSetup = (_, e) => e.ProducesSun = true,
        });

        world.RegisterStaticDef(new UnitDef(
            defId: "peashooter",
            kind: EntityKind.Plant,
            defaultTeam: Team.Plant,
            baseMaxHp: 300f,
            baseTags: EntityTags.Plant | EntityTags.Pea,
            attackInterval: 1.4f,
            damage: 20f,
            projectileSpeed: 4.2f,
            defaultProjectileKind: ProjectileKind.Pea,
            sunCost: 100,
            cooldownSeconds: 7.5f,
            visualProfileKey: "peashooter")
        {
            OnSpawnSetup = (_, e) => e.AttacksEnemies = true,
        });

        world.RegisterStaticDef(new UnitDef(
            defId: "snow_pea",
            kind: EntityKind.Plant,
            defaultTeam: Team.Plant,
            baseMaxHp: 300f,
            baseTags: EntityTags.Plant | EntityTags.Pea | EntityTags.Ice,
            attackInterval: 1.4f,
            damage: 20f,
            projectileSpeed: 4.2f,
            defaultProjectileKind: ProjectileKind.SnowPea,
            sunCost: 175,
            cooldownSeconds: 7.5f,
            visualProfileKey: "snowpea")
        {
            OnSpawnSetup = (_, e) => e.AttacksEnemies = true,
        });

        world.RegisterStaticDef(new UnitDef(
            defId: "wallnut",
            kind: EntityKind.Plant,
            defaultTeam: Team.Plant,
            baseMaxHp: 4000f,
            baseTags: EntityTags.Plant,
            sunCost: 50,
            cooldownSeconds: 30.0f,
            visualProfileKey: "wallnut"));

        // Torchwood: attaches a GridCell Buff that intercepts BeforeProjectilePassCell.
        world.RegisterStaticDef(new UnitDef(
            defId: "torchwood",
            kind: EntityKind.Plant,
            defaultTeam: Team.Plant,
            baseMaxHp: 300f,
            baseTags: EntityTags.Plant | EntityTags.Fire,
            sunCost: 175,
            cooldownSeconds: 7.5f,
            visualProfileKey: "torchwood")
        {
            OnSpawnSetup = (w, e) =>
            {
                var cell = w.Board.TryGetCell(e.Lane, e.Col);
                if (cell == null) return;
                var igniteBuff = new BuffInstance("cell.torchwood", $"entity:{e.Id.Value}", durationTicks: -1);
                igniteBuff.Rules.Add(new RuleBinding("torchwood.ignite_pea", priority: 10)
                {
                    OnBeforePassCell = (World _, Entity? _, ref BeforeProjectilePassCellEvent ev) =>
                    {
                        if (ev.Kind == ProjectileKind.Pea)
                        {
                            ev.Kind = ProjectileKind.FirePea;
                            ev.Damage *= 2.0f;
                            ev.Scale *= 1.15f;
                            ev.Tags |= EntityTags.Fire;
                        }
                        else if (ev.Kind == ProjectileKind.SnowPea)
                        {
                            ev.Kind = ProjectileKind.Pea;
                            ev.Tags &= ~EntityTags.Ice;
                        }
                    },
                });
                cell.AddOrRefreshBuff(igniteBuff);
            },
        });

        // Basic Zombie: de-pvz 1051 PR #4 erratum #1 -> [0.23, 0.37] slots/sec.
        world.RegisterStaticDef(new UnitDef(
            defId: "basic_zombie",
            kind: EntityKind.Zombie,
            defaultTeam: Team.Zombie,
            baseMaxHp: 270f,
            baseTags: EntityTags.Zombie,
            moveSpeedMin: 0.23f,
            moveSpeedMax: 0.37f,
            biteDps: 100f,
            visualProfileKey: "zombie"));

        // Conehead Zombie: HealthLayers armor layer + main HP.
        world.RegisterStaticDef(new UnitDef(
            defId: "conehead_zombie",
            kind: EntityKind.Zombie,
            defaultTeam: Team.Zombie,
            baseMaxHp: 270f,
            baseTags: EntityTags.Zombie,
            moveSpeedMin: 0.23f,
            moveSpeedMax: 0.37f,
            biteDps: 100f,
            visualProfileKey: "conehead")
        {
            CreateArmorLayers = _ => new List<HealthLayer> { new("cone", 370f) },
        });

        // Dolphin Rider: de-pvz 1051 erratum #19 -> approach/ride [0.89, 0.91], airborne leap over first plant, landed [0.23, 0.37].
        world.RegisterStaticDef(new UnitDef(
            defId: "dolphin_rider",
            kind: EntityKind.Zombie,
            defaultTeam: Team.Zombie,
            baseMaxHp: 500f,
            baseTags: EntityTags.Zombie | EntityTags.Aquatic,
            moveSpeedMin: 0.89f,
            moveSpeedMax: 0.91f,
            biteDps: 100f,
            visualProfileKey: "dolphin_rider")
        {
            CustomTick = TickDolphinRider,
        });

        // Lawn Mower: ProtectedFromGlitch Mechanism sweeping its lane on contact.
        world.RegisterStaticDef(new UnitDef(
            defId: "lawn_mower",
            kind: EntityKind.Mechanism,
            defaultTeam: Team.Plant,
            baseMaxHp: 99999f,
            baseTags: EntityTags.Mechanism | EntityTags.Vehicle | EntityTags.ProtectedFromGlitch,
            moveSpeedMin: 5.5f,
            moveSpeedMax: 5.5f,
            visualProfileKey: "lawn_mower")
        {
            CustomTick = TickLawnMower,
        });

        // GridItem: Grave
        world.RegisterStaticDef(new UnitDef(
            defId: "grave",
            kind: EntityKind.GridItem,
            defaultTeam: Team.Neutral,
            baseMaxHp: 400f,
            slotLayer: GridSlotLayer.Main,
            visualProfileKey: "grave"));

        // Collectible: Sun Drop
        world.RegisterStaticDef(new UnitDef(
            defId: "sun_drop",
            kind: EntityKind.Collectible,
            defaultTeam: Team.Plant,
            baseMaxHp: 1f,
            baseTags: EntityTags.Sun,
            widthSlots: 0.4f,
            visualProfileKey: "sun_drop"));
    }

    private static bool TickDolphinRider(World world, Entity zombie)
    {
        bool movingRight = zombie.Team == Team.Plant;
        float dir = movingRight ? 1f : -1f;

        if (zombie.PhaseStep == 1)
        {
            // Respect LivenessAxes.Move (e.g. frozen mid-air pauses leap cleanly).
            if (!zombie.HasAxis(LivenessAxes.Move)) return true;

            zombie.PhaseTimer -= World.Dt;
            zombie.X += dir * 1.45f * World.Dt;
            zombie.Col = Math.Clamp(world.Board.XToCol(zombie.X), 0, world.Board.Columns - 1);
            float t = Math.Clamp(1f - zombie.PhaseTimer / 0.65f, 0f, 1f);
            zombie.Z = MathF.Sin(t * MathF.PI) * 0.95f;
            if (zombie.PhaseTimer <= 0f)
            {
                zombie.PhaseStep = 2;
                zombie.Z = 0f;
                zombie.Exposure = ExposureState.Ground;
                zombie.Stats.SetBase(StatId.MoveSpeed, world.LogicRng.NextRange(0.23f, 0.37f));
                world.SetVisualState(zombie, "moving");
            }
            return true;
        }

        if (zombie.PhaseStep == 0 && zombie.HasAxis(LivenessAxes.Move))
        {
            var blocker = world.FindBlockingTargetForZombie(zombie, movingRight);
            if (blocker != null)
            {
                zombie.PhaseStep = 1;
                zombie.PhaseTimer = 0.65f;
                zombie.Exposure = ExposureState.Airborne;
                world.SetVisualState(zombie, "leaping");
                world.EmitPresentation(new PresentationEvent(PresentationEventKind.ActionTriggered, zombie.Id, zombie.Lane, zombie.X, zombie.Z, "leap"));
                return true;
            }
        }

        return false; // Fall back to standard zombie movement/biting.
    }

    private static bool TickLawnMower(World world, Entity mech)
    {
        if (mech.PhaseStep == 0)
        {
            for (int i = 0; i < world.Entities.Count; i++)
            {
                var z = world.Entities[i];
                if (!z.Alive || z.Kind != EntityKind.Zombie || z.Team != Team.Zombie) continue;
                if (z.Lane == mech.Lane && z.X <= mech.X + 0.45f)
                {
                    mech.PhaseStep = 1;
                    world.SetVisualState(mech, "moving");
                    world.EmitPresentation(new PresentationEvent(PresentationEventKind.SfxCue, mech.Id, mech.Lane, mech.X, mech.Z, "lawnmower"));
                    break;
                }
            }
            return true;
        }

        mech.X += mech.Stats.Get(StatId.MoveSpeed) * World.Dt;
        var snapshot = world.Entities.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            var z = snapshot[i];
            if (!z.Alive || z.Kind != EntityKind.Zombie || z.Team != Team.Zombie || z.Lane != mech.Lane) continue;
            if (MathF.Abs(z.X - mech.X) <= 0.55f)
            {
                world.RemoveEntity(z, emitDeathEvent: true, killerId: mech.Id);
            }
        }

        if (mech.X > world.Board.Columns + 1.0f)
        {
            world.RemoveEntity(mech, emitDeathEvent: false);
        }
        return true;
    }

    public static void SpawnAllLawnMowers(World world)
    {
        for (int lane = 0; lane < world.Board.Lanes; lane++)
        {
            world.SpawnUnit("lawn_mower", lane, x: -0.25f, emitEvents: false);
        }
    }

    public static void ApplyIceTrail(World world, int lane, int startCol, int endCol, int durationTicks = 3000)
    {
        for (int c = Math.Max(0, startCol); c <= Math.Min(world.Board.Columns - 1, endCol); c++)
        {
            var buff = new BuffInstance("terrain.ice_trail", "terrain:ice_trail", durationTicks)
            {
                ExcludedTargetTags = EntityTags.Vehicle,
            };
            buff.Modifiers.Add(new PropertyModifier("terrain:ice_trail", StatId.MoveSpeed, ModifierOp.Mul, 0.5f));
            world.Board.GetCell(lane, c).AddOrRefreshBuff(buff);
        }
    }

    public static void ApplySpeedPad(World world, int lane, int col, int durationTicks = -1)
    {
        if (!world.Board.InBounds(lane, col)) return;
        var buff = new BuffInstance("terrain.speed_pad", "terrain:speed_pad", durationTicks);
        buff.Modifiers.Add(new PropertyModifier("terrain:speed_pad", StatId.MoveSpeed, ModifierOp.Mul, 1.6f));
        world.Board.GetCell(lane, col).AddOrRefreshBuff(buff);
    }

    public static void InstallPeaSplitOverlay(World world)
    {
        var overlay = new BuffInstance("ext.pea_split", "ext:pea_split", durationTicks: -1);
        overlay.Rules.Add(new RuleBinding("ext.pea_split.on_hit", priority: 0)
        {
            AfterEventName = EventNames.AnyProjectileHit,
            OnAfterEvent = (World w, Entity? _, in AfterEvent ev) =>
            {
                if ((ev.Tags & EntityTags.Pea) == 0 || (ev.Tags & EntityTags.SplitChild) != 0)
                {
                    return false;
                }

                w.SpawnDirectProjectile(ev.Source, Team.Plant, ev.Lane, ev.X, ev.Z, ev.ProjectileKind,
                    vx: 3.6f, vy: 1.5f, damage: ev.Value * 0.6f, scale: 0.8f,
                    tags: ev.Tags | EntityTags.SplitChild);
                w.SpawnDirectProjectile(ev.Source, Team.Plant, ev.Lane, ev.X, ev.Z, ev.ProjectileKind,
                    vx: 3.6f, vy: -1.5f, damage: ev.Value * 0.6f, scale: 0.8f,
                    tags: ev.Tags | EntityTags.SplitChild);
                return true;
            },
        });
        world.AddWorldBuff(overlay);
    }

    public static void InstallHeavyShotOverlay(World world)
    {
        var overlay = new BuffInstance("ext.heavy_shot", "ext:heavy_shot", durationTicks: -1);
        overlay.Rules.Add(new RuleBinding("ext.heavy_shot.before_fire", priority: 5)
        {
            OnBeforeFire = (World _, Entity? _, ref BeforeFireProjectileEvent ev) =>
            {
                if (ev.Team != Team.Plant) return;
                ev.Scale *= 1.35f;
                ev.Damage *= 1.25f;
                ev.ExtraTags |= EntityTags.Knockback;
            },
        });
        world.AddWorldBuff(overlay);
    }

    public static void AttachHasteAura(Entity plant, float radiusSlots = 1.6f)
    {
        plant.Auras.Add(new AuraDef(
            auraId: "haste",
            radiusSlots: radiusSlots,
            targetTeam: Team.Plant,
            targetKind: EntityKind.Plant,
            includeSelf: false,
            createBuff: (src, buffSourceId) =>
            {
                var buff = new BuffInstance($"aura.haste.{src.Id.Value}", buffSourceId, durationTicks: -1);
                buff.Modifiers.Add(new PropertyModifier(buffSourceId, StatId.AttackInterval, ModifierOp.Mul, 0.5f));
                return buff;
            }));
    }
}
