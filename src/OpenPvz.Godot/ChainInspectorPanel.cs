// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;

namespace OpenPvz.Godot;

/// <summary>
/// Standalone compact EffectNode-tree inspector &amp; live editor panel.
/// Supports docking on the right of the studio viewport, hiding via F2, or popping out into an independent Godot Window.
/// Renders the focused Entity (or flying ProjectileRecord) directly from its live EffectNode/PhaseRuleSpec tree,
/// lights up executed NodeIds in real time via NodeTraceEvent (SimTime-locked), and supports one-click slot cycling,
/// Before-phase order swapping, in-place mutation, and Pack JSON export.
/// </summary>
public partial class ChainInspectorPanel : PanelContainer
{
    private sealed class NodeCardHandle
    {
        public StyleBoxFlat Style = null!;
        public Color BaseBg;
        public Color BaseBorder;
        public float GlowRemaining;
        public bool LastSucceeded = true;
    }

    private static readonly (string Name, Func<EffectNode> Factory)[] SlotPresets =
    {
        ("弹幕伤害(@projectile)", () => new DamageNode { AmountExpr = "@projectile.damage" }),
        ("3向正弦追踪分裂", () => new ScatterNode
        {
            Count = 3,
            SpreadDeg = 52f,
            Child = new SpawnProjectileNode
            {
                VisualId = "visual:projectile.fire",
                Tags = new List<string> { "pea", "split_child", "fire" },
                DamageExpr = "14",
                Scale = 0.82f,
                LifetimeSeconds = 2.0f,
                Dynamics = new List<DynamicsSpec>
                {
                    new LinearDynamics { Speed = 4.6f },
                    new SineWaveDynamics { Amplitude = 1.2f, Frequency = 8.5f },
                    new HomingDynamics { TurnRate = 4.8f, Range = 3.6f },
                },
                Slots = new ProjectileSlotsSpec { OnHit = new DamageNode { AmountExpr = "@projectile.damage" } },
            },
        }),
        ("黑洞引力场", () => new SpawnZoneNode
        {
            ZoneId = "zone.blackhole",
            VisualId = "visual:zone.blackhole",
            Radius = 1.4f,
            DurationSeconds = 2.0f,
            PullForce = 2.6f,
            PullProjectiles = true,
            Slots = new ZoneSlotsSpec { OnTickEach = new DamageNode { AmountExpr = "10" } },
        }),
        ("全图弹幕异变", () => new BatchSelectNode
        {
            Target = "all_projectiles",
            MaxTargets = 8,
            Slots = new BatchSelectSlotsSpec { ForEach = new ConvertNode { ToPool = "any_projectile" } },
        }),
        ("剥离护甲弹射", () => new StripLayerNode { EjectAsProjectile = true, EjectDamage = 55f }),
        ("冰冻范围爆裂", () => new AreaNode
        {
            Shape = "circle",
            Radius = 1.5f,
            Slots = new AreaSlotsSpec
            {
                ForEach = new SequenceNode
                {
                    Steps = new List<EffectNode>
                    {
                        new DamageNode { AmountExpr = "28" },
                        new ApplyStatusNode { Status = "frozen", DurationSeconds = 1.8f },
                    },
                },
            },
        }),
    };

    private TextureRect _iconPreview = null!;
    private Label _titleLabel = null!;
    private Label _metaLabel = null!;
    private Button _popoutButton = null!;
    private VBoxContainer _treeRoot = null!;
    private Label _traceFeedLabel = null!;

    private readonly Dictionary<string, NodeCardHandle> _nodeCards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _slotPresetCursor = new(StringComparer.Ordinal);
    private readonly Queue<string> _recentFeed = new(4);

    private EntityId _focusedEntityId = EntityId.None;
    private EntityId _focusedProjectileId = EntityId.None;
    private bool _isPoppedOut;
    private float _lastSimTime;

    public event Action? PopoutToggleRequested;
    public event Action<EntityId>? MutateEntityRequested;
    public event Action? RollGlitchSeedRequested;
    public event Action<EntityId>? ExportJsonRequested;
    public event Action<string>? StructureEdited;

    public override void _Ready()
    {
        Theme = UiThemeHelper.GetStudioTheme();
        AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(
            new Color(0.07f, 0.09f, 0.13f, 0.96f),
            new Color(0.24f, 0.36f, 0.48f, 0.92f),
            border: 1,
            radius: 8,
            padH: 10,
            padV: 8));

