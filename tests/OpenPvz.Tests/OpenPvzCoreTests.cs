// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using OpenPvz.Core;
using Xunit;

namespace OpenPvz.Tests;

public sealed class OpenPvzCoreTests
{
    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "project.godot")) && Directory.Exists(Path.Combine(dir, "packs")))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate OpenPVZ repository root containing packs/.");
    }

    private static (World World, MergedContentCatalog Catalog) CreateLoadedWorld(uint seed = 101u, bool installDefaultOverlays = false)
    {
        var catalog = PackLoader.LoadFromProjectRoot(FindRepoRoot(), includeLocalPrivate: false);
        Assert.Empty(catalog.Diagnostics);
        var world = new World(rootSeed: seed, rows: 5, cols: 9);
        catalog.ApplyToWorld(world, installDefaultOverlays: installDefaultOverlays);
        return (world, catalog);
    }

    [Fact]
    public void PureAssetPacks_LoadDeterministically_AndMergePvz2PackWithoutOverwritingPvz1()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"openpvz_pack_merge_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "packs", "pvz1_core", "actors"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "packs", "pvz1_core", "visuals"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "local_packs", "pvz2_future", "actors"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "local_packs", "pvz2_future", "visuals"));

            File.WriteAllText(Path.Combine(tempRoot, "packs", "pvz1_core", "pack.json"),
                """{ "pack_id": "pvz1_core", "load_order": 10, "publish_policy": "public" }""");
            File.WriteAllText(Path.Combine(tempRoot, "packs", "pvz1_core", "actors", "pea.json"),
                """{ "id": "pvz1:peashooter", "display_name": "豌豆", "kind": "plant", "team": "plant", "visual_id": "visual:pvz1.peashooter" }""");
            File.WriteAllText(Path.Combine(tempRoot, "packs", "pvz1_core", "visuals", "visual_map.json"),
                """{ "entries": { "visual:pvz1.peashooter": { "kind": "placeholder", "color": "#38D146" } } }""");

            File.WriteAllText(Path.Combine(tempRoot, "local_packs", "pvz2_future", "pack.json"),
                """{ "pack_id": "pvz2_future", "load_order": 50, "publish_policy": "local_private" }""");
            File.WriteAllText(Path.Combine(tempRoot, "local_packs", "pvz2_future", "actors", "laser.json"),
                """{ "id": "pvz2:laser_bean", "display_name": "激光豆", "kind": "plant", "team": "plant", "visual_id": "visual:pvz2.laser_bean" }""");
            File.WriteAllText(Path.Combine(tempRoot, "local_packs", "pvz2_future", "visuals", "visual_map.json"),
                """{ "entries": { "visual:pvz2.laser_bean": { "kind": "sprite", "path": "visuals/laser.png" } } }""");

            // Public-only load excludes local_private
            var pubCatalog = PackLoader.LoadFromProjectRoot(tempRoot, includeLocalPrivate: false);
            Assert.True(pubCatalog.Actors.ContainsKey("pvz1:peashooter"));
            Assert.False(pubCatalog.Actors.ContainsKey("pvz2:laser_bean"));

            // Merged load includes BOTH pvz1 and pvz2 cleanly without overwriting pvz1 visuals
            var merged = PackLoader.LoadFromProjectRoot(tempRoot, includeLocalPrivate: true);
            Assert.True(merged.Actors.ContainsKey("pvz1:peashooter"));
            Assert.True(merged.Actors.ContainsKey("pvz2:laser_bean"));
            Assert.True(merged.Visuals.ContainsKey("visual:pvz1.peashooter"));
            Assert.True(merged.Visuals.ContainsKey("visual:pvz2.laser_bean"));
            Assert.Equal("pvz2_future", merged.Visuals["visual:pvz2.laser_bean"].SourcePackId);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ExplicitBeforePhaseOrder_ChangesDamageResult_MulThenAddVsAddThenMul()
    {
        static float MeasureFirstShotDamage(int mulOrder, int addOrder)
        {
            var (world, _) = CreateLoadedWorld(seed: 12u);
            var pea = world.PlaceActorOnGrid("pvz1:peashooter", row: 1, col: 1)!;
            pea.Phases.Add(new PhaseRuleSpec
            {
                Id = "mul2",
                Phase = "before_fire",
                Order = mulOrder,
                Steps = new List<ModifyContextNode> { new() { DamageMul = 2.0f } },
            });
            pea.Phases.Add(new PhaseRuleSpec
            {
                Id = "add5",
                Phase = "before_fire",
                Order = addOrder,
                Steps = new List<ModifyContextNode> { new() { DamageAdd = 5.0f } },
            });

            world.SpawnActorAtPos("pvz1:basic_zombie", world.Stage.CellCenter(1, 7));
            for (int t = 0; t < 200 && world.Projectiles.Count == 0; t++) world.StepTick();
            Assert.NotEmpty(world.Projectiles);
            return world.Projectiles[0].Damage;
        }

        // Base damage = 20: (20 * 2) + 5 = 45 vs (20 + 5) * 2 = 50
        Assert.Equal(45f, MeasureFirstShotDamage(mulOrder: 10, addOrder: 20), precision: 2);
        Assert.Equal(50f, MeasureFirstShotDamage(mulOrder: 20, addOrder: 10), precision: 2);
    }

    [Fact]
    public void StackedAdditiveDynamics_SineHomingBounce_MovesContinuouslyIn25DAndTracesNodes()
    {
        var (world, _) = CreateLoadedWorld(seed: 303u);
        var zombie = world.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(5.5f, 3.6f, 0f))!;

        var sp = new SpawnProjectileNode
        {
            NodeId = "root_sp",
            VisualId = "visual:glitch.orb",
            DamageExpr = "20",
            LifetimeSeconds = 3.0f,
            Dynamics = new List<DynamicsSpec>
            {
                new LinearDynamics { Speed = 4.0f },
                new SineWaveDynamics { Amplitude = 1.4f, Frequency = 8.0f },
                new HomingDynamics { TurnRate = 6.0f, Range = 6.0f },
                new BounceDynamics { MaxBounces = 2, BounceBounds = true, BounceTargets = false },
            },
            Slots = new ProjectileSlotsSpec
            {
                OnTimer = new TimerSlotSpec
                {
                    Delay = 0.25f,
                    Effect = new SpawnZoneNode
                    {
                        NodeId = "timer_zone",
                        ZoneId = "zone.blackhole",
                        Radius = 1.4f,
                        DurationSeconds = 2.0f,
                        PullForce = 2.0f,
                        PullProjectiles = true,
                    },
                },
                OnHit = new DamageNode { NodeId = "hit_dmg", AmountExpr = "25" },
            },
        };

        var ctx = new EffectEvalContext
        {
            OwnerId = EntityId.None,
            SourceId = EntityId.None,
            Team = Team.Plant,
            Origin = new Vec3(1.5f, 1.5f, 0f),
            DirectionDeg = 0f,
            PayloadDepth = 0,
            ScaleMul = 1f,
            SpeedMul = 1f,
        };
        Assert.True(world.Executor.Evaluate(world, sp, ctx));

        bool sawLateralWave = false;
        bool sawTimerZone = false;
        var traces = new List<NodeTraceEvent>();

        for (int t = 0; t < 180; t++)
        {
            world.StepTick();
            world.DrainNodeTraces(traces);
            if (world.Projectiles.Count > 0 && MathF.Abs(world.Projectiles[0].Pos.Y - 1.5f) > 0.25f)
            {
                sawLateralWave = true;
            }
            if (world.Zones.Count > 0) sawTimerZone = true;
        }

        Assert.True(sawLateralWave, "Additive Sine + Homing dynamics must move projectile smoothly across Y.");
        Assert.True(sawTimerZone, "Noita on_timer slot must spawn BlackHole zone mid-flight.");
        Assert.Contains(traces, tr => tr.NodeId == "timer_zone" && tr.Succeeded);
        Assert.True(zombie.CurrentHp < 270f || !zombie.Alive, "Homing projectile should curve toward zombie on different row.");
    }

    [Fact]
    public void BatchSelectConvert_RewritesAllFlyingProjectiles_AndProtectedMowersStayUntouched()
    {
        var (world, _) = CreateLoadedWorld(seed: 404u);
        var mower = world.SpawnActorAtPos("pvz1:lawn_mower", new Vec3(-0.25f, 2.5f, 0f), emitEvents: false)!;

        // Launch 3 normal peas
        var sp = new SpawnProjectileNode { NodeId = "p", VisualId = "visual:pvz1.pea", DamageExpr = "20", Tags = new() { "pea" } };
        for (int i = 0; i < 3; i++)
        {
            world.SpawnProjectileFromNode(sp, new EffectEvalContext { Team = Team.Plant, Origin = new Vec3(2f + i, 2.5f, 0f), ScaleMul = 1f, SpeedMul = 1f }, 20f);
        }
        Assert.Equal(3, world.Projectiles.Count);

        var batchConvert = new BatchSelectNode
        {
            NodeId = "batch_proj",
            Target = "all_projectiles",
            MaxTargets = 10,
            Slots = new BatchSelectSlotsSpec
            {
                ForEach = new ConvertNode { NodeId = "conv_fire", ToPool = "any_projectile" },
            },
        };
        Assert.True(world.Executor.Evaluate(world, batchConvert, new EffectEvalContext { Team = Team.Plant, Origin = new Vec3(1f, 2.5f, 0f) }));

        Assert.All(world.Projectiles, p => Assert.True((p.Tags & EntityTags.Fire) != 0));

        // Attempt to batch-convert all entities -> mower must remain completely protected
        var convertAll = new BatchSelectNode
        {
            NodeId = "batch_ent",
            Target = "all_entities",
            MaxTargets = 10,
            Slots = new BatchSelectSlotsSpec { ForEach = new ConvertNode { ToDefId = "pvz1:basic_zombie" } },
        };
        world.Executor.Evaluate(world, convertAll, new EffectEvalContext { Team = Team.Plant, Origin = new Vec3(0f, 2.5f, 0f) });
        Assert.True(mower.Alive);
        Assert.Equal("pvz1:lawn_mower", mower.DefId);
    }

    [Fact]
    public void ClassicPvz1Pack_DolphinErrata19_TorchwoodOrder_AndZoneSpeedCompositionWorkFromPureJson()
    {
        var (world, _) = CreateLoadedWorld(seed: 777u);

        // 1. Dolphin Rider de-pvz #19 speed & leap from pure JSON LeapOnceBehavior
        var wallnut = world.PlaceActorOnGrid("pvz1:wallnut", row: 1, col: 4)!;
        var dolphin = world.SpawnActorAtPos("pvz1:dolphin_rider", new Vec3(6.2f, 1.5f, 0f))!;
        Assert.InRange(dolphin.Stats.GetBase(StatId.MoveSpeed), 0.89f, 0.91f);

        bool sawAirborne = false;
        for (int t = 0; t < 400; t++)
        {
            world.StepTick();
            if (dolphin.PhaseStep == 1 && dolphin.Exposure == ExposureState.Airborne) sawAirborne = true;
            if (dolphin.PhaseStep == 2) break;
        }
        Assert.True(sawAirborne);
        Assert.True(dolphin.Pos.X < wallnut.Pos.X);
        Assert.Equal(4000f, wallnut.CurrentHp);
        Assert.InRange(dolphin.Stats.GetBase(StatId.MoveSpeed), 0.23f, 0.37f);

        // 2. Ice + Haste Zones compose multiplicatively (0.5 * 1.6 = 0.8) without minf() bug
        var basic = world.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(5.0f, 3.5f, 0f))!;
        float baseSpeed = basic.Stats.GetBase(StatId.MoveSpeed);
        Assert.InRange(baseSpeed, 0.23f, 0.37f);

        world.SpawnZone(new SpawnZoneNode { ZoneId = "haste", Radius = 1.5f, DurationSeconds = 5f, MoveSpeedMul = 1.6f },
            new EffectEvalContext { Origin = new Vec3(5.0f, 3.5f, 0f) });
        Assert.Equal(baseSpeed * 1.6f, world.GetEffectiveMoveSpeed(basic), precision: 4);

        world.SpawnZone(new SpawnZoneNode { ZoneId = "ice", Radius = 1.5f, DurationSeconds = 5f, MoveSpeedMul = 0.5f },
            new EffectEvalContext { Origin = new Vec3(5.0f, 3.5f, 0f) });
        Assert.Equal(baseSpeed * 0.8f, world.GetEffectiveMoveSpeed(basic), precision: 4);

        // 3. Torchwood pure-JSON phases ignite Pea (2x=40) and thaw SnowPea (stays 20, removes ice)
        var (wTorch, _) = CreateLoadedWorld(seed: 55u);
        wTorch.PlaceActorOnGrid("pvz1:peashooter", 0, 1);
        wTorch.PlaceActorOnGrid("pvz1:torchwood", 0, 3);
        var z1 = wTorch.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(7.2f, 0.5f, 0f))!;
        for (int t = 0; t < 350 && z1.CurrentHp == 270f; t++) wTorch.StepTick();
        Assert.Equal(230f, z1.CurrentHp, precision: 2);

        var (wThaw, _) = CreateLoadedWorld(seed: 56u);
        wThaw.PlaceActorOnGrid("pvz1:snow_pea", 0, 1);
        wThaw.PlaceActorOnGrid("pvz1:torchwood", 0, 3);
        var z2 = wThaw.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(7.2f, 0.5f, 0f))!;
        for (int t = 0; t < 350 && z2.CurrentHp == 270f; t++) wThaw.StepTick();
        Assert.Equal(250f, z2.CurrentHp, precision: 2);
        Assert.False(z2.HasTag(EntityTags.Slowed), "Thawed snow pea must NOT slow zombie after losing ice tag.");
    }

    [Fact]
    public void StackedSameSourceBuffs_FrozenDolphinPause_AndOnDeathTriggerAllWork()
    {
        var (world, _) = CreateLoadedWorld(seed: 999u);

        // Stacked same-source buff token isolation
        var pea = world.PlaceActorOnGrid("pvz1:peashooter", 0, 1)!;
        var b1 = new BuffInstance("stack.dmg", "shared", durationTicks: 2, BuffStackPolicy.Stack);
        b1.Modifiers.Add(new PropertyModifier("shared", StatId.Damage, ModifierOp.Add, 10f));
        var b2 = new BuffInstance("stack.dmg", "shared", durationTicks: 10, BuffStackPolicy.Stack);
        b2.Modifiers.Add(new PropertyModifier("shared", StatId.Damage, ModifierOp.Add, 10f));
        pea.AddOrRefreshBuff(b1);
        pea.AddOrRefreshBuff(b2);
        Assert.Equal(40f, pea.Stats.Get(StatId.Damage), precision: 2);
        world.StepTicks(2);
        Assert.Equal(30f, pea.Stats.Get(StatId.Damage), precision: 2);

        // OnDeath trigger executes on the dying actor itself
        pea.Triggers.Add(new TriggerSpec
        {
            Id = "death_sun",
            On = EventNames.OnDeath,
            Root = new SpawnEntityNode { NodeId = "on_death_sun", FromPool = "sun", SunValue = 50f },
        });
        world.DealDamage(EntityId.None, pea, 99999f, bypassArmor: true);
        Assert.False(pea.Alive);
        Assert.Contains(world.Entities, e => e.Kind == EntityKind.Collectible);

        // Frozen dolphin pauses mid-air leap
        world.PlaceActorOnGrid("pvz1:wallnut", 2, 4);
        var dolphin = world.SpawnActorAtPos("pvz1:dolphin_rider", new Vec3(5.1f, 2.5f, 0f))!;
        for (int i = 0; i < 100 && dolphin.PhaseStep != 1; i++) world.StepTick();
        Assert.Equal(1, dolphin.PhaseStep);
        World.ApplyNamedStatus(dolphin, "frozen", durationTicks: 40);
        float frozenX = dolphin.Pos.X;
        world.StepTicks(20);
        Assert.Equal(frozenX, dolphin.Pos.X, precision: 4);
    }

    [Fact]
    public void ReviewRegressions_ExplicitTargetNoSplash_PayloadDepthGuard_CustomSun_OrbitNoNaN_AndMechanismImmunity()
    {
        // 1. B6: Killing explicit target A in on_hit step 0 must NOT splash ApplyStatus onto distant zombie B
        var (w1, _) = CreateLoadedWorld(seed: 801u);
        w1.PlaceActorOnGrid("pvz1:snow_pea", 0, 1);
        var zNear = w1.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(3.2f, 0.5f, 0f))!;
        zNear.CurrentHp = 10f; // Dies immediately from snow pea DamageNode (20)
        var zFar = w1.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(6.0f, 0.5f, 0f))!;
        for (int t = 0; t < 260 && zNear.Alive; t++) w1.StepTick();
        Assert.False(zNear.Alive);
        Assert.False(zFar.HasTag(EntityTags.Slowed), "Distant zombie must not be slowed by killed target's on_hit sequence.");

        // 2. B2: AfterEvent propagates PayloadDepth so MaxPayloadDepth cannot be bypassed via projectile_hit
        var (w2, _) = CreateLoadedWorld(seed: 802u);
        int maxDepth = w2.Executor.MaxPayloadDepth;
        var deepOverlay = new OverlayDef
        {
            Id = "test:infinite_hit_loop",
            Triggers = new List<TriggerSpec>
            {
                new()
                {
                    Id = "re_fire",
                    On = "on_global_event",
                    EventName = EventNames.ProjectileHit,
                    Root = new SpawnProjectileNode { VisualId = "visual:projectile.default", DamageExpr = "5" },
                },
            },
        };
        w2.InstallOverlay(deepOverlay);
        var zHit = w2.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(5.0f, 1.5f, 0f))!;
        w2.DispatchAfterEvent(new AfterEvent(EventNames.ProjectileHit, EntityId.None, zHit.Id, zHit.Pos, EntityTags.Pea, payloadDepth: maxDepth + 1));
        Assert.Empty(w2.Projectiles);
        Assert.True(w2.Executor.SuppressedByDepthCount > 0);

        // 3. B1: Zero-pvz1 custom world with pvz2:sun_drop still resolves collectible sun cleanly
        var wCustom = new World(rootSeed: 803u);
        wCustom.RegisterActorDef(new ActorDef
        {
            Id = "pvz2:sun_drop",
            DisplayName = "PvZ2 Sun",
            KindName = "collectible",
            TeamName = "neutral",
            Tags = new List<string> { "sun" },
        });
        var spawnedSun = wCustom.SpawnCollectibleSun(new Vec3(3f, 2f, 0f), 50f);
        Assert.NotNull(spawnedSun);
        Assert.Equal("pvz2:sun_drop", spawnedSun!.DefId);
        Assert.Equal(50f, spawnedSun.CollectibleValue);

        // 4. W5: OrbitDynamics with zero radius never produces NaN coordinates
        var (wOrbit, _) = CreateLoadedWorld(seed: 804u);
        var orbProj = wOrbit.SpawnProjectileFromNode(new SpawnProjectileNode
        {
            DamageExpr = "10",
            Dynamics = new List<DynamicsSpec> { new OrbitDynamics { Radius = 0f, AngularSpeed = 6f, PullStrength = 8f } },
        }, new EffectEvalContext { Team = Team.Plant, Origin = new Vec3(3f, 2f, 0f), ScaleMul = 1f, SpeedMul = 1f }, 10f)!;
        wOrbit.StepTicks(20);
        Assert.False(float.IsNaN(orbProj.Pos.X) || float.IsNaN(orbProj.Pos.Y));

        // 5. W2 + W4: Protected mechanism immune to MutateActorInPlace & ModifyStatNode; OnDeath preserves owner @stat.damage
        var (wProt, _) = CreateLoadedWorld(seed: 805u);
        var mower = wProt.SpawnActorAtPos("pvz1:lawn_mower", new Vec3(-0.25f, 2.5f, 0f), emitEvents: false)!;
        GlitchTreeGenerator.MutateActorInPlace(mower, 12345u);
        Assert.False(mower.HasTag(EntityTags.Glitched));
        Assert.False(wProt.Executor.Evaluate(wProt, new ModifyStatNode { Stat = "move_speed", Op = "mul", Value = 0.1f },
            new EffectEvalContext { TargetEntityId = mower.Id, OwnerId = mower.Id }));

        var bomber = wProt.PlaceActorOnGrid("pvz1:peashooter", 1, 2)!;
        bomber.Stats.SetBase(StatId.Damage, 77f);
        var victim = wProt.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(3.0f, 1.5f, 0f))!;
        bomber.Triggers.Add(new TriggerSpec
        {
            Id = "last_wish",
            On = EventNames.OnDeath,
            Root = new AreaNode { Shape = "circle", Radius = 2.0f, Slots = new AreaSlotsSpec { ForEach = new DamageNode { AmountExpr = "@stat.damage" } } },
        });
        wProt.DealDamage(EntityId.None, bomber, 99999f, bypassArmor: true);
        Assert.Equal(270f - 77f, victim.CurrentHp, precision: 2);
    }

    [Fact]
    public void EffectTreeNarrator_ProducesPlainChineseSummaryAndCardsWithoutRawPlaceholders()
    {
        var (world, _) = CreateLoadedWorld(seed: 806u);
        var weaver = world.PlaceActorOnGrid("chaos:void_weaver", 3, 1)!;
        var torch = world.PlaceActorOnGrid("pvz1:torchwood", 1, 3)!;

        string weaverSummary = EffectTreeNarrator.SummarizeEntity(world, weaver);
        Assert.Contains("黑洞引力场", weaverSummary);
        Assert.DoesNotContain("展开展开", weaverSummary);
        Assert.Contains("扇形齐射", weaverSummary);
        Assert.DoesNotContain("@stat.damage", weaverSummary);
        Assert.DoesNotContain("on_timer", weaverSummary);

        string torchSummary = EffectTreeNarrator.SummarizeEntity(world, torch);
        Assert.Contains("顺序 #10", torchSummary);
        Assert.Contains("顺序 #20", torchSummary);
        Assert.Contains("火焰豌豆", torchSummary);

        var dmgNarrative = EffectTreeNarrator.DescribeNodeCard(new DamageNode { AmountExpr = "@stat.damage" }, weaver);
        Assert.Contains("18 点", dmgNarrative.Title);
        Assert.DoesNotContain("@stat.damage", dmgNarrative.Title);
        Assert.Equal("命中敌人时", EffectTreeNarrator.DescribeSlotRole("on_hit", null));
        Assert.Equal("飞行 0.42 秒后", EffectTreeNarrator.DescribeSlotRole("on_timer(0.42s)", null));
    }
}
