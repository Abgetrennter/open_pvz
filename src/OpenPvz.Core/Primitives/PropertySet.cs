// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

public enum ModifierOp : byte
{
    Add = 0,
    Mul = 1,
    Override = 2,
}

public readonly struct PropertyModifier
{
    public string SourceId { get; }
    public StatId Stat { get; }
    public ModifierOp Op { get; }
    public float Value { get; }
    public int Priority { get; }

    public PropertyModifier(string sourceId, StatId stat, ModifierOp op, float value, int priority = 0)
    {
        SourceId = sourceId;
        Stat = stat;
        Op = op;
        Value = value;
        Priority = priority;
    }
}

/// <summary>
/// Layered numeric pipeline shared by Entities, Projectiles, GridCells, and World rules:
/// final = clamp((base + sum(Add)) * prod(Mul), min, max), with optional highest-priority Override.
/// Tracks each buff attachment via a unique OwnerToken so stacked/same-source buffs remove cleanly.
/// </summary>
public sealed class PropertySet
{
    private readonly struct Entry
    {
        public readonly int OwnerToken;
        public readonly PropertyModifier Modifier;

        public Entry(int ownerToken, PropertyModifier modifier)
        {
            OwnerToken = ownerToken;
            Modifier = modifier;
        }
    }

    private readonly float[] _base = new float[(int)StatId.Count];
    private readonly float[] _cached = new float[(int)StatId.Count];
    private readonly List<Entry> _modifiers = new(4);
    private bool _dirty = true;

    public PropertySet()
    {
        _base[(int)StatId.MaxHp] = 300f;
        _base[(int)StatId.MoveSpeed] = 0f;
        _base[(int)StatId.AttackInterval] = 1.4f;
        _base[(int)StatId.Damage] = 20f;
        _base[(int)StatId.BurstCount] = 1f;
        _base[(int)StatId.ProjectileSpeed] = 4.2f;
        _base[(int)StatId.ProjectileScale] = 1.0f;
        _base[(int)StatId.SunProduction] = 25f;
        _base[(int)StatId.DetectionRange] = 9.5f;
        _base[(int)StatId.BiteDps] = 100f;
    }

    public void SetBase(StatId stat, float value)
    {
        _base[(int)stat] = value;
        _dirty = true;
    }

    public float GetBase(StatId stat) => _base[(int)stat];

    public void AddModifier(in PropertyModifier modifier, int ownerToken = 0)
    {
        _modifiers.Add(new Entry(ownerToken, modifier));
        _dirty = true;
    }

    public int RemoveModifiersByToken(int ownerToken)
    {
        int removed = _modifiers.RemoveAll(e => e.OwnerToken == ownerToken);
        if (removed > 0) _dirty = true;
        return removed;
    }

    public int RemoveModifiersBySource(string sourceId)
    {
        int removed = _modifiers.RemoveAll(e => string.Equals(e.Modifier.SourceId, sourceId, StringComparison.Ordinal));
        if (removed > 0) _dirty = true;
        return removed;
    }

    public float Get(StatId stat)
    {
        if (_dirty) Recompute();
        return _cached[(int)stat];
    }

    public float GetWithExternal(StatId stat, IReadOnlyList<PropertyModifier>? extraModifiers)
    {
        if (extraModifiers == null || extraModifiers.Count == 0)
        {
            return Get(stat);
        }

        return EvaluateStat(stat, extraModifiers);
    }

    private void Recompute()
    {
        for (int i = 0; i < (int)StatId.Count; i++)
        {
            _cached[i] = EvaluateStat((StatId)i, null);
        }
        _dirty = false;
    }

    private float EvaluateStat(StatId stat, IReadOnlyList<PropertyModifier>? external)
    {
        float add = 0f;
        float mul = 1f;
        bool hasOverride = false;
        int bestPriority = int.MinValue;
        float overrideVal = 0f;

        for (int i = 0; i < _modifiers.Count; i++)
        {
            ApplyOne(_modifiers[i].Modifier, stat, ref add, ref mul, ref hasOverride, ref bestPriority, ref overrideVal);
        }
        if (external != null)
        {
            for (int i = 0; i < external.Count; i++)
            {
                ApplyOne(external[i], stat, ref add, ref mul, ref hasOverride, ref bestPriority, ref overrideVal);
            }
        }

        float raw = hasOverride ? overrideVal : (_base[(int)stat] + add) * mul;
        return ClampStat(stat, raw);
    }

    private static void ApplyOne(
        in PropertyModifier m,
        StatId stat,
        ref float add,
        ref float mul,
        ref bool hasOverride,
        ref int bestPriority,
        ref float overrideVal)
    {
        if (m.Stat != stat) return;
        switch (m.Op)
        {
            case ModifierOp.Add:
                add += m.Value;
                break;
            case ModifierOp.Mul:
                mul *= m.Value;
                break;
            case ModifierOp.Override:
                if (!hasOverride || m.Priority >= bestPriority)
                {
                    hasOverride = true;
                    bestPriority = m.Priority;
                    overrideVal = m.Value;
                }
                break;
        }
    }

    private static float ClampStat(StatId stat, float value) => stat switch
    {
        StatId.MaxHp => Math.Clamp(value, 1f, 100000f),
        StatId.MoveSpeed => Math.Clamp(value, 0f, 12f),
        StatId.AttackInterval => Math.Clamp(value, 0.1f, 60f),
        StatId.Damage => Math.Clamp(value, 0f, 100000f),
        StatId.BurstCount => Math.Clamp(value, 1f, 24f),
        StatId.ProjectileSpeed => Math.Clamp(value, 0.25f, 30f),
        StatId.ProjectileScale => Math.Clamp(value, 0.25f, 5f),
        StatId.SunProduction => Math.Clamp(value, 0f, 5000f),
        StatId.DetectionRange => Math.Clamp(value, 0.2f, 20f),
        StatId.BiteDps => Math.Clamp(value, 0f, 10000f),
        _ => value,
    };
}
