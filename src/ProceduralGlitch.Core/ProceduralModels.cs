// SPDX-License-Identifier: MIT
namespace ProceduralGlitch.Core;

public enum GlitchTransparencyMode
{
    Blind = 0,
    Hinted = 1,
    Analyzed = 2,
}

public enum GlitchSafetyTier
{
    SafeOnly = 0,
    Standard = 1,
    Chaos = 2,
}

public enum SliceColorMode : byte
{
    Original = 0,
    Invert = 1,
    HsvTint = 2,
    HighContrastBleach = 3,
}

public sealed class ProceduralConditionDef
{
    public string Id { get; }
    public string DisplayLabel { get; }
    public float Weight { get; }
    public float BaseChance { get; }
    public float ScoreMultiplier { get; }
    public string[] AllowedCarriers { get; }

    public ProceduralConditionDef(
        string id,
        string displayLabel,
        float weight = 1.0f,
        float baseChance = 1.0f,
        float scoreMultiplier = 1.0f,
        string[]? allowedCarriers = null)
    {
        Id = id;
        DisplayLabel = displayLabel;
        Weight = weight;
        BaseChance = baseChance;
        ScoreMultiplier = scoreMultiplier;
        AllowedCarriers = allowedCarriers ?? Array.Empty<string>();
    }
}

public sealed class ProceduralActionDef
{
    public string Id { get; }
    public string DisplayLabel { get; }
    public float Weight { get; }
    public float BaseScore { get; }
    public GlitchSafetyTier MinimumTier { get; }
    public float MinMagnitude { get; }
    public float MaxMagnitude { get; }
    public string[] Hints { get; }

    public ProceduralActionDef(
        string id,
        string displayLabel,
        float weight,
        float baseScore,
        GlitchSafetyTier minimumTier = GlitchSafetyTier.Standard,
        float minMagnitude = 1.0f,
        float maxMagnitude = 1.0f,
        string[]? hints = null)
    {
        Id = id;
        DisplayLabel = displayLabel;
        Weight = weight;
        BaseScore = baseScore;
        MinimumTier = minimumTier;
        MinMagnitude = minMagnitude;
        MaxMagnitude = maxMagnitude;
        Hints = hints ?? Array.Empty<string>();
    }
}

public sealed class ProceduralStatDef
{
    public string StatKey { get; }
    public float MinDelta { get; }
    public float MaxDelta { get; }

    public ProceduralStatDef(string statKey, float minDelta, float maxDelta)
    {
        StatKey = statKey;
        MinDelta = minDelta;
        MaxDelta = maxDelta;
    }
}

public sealed class ProceduralRule
{
    public const string ChainConditionId = "chain";

    public string ConditionId { get; }
    public bool IsChain => string.Equals(ConditionId, ChainConditionId, StringComparison.Ordinal);
    public float BaseChance { get; }
    public float ChanceScale { get; }
    public string ActionId { get; }
    public float Magnitude { get; }
    public int VariantRoll { get; }
    public float EffectiveScore { get; }
    public bool AcceptedByChaosBypass { get; }

    public ProceduralRule(
        string conditionId,
        float baseChance,
        float chanceScale,
        string actionId,
        float magnitude,
        int variantRoll,
        float effectiveScore,
        bool acceptedByChaosBypass)
    {
        ConditionId = conditionId;
        BaseChance = baseChance;
        ChanceScale = chanceScale;
        ActionId = actionId;
        Magnitude = magnitude;
        VariantRoll = variantRoll;
        EffectiveScore = effectiveScore;
        AcceptedByChaosBypass = acceptedByChaosBypass;
    }
}

/// <summary>
/// Logic-only intermediate representation. Produced strictly from LogicRng so visual/localization
/// changes never perturb gameplay outcomes.
/// </summary>
public sealed class ProceduralSpec
{
    public uint Seed { get; }
    public string CarrierKind { get; }
    public int Cost { get; }
    public float CooldownSeconds { get; }
    public string? InheritedRef { get; }
    public IReadOnlyDictionary<string, float> StatDeltas { get; }
    public float TargetScore { get; }
    public float TotalScore { get; }
    public IReadOnlyList<ProceduralRule> Rules { get; }
    public bool HasChaosBypass { get; }

