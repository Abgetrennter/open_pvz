// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json.Serialization;

namespace OpenPvz.Core;

/// <summary>
/// First-class composable EffectNode tree IR.
/// Directly serialized from/to Pack JSON, rendered 1:1 in ChainInspectorPanel, and synthesized by GlitchTreeGenerator.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SpawnProjectileNode), "spawn_projectile")]
[JsonDerivedType(typeof(AreaNode), "area")]
[JsonDerivedType(typeof(BatchSelectNode), "batch_select")]
[JsonDerivedType(typeof(SpawnZoneNode), "spawn_zone")]
[JsonDerivedType(typeof(SequenceNode), "sequence")]
[JsonDerivedType(typeof(ScatterNode), "scatter")]
[JsonDerivedType(typeof(DelayNode), "delay")]
[JsonDerivedType(typeof(ModifyContextNode), "modify_context")]
[JsonDerivedType(typeof(DamageNode), "damage")]
[JsonDerivedType(typeof(ApplyStatusNode), "apply_status")]
[JsonDerivedType(typeof(PushPullNode), "push_pull")]
[JsonDerivedType(typeof(SpawnEntityNode), "spawn_entity")]
[JsonDerivedType(typeof(ConvertNode), "convert")]
[JsonDerivedType(typeof(ModifyStatNode), "modify_stat")]
[JsonDerivedType(typeof(StripLayerNode), "strip_layer")]
public abstract class EffectNode
{
    [JsonPropertyName("node_id")]
    public string NodeId { get; set; } = "";

    [JsonIgnore]
    public abstract string TypeName { get; }

    public abstract EffectNode Clone();
    public abstract string ShortLabel();

    public void EnsureNodeIds(string prefix, ref int counter, HashSet<string>? usedIds = null)
    {
        if (string.IsNullOrWhiteSpace(NodeId) || (usedIds != null && usedIds.Contains(NodeId)))
        {
            string candidate;
            do
            {
                candidate = $"{prefix}_{counter++}";
            } while (usedIds != null && usedIds.Contains(candidate));
            NodeId = candidate;
        }
        usedIds?.Add(NodeId);
        foreach (var (_, child) in EnumerateSlots())
        {
            child?.EnsureNodeIds(prefix, ref counter, usedIds);
        }
    }

    public virtual IEnumerable<(string SlotName, EffectNode? Child)> EnumerateSlots()
    {
        yield break;
    }

    public virtual bool TryReplaceSlot(string slotName, EffectNode? replacement) => false;
}

public sealed class TimerSlotSpec
{
    [JsonPropertyName("delay")] public float Delay { get; set; } = 0.35f;
    [JsonPropertyName("effect")] public EffectNode? Effect { get; set; }

    public TimerSlotSpec Clone() => new() { Delay = Delay, Effect = Effect?.Clone() };
}

public sealed class IntervalSlotSpec
{
    [JsonPropertyName("interval")] public float Interval { get; set; } = 0.2f;
    [JsonPropertyName("effect")] public EffectNode? Effect { get; set; }

    public IntervalSlotSpec Clone() => new() { Interval = Interval, Effect = Effect?.Clone() };
}

public sealed class ProjectileSlotsSpec
{
    [JsonPropertyName("on_hit")] public EffectNode? OnHit { get; set; }
    [JsonPropertyName("on_timer")] public TimerSlotSpec? OnTimer { get; set; }
    [JsonPropertyName("while_flying")] public IntervalSlotSpec? WhileFlying { get; set; }
    [JsonPropertyName("on_expire")] public EffectNode? OnExpire { get; set; }

    public ProjectileSlotsSpec Clone() => new()
    {
        OnHit = OnHit?.Clone(),
        OnTimer = OnTimer?.Clone(),
        WhileFlying = WhileFlying?.Clone(),
        OnExpire = OnExpire?.Clone(),
    };
}

// ── B. Carriers & Spatial Selectors ────────────────────────────────────

