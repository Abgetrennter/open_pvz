// SPDX-License-Identifier: MIT
namespace ProceduralGlitch.Core;

/// <summary>
/// Shared anti-avalanche rule dispatcher matching procedural_glitch_blueprint.md §2.4:
/// - Reentrancy guard (RecursionDepth &lt; MaxRecursionDepth)
/// - Per-tick breadth quota (TriggersThisTick &lt; MaxTriggersPerTick)
/// - Sequential CHAIN short-circuiting based on previous rule's boolean return value
/// </summary>
public sealed class ProceduralRuleDispatcher
{
    public int MaxRecursionDepth { get; set; }
    public int MaxTriggersPerTick { get; set; }

    public int RecursionDepth { get; private set; }
    public int TriggersThisTick { get; private set; }
    public int SuppressedByDepthCount { get; private set; }
    public int SuppressedByQuotaCount { get; private set; }

    public ProceduralRuleDispatcher(int maxRecursionDepth = 1, int maxTriggersPerTick = 32)
    {
        MaxRecursionDepth = Math.Max(1, maxRecursionDepth);
        MaxTriggersPerTick = Math.Max(1, maxTriggersPerTick);
    }

    public void BeginTick()
    {
        TriggersThisTick = 0;
    }

    /// <summary>
    /// Evaluates one procedural rule list for an incoming event.
    /// Returns the number of rules that actually fired.
    /// </summary>
    public int Dispatch<TContext>(
        string eventType,
        IReadOnlyList<ProceduralRule> rules,
        TContext context,
        ref DeterministicRng logicRng,
        Func<ProceduralRule, TContext, bool> filterPredicate,
        Func<ProceduralRule, TContext, bool> executeAction)
    {
        if (RecursionDepth >= MaxRecursionDepth)
        {
            SuppressedByDepthCount++;
            return 0;
        }

        if (TriggersThisTick >= MaxTriggersPerTick)
        {
            SuppressedByQuotaCount++;
            return 0;
        }

        int fired = 0;
        RecursionDepth++;
        try
        {
            int lastFiredIdx = -1;
            for (int i = 0; i < rules.Count; i++)
            {
                if (TriggersThisTick >= MaxTriggersPerTick)
                {
                    SuppressedByQuotaCount++;
                    break;
                }

                var rule = rules[i];
                bool matched = rule.IsChain
                    ? (i > 0 && lastFiredIdx == i - 1)
                    : string.Equals(rule.ConditionId, eventType, StringComparison.Ordinal);

                if (!matched) continue;

                if (!rule.IsChain)
                {
                    if (!filterPredicate(rule, context)) continue;
                    float chance = Math.Clamp(rule.BaseChance * rule.ChanceScale, 0f, 1f);
                    if (!logicRng.NextChance(chance)) continue;
                }

                bool succeeded = executeAction(rule, context);
                if (succeeded)
                {
                    lastFiredIdx = i;
                    TriggersThisTick++;
                    fired++;
                }
            }
        }
        finally
        {
            RecursionDepth--;
        }

        return fired;
    }
}
