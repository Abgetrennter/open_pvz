// SPDX-License-Identifier: GPL-3.0-or-later
using OpenPvz.Core;
using Xunit;

namespace OpenPvz.Tests;

public sealed class OpenPvzCoreTests
{
    [Fact]
    public void PropertySet_ComposesSpeedBuffsAndDebuffsWithoutClampingAwayHaste()
    {
        var world = new World(rootSeed: 101u);
        ClassicUnitCatalog.RegisterAll(world);

        var zombie = world.SpawnUnit("basic_zombie", lane: 2, x: 4.5f)!;
        float baseSpeed = zombie.Stats.GetBase(StatId.MoveSpeed);
        Assert.InRange(baseSpeed, 0.23f, 0.37f); // de-pvz #1 verified range

        // Speed pad alone -> 1.6x (previously swallowed by v1 minf()!)
        ClassicUnitCatalog.ApplySpeedPad(world, lane: 2, col: 4);
        Assert.Equal(baseSpeed * 1.6f, world.GetEffectiveMoveSpeed(zombie), precision: 4);

        // Ice trail + Speed pad together -> 1.6 * 0.5 = 0.8x
        ClassicUnitCatalog.ApplyIceTrail(world, lane: 2, startCol: 4, endCol: 4);
        Assert.Equal(baseSpeed * 0.8f, world.GetEffectiveMoveSpeed(zombie), precision: 4);
    }

    [Fact]
    public void DolphinRider_MatchesDePvz19Speeds_LeapsFirstPlant_AndSlowsOnLanding()
    {
        var world = new World(rootSeed: 777u);
        ClassicUnitCatalog.RegisterAll(world);

        var wallnut = world.PlacePlant("wallnut", lane: 1, col: 4)!;
        var dolphin = world.SpawnUnit("dolphin_rider", lane: 1, x: 6.2f)!;

        // Approach / Ride phase speed [0.89, 0.91] slots/sec
        float approachSpeed = dolphin.Stats.GetBase(StatId.MoveSpeed);
        Assert.InRange(approachSpeed, 0.89f, 0.91f);
        Assert.Equal(0, dolphin.PhaseStep);

        bool sawAirborneLeap = false;
        for (int t = 0; t < 400; t++)
        {
            world.StepTick();
            if (dolphin.PhaseStep == 1 && dolphin.Exposure == ExposureState.Airborne)
            {
                sawAirborneLeap = true;
            }
            if (dolphin.PhaseStep == 2) break;
        }

        Assert.True(sawAirborneLeap, "Dolphin rider should enter Airborne leap over first plant.");
        Assert.Equal(2, dolphin.PhaseStep);
        Assert.True(dolphin.X < wallnut.X, "Dolphin rider should land behind Wall-nut.");
        Assert.Equal(4000f, wallnut.CurrentHp); // Skipped without biting
        Assert.InRange(dolphin.Stats.GetBase(StatId.MoveSpeed), 0.23f, 0.37f); // Landed speed
    }

    [Fact]
    public void Torchwood_RewritesPeaToFirePeaAndThawsSnowPea_ViaBeforePassCell()
    {
        var world = new World(rootSeed: 55u);
        ClassicUnitCatalog.RegisterAll(world);

        world.PlacePlant("peashooter", lane: 0, col: 1);
        world.PlacePlant("torchwood", lane: 0, col: 3);
        var zombie = world.SpawnUnit("basic_zombie", lane: 0, x: 7.5f)!;

        // Step until first pea crosses torchwood and hits zombie
        float initialHp = zombie.CurrentHp;
        bool sawFirePea = false;
        for (int t = 0; t < 350; t++)
        {
            world.StepTick();
            foreach (var p in world.Projectiles)
            {
                if (p.Kind == ProjectileKind.FirePea) sawFirePea = true;
            }
            if (zombie.CurrentHp < initialHp) break;
        }

        Assert.True(sawFirePea, "Torchwood must convert Pea -> FirePea.");
        Assert.Equal(initialHp - 40f, zombie.CurrentHp, precision: 2); // 20 * 2x = 40 fire damage

        // Verify SnowPea thaws back to normal Pea when crossing Torchwood
        var world2 = new World(rootSeed: 56u);
        ClassicUnitCatalog.RegisterAll(world2);
        world2.PlacePlant("snow_pea", lane: 0, col: 1);
        world2.PlacePlant("torchwood", lane: 0, col: 3);
        var z2 = world2.SpawnUnit("basic_zombie", lane: 0, x: 7.5f)!;

        for (int t = 0; t < 350 && z2.CurrentHp == 270f; t++) world2.StepTick();
        Assert.Equal(250f, z2.CurrentHp, precision: 2); // 20 dmg normal pea
        Assert.False(z2.HasTag(EntityTags.Slowed), "Thawed SnowPea must not apply Slowed.");
    }