public sealed class SpawnProjectileNode : EffectNode
{
    [JsonPropertyName("visual_id")] public string VisualId { get; set; } = "visual:projectile.default";
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new() { "pea" };
    [JsonPropertyName("damage")] public string DamageExpr { get; set; } = "@stat.damage";
    [JsonPropertyName("scale")] public float Scale { get; set; } = 1.0f;
    [JsonPropertyName("pierce")] public int Pierce { get; set; } = 1;
    [JsonPropertyName("lifetime")] public float LifetimeSeconds { get; set; } = 4.5f;
    [JsonPropertyName("angle_offset_deg")] public float AngleOffsetDeg { get; set; } = 0f;
    [JsonPropertyName("dynamics")] public List<DynamicsSpec> Dynamics { get; set; } = new() { new LinearDynamics() };
    [JsonPropertyName("slots")] public ProjectileSlotsSpec Slots { get; set; } = new();

    public override string TypeName => "spawn_projectile";
    public override string ShortLabel()
    {
        int dot = VisualId.LastIndexOf('.');
        string vis = dot >= 0 && dot + 1 < VisualId.Length ? VisualId[(dot + 1)..] : VisualId;
        return Pierce > 1 ? $"发射弹幕 ({vis}, 穿×{Pierce})" : $"发射弹幕 ({vis})";
    }

    public override IEnumerable<(string SlotName, EffectNode? Child)> EnumerateSlots()
    {
        yield return ("on_hit", Slots.OnHit);
        if (Slots.OnTimer != null) yield return ($"on_timer({Slots.OnTimer.Delay:0.##}s)", Slots.OnTimer.Effect);
        if (Slots.WhileFlying != null) yield return ($"while_flying({Slots.WhileFlying.Interval:0.##}s)", Slots.WhileFlying.Effect);
        if (Slots.OnExpire != null) yield return ("on_expire", Slots.OnExpire);
    }

    public override bool TryReplaceSlot(string slotName, EffectNode? replacement)
    {
        if (slotName == "on_hit") { Slots.OnHit = replacement; return true; }
        if (slotName.StartsWith("on_timer", StringComparison.Ordinal))
        {
            Slots.OnTimer ??= new TimerSlotSpec();
            Slots.OnTimer.Effect = replacement;
            return true;
        }
        if (slotName.StartsWith("while_flying", StringComparison.Ordinal))
        {
            Slots.WhileFlying ??= new IntervalSlotSpec();
            Slots.WhileFlying.Effect = replacement;
            return true;
        }
        if (slotName == "on_expire") { Slots.OnExpire = replacement; return true; }
        return false;
    }

    public override EffectNode Clone() => new SpawnProjectileNode
    {
        NodeId = NodeId,
        VisualId = VisualId,
        Tags = new List<string>(Tags),
        DamageExpr = DamageExpr,
        Scale = Scale,
        Pierce = Pierce,
        LifetimeSeconds = LifetimeSeconds,
        AngleOffsetDeg = AngleOffsetDeg,
        Dynamics = Dynamics.Select(d => d.Clone()).ToList(),
        Slots = Slots.Clone(),
    };
}

public sealed class AreaSlotsSpec
{
    [JsonPropertyName("for_each")] public EffectNode? ForEach { get; set; }
    [JsonPropertyName("after")] public EffectNode? After { get; set; }

    public AreaSlotsSpec Clone() => new() { ForEach = ForEach?.Clone(), After = After?.Clone() };
}

public sealed class AreaNode : EffectNode
{
    [JsonPropertyName("shape")] public string Shape { get; set; } = "circle"; // circle | cone | line | global
    [JsonPropertyName("radius")] public float Radius { get; set; } = 1.6f;
    [JsonPropertyName("width")] public float Width { get; set; } = 0.8f;
    [JsonPropertyName("angle_deg")] public float AngleDeg { get; set; } = 60f;
    [JsonPropertyName("team_filter")] public string TeamFilter { get; set; } = "hostile"; // hostile | ally | any
    [JsonPropertyName("required_tag")] public string? RequiredTag { get; set; }
    [JsonPropertyName("slots")] public AreaSlotsSpec Slots { get; set; } = new();

    public override string TypeName => "area";
    public override string ShortLabel() => Shape == "global" ? "全舞台区域" : $"区域({Shape} r={Radius:0.#})";

    public override IEnumerable<(string SlotName, EffectNode? Child)> EnumerateSlots()
    {
        yield return ("for_each", Slots.ForEach);
        if (Slots.After != null) yield return ("after", Slots.After);
    }