        var outer = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        outer.AddThemeConstantOverride("separation", 6);
        AddChild(outer);

        // 1. Header bar
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 8);
        outer.AddChild(headerRow);

        _iconPreview = new TextureRect
        {
            CustomMinimumSize = new Vector2(44f, 44f),
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Visible = false,
        };
        headerRow.AddChild(_iconPreview);

        var titleCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titleCol.AddThemeConstantOverride("separation", 2);
        headerRow.AddChild(titleCol);

        _titleLabel = new Label { Text = "链式节点树检视器", ClipText = true };
        _titleLabel.AddThemeFontSizeOverride("font_size", 14);
        _titleLabel.AddThemeColorOverride("font_color", new Color(0.45f, 0.95f, 0.98f));
        titleCol.AddChild(_titleLabel);

        _metaLabel = new Label { Text = "左键点击舞台演员或暂停态弹幕查看实时执行链", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _metaLabel.AddThemeFontSizeOverride("font_size", 11);
        _metaLabel.AddThemeColorOverride("font_color", new Color(0.72f, 0.80f, 0.88f));
        titleCol.AddChild(_metaLabel);

        _popoutButton = new Button { Text = "弹出窗口", TooltipText = "弹出为独立浮窗 / 停靠回右侧" };
        _popoutButton.AddThemeFontSizeOverride("font_size", 11);
        _popoutButton.Pressed += () => PopoutToggleRequested?.Invoke();
        headerRow.AddChild(_popoutButton);

        // 2. Quick action buttons
        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", 5);
        outer.AddChild(actionRow);

        var btnMutate = CreateActionButton("局部变异", new Color(0.32f, 0.16f, 0.44f), new Color(0.78f, 0.36f, 0.98f));
        btnMutate.TooltipText = "往当前演员的 EffectNode 树原地注入新动力学或定时载荷";
        btnMutate.Pressed += () => { if (_focusedEntityId.IsValid) MutateEntityRequested?.Invoke(_focusedEntityId); };
        actionRow.AddChild(btnMutate);

        var btnRoll = CreateActionButton("换种新树", new Color(0.16f, 0.28f, 0.38f), new Color(0.32f, 0.78f, 0.95f));
        btnRoll.TooltipText = "抽取新的 uint32 种子生成一套全新同构错误树";
        btnRoll.Pressed += () => RollGlitchSeedRequested?.Invoke();
        actionRow.AddChild(btnRoll);

        var btnExport = CreateActionButton("导出JSON", new Color(0.16f, 0.30f, 0.22f), new Color(0.36f, 0.84f, 0.52f));
        btnExport.TooltipText = "将当前演员（含现场编辑/变异后的节点树）导出为标准 Pack JSON";
        btnExport.Pressed += () => { if (_focusedEntityId.IsValid) ExportJsonRequested?.Invoke(_focusedEntityId); };
        actionRow.AddChild(btnExport);

        var sep = new HSeparator();
        outer.AddChild(sep);

        // 3. Scrollable recursive tree container
        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        outer.AddChild(scroll);

        _treeRoot = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _treeRoot.AddThemeConstantOverride("separation", 5);
        scroll.AddChild(_treeRoot);

        // 4. Compact execution trace footer
        var footerPanel = new PanelContainer();
        footerPanel.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(
            new Color(0.05f, 0.07f, 0.10f, 0.96f),
            new Color(0.20f, 0.28f, 0.36f, 0.85f),
            border: 1,
            radius: 4,
            padH: 6,
            padV: 4));
        outer.AddChild(footerPanel);

        _traceFeedLabel = new Label
        {
            Text = "实时轨迹: 等待节点触发... (F2 可折叠本面板)",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(0f, 34f),
        };
        _traceFeedLabel.AddThemeFontSizeOverride("font_size", 11);
        _traceFeedLabel.AddThemeColorOverride("font_color", new Color(0.65f, 0.92f, 0.76f));
        footerPanel.AddChild(_traceFeedLabel);
    }

    public void SetPoppedOutState(bool poppedOut)
    {
        _isPoppedOut = poppedOut;
        if (_popoutButton != null)
        {
            _popoutButton.Text = _isPoppedOut ? "停靠右侧" : "弹出窗口";
        }
    }

    public void PushStatusMessage(string msg)
    {
        if (_recentFeed.Count >= 2) _recentFeed.Dequeue();
        _recentFeed.Enqueue(msg);
        if (_traceFeedLabel != null)
        {
            _traceFeedLabel.Text = string.Join("\n", _recentFeed);
        }
    }

    public void InspectEntity(World world, Entity entity, Texture2D? iconTexture = null)
    {
        _focusedEntityId = entity.Id;
        _focusedProjectileId = EntityId.None;

        if (iconTexture != null)
        {
            _iconPreview.Texture = iconTexture;
            _iconPreview.Visible = true;
        }
        else
        {
            _iconPreview.Visible = false;
        }

        var def = world.GetActorDef(entity.DefId);
        string packLabel = !string.IsNullOrWhiteSpace(def?.SourcePackId) ? def.SourcePackId : "runtime";
        _titleLabel.Text = $"{entity.DisplayName}  ({entity.DefId})";
        RefreshEntityHeaderMeta(entity, packLabel);
        RebuildEntityTree(world, entity);
    }

    public void InspectProjectile(ProjectileRecord proj)
    {
        _focusedEntityId = EntityId.None;
        _focusedProjectileId = proj.Id;
        _iconPreview.Visible = false;

        _titleLabel.Text = $"飞行弹幕 {proj.Id}  [深度={proj.PayloadDepth}]";
        _metaLabel.Text = $"伤害={proj.Damage:0.#} · 缩放={proj.Scale:0.##} · 穿透={proj.PierceRemaining} · 坐标={proj.Pos}";
        RebuildProjectileTree(proj);
    }

    public void RefreshLiveMetricsAndTraces(World world, IReadOnlyList<NodeTraceEvent> traces)
    {
        float simDelta = MathF.Max(0f, world.SimTime - _lastSimTime);
        _lastSimTime = world.SimTime;

        // Refresh focused entity or flying projectile metrics without rebuilding the tree
        if (_focusedEntityId.IsValid && world.TryGetEntity(_focusedEntityId) is { } ent)
        {
            var def = world.GetActorDef(ent.DefId);
            RefreshEntityHeaderMeta(ent, def?.SourcePackId ?? "runtime");
        }
        else if (_focusedProjectileId.IsValid)
        {
            if (world.TryGetProjectile(_focusedProjectileId) is { } liveProj)
            {
                _metaLabel.Text = $"伤害={liveProj.Damage:0.#} · 缩放={liveProj.Scale:0.##} · 穿透={liveProj.PierceRemaining} · 坐标={liveProj.Pos}";
            }
            else
            {
                _metaLabel.Text = "该飞行弹幕已命中或消散";
            }
        }

        // Decay existing node glows strictly by SimTime (so Pause freezes exact lit paths!)
        if (simDelta > 0f)
        {
            foreach (var handle in _nodeCards.Values)
            {
                if (handle.GlowRemaining <= 0f) continue;
                handle.GlowRemaining = MathF.Max(0f, handle.GlowRemaining - simDelta);
                ApplyCardGlow(handle);
            }
        }

        // Light up newly traced nodes belonging to the focused actor (or any projectile sourced from it)
        for (int i = 0; i < traces.Count; i++)
        {
            var tr = traces[i];
            if (_focusedEntityId.IsValid && tr.OwnerEntity == _focusedEntityId)
            {
                if (_nodeCards.TryGetValue(tr.NodeId, out var handle))
                {
                    handle.GlowRemaining = 0.85f;
                    handle.LastSucceeded = tr.Succeeded;
                    ApplyCardGlow(handle);
                }

                string mark = tr.Succeeded ? "●" : "○";
                PushStatusMessage($"t={world.SimTime:0.00}s {mark} {tr.Label} (d={tr.Depth})");
            }
        }
    }

    private void RefreshEntityHeaderMeta(Entity entity, string packLabel)
    {
        int liveArmor = entity.ArmorLayers.Count(a => !a.IsDestroyed);
        string armorText = liveArmor > 0 ? $" · 护甲={entity.ArmorLayers.Where(a => !a.IsDestroyed).Sum(a => a.CurrentHp):0}" : "";
        string status = "";
        if (entity.HasTag(EntityTags.Glitched)) status += "[变异]";
        if (entity.HasTag(EntityTags.Frozen)) status += "[冰冻]";
        if (entity.HasTag(EntityTags.Slowed)) status += "[减速]";
        if (entity.HasTag(EntityTags.Burning)) status += "[灼烧]";
        if (entity.HasTag(EntityTags.Hasted)) status += "[加速]";
        _metaLabel.Text = $"来源包:{packLabel} · HP {entity.CurrentHp:0}/{entity.Stats.Get(StatId.MaxHp):0}{armorText} {status}".Trim();
    }

    private void ClearTree()
    {
        _nodeCards.Clear();
        foreach (Node child in _treeRoot.GetChildren())
        {
            child.QueueFree();
        }
    }

    private void RebuildEntityTree(World world, Entity entity)
    {
        ClearTree();

        // Section 1: Explicit-order Before Phases (with live ↑/↓ reorder controls!)
        if (entity.Phases.Count > 0)
        {
            AddSectionHeader($"显式顺序前置阶段 (Before ×{entity.Phases.Count})", new Color(0.98f, 0.72f, 0.24f));
            var ordered = entity.Phases.OrderBy(p => p.Order).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                var phase = ordered[i];
                AddPhaseRuleCard(world, entity, phase, i, ordered.Count);
            }
        }

        // Section 2: Parameterized Behaviors
        if (entity.Behaviors.Count > 0)
        {
            AddSectionHeader($"参数化基础行为 (×{entity.Behaviors.Count})", new Color(0.56f, 0.88f, 0.62f));
            foreach (var b in entity.Behaviors)
            {
                string desc = b switch
                {
                    WalkAndBiteBehavior w => $"行进啃咬 (速 {w.SpeedMin:0.##}~{w.SpeedMax:0.##}, 啃 {w.BiteDps:0}/s)",
                    LeapOnceBehavior l => $"遇阻单次跨越 (骑速 {l.RideSpeedMin:0.##}, 跃高 {l.LeapHeight:0.##})",
                    LaneSweepBehavior s => $"清道扫荡机制 (触发r={s.TriggerRadius:0.##}, 速 {s.SweepSpeed:0.#})",
                    _ => b.TypeName,
                };
                AddInfoBadgeCard(desc, new Color(0.12f, 0.20f, 0.16f), new Color(0.36f, 0.74f, 0.46f));
            }
        }

        // Section 3: Triggers & Recursive EffectNode Trees
        AddSectionHeader($"触发与递归效果树 (Triggers ×{entity.Triggers.Count})", new Color(0.36f, 0.90f, 0.98f));
        if (entity.Triggers.Count == 0)
        {
            AddInfoBadgeCard("该演员暂无触发树 — 点上方「局部变异」即可现场长出链条！", new Color(0.14f, 0.16f, 0.22f), new Color(0.42f, 0.48f, 0.60f));
            return;
        }

        for (int t = 0; t < entity.Triggers.Count; t++)
        {
            var trig = entity.Triggers[t];
            AddTriggerHeader(entity, trig);
            if (trig.Root != null)
            {
                AddEffectNodeCardRecursive(world, entity, trig.Root, parentNode: null, slotName: null, depth: 0);
            }
        }
    }

    private void RebuildProjectileTree(ProjectileRecord proj)
    {
        ClearTree();

        if (proj.Dynamics is { Count: > 0 })
        {
            AddSectionHeader($"叠加动力学 ΣΔv (×{proj.Dynamics.Count})", new Color(0.42f, 0.96f, 0.78f));
            string dynLine = string.Join("  +  ", proj.Dynamics.Select(d => d.Summary()));
            AddInfoBadgeCard(dynLine, new Color(0.10f, 0.22f, 0.22f), new Color(0.26f, 0.86f, 0.78f));
        }

        AddSectionHeader("随弹幕携带的延迟/命中载荷槽", new Color(0.95f, 0.46f, 0.98f));
        if (proj.Slots == null)
        {
            AddInfoBadgeCard("无额外载荷槽", new Color(0.14f, 0.16f, 0.20f), new Color(0.35f, 0.40f, 0.48f));
            return;
        }

        if (proj.Slots.OnHit != null) AddReadOnlyNodeRecursive(proj.Slots.OnHit, "on_hit", 0);
        if (proj.Slots.OnTimer?.Effect != null)
        {
            string firedTag = proj.OnTimerFired ? " (已燃)" : "";
            AddReadOnlyNodeRecursive(proj.Slots.OnTimer.Effect, $"on_timer({proj.Slots.OnTimer.Delay:0.##}s){firedTag}", 0);
        }
        if (proj.Slots.WhileFlying?.Effect != null)
        {
            AddReadOnlyNodeRecursive(proj.Slots.WhileFlying.Effect, $"while_flying({proj.Slots.WhileFlying.Interval:0.##}s)", 0);
        }
        if (proj.Slots.OnExpire != null) AddReadOnlyNodeRecursive(proj.Slots.OnExpire, "on_expire", 0);
    }

    private void AddSectionHeader(string text, Color color)
    {
        var lbl = new Label { Text = $"▸ {text}" };
        lbl.AddThemeFontSizeOverride("font_size", 11);
        lbl.AddThemeColorOverride("font_color", color);
        _treeRoot.AddChild(lbl);
    }

    private void AddInfoBadgeCard(string text, Color bg, Color border)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(bg, border, border: 1, radius: 4, padH: 8, padV: 4));
        var lbl = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        lbl.AddThemeFontSizeOverride("font_size", 11);
        panel.AddChild(lbl);
        _treeRoot.AddChild(panel);
    }

    private void AddPhaseRuleCard(World world, Entity entity, PhaseRuleSpec phase, int orderedIdx, int total)
    {
        var panel = new PanelContainer();
        var baseBg = new Color(0.18f, 0.15f, 0.09f, 0.96f);
        var baseBorder = new Color(0.88f, 0.62f, 0.22f, 0.90f);
        var style = UiThemeHelper.MakeBox(baseBg, baseBorder, border: 1, radius: 5, padH: 8, padV: 5, leftAccent: 4);
        panel.AddThemeStyleboxOverride("panel", style);

        var handle = new NodeCardHandle { Style = style, BaseBg = baseBg, BaseBorder = baseBorder };
        for (int s = 0; s < phase.Steps.Count; s++)
        {
            if (!string.IsNullOrWhiteSpace(phase.Steps[s].NodeId))
            {
                _nodeCards[phase.Steps[s].NodeId] = handle;
            }
        }

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        panel.AddChild(row);

        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddChild(textCol);

        string cond = "";
        if (!string.IsNullOrWhiteSpace(phase.When.HasTag)) cond += $" 含:{phase.When.HasTag}";
        if (!string.IsNullOrWhiteSpace(phase.When.NotTag)) cond += $" 排:{phase.When.NotTag}";
        var head = new Label { Text = $"[order={phase.Order}] {phase.Phase}{cond}" };
        head.AddThemeFontSizeOverride("font_size", 11);
        head.AddThemeColorOverride("font_color", new Color(1.0f, 0.86f, 0.45f));
        textCol.AddChild(head);

        string stepsSummary = string.Join(" → ", phase.Steps.Select(s => s.ShortLabel()));
        var body = new Label { Text = $"{phase.Id}: {stepsSummary}", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        body.AddThemeFontSizeOverride("font_size", 11);
        textCol.AddChild(body);

        if (total > 1)
        {
            var upBtn = new Button { Text = "↑", CustomMinimumSize = new Vector2(24f, 22f), Disabled = orderedIdx == 0 };
            upBtn.Pressed += () => SwapPhaseOrder(world, entity, orderedIdx, orderedIdx - 1);
            row.AddChild(upBtn);

            var dnBtn = new Button { Text = "↓", CustomMinimumSize = new Vector2(24f, 22f), Disabled = orderedIdx == total - 1 };
            dnBtn.Pressed += () => SwapPhaseOrder(world, entity, orderedIdx, orderedIdx + 1);
            row.AddChild(dnBtn);
        }

        _treeRoot.AddChild(panel);
    }

    private void SwapPhaseOrder(World world, Entity entity, int idxA, int idxB)
    {
        if (!entity.Alive || world.TryGetEntity(entity.Id) == null) return;
        var ordered = entity.Phases.OrderBy(p => p.Order).ToList();
        if (idxA < 0 || idxB < 0 || idxA >= ordered.Count || idxB >= ordered.Count) return;

        // If equal orders exist, normalize to distinct ascending steps first so ↑/↓ always moves as intended.
        if (ordered[idxA].Order == ordered[idxB].Order)
        {
            for (int k = 0; k < ordered.Count; k++) ordered[k].Order = (k + 1) * 10;
        }
        (ordered[idxA].Order, ordered[idxB].Order) = (ordered[idxB].Order, ordered[idxA].Order);
        RebuildEntityTree(world, entity);
        StructureEdited?.Invoke($"已调换阶段顺序: {ordered[idxA].Id} ↔ {ordered[idxB].Id}");
    }

    private void AddTriggerHeader(Entity entity, TriggerSpec trig)
    {
        string triggerKind = trig.On switch
        {
            EventNames.Periodically => $"周期({(trig.IntervalOverride > 0f ? trig.IntervalOverride : entity.Stats.Get(StatId.AttackInterval)):0.##}s)",
            EventNames.OnPlace => "登场触发",
            EventNames.WhenDamaged => "受伤触发",
            EventNames.WhenLayerDestroyed => "破甲触发",
            EventNames.OnDeath => "死亡遗言",
            "on_global_event" => $"全局监听({trig.EventName})",
            _ => trig.On,
        };
        string chanceText = trig.When.Chance < 0.999f ? $" · 概率 {trig.When.Chance * 100f:0}%" : "";
        var bar = new PanelContainer();
        bar.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(
            new Color(0.11f, 0.17f, 0.25f, 0.96f),
            new Color(0.28f, 0.62f, 0.88f, 0.90f),
            border: 1,
            radius: 4,
            padH: 8,
            padV: 3));
        var lbl = new Label { Text = $"触发 [{trig.Id}] {triggerKind}{chanceText}" };
        lbl.AddThemeFontSizeOverride("font_size", 11);
        lbl.AddThemeColorOverride("font_color", new Color(0.68f, 0.92f, 1.0f));
        bar.AddChild(lbl);
        _treeRoot.AddChild(bar);
    }

    private void AddEffectNodeCardRecursive(
        World world,
        Entity entity,
        EffectNode node,
        EffectNode? parentNode,
        string? slotName,
        int depth)
    {
        var indentBox = new MarginContainer();
        indentBox.AddThemeConstantOverride("margin_left", Math.Min(depth, 5) * 14);
        _treeRoot.AddChild(indentBox);

        (Color bg, Color border) = GetNodePalette(node);
        var style = UiThemeHelper.MakeBox(bg, border, border: 1, radius: 5, padH: 8, padV: 4, leftAccent: 4);
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", style);
        indentBox.AddChild(card);

        if (!string.IsNullOrWhiteSpace(node.NodeId))
        {
            _nodeCards[node.NodeId] = new NodeCardHandle { Style = style, BaseBg = bg, BaseBorder = border };
        }

        var vcol = new VBoxContainer();
        vcol.AddThemeConstantOverride("separation", 2);
        card.AddChild(vcol);

        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 6);
        vcol.AddChild(topRow);

        string slotPrefix = string.IsNullOrWhiteSpace(slotName) ? "" : $"[{slotName}] ";
        var label = new Label
        {
            Text = $"{slotPrefix}{node.ShortLabel()}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        label.AddThemeFontSizeOverride("font_size", 11);
        topRow.AddChild(label);

        if (parentNode != null && !string.IsNullOrWhiteSpace(slotName))
        {
            var cycleBtn = new Button
            {
                Text = "换槽",
                CustomMinimumSize = new Vector2(40f, 20f),
                TooltipText = "点击切换该插槽挂接的子效果节点（立即生效）",
            };
            cycleBtn.AddThemeFontSizeOverride("font_size", 10);
            string capturedSlot = slotName;
            string cursorKey = $"{parentNode.NodeId}:{capturedSlot}";
            cycleBtn.Pressed += () =>
            {
                if (!entity.Alive || world.TryGetEntity(entity.Id) == null) return;
                int nextIdx = (_slotPresetCursor.TryGetValue(cursorKey, out int cur) ? cur + 1 : 0) % SlotPresets.Length;
                _slotPresetCursor[cursorKey] = nextIdx;
                var preset = SlotPresets[nextIdx];
                if (parentNode.TryReplaceSlot(capturedSlot, preset.Factory()))
                {
                    entity.EnsureInstanceNodeIds();
                    RebuildEntityTree(world, entity);
                    StructureEdited?.Invoke($"已替换 [{capturedSlot}] → {preset.Name}");
                }
            };
            topRow.AddChild(cycleBtn);
        }

        if (node is SpawnProjectileNode sp && sp.Dynamics.Count > 0)
        {
            var dynLbl = new Label
            {
                Text = "ΣΔv: " + string.Join(" + ", sp.Dynamics.Select(d => d.Summary())),
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            dynLbl.AddThemeFontSizeOverride("font_size", 10);
            dynLbl.AddThemeColorOverride("font_color", new Color(0.58f, 0.94f, 0.84f));
            vcol.AddChild(dynLbl);
        }

        foreach (var (childSlot, childNode) in node.EnumerateSlots())
        {
            if (childNode != null)
            {
                AddEffectNodeCardRecursive(world, entity, childNode, node, childSlot, depth + 1);
            }
        }
    }

    private void AddReadOnlyNodeRecursive(EffectNode node, string slotName, int depth)
    {
        var indentBox = new MarginContainer();
        indentBox.AddThemeConstantOverride("margin_left", Math.Min(depth, 5) * 14);
        _treeRoot.AddChild(indentBox);

        (Color bg, Color border) = GetNodePalette(node);
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(bg, border, border: 1, radius: 5, padH: 8, padV: 4, leftAccent: 4));
        indentBox.AddChild(card);

        var lbl = new Label
        {
            Text = $"[{slotName}] {node.ShortLabel()}",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        lbl.AddThemeFontSizeOverride("font_size", 11);
        card.AddChild(lbl);

        foreach (var (childSlot, childNode) in node.EnumerateSlots())
        {
            if (childNode != null) AddReadOnlyNodeRecursive(childNode, childSlot, depth + 1);
        }
    }

    private static (Color Bg, Color Border) GetNodePalette(EffectNode node) => node switch
    {
        SpawnProjectileNode => (new Color(0.10f, 0.18f, 0.24f, 0.96f), new Color(0.28f, 0.80f, 0.98f)),
        ScatterNode or SequenceNode or DelayNode => (new Color(0.16f, 0.14f, 0.24f, 0.96f), new Color(0.66f, 0.50f, 0.96f)),
        SpawnZoneNode or AreaNode => (new Color(0.18f, 0.11f, 0.24f, 0.96f), new Color(0.86f, 0.36f, 0.98f)),
        BatchSelectNode or ConvertNode => (new Color(0.24f, 0.12f, 0.18f, 0.96f), new Color(0.98f, 0.38f, 0.62f)),
        StripLayerNode or PushPullNode => (new Color(0.22f, 0.17f, 0.10f, 0.96f), new Color(0.96f, 0.72f, 0.24f)),
        _ => (new Color(0.12f, 0.19f, 0.15f, 0.96f), new Color(0.36f, 0.84f, 0.52f)),
    };

    private static void ApplyCardGlow(NodeCardHandle handle)
    {
        float t = Math.Clamp(handle.GlowRemaining / 0.85f, 0f, 1f);
        Color glowBorder = handle.LastSucceeded ? new Color(0.28f, 1.0f, 0.94f) : new Color(1.0f, 0.74f, 0.24f);
        Color glowBg = handle.LastSucceeded ? new Color(0.14f, 0.42f, 0.46f, 1f) : new Color(0.36f, 0.26f, 0.10f, 1f);
        handle.Style.BorderColor = handle.BaseBorder.Lerp(glowBorder, t);
        handle.Style.BgColor = handle.BaseBg.Lerp(glowBg, t * 0.90f);
    }

    private static Button CreateActionButton(string text, Color bg, Color border)
    {
        var btn = new Button { Text = text, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        btn.AddThemeFontSizeOverride("font_size", 11);
        btn.AddThemeStyleboxOverride("normal", UiThemeHelper.MakeBox(bg, border, border: 1, radius: 4, padH: 6, padV: 4));
        btn.AddThemeStyleboxOverride("hover", UiThemeHelper.MakeBox(bg.Lightened(0.14f), border.Lightened(0.15f), border: 1, radius: 4, padH: 6, padV: 4));
        return btn;
    }
}
