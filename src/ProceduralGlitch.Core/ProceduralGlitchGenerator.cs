// SPDX-License-Identifier: MIT
namespace ProceduralGlitch.Core;

/// <summary>
/// Core TMTRAINER-inspired procedural generator implementing:
/// 1) Split LogicRng / VisualRng streams from a single uint32 seed
/// 2) Score budget + 5% chaos bypass + 75% CHAIN chaining
/// 3) Frequency-penalty scaling so high-frequency triggers do not spam high-budget actions
/// </summary>
public static class ProceduralGlitchGenerator
{
    public static ProceduralSpec GenerateLogicSpec(uint seed, string carrierKind, ProceduralGenerationPolicy policy)
    {
        if (policy.Conditions.Count == 0)
        {
            throw new ArgumentException("Policy must provide at least one condition.", nameof(policy));
        }

        if (policy.Actions.Count == 0)
        {
            throw new ArgumentException("Policy must provide at least one action.", nameof(policy));
        }

        var rng = DeterministicRng.CreateLogicStream(seed);

        int cost = policy.CostTable.Length > 0 ? rng.Pick(policy.CostTable) : 100;
        float cooldown = policy.CooldownTable.Length > 0 ? rng.Pick(policy.CooldownTable) : 7.5f;

        // Higher sun cost / longer cooldown buys a larger score budget.
        float cooldownBonus = cooldown * 0.35f;
        float targetScore = MathF.Max(10f, policy.BaseTargetScore + cost * policy.CostToScoreFactor + cooldownBonus);

        string? inheritedRef = null;
        if (policy.InheritableRefs.Count > 0 && rng.NextChance(policy.InheritRefChance))
        {
            inheritedRef = rng.Pick(policy.InheritableRefs);
        }

        var statDeltas = new Dictionary<string, float>(StringComparer.Ordinal);
        if (policy.Stats.Count > 0 && policy.MaxStatRolls > 0)
        {
            int rolls = rng.NextInt(0, policy.MaxStatRolls + 1);
            for (int i = 0; i < rolls; i++)
            {
                var stat = rng.Pick(policy.Stats);
                float delta = MathF.Round(rng.NextRange(stat.MinDelta, stat.MaxDelta), 2);
                if (MathF.Abs(delta) >= 0.01f)
                {
                    statDeltas[stat.StatKey] = statDeltas.TryGetValue(stat.StatKey, out float prev)
                        ? MathF.Round(prev + delta, 2)
                        : delta;
                }
            }
        }

        var carrierConditions = FilterConditionsForCarrier(policy.Conditions, carrierKind);
        var allowedActions = FilterActionsForSafety(policy.Actions, policy.SafetyTier);

        var rules = new List<ProceduralRule>(policy.MaxRules);
        float curScore = 0f;
        bool hasChaosBypass = false;
        int maxAttempts = Math.Max(1, policy.MaxAttempts);
        int chaosMod = Math.Max(1, policy.ChaosBypassMod);
        // Roll the ~5% chaos-bypass privilege once per spec (not once per rejected attempt,
        // which would compound 1 - 0.95^N into ~87% bypass rate).
        bool chaosTicketAvailable = (rng.NextUInt() % (uint)chaosMod) == 0u;
        int consecutiveRejects = 0;

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (curScore >= targetScore || rules.Count >= policy.MaxRules)
            {
                break;
            }

            // First rule always picks a concrete trigger; subsequent rules have 75% chance to CHAIN.
            bool isChain = rules.Count > 0 && (rng.NextUInt() & 3u) != 0u;
            ProceduralConditionDef? chosenCond = isChain
                ? null
                : rng.PickWeighted(carrierConditions, static c => c.Weight);

            var chosenAction = rng.PickWeighted(allowedActions, static a => a.Weight);
            float magnitude = MathF.Round(rng.NextRange(chosenAction.MinMagnitude, chosenAction.MaxMagnitude), 2);
            int variantRoll = rng.NextInt(0, 1024);

            // Frequency penalty: high-frequency triggers amplify action score cost.
            float freqMultiplier = isChain ? 0.85f : MathF.Max(0.1f, chosenCond!.ScoreMultiplier);
            float magFactor = 0.7f + 0.3f * MathF.Max(0.5f, magnitude);
            float effScore = MathF.Round(chosenAction.BaseScore * freqMultiplier * magFactor, 2);

            bool withinBudget = curScore + effScore <= targetScore;
            bool chaosBypass = !withinBudget && chaosTicketAvailable && !hasChaosBypass;
            bool lastAttemptGuarantee = (attempt == maxAttempts - 1 || consecutiveRejects >= 15) && rules.Count == 0;

            if (withinBudget || chaosBypass || lastAttemptGuarantee)
            {
                string condId = isChain ? ProceduralRule.ChainConditionId : chosenCond!.Id;
                float baseChance = isChain ? 1.0f : chosenCond!.BaseChance;
                rules.Add(new ProceduralRule(
                    conditionId: condId,
                    baseChance: baseChance,
                    chanceScale: 1.0f,
                    actionId: chosenAction.Id,
                    magnitude: magnitude,
                    variantRoll: variantRoll,
                    effectiveScore: effScore,
                    acceptedByChaosBypass: chaosBypass));
                curScore = MathF.Round(curScore + effScore, 2);
                consecutiveRejects = 0;
                if (chaosBypass)
                {
                    hasChaosBypass = true;
                }
            }
            else
            {
                consecutiveRejects++;
                if (consecutiveRejects >= 16 && rules.Count > 0)
                {
                    break;
                }
            }
        }