    public override bool TryReplaceSlot(string slotName, EffectNode? replacement)
    {
        if (slotName == "for_each") { Slots.ForEach = replacement; return true; }
        if (slotName == "after") { Slots.After = replacement; return true; }
        return false;
    }

    public override EffectNode Clone() => new AreaNode
    {
        NodeId = NodeId,
        Shape = Shape,
        Radius = Radius,
        Width = Width,
        AngleDeg = AngleDeg,
        TeamFilter = TeamFilter,
        RequiredTag = RequiredTag,
        Slots = Slots.Clone(),
    };
}

public sealed class BatchSelectSlotsSpec
{
    [JsonPropertyName("for_each")] public EffectNode? ForEach { get; set; }
    public BatchSelectSlotsSpec Clone() => new() { ForEach = ForEach?.Clone() };
}

public sealed class BatchSelectNode : EffectNode
{
    /// <summary>all_projectiles | all_enemies | all_allies | all_collectibles | all_entities</summary>
    [JsonPropertyName("target")] public string Target { get; set; } = "all_projectiles";
    [JsonPropertyName("required_tag")] public string? RequiredTag { get; set; }
    [JsonPropertyName("max_targets")] public int MaxTargets { get; set; } = 12;
    [JsonPropertyName("slots")] public BatchSelectSlotsSpec Slots { get; set; } = new();

    public override string TypeName => "batch_select";
    public override string ShortLabel() => $"全图批选({Target} ≤{MaxTargets})";

    public override IEnumerable<(string SlotName, EffectNode? Child)> EnumerateSlots()
    {
        yield return ("for_each", Slots.ForEach);
    }

    public override bool TryReplaceSlot(string slotName, EffectNode? replacement)
    {
        if (slotName == "for_each") { Slots.ForEach = replacement; return true; }
        return false;
    }

    public override EffectNode Clone() => new BatchSelectNode
    {
        NodeId = NodeId,
        Target = Target,
        RequiredTag = RequiredTag,
        MaxTargets = MaxTargets,
        Slots = Slots.Clone(),
    };
}

public sealed class ZoneSlotsSpec
{
    [JsonPropertyName("on_tick_each")] public EffectNode? OnTickEach { get; set; }
    public ZoneSlotsSpec Clone() => new() { OnTickEach = OnTickEach?.Clone() };
}

public sealed class SpawnZoneNode : EffectNode
{
    [JsonPropertyName("zone_id")] public string ZoneId { get; set; } = "zone.generic";
    [JsonPropertyName("visual_id")] public string VisualId { get; set; } = "visual:zone.default";
    [JsonPropertyName("radius")] public float Radius { get; set; } = 1.4f;
    [JsonPropertyName("duration")] public float DurationSeconds { get; set; } = 5.0f;
    [JsonPropertyName("tick_interval")] public float TickIntervalSeconds { get; set; } = 0.25f;
    [JsonPropertyName("move_speed_mul")] public float MoveSpeedMul { get; set; } = 1.0f;
    [JsonPropertyName("pull_force")] public float PullForce { get; set; } = 0f;
    [JsonPropertyName("pull_projectiles")] public bool PullProjectiles { get; set; } = false;
    [JsonPropertyName("exclude_tags")] public List<string> ExcludeTags { get; set; } = new();
    [JsonPropertyName("slots")] public ZoneSlotsSpec Slots { get; set; } = new();

    public override string TypeName => "spawn_zone";
    public override string ShortLabel() => PullForce != 0f
        ? $"场域({ZoneId} 吸力={PullForce:0.#})"
        : $"场域({ZoneId} 速x{MoveSpeedMul:0.#})";

    public override IEnumerable<(string SlotName, EffectNode? Child)> EnumerateSlots()
    {
        if (Slots.OnTickEach != null) yield return ("on_tick_each", Slots.OnTickEach);
    }

    public override bool TryReplaceSlot(string slotName, EffectNode? replacement)
    {
        if (slotName == "on_tick_each") { Slots.OnTickEach = replacement; return true; }
        return false;
    }

    public override EffectNode Clone() => new SpawnZoneNode
    {
        NodeId = NodeId,
        ZoneId = ZoneId,
        VisualId = VisualId,
        Radius = Radius,
        DurationSeconds = DurationSeconds,
        TickIntervalSeconds = TickIntervalSeconds,
        MoveSpeedMul = MoveSpeedMul,
        PullForce = PullForce,
        PullProjectiles = PullProjectiles,
        ExcludeTags = new List<string>(ExcludeTags),
        Slots = Slots.Clone(),
    };
}

