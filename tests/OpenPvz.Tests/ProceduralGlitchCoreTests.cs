// SPDX-License-Identifier: MIT
using System.Text;
using ProceduralGlitch.Core;
using Xunit;

namespace OpenPvz.Tests;

public sealed class ProceduralGlitchCoreTests
{
    private static ProceduralGenerationPolicy CreateDefaultTestPolicy() => new()
    {
        SafetyTier = GlitchSafetyTier.Standard,
        MaxRules = 6,
        ChaosBypassMod = 20,
        InheritableRefs = new[] { "peashooter", "wallnut", "sunflower", "torchwood" },
        Conditions = new[]
        {
            new ProceduralConditionDef("on_place", "种下", weight: 1.5f, baseChance: 1.0f, scoreMultiplier: 1.0f),
            new ProceduralConditionDef("periodically", "周期", weight: 2.0f, baseChance: 1.0f, scoreMultiplier: 2.2f),
            new ProceduralConditionDef("when_damaged", "受伤", weight: 1.5f, baseChance: 0.35f, scoreMultiplier: 1.6f),
            new ProceduralConditionDef("on_death", "死亡", weight: 1.5f, baseChance: 1.0f, scoreMultiplier: 0.9f),
            new ProceduralConditionDef("any_zombie_spawned", "僵尸出生", weight: 1.0f, baseChance: 0.15f, scoreMultiplier: 4.5f),
            new ProceduralConditionDef("any_projectile_hit", "弹幕命中", weight: 0.8f, baseChance: 0.05f, scoreMultiplier: 8.0f),
        },
        Actions = new[]
        {
            new ProceduralActionDef("spawn_projectile", "发射弹幕", weight: 3.0f, baseScore: 8f, minMagnitude: 1f, maxMagnitude: 3f, hints: new[] { "攻击" }),
            new ProceduralActionDef("explode", "爆炸", weight: 1.2f, baseScore: 24f, minMagnitude: 0.8f, maxMagnitude: 1.8f, hints: new[] { "爆炸" }),
            new ProceduralActionDef("produce_sun", "产阳光", weight: 2.0f, baseScore: 10f, minMagnitude: 1f, maxMagnitude: 2.5f, hints: new[] { "经济" }),
            new ProceduralActionDef("apply_status", "施加状态", weight: 2.0f, baseScore: 9f, minMagnitude: 0.5f, maxMagnitude: 2f, hints: new[] { "控制" }),
            new ProceduralActionDef("spawn_entity", "召唤单位", weight: 1.0f, baseScore: 22f, minMagnitude: 1f, maxMagnitude: 2f, hints: new[] { "召唤" }),
            new ProceduralActionDef("convert_entities", "转换实体", weight: 0.7f, baseScore: 28f, minMagnitude: 1f, maxMagnitude: 2f, hints: new[] { "转换" }),
        },
        Stats = new[]
        {
            new ProceduralStatDef("max_hp_mul", -0.35f, 0.75f),
            new ProceduralStatDef("attack_speed_mul", -0.25f, 0.80f),
            new ProceduralStatDef("damage_mul", -0.25f, 0.90f),
        },
        SfxPool = new[] { "splat", "pop", "chime", "boing" },
    };

    [Fact]
    public void SingleSeed_IsBitDeterministic_AndSplitsLogicFromVisual()
    {
        var policyA = CreateDefaultTestPolicy();
        var policyB = CreateDefaultTestPolicy();
        policyB.NameFragments = new[] { "DIFF_LANG_A", "DIFF_LANG_B" };
        policyB.SliceGridSize = 4;
        policyB.SourceAssetPoolSize = 12;

        for (uint seed = 1; seed <= 500; seed++)
        {
            var specA = ProceduralGlitchGenerator.GenerateLogicSpec(seed, "card", policyA);
            var specB = ProceduralGlitchGenerator.GenerateLogicSpec(seed, "card", policyB);

            Assert.Equal(specA.Cost, specB.Cost);
            Assert.Equal(specA.CooldownSeconds, specB.CooldownSeconds);
            Assert.Equal(specA.InheritedRef, specB.InheritedRef);
            Assert.Equal(specA.TotalScore, specB.TotalScore);
            Assert.Equal(specA.Rules.Count, specB.Rules.Count);
            for (int i = 0; i < specA.Rules.Count; i++)
            {
                Assert.Equal(specA.Rules[i].ConditionId, specB.Rules[i].ConditionId);
                Assert.Equal(specA.Rules[i].ActionId, specB.Rules[i].ActionId);
                Assert.Equal(specA.Rules[i].Magnitude, specB.Rules[i].Magnitude);
                Assert.Equal(specA.Rules[i].VariantRoll, specB.Rules[i].VariantRoll);
            }
        }
    }

