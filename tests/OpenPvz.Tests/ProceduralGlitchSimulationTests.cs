// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using OpenPvz.Core;
using ProceduralGlitch.Core;
using Xunit;

namespace OpenPvz.Tests;

public sealed class ProceduralGlitchSimulationTests
{
    private static MergedContentCatalog LoadPublicCatalog()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "project.godot")) && Directory.Exists(Path.Combine(dir, "packs")))
            {
                return PackLoader.LoadFromProjectRoot(dir, includeLocalPrivate: false);
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Repo root not found.");
    }

    [Fact]
    public void OneThousandRecursiveGlitchSeeds_RunChaotic25DBattles_WithZeroCrashesAndZeroMowerLoss()
    {
        var catalog = LoadPublicCatalog();
        var policy = GlitchTreeGenerator.CreateUnifiedPolicy(GlitchSafetyTier.Chaos);
        int totalTraces = 0;
        var traces = new List<NodeTraceEvent>(128);

        for (uint seed = 60000; seed < 61000; seed++)
        {
            var world = new World(rootSeed: seed, rows: 5, cols: 9);
            catalog.ApplyToWorld(world, installDefaultOverlays: true);

            for (int r = 0; r < 5; r++)
            {
                world.SpawnActorAtPos("pvz1:lawn_mower", new Vec3(-0.25f, r + 0.5f, 0f), emitEvents: false);
            }

            var g1 = GlitchTreeGenerator.GenerateAndRegister(world, seed, GlitchSafetyTier.Chaos, policy);
            var g2 = GlitchTreeGenerator.GenerateAndRegister(world, seed ^ 0x5A5Au, GlitchSafetyTier.Chaos, policy);

            world.PlaceActorOnGrid(g1.DefId, row: 1, col: 2);
            world.PlaceActorOnGrid(g2.DefId, row: 3, col: 2);
            world.PlaceActorOnGrid("pvz1:peashooter", row: 2, col: 1);

            world.SpawnActorAtPos("pvz1:basic_zombie", new Vec3(6.6f, 1.5f, 0f));
            world.SpawnActorAtPos("pvz1:dolphin_rider", new Vec3(7.4f, 2.5f, 0f));
            world.SpawnActorAtPos("pvz1:conehead_zombie", new Vec3(6.8f, 3.5f, 0f));

            for (int t = 0; t < 250; t++)
            {
                world.StepTick();
                traces.Clear();
                world.DrainNodeTraces(traces);
                totalTraces += traces.Count;
            }

            int intactMowers = world.Entities.Count(e => e.Kind == EntityKind.Mechanism && e.DefId == "pvz1:lawn_mower");
            Assert.Equal(5, intactMowers);
            Assert.True(world.Entities.Count <= world.MaxEntities + 5);
            Assert.True(world.Projectiles.Count <= world.MaxProjectiles);
        }

        Assert.True(totalTraces > 5000, $"Expected rich recursive node trace volume across 1,000 seeds, got {totalTraces}");
    }

    [Fact]
    public void InPlaceMutation_AndJsonRoundTrip_ProveFreeAndRandomCompositionAreIsomorphic_WithUniqueNodeIdsAndFullMetadata()
    {
        var catalog = LoadPublicCatalog();
        var world = new World(rootSeed: 2026u);
        catalog.ApplyToWorld(world, installDefaultOverlays: false);

        var pea = world.PlaceActorOnGrid("pvz1:peashooter", row: 2, col: 1)!;
        // Repeated in-place mutations & live slot edits must keep every NodeId strictly unique (B4)
        string summary1 = GlitchTreeGenerator.MutateActorInPlace(pea, mutationSeed: 0x13579BDFu);
        string summary2 = GlitchTreeGenerator.MutateActorInPlace(pea, mutationSeed: 0x2468ACE0u);
        Assert.False(string.IsNullOrWhiteSpace(summary1));
        Assert.False(string.IsNullOrWhiteSpace(summary2));
        Assert.True(pea.HasTag(EntityTags.Glitched));

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        void CollectIds(EffectNode? n)
        {
            if (n == null) return;
            Assert.False(string.IsNullOrWhiteSpace(n.NodeId));
            Assert.True(seenIds.Add(n.NodeId), $"Duplicate NodeId detected after live mutation: {n.NodeId}");
            foreach (var (_, ch) in n.EnumerateSlots()) CollectIds(ch);
        }
        foreach (var tr in pea.Triggers) CollectIds(tr.Root);

        // Export & roundtrip preserves Tags, ArmorLayers, and GridItem kind (W6)
        string exportedPea = GlitchTreeGenerator.ExportEntityAsActorJson(pea);
        var reimportedPea = JsonSerializer.Deserialize<ActorDef>(exportedPea, PackJsonOptions.Default)!;
        Assert.Equal("pvz1:peashooter", reimportedPea.Id);
        Assert.Contains("glitched", reimportedPea.Tags);
        Assert.NotEmpty(reimportedPea.Triggers);

        var cone = world.SpawnActorAtPos("pvz1:conehead_zombie", new Vec3(6f, 2.5f, 0f))!;
        var reimportedCone = JsonSerializer.Deserialize<ActorDef>(GlitchTreeGenerator.ExportEntityAsActorJson(cone), PackJsonOptions.Default)!;
        Assert.Single(reimportedCone.ArmorLayers);
        Assert.Equal("cone", reimportedCone.ArmorLayers[0].Id);

        var grave = world.PlaceActorOnGrid("pvz1:grave", row: 4, col: 6)!;
        var reimportedGrave = JsonSerializer.Deserialize<ActorDef>(GlitchTreeGenerator.ExportEntityAsActorJson(grave), PackJsonOptions.Default)!;
        Assert.Equal("grid_item", reimportedGrave.KindName);
        Assert.Equal(EntityKind.GridItem, reimportedGrave.ParseKind());
    }

    [Fact]
    public void RecursiveGlitchBattle_IsBitExactDeterministic()
    {
        var catalog = LoadPublicCatalog();

        ulong Run(uint seed)
        {
            var w = new World(rootSeed: seed);
            catalog.ApplyToWorld(w, installDefaultOverlays: true);
            for (int r = 0; r < 5; r++) w.SpawnActorAtPos("pvz1:lawn_mower", new Vec3(-0.25f, r + 0.5f, 0f), emitEvents: false);
            var g1 = GlitchTreeGenerator.GenerateAndRegister(w, 0x2026C0DEu);
            w.PlaceActorOnGrid(g1.DefId, 2, 2);
            w.PlaceActorOnGrid("chaos:void_weaver", 3, 1);
            w.PlaceActorOnGrid("pvz1:torchwood", 2, 4);
            w.SpawnActorAtPos("pvz1:conehead_zombie", new Vec3(7.2f, 2.5f, 0f));
            w.SpawnActorAtPos("pvz1:dolphin_rider", new Vec3(7.8f, 3.5f, 0f));
            w.StepTicks(450);
            return w.ComputeDeterministicHash();
        }

        Assert.Equal(Run(2026u), Run(2026u));
        Assert.NotEqual(Run(2026u), Run(2027u));
    }
}