// ── C. Flow & Modifiers ────────────────────────────────────────────────

public sealed class SequenceNode : EffectNode
{
    [JsonPropertyName("chain_mode")] public bool ChainMode { get; set; } = false;
    [JsonPropertyName("steps")] public List<EffectNode> Steps { get; set; } = new();

    public override string TypeName => "sequence";
    public override string ShortLabel() => ChainMode ? $"CHAIN连招({Steps.Count}步)" : $"顺序({Steps.Count}步)";

    public override IEnumerable<(string SlotName, EffectNode? Child)> EnumerateSlots()
    {
        for (int i = 0; i < Steps.Count; i++)
        {
            yield return ($"step[{i}]", Steps[i]);
        }
    }

    public override bool TryReplaceSlot(string slotName, EffectNode? replacement)
    {
        if (!slotName.StartsWith("step[", StringComparison.Ordinal) || !slotName.EndsWith("]", StringComparison.Ordinal))
        {
            return false;
        }
        if (!int.TryParse(slotName[5..^1], out int idx) || idx < 0 || idx >= Steps.Count) return false;
        if (replacement == null) Steps.RemoveAt(idx);
        else Steps[idx] = replacement;
        return true;
    }

    public override EffectNode Clone() => new SequenceNode
    {
        NodeId = NodeId,
        ChainMode = ChainMode,
        Steps = Steps.Select(s => s.Clone()).ToList(),
    };
}

public sealed class ScatterNode : EffectNode
{
    [JsonPropertyName("count")] public int Count { get; set; } = 3;
    [JsonPropertyName("spread_deg")] public float SpreadDeg { get; set; } = 36f;
    [JsonPropertyName("ring_mode")] public bool RingMode { get; set; } = false;
    [JsonPropertyName("child")] public EffectNode? Child { get; set; }

    public override string TypeName => "scatter";
    public override string ShortLabel() => RingMode ? $"环形散射(x{Count})" : $"扇形散射(x{Count}, {SpreadDeg:0}°)";

    public override IEnumerable<(string SlotName, EffectNode? Child)> EnumerateSlots()
    {
        yield return ("child", Child);
    }

    public override bool TryReplaceSlot(string slotName, EffectNode? replacement)
    {
        if (slotName == "child") { Child = replacement; return true; }
        return false;
    }

    public override EffectNode Clone() => new ScatterNode
    {
        NodeId = NodeId,
        Count = Count,
        SpreadDeg = SpreadDeg,
        RingMode = RingMode,
        Child = Child?.Clone(),
    };
}

public sealed class DelayNode : EffectNode
{
    [JsonPropertyName("delay")] public float DelaySeconds { get; set; } = 0.4f;
    [JsonPropertyName("child")] public EffectNode? Child { get; set; }

    public override string TypeName => "delay";
    public override string ShortLabel() => $"延迟({DelaySeconds:0.##}s)";

    public override IEnumerable<(string SlotName, EffectNode? Child)> EnumerateSlots()
    {
        yield return ("child", Child);
    }

    public override bool TryReplaceSlot(string slotName, EffectNode? replacement)
    {
        if (slotName == "child") { Child = replacement; return true; }
        return false;
    }

    public override EffectNode Clone() => new DelayNode
    {
        NodeId = NodeId,
        DelaySeconds = DelaySeconds,
        Child = Child?.Clone(),
    };
}

public sealed class ModifyContextNode : EffectNode
{
    [JsonPropertyName("damage_add")] public float DamageAdd { get; set; } = 0f;
    [JsonPropertyName("damage_mul")] public float DamageMul { get; set; } = 1.0f;
    [JsonPropertyName("scale_mul")] public float ScaleMul { get; set; } = 1.0f;
    [JsonPropertyName("speed_mul")] public float SpeedMul { get; set; } = 1.0f;
    [JsonPropertyName("add_tags")] public List<string> AddTags { get; set; } = new();
    [JsonPropertyName("remove_tags")] public List<string> RemoveTags { get; set; } = new();
    [JsonPropertyName("set_visual")] public string? SetVisualId { get; set; }
    [JsonPropertyName("cancel")] public bool Cancel { get; set; } = false;