    [Fact]
    public void TenThousandSeeds_RespectBudget_ProduceChainsAndChaosBypass_AndValidUtf8()
    {
        var policy = CreateDefaultTestPolicy();
        int totalRules = 0;
        int chainRules = 0;
        int chaosSpecs = 0;
        var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        for (uint seed = 1000; seed < 11000; seed++)
        {
            var spec = ProceduralGlitchGenerator.GenerateLogicSpec(seed, "card", policy);
            Assert.InRange(spec.Rules.Count, 1, policy.MaxRules);
            Assert.False(spec.Rules[0].IsChain);

            totalRules += spec.Rules.Count;
            if (spec.HasChaosBypass) chaosSpecs++;
            foreach (var r in spec.Rules)
            {
                if (r.IsChain) chainRules++;
            }

            // Verify presentation only on a 1,000-seed sample for speed while still validating UTF-8 & 8x8 recipe.
            if (seed < 2000)
            {
                var pres = ProceduralGlitchGenerator.GeneratePresentationSpec(spec, policy);
                Assert.Equal(64, pres.TileRecipe.Count);
                Assert.False(string.IsNullOrWhiteSpace(pres.GlitchedName));
                byte[] encoded = utf8Strict.GetBytes(pres.GlitchedName + pres.GlitchedDesc);
                Assert.True(encoded.Length > 0);
            }
        }

        double avgRules = totalRules / 10000.0;
        Assert.InRange(avgRules, 2.0, 6.0);
        Assert.True(chainRules > 5000, $"Expected meaningful CHAIN rule volume (~75% of follow-up rules), got {chainRules}");
        // Chaos bypass ticket is 1/20 (5%) per spec, so on 10k seeds it should sit cleanly around ~3%..6%.
        Assert.InRange(chaosSpecs, 250, 650);
    }

    [Fact]
    public void Dispatcher_EnforcesReentrancyGuard_PerTickQuota_AndChainShortCircuit()
    {
        var dispatcher = new ProceduralRuleDispatcher(maxRecursionDepth: 1, maxTriggersPerTick: 4);
        var rng = DeterministicRng.CreateLogicStream(42u);

        var rules = new[]
        {
            new ProceduralRule("on_hit", 1f, 1f, "step1", 1f, 0, 5f, false),
            new ProceduralRule(ProceduralRule.ChainConditionId, 1f, 1f, "step2_fail", 1f, 0, 5f, false),
            new ProceduralRule(ProceduralRule.ChainConditionId, 1f, 1f, "step3_blocked", 1f, 0, 5f, false),
        };

        var executed = new List<string>();
        int nestedFired = -1;

        dispatcher.BeginTick();
        int count = dispatcher.Dispatch(
            "on_hit",
            rules,
            context: 0,
            ref rng,
            (_, _) => true,
            (rule, _) =>
            {
                executed.Add(rule.ActionId);
                if (rule.ActionId == "step1")
                {
                    // Reentrant dispatch must be suppressed when maxRecursionDepth == 1.
                    var nestedRng = DeterministicRng.CreateLogicStream(99u);
                    nestedFired = dispatcher.Dispatch("on_hit", rules, 0, ref nestedRng, (_, _) => true, (_, _) => true);
                    return true;
                }
                if (rule.ActionId == "step2_fail")
                {
                    return false; // Must break CHAIN before step3_blocked.
                }
                return true;
            });

        Assert.Equal(1, count);
        Assert.Equal(0, nestedFired);
        Assert.Equal(1, dispatcher.SuppressedByDepthCount);
        Assert.Equal(new[] { "step1", "step2_fail" }, executed);

        // Now verify per-tick breadth quota stops execution at 4 total triggers.
        var simpleRule = new[] { new ProceduralRule("tick", 1f, 1f, "ping", 1f, 0, 1f, false) };
        int extraFired = 0;
        for (int i = 0; i < 10; i++)
        {
            extraFired += dispatcher.Dispatch("tick", simpleRule, 0, ref rng, (_, _) => true, (_, _) => true);
        }

        Assert.Equal(3, extraFired); // 1 from earlier + 3 = quota 4
        Assert.True(dispatcher.SuppressedByQuotaCount > 0);
    }

    [Fact]
    public void Dispatcher_NeverFiresLeadingChainRule_AndSafetyTierFailsClosed()
    {
        var dispatcher = new ProceduralRuleDispatcher(maxRecursionDepth: 1, maxTriggersPerTick: 10);
        var rng = DeterministicRng.CreateLogicStream(7u);
        var badLeadingChain = new[]
        {
            new ProceduralRule(ProceduralRule.ChainConditionId, 1f, 1f, "should_not_fire", 1f, 0, 1f, false),
        };

        dispatcher.BeginTick();
        int fired = dispatcher.Dispatch("any_event", badLeadingChain, 0, ref rng, (_, _) => true, (_, _) => true);
        Assert.Equal(0, fired);

        var chaosOnlyPolicy = new ProceduralGenerationPolicy
        {
            SafetyTier = GlitchSafetyTier.SafeOnly,
            Conditions = new[] { new ProceduralConditionDef("on_place", "Place") },
            Actions = new[] { new ProceduralActionDef("consume_self", "Sacrifice", 1f, 10f, GlitchSafetyTier.Chaos) },
        };
        Assert.Throws<ArgumentException>(() => ProceduralGlitchGenerator.GenerateLogicSpec(123u, "card", chaosOnlyPolicy));
    }

    [Fact]
    public void TransparencyModes_FormatBlindHintedAndAnalyzedDistinctly()
    {
        var policy = CreateDefaultTestPolicy();
        var spec = ProceduralGlitchGenerator.GenerateLogicSpec(0xC0FFEEu, "card", policy);
        var pres = ProceduralGlitchGenerator.GeneratePresentationSpec(spec, policy);

        string blind = FakeCorruptText.FormatDisplaySummary(spec, pres, GlitchTransparencyMode.Blind);
        string hinted = FakeCorruptText.FormatDisplaySummary(spec, pres, GlitchTransparencyMode.Hinted);
        string analyzed = FakeCorruptText.FormatDisplaySummary(spec, pres, GlitchTransparencyMode.Analyzed);

        Assert.DoesNotContain("[GLITCH #", blind);
        Assert.Contains($"[Cost:{spec.Cost}]", hinted);
        Assert.Contains("[GLITCH #00C0FFEE]", analyzed);
    }
}
