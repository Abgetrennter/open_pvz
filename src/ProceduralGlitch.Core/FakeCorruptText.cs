// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;

namespace ProceduralGlitch.Core;

/// <summary>
/// Simulated-corruption text synthesizer (TMTRAINER invariant #3):
/// stitches fragments and printable ASCII/symbol noise with guaranteed valid UTF-8 output.
/// </summary>
public static class FakeCorruptText
{
    private const string GlitchAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_#$%&@!?+-=/<>[]~";

    private static readonly string[] DefaultFragments =
    {
        "ERR", "NULL", "PTR", "0xFF", "GLCH", "SYN", "MEM", "BIT",
        "SYS", "NODE", "VEC", "CRC", "XOR", "HEX", "SIG", "RAW",
    };

    public static string GenerateGlitchedName(ref DeterministicRng visualRng, IReadOnlyList<string>? fragments = null, int maxLen = 18)
    {
        IReadOnlyList<string> pool = (fragments != null && fragments.Count > 0) ? fragments : DefaultFragments;
        var sb = new StringBuilder(maxLen + 4);
        int chunks = visualRng.NextInt(2, 4);
        for (int c = 0; c < chunks && sb.Length < maxLen; c++)
        {
            if (visualRng.NextChance(0.65f))
            {
                string frag = visualRng.Pick(pool);
                int start = frag.Length > 1 ? visualRng.NextInt(0, frag.Length) : 0;
                int take = Math.Min(frag.Length - start, visualRng.NextInt(1, Math.Max(2, frag.Length + 1)));
                sb.Append(frag, start, take);
            }
            else
            {
                int noiseLen = visualRng.NextInt(1, 4);
                for (int n = 0; n < noiseLen && sb.Length < maxLen; n++)
                {
                    sb.Append(GlitchAlphabet[visualRng.NextInt(0, GlitchAlphabet.Length)]);
                }
            }

            if (c + 1 < chunks && sb.Length < maxLen && visualRng.NextChance(0.35f))
            {
                sb.Append(GlitchAlphabet[visualRng.NextInt(36, GlitchAlphabet.Length)]);
            }
        }

        return Sanitize(sb.ToString(), maxLen);
    }

    public static string GenerateGlitchedDesc(ref DeterministicRng visualRng, IReadOnlyList<string>? fragments = null, int maxLen = 40)
    {
        var sb = new StringBuilder(maxLen + 8);
        int words = visualRng.NextInt(3, 6);
        for (int i = 0; i < words && sb.Length < maxLen; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(GenerateGlitchedName(ref visualRng, fragments, Math.Min(10, Math.Max(4, maxLen - sb.Length))));
        }

        return Sanitize(sb.ToString(), maxLen);
    }

    public static string FormatDisplaySummary(
        ProceduralSpec spec,
        PresentationSpec presentation,
        GlitchTransparencyMode mode,
        IReadOnlyDictionary<string, string>? conditionLabels = null,
        IReadOnlyDictionary<string, string>? actionLabels = null)
    {
        switch (mode)
        {
            case GlitchTransparencyMode.Blind:
                return $"{presentation.GlitchedName}\n{presentation.GlitchedDesc}";

            case GlitchTransparencyMode.Hinted:
            {
                string hints = presentation.HintTags.Count > 0
                    ? string.Join(" ", presentation.HintTags)
                    : $"[Cost:{spec.Cost}]";
                return $"{presentation.GlitchedName} {hints}\n{presentation.GlitchedDesc}";
            }

            case GlitchTransparencyMode.Analyzed:
            default:
            {
                var sb = new StringBuilder();
                var inv = CultureInfo.InvariantCulture;
                sb.Append(FormattableString.Invariant($"[GLITCH #{spec.Seed:X8}] Cost:{spec.Cost} CD:{spec.CooldownSeconds:0.#}s Score:{spec.TotalScore:0.#}/{spec.TargetScore:0.#}"));
                if (!string.IsNullOrEmpty(spec.InheritedRef))
                {
                    sb.Append($" Base:{spec.InheritedRef}");
                }
                if (spec.HasChaosBypass)
                {
                    sb.Append(" [CHAOS]");
                }
                foreach (var kv in spec.StatDeltas)
                {
                    string sign = kv.Value >= 0 ? "+" : "";
                    sb.Append($"\n  Stat {kv.Key}: {sign}{kv.Value.ToString("0.##", inv)}");
                }
                for (int i = 0; i < spec.Rules.Count; i++)
                {
                    var r = spec.Rules[i];
                    string cond = r.IsChain
                        ? "CHAIN"
                        : (conditionLabels != null && conditionLabels.TryGetValue(r.ConditionId, out var cl) ? cl : r.ConditionId);
                    string act = actionLabels != null && actionLabels.TryGetValue(r.ActionId, out var al) ? al : r.ActionId;
                    int pct = (int)Math.Round(Math.Clamp(r.BaseChance * r.ChanceScale, 0f, 1f) * 100f);
                    sb.Append($"\n  #{i + 1} [{cond}{(r.IsChain ? "" : $" {pct}%")}] -> {act} (x{r.Magnitude.ToString("0.##", inv)})");
                }
                return sb.ToString();
            }
        }
    }

    public static string Sanitize(string input, int maxLen)
    {
        if (string.IsNullOrEmpty(input))
        {
            return "GLITCH_00";
        }

        var sb = new StringBuilder(Math.Min(input.Length, maxLen));
        foreach (char ch in input)
        {
            if (sb.Length >= maxLen) break;
            if (char.IsControl(ch) || char.IsSurrogate(ch)) continue;
            sb.Append(ch);
        }

        return sb.Length > 0 ? sb.ToString() : "GLITCH_00";
    }
}