    public override string TypeName => "modify_context";
    public override string ShortLabel()
    {
        if (Cancel) return "取消动作";
        var parts = new List<string>(3);
        if (DamageAdd != 0f) parts.Add($"伤{(DamageAdd > 0 ? "+" : "")}{DamageAdd:0.#}");
        if (MathF.Abs(DamageMul - 1f) > 0.001f) parts.Add($"伤x{DamageMul:0.##}");
        if (MathF.Abs(ScaleMul - 1f) > 0.001f) parts.Add($"体x{ScaleMul:0.##}");
        if (!string.IsNullOrEmpty(SetVisualId)) parts.Add("换形");
        return parts.Count > 0 ? $"改写({string.Join(",", parts)})" : "改写上下文";
    }

    public override EffectNode Clone() => new ModifyContextNode
    {
        NodeId = NodeId,
        DamageAdd = DamageAdd,
        DamageMul = DamageMul,
        ScaleMul = ScaleMul,
        SpeedMul = SpeedMul,
        AddTags = new List<string>(AddTags),
        RemoveTags = new List<string>(RemoveTags),
        SetVisualId = SetVisualId,
        Cancel = Cancel,
    };
}

// ── D. Atomic Effects ──────────────────────────────────────────────────

public sealed class DamageNode : EffectNode
{
    [JsonPropertyName("amount")] public string AmountExpr { get; set; } = "@stat.damage";
    [JsonPropertyName("bypass_armor")] public bool BypassArmor { get; set; } = false;
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();

    public override string TypeName => "damage";
    public override string ShortLabel() => BypassArmor ? $"穿透伤害({AmountExpr})" : $"伤害({AmountExpr})";

    public override EffectNode Clone() => new DamageNode
    {
        NodeId = NodeId,
        AmountExpr = AmountExpr,
        BypassArmor = BypassArmor,
        Tags = new List<string>(Tags),
    };
}

public sealed class ApplyStatusNode : EffectNode
{
    /// <summary>slowed | frozen | burning | hypno | hasted</summary>
    [JsonPropertyName("status")] public string Status { get; set; } = "slowed";
    [JsonPropertyName("duration")] public float DurationSeconds { get; set; } = 3.0f;
    [JsonPropertyName("magnitude")] public float Magnitude { get; set; } = 1.0f;
    [JsonPropertyName("required_context_tag")] public string? RequiredContextTag { get; set; }

    public override string TypeName => "apply_status";
    public override string ShortLabel() => $"状态({Status} {DurationSeconds:0.#}s)";

    public override EffectNode Clone() => new ApplyStatusNode
    {
        NodeId = NodeId,
        Status = Status,
        DurationSeconds = DurationSeconds,
        Magnitude = Magnitude,
        RequiredContextTag = RequiredContextTag,
    };
}

public sealed class PushPullNode : EffectNode
{
    /// <summary>knockback | pull_to_origin | random_relocate | swap_position</summary>
    [JsonPropertyName("mode")] public string Mode { get; set; } = "knockback";
    [JsonPropertyName("force")] public float Force { get; set; } = 1.0f;

    public override string TypeName => "push_pull";
    public override string ShortLabel() => Mode switch
    {
        "pull_to_origin" => $"吸聚({Force:0.#})",
        "random_relocate" => "随机换位",
        "swap_position" => "互换位置",
        _ => $"击退({Force:0.#})",
    };

    public override EffectNode Clone() => new PushPullNode { NodeId = NodeId, Mode = Mode, Force = Force };
}

public sealed class SpawnEntityNode : EffectNode
{
    [JsonPropertyName("def_id")] public string? DefId { get; set; }
    /// <summary>Optional dynamic pool: "any_registered" | "any_plant" | "any_zombie" | "sun"</summary>
    [JsonPropertyName("from_pool")] public string? FromPool { get; set; }
    [JsonPropertyName("offset_x")] public float OffsetX { get; set; } = 0f;
    [JsonPropertyName("offset_y")] public float OffsetY { get; set; } = 0f;
    [JsonPropertyName("sun_value")] public float SunValue { get; set; } = 25f;