        return new ProceduralSpec(
            seed: seed,
            carrierKind: carrierKind,
            cost: cost,
            cooldownSeconds: cooldown,
            inheritedRef: inheritedRef,
            statDeltas: statDeltas,
            targetScore: MathF.Round(targetScore, 2),
            totalScore: curScore,
            rules: rules,
            hasChaosBypass: hasChaosBypass);
    }

    /// <summary>
    /// Generates purely cosmetic data strictly from VisualRng. Never touches or feeds back into LogicRng.
    /// </summary>
    public static PresentationSpec GeneratePresentationSpec(ProceduralSpec logicSpec, ProceduralGenerationPolicy policy)
    {
        var visualRng = DeterministicRng.CreateVisualStream(logicSpec.Seed);

        string name = FakeCorruptText.GenerateGlitchedName(ref visualRng, policy.NameFragments);
        string desc = FakeCorruptText.GenerateGlitchedDesc(ref visualRng, policy.NameFragments);
        int clampedGrid = Math.Clamp(policy.SliceGridSize, 2, 16);
        var tiles = SliceStitcher.BuildRecipe(ref visualRng, clampedGrid, policy.SourceAssetPoolSize);
        string? sfx = policy.SfxPool.Count > 0 ? visualRng.Pick(policy.SfxPool) : null;

        var hints = new List<string>(3) { $"[Cost:{logicSpec.Cost}]" };
        if (logicSpec.Rules.Count > 0)
        {
            string firstCond = logicSpec.Rules[0].ConditionId;
            for (int i = 0; i < policy.Conditions.Count; i++)
            {
                if (string.Equals(policy.Conditions[i].Id, firstCond, StringComparison.Ordinal))
                {
                    hints.Add($"[{policy.Conditions[i].DisplayLabel}]");
                    break;
                }
            }

            foreach (var r in logicSpec.Rules)
            {
                for (int i = 0; i < policy.Actions.Count; i++)
                {
                    if (string.Equals(policy.Actions[i].Id, r.ActionId, StringComparison.Ordinal) &&
                        policy.Actions[i].Hints.Length > 0)
                    {
                        string tag = $"[{policy.Actions[i].Hints[0]}]";
                        if (!hints.Contains(tag))
                        {
                            hints.Add(tag);
                        }
                        break;
                    }
                }
                if (hints.Count >= 3) break;
            }
        }

        return new PresentationSpec(
            seed: logicSpec.Seed,
            glitchedName: name,
            glitchedDesc: desc,
            gridSize: clampedGrid,
            tileRecipe: tiles,
            sfxRef: sfx,
            hintTags: hints);
    }

    private static List<ProceduralConditionDef> FilterConditionsForCarrier(
        IReadOnlyList<ProceduralConditionDef> all, string carrierKind)
    {
        var filtered = new List<ProceduralConditionDef>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            if (c.AllowedCarriers.Length == 0 || Array.IndexOf(c.AllowedCarriers, carrierKind) >= 0)
            {
                filtered.Add(c);
            }
        }
        return filtered.Count > 0 ? filtered : new List<ProceduralConditionDef>(all);
    }

    private static List<ProceduralActionDef> FilterActionsForSafety(
        IReadOnlyList<ProceduralActionDef> all, GlitchSafetyTier tier)
    {
        var filtered = new List<ProceduralActionDef>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].MinimumTier <= tier)
            {
                filtered.Add(all[i]);
            }
        }
        if (filtered.Count == 0)
        {
            throw new ArgumentException($"No actions satisfy safety tier '{tier}'.", nameof(all));
        }
        return filtered;
    }
}