    [Fact]
    public void CrossPackOverlays_AndHasteAura_ComposeCleanlyWithoutEditingPeashooter()
    {
        var world = new World(rootSeed: 2026u);
        ClassicUnitCatalog.RegisterAll(world);
        ClassicUnitCatalog.InstallPeaSplitOverlay(world);
        ClassicUnitCatalog.InstallHeavyShotOverlay(world);

        var sun = world.PlacePlant("sunflower", lane: 2, col: 1)!;
        ClassicUnitCatalog.AttachHasteAura(sun, radiusSlots: 1.5f);
        var pea = world.PlacePlant("peashooter", lane: 2, col: 2)!;
        var zombie = world.SpawnUnit("conehead_zombie", lane: 2, x: 5.0f)!;

        // Run 1 tick to let Aura synchronize
        world.StepTick();
        Assert.Equal(0.7f, pea.Stats.Get(StatId.AttackInterval), precision: 3); // 1.4s * 0.5x

        bool sawSplitChildren = false;
        float startX = zombie.X;
        for (int t = 0; t < 200; t++)
        {
            world.StepTick();
            foreach (var p in world.Projectiles)
            {
                if ((p.Tags & EntityTags.SplitChild) != 0) sawSplitChildren = true;
            }
        }

        Assert.True(sawSplitChildren, "PeaSplit overlay must spawn angled split children on hit.");
        Assert.True(zombie.X > startX - 0.5f, "HeavyShot knockback should impede zombie advance.");

        // Removing Sunflower automatically cleans up its Aura buff from Peashooter
        world.RemoveEntity(sun, emitDeathEvent: false);
        Assert.Equal(1.4f, pea.Stats.Get(StatId.AttackInterval), precision: 3);
    }

    [Fact]
    public void LawnMower_ProtectsLaneAndClearsAllHostileZombies()
    {
        var world = new World(rootSeed: 9u);
        ClassicUnitCatalog.RegisterAll(world);
        ClassicUnitCatalog.SpawnAllLawnMowers(world);

        var z1 = world.SpawnUnit("basic_zombie", lane: 3, x: 0.3f)!;
        var z2 = world.SpawnUnit("conehead_zombie", lane: 3, x: 4.0f)!;

        world.StepTicks(250);

        Assert.False(z1.Alive);
        Assert.False(z2.Alive);
        Assert.False(world.HouseBreached);
    }

    [Fact]
    public void Simulation_IsBitExactDeterministicAcrossRuns()
    {
        static ulong RunBattle(uint seed)
        {
            var w = new World(rootSeed: seed);
            ClassicUnitCatalog.RegisterAll(w);
            ClassicUnitCatalog.SpawnAllLawnMowers(w);
            ClassicUnitCatalog.InstallPeaSplitOverlay(w);

            w.PlacePlant("sunflower", 1, 0);
            w.PlacePlant("peashooter", 1, 1);
            w.PlacePlant("torchwood", 1, 3);
            w.PlacePlant("wallnut", 1, 5);
            w.SpawnUnit("dolphin_rider", 1, 8.2f);
            w.SpawnUnit("conehead_zombie", 1, 8.8f);
            w.StepTicks(600);
            return w.ComputeDeterministicHash();
        }

        ulong hash1 = RunBattle(0x1234ABCDu);
        ulong hash2 = RunBattle(0x1234ABCDu);
        ulong hash3 = RunBattle(0x9999ABCDu);

        Assert.Equal(hash1, hash2);
        Assert.NotEqual(hash1, hash3);
    }