    public override string TypeName => "spawn_entity";
    public override string ShortLabel() => !string.IsNullOrEmpty(DefId) ? $"生成({DefId})" : $"随机生成({FromPool ?? "any"})";

    public override EffectNode Clone() => new SpawnEntityNode
    {
        NodeId = NodeId,
        DefId = DefId,
        FromPool = FromPool,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
        SunValue = SunValue,
    };
}

public sealed class ConvertNode : EffectNode
{
    [JsonPropertyName("to_def_id")] public string? ToDefId { get; set; }
    /// <summary>Dynamic pool: "any_registered" | "any_projectile" | "any_entity" | "sun"</summary>
    [JsonPropertyName("to_pool")] public string? ToPool { get; set; }
    [JsonPropertyName("to_projectile_visual")] public string? ToProjectileVisual { get; set; }

    public override string TypeName => "convert";
    public override string ShortLabel() => !string.IsNullOrEmpty(ToDefId) ? $"转换→{ToDefId}" : $"转换→{ToPool ?? "随机"}";

    public override EffectNode Clone() => new ConvertNode
    {
        NodeId = NodeId,
        ToDefId = ToDefId,
        ToPool = ToPool,
        ToProjectileVisual = ToProjectileVisual,
    };
}

public sealed class ModifyStatNode : EffectNode
{
    [JsonPropertyName("stat")] public string Stat { get; set; } = "attack_interval";
    [JsonPropertyName("op")] public string Op { get; set; } = "mul"; // add | mul | override
    [JsonPropertyName("value")] public float Value { get; set; } = 0.7f;
    [JsonPropertyName("duration")] public float DurationSeconds { get; set; } = 4.0f;

    public override string TypeName => "modify_stat";
    public override string ShortLabel() => $"改属性({Stat} {Op} {Value:0.##})";

    public override EffectNode Clone() => new ModifyStatNode
    {
        NodeId = NodeId,
        Stat = Stat,
        Op = Op,
        Value = Value,
        DurationSeconds = DurationSeconds,
    };
}

public sealed class StripLayerNode : EffectNode
{
    [JsonPropertyName("required_tag")] public string? RequiredTag { get; set; }
    [JsonPropertyName("eject_as_projectile")] public bool EjectAsProjectile { get; set; } = true;
    [JsonPropertyName("eject_damage")] public float EjectDamage { get; set; } = 60f;

    public override string TypeName => "strip_layer";
    public override string ShortLabel() => EjectAsProjectile ? "剥离护甲并弹出" : "剥离护甲";

    public override EffectNode Clone() => new StripLayerNode
    {
        NodeId = NodeId,
        RequiredTag = RequiredTag,
        EjectAsProjectile = EjectAsProjectile,
        EjectDamage = EjectDamage,
    };
}

// ── Trigger, Phase & Parameterized Behavior Specs ──────────────────────

public sealed class ConditionFilterSpec
{
    [JsonPropertyName("has_target_ahead_range")] public float HasTargetAheadRange { get; set; } = 0f;
    [JsonPropertyName("radius")] public float Radius { get; set; } = 0f;
    [JsonPropertyName("has_tag")] public string? HasTag { get; set; }
    [JsonPropertyName("not_tag")] public string? NotTag { get; set; }
    [JsonPropertyName("chance")] public float Chance { get; set; } = 1.0f;

    public ConditionFilterSpec Clone() => new()
    {
        HasTargetAheadRange = HasTargetAheadRange,
        Radius = Radius,
        HasTag = HasTag,
        NotTag = NotTag,
        Chance = Chance,
    };
}

public sealed class TriggerSpec
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    /// <summary>periodically | on_place | when_damaged | when_layer_destroyed | on_death | on_global_event</summary>
    [JsonPropertyName("on")] public string On { get; set; } = "periodically";
    /// <summary>When on == "on_global_event": projectile_hit | entity_died | zombie_spawned | projectile_fired</summary>
    [JsonPropertyName("event")] public string? EventName { get; set; }
    /// <summary>Optional interval override in seconds; &lt;= 0 uses host StatId.AttackInterval.</summary>
    [JsonPropertyName("interval")] public float IntervalOverride { get; set; } = 0f;
    [JsonPropertyName("when")] public ConditionFilterSpec When { get; set; } = new();
    [JsonPropertyName("root")] public EffectNode? Root { get; set; }
    [JsonIgnore] internal float PeriodicTimer;

    public TriggerSpec Clone() => new()
    {
        Id = Id,
        On = On,
        EventName = EventName,
        IntervalOverride = IntervalOverride,
        When = When.Clone(),
        Root = Root?.Clone(),
    };
}

