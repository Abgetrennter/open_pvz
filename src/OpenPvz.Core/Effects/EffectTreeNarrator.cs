// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;

namespace OpenPvz.Core;

public readonly record struct NodeNarrative(string Title, string Detail);

/// <summary>
/// Pure-C# human-readable Simplified Chinese narrator for EffectNode trees, PhaseRuleSpecs,
/// BehaviorSpecs, and live NodeTraceEvents. Keeps ChainInspectorPanel intuitive for both
/// interactive play and video capture without coupling core simulation to UI.
/// </summary>
public static class EffectTreeNarrator
{
    public static string SummarizeEntity(World world, Entity entity)
    {
        var lines = new List<string>(4);

        // 1. Parameterized movement/combat behaviors
        for (int i = 0; i < entity.Behaviors.Count; i++)
        {
            lines.Add("• " + DescribeBehavior(entity.Behaviors[i]));
        }

        // 2. Explicit-order Before phases
        if (entity.Phases.Count > 0)
        {
            var ordered = entity.Phases.OrderBy(p => p.Order).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                var ph = ordered[i];
                lines.Add($"• 顺序 #{ph.Order}：{DescribePhasePlain(ph)}");
            }
        }

        // 3. Triggers & recursive trees
        for (int i = 0; i < entity.Triggers.Count; i++)
        {
            var trig = entity.Triggers[i];
            string whenText = DescribeTriggerHeadline(entity, trig);
            string body = trig.Root != null ? SummarizeNodeInline(trig.Root, entity, depth: 0) : "无动作";
            lines.Add($"• {whenText}：{body}");
        }

        if (lines.Count == 0)
        {
            return "• 纯静态/被动角色，目前没有主动触发连招。点上方「局部变异」可以现场给它长出新效果链！";
        }