    [Fact]
    public void StackedSameSourceBuffs_AndMultiAuraRemoval_NeverCollideOrThrow()
    {
        var world = new World(rootSeed: 321u);
        ClassicUnitCatalog.RegisterAll(world);

        var pea = world.PlacePlant("peashooter", 1, 2)!;
        var b1 = new BuffInstance("stack.dmg", "shared_src", durationTicks: 2, BuffStackPolicy.Stack);
        b1.Modifiers.Add(new PropertyModifier("shared_src", StatId.Damage, ModifierOp.Add, 10f));
        var b2 = new BuffInstance("stack.dmg", "shared_src", durationTicks: 10, BuffStackPolicy.Stack);
        b2.Modifiers.Add(new PropertyModifier("shared_src", StatId.Damage, ModifierOp.Add, 10f));

        pea.AddOrRefreshBuff(b1);
        pea.AddOrRefreshBuff(b2);
        Assert.Equal(40f, pea.Stats.Get(StatId.Damage), precision: 2);

        // Expire b1 only; b2 with same SourceId must remain intact!
        world.StepTicks(2);
        Assert.Equal(30f, pea.Stats.Get(StatId.Damage), precision: 2);

        // Multi-aura source death must safely remove multiple aura buffs without index-out-of-range.
        var sun = world.PlacePlant("sunflower", 1, 1)!;
        ClassicUnitCatalog.AttachHasteAura(sun, radiusSlots: 2.0f);
        sun.Auras.Add(new AuraDef("dmg_aura", 2.0f, (src, srcId) =>
        {
            var b = new BuffInstance("aura.dmg", srcId, -1);
            b.Modifiers.Add(new PropertyModifier(srcId, StatId.Damage, ModifierOp.Add, 5f));
            return b;
        }, targetTeam: Team.Plant, targetKind: EntityKind.Plant));

        world.StepTick();
        Assert.Equal(35f, pea.Stats.Get(StatId.Damage), precision: 2);
        world.RemoveEntity(sun, emitDeathEvent: false);
        Assert.Equal(30f, pea.Stats.Get(StatId.Damage), precision: 2);
    }

    [Fact]
    public void FrozenDolphinPausesMidAirLeap_AndBeforeRulesHonorPriority()
    {
        var world = new World(rootSeed: 654u);
        ClassicUnitCatalog.RegisterAll(world);

        world.PlacePlant("wallnut", 1, 4);
        var dolphin = world.SpawnUnit("dolphin_rider", 1, 5.1f)!;

        // Advance until leap starts
        for (int i = 0; i < 100 && dolphin.PhaseStep != 1; i++) world.StepTick();
        Assert.Equal(1, dolphin.PhaseStep);

        World.ApplyFreezeStatus(dolphin, durationTicks: 50);
        float frozenX = dolphin.X;
        world.StepTicks(20);
        Assert.Equal(frozenX, dolphin.X, precision: 4); // Frozen mid-air must not advance

        // Verify RuleBinding.Priority ordering on BeforeFire (higher priority runs first)
        var order = new List<int>();
        var overlay = new BuffInstance("test.prio", "test:prio", -1);
        overlay.Rules.Add(new RuleBinding("low", priority: 1)
        {
            OnBeforeFire = (World _, Entity? _, ref BeforeFireProjectileEvent _) => order.Add(1),
        });
        overlay.Rules.Add(new RuleBinding("high", priority: 100)
        {
            OnBeforeFire = (World _, Entity? _, ref BeforeFireProjectileEvent _) => order.Add(100),
        });
        world.AddWorldBuff(overlay);

        var pea = world.PlacePlant("peashooter", 0, 1)!;
        world.FireProjectile(pea, ProjectileKind.Pea, 20f, 4.2f);
        Assert.Equal(new[] { 100, 1 }, order);
    }

    [Fact]
    public void PlacePlantFailureRefundsSun_AndSafeConvertChecksLiveColAndSlotAndPresentationDrain()
    {
        var world = new World(rootSeed: 987u);
        ClassicUnitCatalog.RegisterAll(world);
        world.SunBank = 150;

        // Out-of-bounds placement fails and does not spend sun
        Assert.Null(world.PlacePlant("peashooter", lane: 99, col: 1, spendSun: true));
        Assert.Equal(150, world.SunBank);

        // First placement succeeds and spends 100 sun
        Assert.NotNull(world.PlacePlant("peashooter", lane: 0, col: 1, spendSun: true));
        Assert.Equal(50, world.SunBank);

        // Occupied slot fails without spending remaining 50 sun
        Assert.Null(world.PlacePlant("wallnut", lane: 0, col: 1, spendSun: true));
        Assert.Equal(50, world.SunBank);

        // SafeConvertEntity on occupied slot aborts cleanly without deleting target
        var z = world.SpawnUnit("basic_zombie", lane: 0, x: 1.5f)!;
        Assert.Null(world.SafeConvertEntity(z, "wallnut"));
        Assert.True(z.Alive);

        // SafeConvertEntity to sun_drop sets CollectibleValue=25 and finite lifetime
        var sun = world.SafeConvertEntity(z, "sun_drop");
        Assert.NotNull(sun);
        Assert.Equal(25f, sun!.CollectibleValue);
        Assert.True(sun.LifetimeTicksRemaining > 0);

        // Presentation events accumulate across multiple StepTicks until drained
        world.ClearPresentationEvents();
        world.StepTicks(5);
        var drained = new List<PresentationEvent>();
        world.DrainPresentationEvents(drained);
        Assert.Empty(world.PendingPresentationEvents);
    }
}