    public ProceduralSpec(
        uint seed,
        string carrierKind,
        int cost,
        float cooldownSeconds,
        string? inheritedRef,
        IReadOnlyDictionary<string, float> statDeltas,
        float targetScore,
        float totalScore,
        IReadOnlyList<ProceduralRule> rules,
        bool hasChaosBypass)
    {
        Seed = seed;
        CarrierKind = carrierKind;
        Cost = cost;
        CooldownSeconds = cooldownSeconds;
        InheritedRef = inheritedRef;
        StatDeltas = statDeltas;
        TargetScore = targetScore;
        TotalScore = totalScore;
        Rules = rules;
        HasChaosBypass = hasChaosBypass;
    }
}

public readonly struct SliceTileOp
{
    public int SrcAssetIdx { get; }
    public int SrcTileX { get; }
    public int SrcTileY { get; }
    public int DstTileX { get; }
    public int DstTileY { get; }
    public SliceColorMode ColorMode { get; }
    public byte TintHueByte { get; }

    public SliceTileOp(
        int srcAssetIdx,
        int srcTileX,
        int srcTileY,
        int dstTileX,
        int dstTileY,
        SliceColorMode colorMode,
        byte tintHueByte)
    {
        SrcAssetIdx = srcAssetIdx;
        SrcTileX = srcTileX;
        SrcTileY = srcTileY;
        DstTileX = dstTileX;
        DstTileY = dstTileY;
        ColorMode = colorMode;
        TintHueByte = tintHueByte;
    }
}

/// <summary>
/// Presentation-only recipe produced strictly from VisualRng.
/// </summary>
public sealed class PresentationSpec
{
    public uint Seed { get; }
    public string GlitchedName { get; }
    public string GlitchedDesc { get; }
    public int GridSize { get; }
    public IReadOnlyList<SliceTileOp> TileRecipe { get; }
    public string? SfxRef { get; }
    public IReadOnlyList<string> HintTags { get; }

    public PresentationSpec(
        uint seed,
        string glitchedName,
        string glitchedDesc,
        int gridSize,
        IReadOnlyList<SliceTileOp> tileRecipe,
        string? sfxRef,
        IReadOnlyList<string> hintTags)
    {
        Seed = seed;
        GlitchedName = glitchedName;
        GlitchedDesc = glitchedDesc;
        GridSize = gridSize;
        TileRecipe = tileRecipe;
        SfxRef = sfxRef;
        HintTags = hintTags;
    }
}

public sealed class ProceduralGenerationPolicy
{
    public GlitchSafetyTier SafetyTier { get; set; } = GlitchSafetyTier.Standard;
    public int MaxRules { get; set; } = 6;
    public int MaxAttempts { get; set; } = 100;
    public int ChaosBypassMod { get; set; } = 20; // 1/20 = 5%
    public float BaseTargetScore { get; set; } = 25f;
    public float CostToScoreFactor { get; set; } = 0.14f;
    public float InheritRefChance { get; set; } = 0.55f;
    public int MaxStatRolls { get; set; } = 2;
    public int SliceGridSize { get; set; } = 8;
    public int SourceAssetPoolSize { get; set; } = 4;
    public int[] CostTable { get; set; } = new[] { 0, 25, 50, 75, 100, 125, 150, 175, 200, 250, 300, 350, 500 };
    public float[] CooldownTable { get; set; } = new[] { 5.0f, 7.5f, 15.0f, 30.0f, 50.0f };
    public IReadOnlyList<string> InheritableRefs { get; set; } = Array.Empty<string>();
    public IReadOnlyList<ProceduralConditionDef> Conditions { get; set; } = Array.Empty<ProceduralConditionDef>();
    public IReadOnlyList<ProceduralActionDef> Actions { get; set; } = Array.Empty<ProceduralActionDef>();
    public IReadOnlyList<ProceduralStatDef> Stats { get; set; } = Array.Empty<ProceduralStatDef>();
    public IReadOnlyList<string> NameFragments { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> SfxPool { get; set; } = Array.Empty<string>();
}