public sealed class PhaseRuleSpec
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    /// <summary>before_fire | before_projectile_pass_near | before_damage</summary>
    [JsonPropertyName("phase")] public string Phase { get; set; } = "before_fire";
    /// <summary>Explicit ascending execution order (lower runs first, e.g. order 10 before order 20).</summary>
    [JsonPropertyName("order")] public int Order { get; set; } = 10;
    [JsonPropertyName("when")] public ConditionFilterSpec When { get; set; } = new();
    [JsonPropertyName("steps")] public List<ModifyContextNode> Steps { get; set; } = new();

    public PhaseRuleSpec Clone() => new()
    {
        Id = Id,
        Phase = Phase,
        Order = Order,
        When = When.Clone(),
        Steps = Steps.Select(s => (ModifyContextNode)s.Clone()).ToList(),
    };
}

/// <summary>
/// Parameterized reusable continuous behavior components (F-group) so classic multi-phase units
/// require zero species hardcoding in World.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(WalkAndBiteBehavior), "walk_and_bite")]
[JsonDerivedType(typeof(LeapOnceBehavior), "leap_once_over_blocker")]
[JsonDerivedType(typeof(LaneSweepBehavior), "lane_sweep_mechanism")]
public abstract class BehaviorSpec
{
    [JsonIgnore] public abstract string TypeName { get; }
    public abstract BehaviorSpec Clone();
}

public sealed class WalkAndBiteBehavior : BehaviorSpec
{
    [JsonPropertyName("speed_min")] public float SpeedMin { get; set; } = 0.23f;
    [JsonPropertyName("speed_max")] public float SpeedMax { get; set; } = 0.37f;
    [JsonPropertyName("bite_dps")] public float BiteDps { get; set; } = 100f;

    public override string TypeName => "walk_and_bite";
    public override BehaviorSpec Clone() => new WalkAndBiteBehavior { SpeedMin = SpeedMin, SpeedMax = SpeedMax, BiteDps = BiteDps };
}

public sealed class LeapOnceBehavior : BehaviorSpec
{
    [JsonPropertyName("ride_speed_min")] public float RideSpeedMin { get; set; } = 0.89f;
    [JsonPropertyName("ride_speed_max")] public float RideSpeedMax { get; set; } = 0.91f;
    [JsonPropertyName("land_speed_min")] public float LandSpeedMin { get; set; } = 0.23f;
    [JsonPropertyName("land_speed_max")] public float LandSpeedMax { get; set; } = 0.37f;
    [JsonPropertyName("leap_duration")] public float LeapDuration { get; set; } = 0.65f;
    [JsonPropertyName("leap_speed")] public float LeapSpeed { get; set; } = 1.45f;
    [JsonPropertyName("leap_height")] public float LeapHeight { get; set; } = 0.95f;

    public override string TypeName => "leap_once_over_blocker";
    public override BehaviorSpec Clone() => new LeapOnceBehavior
    {
        RideSpeedMin = RideSpeedMin,
        RideSpeedMax = RideSpeedMax,
        LandSpeedMin = LandSpeedMin,
        LandSpeedMax = LandSpeedMax,
        LeapDuration = LeapDuration,
        LeapSpeed = LeapSpeed,
        LeapHeight = LeapHeight,
    };
}

public sealed class LaneSweepBehavior : BehaviorSpec
{
    [JsonPropertyName("trigger_radius")] public float TriggerRadius { get; set; } = 0.55f;
    [JsonPropertyName("sweep_speed")] public float SweepSpeed { get; set; } = 5.5f;
    [JsonPropertyName("kill_radius")] public float KillRadius { get; set; } = 0.58f;

    public override string TypeName => "lane_sweep_mechanism";
    public override BehaviorSpec Clone() => new LaneSweepBehavior
    {
        TriggerRadius = TriggerRadius,
        SweepSpeed = SweepSpeed,
        KillRadius = KillRadius,
    };
}
