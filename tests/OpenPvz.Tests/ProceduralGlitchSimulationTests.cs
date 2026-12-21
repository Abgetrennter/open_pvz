// SPDX-License-Identifier: GPL-3.0-or-later
using OpenPvz.Core;
using ProceduralGlitch.Core;
using Xunit;

namespace OpenPvz.Tests;

public sealed class ProceduralGlitchSimulationTests
{
    [Fact]
    public void OneThousandRandomGlitchSeeds_RunIntenseBattles_WithZeroCrashesAndZeroMowerLoss()
    {
        var policy = ProceduralGlitchAdapter.CreatePvzPolicy(GlitchSafetyTier.Chaos);
        int totalGlitchEvents = 0;
        var drained = new List<PresentationEvent>(64);

        for (uint seed = 50000; seed < 51000; seed++)
        {
            var world = new World(rootSeed: seed, lanes: 5, columns: 9, maxRecursionDepth: 1, maxTriggersPerTick: 24);
            ClassicUnitCatalog.RegisterAll(world);
            ClassicUnitCatalog.SpawnAllLawnMowers(world);

            var cardA = ProceduralGlitchAdapter.RegisterGlitchUnit(world, seed, GlitchSafetyTier.Chaos, policy);
            var cardB = ProceduralGlitchAdapter.RegisterGlitchUnit(world, seed ^ 0x5A5Au, GlitchSafetyTier.Chaos, policy);

            world.PlacePlant(cardA.DefId, lane: 1, col: 2);
            world.PlacePlant(cardB.DefId, lane: 3, col: 2);
            world.PlacePlant("peashooter", lane: 2, col: 1);

            world.SpawnUnit("basic_zombie", lane: 1, x: 6.5f);
            world.SpawnUnit("dolphin_rider", lane: 2, x: 7.5f);
            world.SpawnUnit("conehead_zombie", lane: 3, x: 6.8f);

            for (int t = 0; t < 300; t++)
            {
                world.StepTick();
                drained.Clear();
                world.DrainPresentationEvents(drained);
                for (int i = 0; i < drained.Count; i++)
                {
                    if (drained[i].Kind == PresentationEventKind.GlitchFired)
                    {
                        totalGlitchEvents++;
                    }
                }
            }

            // Every unactivated lawn mower must still be intact and never converted/destroyed by glitch actions.
            int intactMowers = 0;
            foreach (var e in world.Entities)
            {
                if (e.Kind == EntityKind.Mechanism && e.DefId == "lawn_mower")
                {
                    Assert.True(e.IsProtectedFromGlitch);
                    intactMowers++;
                }
            }
            Assert.Equal(5, intactMowers);
            // Strict entity cap: only fixed 5 lane mowers can exceed MaxEntities if spawned separately.
            Assert.True(world.Entities.Count <= world.MaxEntities + world.Board.Lanes);
            Assert.True(world.Projectiles.Count <= world.MaxProjectiles);
        }

        Assert.True(totalGlitchEvents > 1000, $"Expected active glitch rule firings across 1,000 seeds, got {totalGlitchEvents}");
    }

    [Fact]
    public void OnDeathGlitchRule_ActuallyFiresWhenGlitchPlantDies()
    {
        var world = new World(rootSeed: 77u);
        ClassicUnitCatalog.RegisterAll(world);

        var deathOnlyPolicy = new ProceduralGenerationPolicy
        {
            SafetyTier = GlitchSafetyTier.SafeOnly,
            MaxRules = 1,
            Conditions = new[] { new ProceduralConditionDef(EventNames.OnDeath, "死亡", weight: 1f, baseChance: 1f, scoreMultiplier: 1f) },
            Actions = new[] { new ProceduralActionDef("produce_sun", "产阳光", weight: 1f, baseScore: 5f, GlitchSafetyTier.SafeOnly, 1f, 1f) },
        };

        var card = ProceduralGlitchAdapter.RegisterGlitchUnit(world, 42u, GlitchSafetyTier.SafeOnly, deathOnlyPolicy);
        var plant = world.PlacePlant(card.DefId, lane: 2, col: 3)!;
        int beforeEntities = world.Entities.Count;

        world.DealDamage(EntityId.None, plant, 99999f, bypassArmor: true);

        Assert.False(plant.Alive);
        Assert.Contains(world.Entities, e => e.Kind == EntityKind.Collectible);
        Assert.Contains(world.PendingPresentationEvents, ev => ev.Kind == PresentationEventKind.GlitchFired && ev.Tag == "produce_sun");
        Assert.True(world.Entities.Count >= beforeEntities); // Plant died (-1), sun spawned (+1)
    }

    [Fact]
    public void EntityCap_CreditsSunBankInsteadOfBypassingMaxEntitiesWithCollectibles()
    {
        var world = new World(rootSeed: 88u) { MaxEntities = 3 };
        ClassicUnitCatalog.RegisterAll(world);

        world.PlacePlant("wallnut", 0, 0);
        world.PlacePlant("wallnut", 0, 1);
        world.PlacePlant("wallnut", 0, 2);
        Assert.Equal(3, world.Entities.Count);

        int sunBefore = world.SunBank;
        Assert.Null(world.SpawnCollectibleSun(0, 1.0f, 25f));
        Assert.Equal(3, world.Entities.Count);
        Assert.Equal(sunBefore + 25, world.SunBank);
    }

    [Fact]
    public void ProtectedFromGlitch_BlocksSafeConvertEntityAndExplodeOnLawnMower()
    {
        var world = new World(rootSeed: 31415u);
        ClassicUnitCatalog.RegisterAll(world);
        ClassicUnitCatalog.SpawnAllLawnMowers(world);

        Entity mower = world.Entities.First(e => e.DefId == "lawn_mower");
        Assert.Null(world.SafeConvertEntity(mower, "basic_zombie"));
        Assert.True(mower.Alive);

        world.Explode(EntityId.None, Team.Zombie, mower.Lane, mower.X, radiusSlots: 3.0f, damage: 999999f);
        Assert.True(mower.Alive);
    }

    [Fact]
    public void GlitchSeedBattle_IsBitExactDeterministic()
    {
        static ulong RunGlitchMatch(uint seed)
        {
            var w = new World(rootSeed: seed);
            ClassicUnitCatalog.RegisterAll(w);
            ClassicUnitCatalog.SpawnAllLawnMowers(w);
            ClassicUnitCatalog.InstallPeaSplitOverlay(w);

            var c1 = ProceduralGlitchAdapter.RegisterGlitchUnit(w, 0xBAD0F00Du);
            var c2 = ProceduralGlitchAdapter.RegisterGlitchUnit(w, 0xCAFEBABEu);
            w.PlacePlant(c1.DefId, 1, 2);
            w.PlacePlant(c2.DefId, 2, 2);
            w.PlacePlant("torchwood", 1, 4);
            w.SpawnUnit("basic_zombie", 1, 7.5f);
            w.SpawnUnit("dolphin_rider", 2, 8.0f);
            w.StepTicks(500);
            return w.ComputeDeterministicHash();
        }

        Assert.Equal(RunGlitchMatch(2026u), RunGlitchMatch(2026u));
    }
}
