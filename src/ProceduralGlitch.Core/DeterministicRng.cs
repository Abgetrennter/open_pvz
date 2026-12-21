// SPDX-License-Identifier: MIT
namespace ProceduralGlitch.Core;

/// <summary>
/// Deterministic 32-bit PRNG (XorShift32 seeded via SplitMix32 avalanche).
/// Shared across games so a single uint32 seed reproduces identical rolls on every platform.
/// </summary>
public struct DeterministicRng
{
    public const uint LogicStreamSalt = 0xA1B2C3D4u;
    public const uint VisualStreamSalt = 0xB2C3D4E5u;

    private uint _state;

    public DeterministicRng(uint seed)
    {
        _state = Mix(seed);
        if (_state == 0u)
        {
            _state = 0x9E3779B9u;
        }
    }

    public readonly uint State => _state;

    public static uint Mix(uint value)
    {
        uint x = value + 0x9E3779B9u;
        x = (x ^ (x >> 16)) * 0x85EBCA6Bu;
        x = (x ^ (x >> 13)) * 0xC2B2AE35u;
        return x ^ (x >> 16);
    }

    public static uint DeriveSeed(uint rootSeed, uint salt) => Mix(rootSeed ^ Mix(salt));

    public static DeterministicRng CreateLogicStream(uint rootSeed) => new(DeriveSeed(rootSeed, LogicStreamSalt));

    public static DeterministicRng CreateVisualStream(uint rootSeed) => new(DeriveSeed(rootSeed, VisualStreamSalt));

    public uint NextUInt()
    {
        uint x = _state;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _state = x;
        return x;
    }

    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            return minInclusive;
        }

        ulong span = (ulong)((long)maxExclusive - minInclusive);
        return (int)(minInclusive + (long)(NextUInt() % span));
    }

    /// <summary>Returns a deterministic float in [0, 1).</summary>
    public float NextFloat() => (NextUInt() >> 8) * (1.0f / 16777216.0f);

    public float NextRange(float min, float max) => min + (max - min) * NextFloat();

    public bool NextChance(float probability)
    {
        if (probability <= 0f) return false;
        if (probability >= 1f) return true;
        return NextFloat() < probability;
    }

    public T Pick<T>(IReadOnlyList<T> items)
    {
        if (items.Count == 0)
        {
            throw new InvalidOperationException("Cannot pick from an empty collection.");
        }

        return items[NextInt(0, items.Count)];
    }

    public T PickWeighted<T>(IReadOnlyList<T> items, Func<T, float> weightSelector)
    {
        if (items.Count == 0)
        {
            throw new InvalidOperationException("Cannot pick weighted item from an empty collection.");
        }

        float total = 0f;
        for (int i = 0; i < items.Count; i++)
        {
            float w = weightSelector(items[i]);
            if (w > 0f) total += w;
        }

        if (total <= 0f)
        {
            return items[NextInt(0, items.Count)];
        }

        float roll = NextFloat() * total;
        float acc = 0f;
        for (int i = 0; i < items.Count; i++)
        {
            float w = weightSelector(items[i]);
            if (w <= 0f) continue;
            acc += w;
            if (roll < acc)
            {
                return items[i];
            }
        }

        return items[items.Count - 1];
    }
}