        return string.Join("\n", lines);
    }

    public static string SummarizeProjectile(ProjectileRecord proj)
    {
        var lines = new List<string>(3)
        {
            $"• 当前携带 {proj.Damage:0.#} 点伤害，剩余可穿透 {proj.PierceRemaining} 次（当前处于第 {proj.PayloadDepth + 1} 层弹幕派生）。",
        };
        if (proj.Dynamics is { Count: > 0 })
        {
            lines.Add("• 飞行轨迹：" + DescribeDynamicsDetailed(proj.Dynamics));
        }
        if (proj.Slots != null)
        {
            var parts = new List<string>(4);
            if (proj.Slots.OnTimer?.Effect != null)
                parts.Add($"飞行 {proj.Slots.OnTimer.Delay:0.##} 秒后 → {SummarizeNodeInline(proj.Slots.OnTimer.Effect, null, 0, proj.Damage)}");
            if (proj.Slots.WhileFlying?.Effect != null)
                parts.Add($"飞行途中每 {proj.Slots.WhileFlying.Interval:0.##} 秒 → {SummarizeNodeInline(proj.Slots.WhileFlying.Effect, null, 0, proj.Damage)}");
            if (proj.Slots.OnHit != null)
                parts.Add($"命中敌人时 → {SummarizeNodeInline(proj.Slots.OnHit, null, 0, proj.Damage)}");
            if (proj.Slots.OnExpire != null)
                parts.Add($"消散时 → {SummarizeNodeInline(proj.Slots.OnExpire, null, 0, proj.Damage)}");
            if (parts.Count > 0)
            {
                lines.Add("• 随弹携带载荷：" + string.Join("；", parts));
            }
        }
        return string.Join("\n", lines);
    }

    public static string DescribeBehavior(BehaviorSpec behavior) => behavior switch
    {
        WalkAndBiteBehavior w =>
            $"持续行进（{w.SpeedMin:0.##}~{w.SpeedMax:0.##} 格/秒），遇到阻挡目标就停下啃咬（{w.BiteDps:0} 伤/秒）",
        LeapOnceBehavior l =>
            $"高速突进（{l.RideSpeedMin:0.##}~{l.RideSpeedMax:0.##} 格/秒），遇到首个植物立刻腾空跨越（{l.LeapDuration:0.##} 秒），落地后转为普通步行（{l.LandSpeedMin:0.##}~{l.LandSpeedMax:0.##} 格/秒）",
        LaneSweepBehavior s =>
            $"防线兜底机制：僵尸靠近至 {s.TriggerRadius:0.##} 格内自动启动，以 {s.SweepSpeed:0.#} 格/秒横扫整行并清除沿途僵尸",
        _ => behavior.TypeName,
    };

    public static string DescribePhasePlain(PhaseRuleSpec phase)
    {
        string timing = phase.Phase.ToLowerInvariant() switch
        {
            "before_projectile_pass_near" => $"弹幕飞经附近（半径 {(phase.When.Radius > 0f ? phase.When.Radius : 0.5f):0.##} 格）时",
            "before_fire" => "发射弹幕瞬间",
            "before_damage" => "伤害结算前",
            _ => phase.Phase,
        };
        string cond = DescribeConditionPlain(phase.When);
        string ops = string.Join("，且", phase.Steps.Select(DescribeModifyContext));
        return string.IsNullOrEmpty(cond)
            ? $"{timing}：{ops}"
            : $"{timing}（仅当{cond}）：{ops}";
    }

    public static string DescribeTriggerHeadline(Entity? entity, TriggerSpec trig)
    {
        string baseWhen = trig.On switch
        {
            EventNames.Periodically =>
                $"每 {(trig.IntervalOverride > 0f ? trig.IntervalOverride : (entity?.Stats.Get(StatId.AttackInterval) ?? 1.5f)):0.##} 秒",
            EventNames.OnPlace => "刚被种下登场时",
            EventNames.WhenDamaged => "自身受到伤害时",
            EventNames.WhenLayerDestroyed => "自身护甲被击碎时",
            EventNames.OnDeath => "自身阵亡遗言时",
            "on_global_event" => trig.EventName switch
            {
                EventNames.ProjectileHit => "场上任意弹幕命中时",
                EventNames.EntityDied => "场上任意单位阵亡时",
                EventNames.ZombieSpawned => "场上有新僵尸出现时",
                EventNames.ProjectileFired => "场上任意弹幕发射时",
                _ => $"全局事件({trig.EventName})",
            },
            _ => trig.On,
        };

        var extras = new List<string>(3);
        if (trig.When.HasTargetAheadRange > 0f)
        {
            extras.Add($"前方 {trig.When.HasTargetAheadRange:0.#} 格内有敌人");
        }
        string condTags = DescribeConditionPlain(trig.When);
        if (!string.IsNullOrEmpty(condTags)) extras.Add(condTags);
        if (trig.When.Chance < 0.999f)
        {
            extras.Add($"{trig.When.Chance * 100f:0}% 概率触发");
        }

        return extras.Count > 0 ? $"{baseWhen}（{string.Join("，", extras)}）" : baseWhen;
    }

    public static string DescribeSlotRole(string slotName, EffectNode? parent)
    {
        if (slotName == "on_hit") return "命中敌人时";
        if (slotName == "on_expire") return "弹幕消散时";
        if (slotName == "for_each") return "对范围内每个目标";
        if (slotName == "after") return "结算完毕后";
        if (slotName == "on_tick_each") return "场域每次脉动时";
        if (slotName == "child")
        {
            return parent switch
            {
                ScatterNode => "齐射内容",
                DelayNode => "到期后执行",
                _ => "子效果",
            };
        }
        if (slotName.StartsWith("on_timer(", StringComparison.Ordinal) && slotName.EndsWith(")", StringComparison.Ordinal))
        {
            string delay = slotName["on_timer(".Length..^1].Replace("s", " 秒");
            return $"飞行 {delay}后";
        }
        if (slotName.StartsWith("while_flying(", StringComparison.Ordinal) && slotName.EndsWith(")", StringComparison.Ordinal))
        {
            string interval = slotName["while_flying(".Length..^1].Replace("s", " 秒");
            return $"飞行中每 {interval}";
        }
        if (slotName.StartsWith("step[", StringComparison.Ordinal) && slotName.EndsWith("]", StringComparison.Ordinal) &&
            int.TryParse(slotName[5..^1], out int idx))
        {
            bool isChain = parent is SequenceNode { ChainMode: true };
            return isChain ? $"连锁第 {idx + 1} 步" : $"第 {idx + 1} 步";
        }
        return slotName;
    }

    public static NodeNarrative DescribeNodeCard(EffectNode node, Entity? owner, float? projectileDamage = null)
    {
        switch (node)
        {
            case ScatterNode sc:
                return sc.RingMode
                    ? new NodeNarrative($"360° 环形齐射 {sc.Count} 发", "同时朝四周均匀发射下方内容，互不阻塞")
                    : new NodeNarrative($"扇形齐射 {sc.Count} 发（展开 {sc.SpreadDeg:0}°）", "在前方扇面内同时多方向发射下方内容");

            case SpawnProjectileNode sp:
            {
                string visName = TranslateProjectileVisual(sp.VisualId);
                string dmgDesc = FormatDamageExpression(sp.DamageExpr, owner, projectileDamage);
                string pierceText = sp.Pierce > 1 ? $"可连续穿透 {sp.Pierce} 名敌人" : "命中 1 名敌人后消散";
                string dynText = sp.Dynamics.Count > 0 ? DescribeDynamicsDetailed(sp.Dynamics) : "直线飞行";
                return new NodeNarrative(
                    $"发射「{visName}」",
                    $"单发伤害 {dmgDesc} · {pierceText} · 最长飞行 {sp.LifetimeSeconds:0.#} 秒\n飞行轨迹：{dynText}");
            }

            case SequenceNode seq:
                return seq.ChainMode
                    ? new NodeNarrative($"多米诺连锁（共 {seq.Steps.Count} 步）", "按顺序依次执行；只要某一步没生效，后面的步骤就会当场中断")
                    : new NodeNarrative($"依次执行 {seq.Steps.Count} 个动作", "从第 1 步到最后一步顺序结算，前一步失败不影响下一步");

            case DelayNode d:
                return new NodeNarrative($"延迟 {d.DelaySeconds:0.##} 秒后触发", "等待指定时间后，在原地继续执行下方效果");

            case SpawnZoneNode z:
            {
                string zoneName = TranslateZoneName(z.ZoneId);
                var effects = new List<string>(3) { $"半径 {z.Radius:0.##} 格，持续 {z.DurationSeconds:0.#} 秒" };
                if (MathF.Abs(z.PullForce) > 0.01f)
                {
                    effects.Add($"向中心强力吸扯僵尸{(z.PullProjectiles ? "与飞行弹幕" : "")}（吸力 {z.PullForce:0.#}）");
                }
                if (MathF.Abs(z.MoveSpeedMul - 1f) > 0.01f)
                {
                    effects.Add($"范围内移速变为 {z.MoveSpeedMul * 100f:0}%");
                }
                if (z.ExcludeTags.Count > 0)
                {
                    effects.Add($"对{TranslateTagList(z.ExcludeTags)}无效");
                }
                return new NodeNarrative($"展开「{zoneName}」", string.Join("；", effects));
            }

            case AreaNode a:
            {
                string shapeText = a.Shape.ToLowerInvariant() switch
                {
                    "global" => "覆盖整个舞台",
                    "line" => $"整行横扫（宽 {a.Width:0.#} 格）",
                    "cone" => $"前方 {a.AngleDeg:0}° 扇形（半径 {a.Radius:0.#} 格）",
                    _ => $"圆形范围（半径 {a.Radius:0.#} 格）",
                };
                string teamText = TranslateTeamFilter(a.TeamFilter);
                string tagText = !string.IsNullOrWhiteSpace(a.RequiredTag) ? $"且带「{TranslateTag(a.RequiredTag)}」标签的" : "";
                return new NodeNarrative($"范围扫描：{shapeText}", $"找出范围内所有{tagText}{teamText}，逐一执行下方效果");
            }

            case BatchSelectNode b:
            {
                string targetText = TranslateBatchTarget(b.Target);
                string tagText = !string.IsNullOrWhiteSpace(b.RequiredTag) ? $"带「{TranslateTag(b.RequiredTag)}」的" : "";
                return new NodeNarrative($"全图批量选中（最多 {b.MaxTargets} 个{targetText}）", $"跨越全屏一次性筛选{tagText}{targetText}，逐个执行下方动作");
            }

            case DamageNode dmg:
            {
                string amtShort = FormatDamageAmountShort(dmg.AmountExpr, owner, projectileDamage, out string sourceNote);
                string armorNote = dmg.BypassArmor
                    ? "穿透伤害：直接扣除本体生命，无视路障等外层护甲"
                    : "常规伤害：优先消耗外层护甲，击碎后再扣本体生命";
                string detail = string.IsNullOrEmpty(sourceNote) ? armorNote : $"{sourceNote}；{armorNote}";
                return new NodeNarrative(dmg.BypassArmor ? $"造成 {amtShort} 穿透伤害" : $"造成 {amtShort} 伤害", detail);
            }

            case ApplyStatusNode st:
            {
                string name = TranslateStatus(st.Status);
                string explain = TranslateStatusExplanation(st.Status);
                string req = !string.IsNullOrWhiteSpace(st.RequiredContextTag)
                    ? $"（前提：弹幕仍保留「{TranslateTag(st.RequiredContextTag)}」属性，被融化后不生效）"
                    : "";
                return new NodeNarrative($"附加「{name}」状态（持续 {st.DurationSeconds:0.#} 秒）", $"{explain}{req}");
            }

            case StripLayerNode strip:
            {
                string req = !string.IsNullOrWhiteSpace(strip.RequiredTag) ? $"带「{TranslateTag(strip.RequiredTag)}」的" : "";
                return strip.EjectAsProjectile
                    ? new NodeNarrative("剥离护甲并弹射反击", $"扯掉目标最外层{req}护甲，化作 {strip.EjectDamage:0.#} 伤反弹金属弹向前飞出（目标无护甲则跳过）")
                    : new NodeNarrative("直接剥离外层护甲", $"瞬间清除目标最外层{req}护甲（目标无护甲则跳过）");
            }

            case PushPullNode pp:
                return pp.Mode.ToLowerInvariant() switch
                {
                    "pull_to_origin" => new NodeNarrative($"将目标向中心吸聚（力度 {pp.Force:0.#}）", "把命中的敌方单位拉向触发中心，便于集中聚怪"),
                    "random_relocate" => new NodeNarrative("随机空间传送换位", "把目标随机传送到其他行与附近位置，打乱阵型"),
                    "swap_position" => new NodeNarrative("与目标互换位置", "双方瞬间交换场上坐标（固定植物与小推车不参与）"),
                    _ => new NodeNarrative($"击退目标（力度 {pp.Force:0.#}）", "把目标沿来路强行推回一段距离"),
                };

            case SpawnEntityNode se:
            {
                if (string.Equals(se.FromPool, "sun", StringComparison.OrdinalIgnoreCase))
                {
                    return new NodeNarrative($"产出 {se.SunValue:0} 点阳光", "在原地弹出可收集阳光球");
                }
                if (!string.IsNullOrWhiteSpace(se.DefId))
                {
                    return new NodeNarrative($"原地召唤「{se.DefId}」", "直接在当前位置生成指定单位或掉落物");
                }
                return new NodeNarrative($"跨包随机召唤（{TranslatePool(se.FromPool)}）", "从所有已加载扩展包中随机挑一个单位原地召唤出来");
            }

            case ConvertNode conv:
            {
                if (!string.IsNullOrWhiteSpace(conv.ToProjectileVisual) ||
                    string.Equals(conv.ToPool, "any_projectile", StringComparison.OrdinalIgnoreCase))
                {
                    return new NodeNarrative("弹幕异变强化", "将目标弹幕原地转为炽热变异弹（伤害 ×1.4、体型 ×1.25、附带火焰属性）");
                }
                string dest = !string.IsNullOrWhiteSpace(conv.ToDefId) ? $"「{conv.ToDefId}」" : TranslatePool(conv.ToPool);
                return new NodeNarrative($"原地变异转换为{dest}", "移除原目标并在同一位置替换成新单位（小推车等受保护机制免疫）");
            }

            case ModifyStatNode ms:
            {
                string statName = TranslateStat(ms.Stat);
                string opText = ms.Op.ToLowerInvariant() switch
                {
                    "add" => $"{(ms.Value >= 0 ? "+" : "")}{ms.Value:0.##}",
                    "override" => $"直接改为 {ms.Value:0.##}",
                    _ => $"×{ms.Value:0.##}",
                };
                string dur = ms.DurationSeconds > 0f ? $"持续 {ms.DurationSeconds:0.#} 秒" : "永久生效";
                return new NodeNarrative($"修改属性：{statName} {opText}", $"给目标施加临时属性增益/减益（{dur}，防变异机制免疫）");
            }

            case ModifyContextNode mc:
                return new NodeNarrative("改写上下文参数", DescribeModifyContext(mc));

            default:
                return new NodeNarrative(node.ShortLabel(), node.TypeName);
        }
    }

    public static string DescribeTraceFeedLine(float simTime, in NodeTraceEvent tr, EffectNode? matchedNode, Entity? owner)
    {
        string title = matchedNode != null
            ? DescribeNodeCard(matchedNode, owner).Title
            : tr.Label;
        string verdict = tr.Succeeded ? "✓ 触发成功" : "× 未满足条件/跳过";
        return $"{simTime:0.00}秒 {verdict}：{title}";
    }

    public static string DescribeDynamicsDetailed(IReadOnlyList<DynamicsSpec> list)
    {
        var parts = new List<string>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            parts.Add(list[i] switch
            {
                LinearDynamics l => MathF.Abs(l.Accel) > 0.01f
                    ? $"直线({l.Speed:0.#}格/秒, 加速度{l.Accel:+0.#;-0.#})"
                    : $"直线({l.Speed:0.#}格/秒)",
                SineWaveDynamics s => $"蛇形波动(摆幅{s.Amplitude:0.#}格)",
                HomingDynamics h => $"自动追踪({h.Range:0.#}格内锁敌)",
                OrbitDynamics o => $"环绕公转(半径{o.Radius:0.#}格)",
                GravityWellDynamics g => g.Repel ? $"排斥偏转(半径{g.Radius:0.#}格)" : $"引力弯曲(半径{g.Radius:0.#}格)",
                BounceDynamics b => b.BounceTargets ? $"撞墙/撞敌反弹(最多{b.MaxBounces}次)" : $"边界反弹(最多{b.MaxBounces}次)",
                _ => list[i].Summary(),
            });
        }
        return string.Join(" + ", parts);
    }

    public static string DescribeModifyContext(ModifyContextNode mod)
    {
        if (mod.Cancel) return "直接拦截并取消该次动作";
        var parts = new List<string>(5);
        if (MathF.Abs(mod.DamageMul - 1f) > 0.001f) parts.Add($"伤害 ×{mod.DamageMul:0.##}");
        if (MathF.Abs(mod.DamageAdd) > 0.001f) parts.Add($"伤害 {(mod.DamageAdd > 0 ? "+" : "")}{mod.DamageAdd:0.#}");
        if (MathF.Abs(mod.ScaleMul - 1f) > 0.001f) parts.Add($"体型 ×{mod.ScaleMul:0.##}");
        if (MathF.Abs(mod.SpeedMul - 1f) > 0.001f) parts.Add($"速度 ×{mod.SpeedMul:0.##}");
        if (mod.AddTags.Count > 0) parts.Add($"附加「{TranslateTagList(mod.AddTags)}」属性");
        if (mod.RemoveTags.Count > 0) parts.Add($"移除「{TranslateTagList(mod.RemoveTags)}」属性");
        if (!string.IsNullOrWhiteSpace(mod.SetVisualId)) parts.Add($"外观变为「{TranslateProjectileVisual(mod.SetVisualId!)}」");
        return parts.Count > 0 ? string.Join("、", parts) : "保持原样透传";
    }

    private static string SummarizeNodeInline(EffectNode node, Entity? owner, int depth, float? projDmg = null)
    {
        if (depth >= 3) return DescribeNodeCard(node, owner, projDmg).Title;

        switch (node)
        {
            case ScatterNode sc when sc.Child != null:
                string mode = sc.RingMode ? $"环形齐射 {sc.Count} 发" : $"扇形齐射 {sc.Count} 发";
                return $"{mode} → {SummarizeNodeInline(sc.Child, owner, depth + 1, projDmg)}";

            case SpawnProjectileNode sp:
            {
                string vis = TranslateProjectileVisual(sp.VisualId);
                string dyn = sp.Dynamics.Count > 1 ? $"（{DescribeDynamicsDetailed(sp.Dynamics)}）" : "";
                var extras = new List<string>(2);
                if (sp.Slots.OnTimer?.Effect != null)
                    extras.Add($"飞 {sp.Slots.OnTimer.Delay:0.##} 秒后{DescribeNodeCard(sp.Slots.OnTimer.Effect, owner, projDmg).Title}");
                if (sp.Slots.OnHit != null)
                    extras.Add($"命中{SummarizeNodeInline(sp.Slots.OnHit, owner, depth + 1, projDmg)}");
                return extras.Count > 0
                    ? $"发射{vis}{dyn}，{string.Join("；", extras)}"
                    : $"发射{vis}{dyn}";
            }

            case SequenceNode seq:
                string sep = seq.ChainMode ? " → 若成功继续 " : " + ";
                return string.Join(sep, seq.Steps.Select(s => SummarizeNodeInline(s, owner, depth + 1, projDmg)));

            case AreaNode a when a.Slots.ForEach != null:
                return $"范围内{SummarizeNodeInline(a.Slots.ForEach, owner, depth + 1, projDmg)}";

            case BatchSelectNode b when b.Slots.ForEach != null:
                return $"全图挑最多 {b.MaxTargets} 个{TranslateBatchTarget(b.Target)}{DescribeNodeCard(b.Slots.ForEach, owner, projDmg).Title}";

            default:
                return DescribeNodeCard(node, owner, projDmg).Title;
        }
    }

    private static string FormatDamageAmountShort(string? expr, Entity? owner, float? projectileDamage, out string sourceNote)
    {
        string trimmed = (expr ?? "").Trim();
        if (string.Equals(trimmed, "@projectile.damage", StringComparison.OrdinalIgnoreCase))
        {
            sourceNote = "数值继承当前弹幕实时伤害（受火炬等增伤影响）";
            return projectileDamage.HasValue
                ? $"{projectileDamage.Value:0.#} 点"
                : (owner != null ? $"{owner.Stats.Get(StatId.Damage):0.#} 点" : "实时");
        }
        if (string.Equals(trimmed, "@stat.damage", StringComparison.OrdinalIgnoreCase))
        {
            sourceNote = projectileDamage.HasValue
                ? "数值随火炬等弹幕增伤同步变化"
                : "数值随本单位实时攻击力变化";
            return projectileDamage.HasValue
                ? $"{projectileDamage.Value:0.#} 点"
                : (owner != null ? $"{owner.Stats.Get(StatId.Damage):0.#} 点" : "自身攻击力");
        }
        sourceNote = "";
        if (float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out float literal))
        {
            return $"{literal:0.#} 点";
        }
        return $"{EffectExecutor.ResolveExpression(trimmed, owner, 20f):0.#} 点";
    }

    private static string FormatDamageExpression(string? expr, Entity? owner, float? projectileDamage)
    {
        string trimmed = (expr ?? "").Trim();
        if (string.Equals(trimmed, "@projectile.damage", StringComparison.OrdinalIgnoreCase))
        {
            return projectileDamage.HasValue
                ? $"{projectileDamage.Value:0.#} 点（继承弹幕实时伤害）"
                : (owner != null ? $"弹幕实时伤害（当前基线 {owner.Stats.Get(StatId.Damage):0.#} 点）" : "弹幕实时伤害");
        }
        if (string.Equals(trimmed, "@stat.damage", StringComparison.OrdinalIgnoreCase))
        {
            if (projectileDamage.HasValue) return $"{projectileDamage.Value:0.#} 点（随火炬等增伤变化）";
            return owner != null
                ? $"{owner.Stats.Get(StatId.Damage):0.#} 点（随自身攻击力变化）"
                : "随自身攻击力变化";
        }
        if (float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out float literal))
        {
            return $"{literal:0.#} 点";
        }
        return $"{EffectExecutor.ResolveExpression(trimmed, owner, 20f):0.#} 点";
    }

    private static string DescribeConditionPlain(ConditionFilterSpec when)
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(when.HasTag))
        {
            parts.Add($"带有「{TranslateTagCsv(when.HasTag)}」");
        }
        if (!string.IsNullOrWhiteSpace(when.NotTag))
        {
            parts.Add($"不带「{TranslateTagCsv(when.NotTag)}」");
        }
        return string.Join("且", parts);
    }

    private static string TranslateTagCsv(string csv)
    {
        var items = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join("/", items.Select(TranslateTag));
    }

    private static string TranslateTagList(IReadOnlyList<string> tags) =>
        string.Join("/", tags.Select(TranslateTag));

    private static string TranslateTag(string tag) => tag.Trim().ToLowerInvariant() switch
    {
        "pea" => "豌豆",
        "ice" => "冰冻",
        "fire" => "火焰",
        "electric" => "虚空电击",
        "metal" => "金属",
        "plant" => "植物",
        "zombie" => "僵尸",
        "glitched" => "故障变异",
        "split_child" => "分裂子体",
        "vehicle" => "载具",
        "sun" => "阳光",
        "protected_from_glitch" => "防变异保护",
        "plastic" => "塑料",
        "cone" => "路障",
        _ => tag,
    };

    private static string TranslateProjectileVisual(string visualId)
    {
        string low = visualId.ToLowerInvariant();
        if (low.Contains("fire")) return "火焰豌豆";
        if (low.Contains("snow") || low.Contains("ice")) return "寒冰豌豆";
        if (low.Contains("orb") || low.Contains("glitch")) return "虚空能量球";
        if (low.Contains("metal")) return "反弹护甲碎片";
        return "豌豆弹幕";
    }

    private static string TranslateZoneName(string zoneId)
    {
        string low = zoneId.ToLowerInvariant();
        if (low.Contains("blackhole")) return "黑洞引力场";
        if (low.Contains("haste")) return "疾风加速场";
        if (low.Contains("ice")) return "冰霜减速场";
        return $"场域({zoneId})";
    }

    public static string TranslateStatus(string status) => status.ToLowerInvariant() switch
    {
        "slowed" => "减速",
        "frozen" => "完全冰冻",
        "burning" => "持续灼烧",
        "hypno" => "魅惑反水",
        "hasted" => "急速",
        _ => status,
    };

    private static string TranslateStatusExplanation(string status) => status.ToLowerInvariant() switch
    {
        "slowed" => "使目标移动速度减半",
        "frozen" => "彻底定身，暂停移动与攻击（含半空中的海豚跳跃）",
        "burning" => "每 0.5 秒造成 15 点火焰穿透伤害",
        "hypno" => "让僵尸掉头叛变，反向啃咬其他僵尸",
        "hasted" => "同时提升目标的移动速度与出手频率",
        _ => "施加对应异常状态",
    };

    private static string TranslateTeamFilter(string teamFilter) => teamFilter.ToLowerInvariant() switch
    {
        "ally" => "友方单位",
        "any" => "任意单位",
        _ => "敌方单位",
    };

    private static string TranslateBatchTarget(string target) => target.ToLowerInvariant() switch
    {
        "all_projectiles" => "飞行弹幕",
        "all_enemies" => "敌方单位",
        "all_allies" => "友方单位",
        "all_collectibles" => "掉落物",
        _ => "场上单位",
    };

    private static string TranslatePool(string? pool) => (pool ?? "any_registered").ToLowerInvariant() switch
    {
        "any_plant" => "任意已加载植物",
        "any_zombie" => "任意已加载僵尸",
        "sun" => "阳光掉落物",
        "any_projectile" => "强化变异弹幕",
        _ => "跨包随机单位",
    };

    private static string TranslateStat(string stat) => stat.ToLowerInvariant() switch
    {
        "max_hp" => "最大生命值",
        "move_speed" => "移动速度",
        "attack_interval" => "出手间隔",
        "damage" => "攻击力",
        "bite_dps" => "啃咬秒伤",
        _ => stat,
    };
}
