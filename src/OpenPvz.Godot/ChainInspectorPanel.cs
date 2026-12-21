// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;

namespace OpenPvz.Godot;

/// <summary>
/// Standalone human-readable EffectNode-tree inspector &amp; live editor panel.
/// Displays a plain-Chinese summary card on top plus detailed per-node cards (no raw internal tags),
/// lights up executed NodeIds in real time via NodeTraceEvent (SimTime-locked, freezes on pause)
/// with explicit "✓ 刚触发 / × 跳过" badges, and supports one-click slot cycling, Before-phase
/// order swapping, in-place mutation, Window pop-out, F2 hide, and Pack JSON export.
/// </summary>
public partial class ChainInspectorPanel : PanelContainer
{
    private sealed class NodeCardHandle
    {
        public StyleBoxFlat Style = null!;
        public Label? StatusBadge;
        public EffectNode? Node;
        public Color BaseBg;
        public Color BaseBorder;
        public float GlowRemaining;
        public bool LastSucceeded = true;
    }

    private static readonly (string Name, Func<EffectNode> Factory)[] SlotPresets =
    {
        ("弹幕伤害(随增伤变化)", () => new DamageNode { AmountExpr = "@projectile.damage" }),
        ("3向蛇形追踪火焰分裂", () => new ScatterNode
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
        ("黑洞引力场(吸怪+吸弹)", () => new SpawnZoneNode
        {
            ZoneId = "zone.blackhole",
            VisualId = "visual:zone.blackhole",
            Radius = 1.4f,
            DurationSeconds = 2.0f,
            PullForce = 2.6f,
            PullProjectiles = true,
            Slots = new ZoneSlotsSpec { OnTickEach = new DamageNode { AmountExpr = "10" } },
        }),
        ("全图弹幕批量异变", () => new BatchSelectNode
        {
            Target = "all_projectiles",
            MaxTargets = 8,
            Slots = new BatchSelectSlotsSpec { ForEach = new ConvertNode { ToPool = "any_projectile" } },
        }),
        ("剥离护甲并弹射反击", () => new StripLayerNode { EjectAsProjectile = true, EjectDamage = 55f }),
        ("冰冻范围爆裂(定身)", () => new AreaNode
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

        _titleLabel = new Label { Text = "效果链解读面板", ClipText = true };
        _titleLabel.AddThemeFontSizeOverride("font_size", 14);
        _titleLabel.AddThemeColorOverride("font_color", new Color(0.45f, 0.95f, 0.98f));
        titleCol.AddChild(_titleLabel);

        _metaLabel = new Label { Text = "左键点击草坪上的任意单位（或暂停后点弹幕）即可查看详情", AutowrapMode = TextServer.AutowrapMode.WordSmart };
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
        btnMutate.TooltipText = "原地给当前单位追加新轨迹或定时黑洞/分裂载荷";
        btnMutate.Pressed += () => { if (_focusedEntityId.IsValid) MutateEntityRequested?.Invoke(_focusedEntityId); };
        actionRow.AddChild(btnMutate);

        var btnRoll = CreateActionButton("换种新树", new Color(0.16f, 0.28f, 0.38f), new Color(0.32f, 0.78f, 0.95f));
        btnRoll.TooltipText = "换一颗随机种子生成全新的错误树卡牌";
        btnRoll.Pressed += () => RollGlitchSeedRequested?.Invoke();
        actionRow.AddChild(btnRoll);

        var btnExport = CreateActionButton("导出JSON", new Color(0.16f, 0.30f, 0.22f), new Color(0.36f, 0.84f, 0.52f));
        btnExport.TooltipText = "将当前单位（含现场修改后的连招）导出为标准扩展包 JSON";
        btnExport.Pressed += () => { if (_focusedEntityId.IsValid) ExportJsonRequested?.Invoke(_focusedEntityId); };
        actionRow.AddChild(btnExport);

        outer.AddChild(new HSeparator());

        // 3. Scrollable summary + detailed node tree
        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        outer.AddChild(scroll);

        _treeRoot = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _treeRoot.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(_treeRoot);

        // 4. Live execution trace footer (plain Chinese)
        var footerPanel = new PanelContainer();
        footerPanel.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(
            new Color(0.05f, 0.07f, 0.10f, 0.96f),
            new Color(0.20f, 0.28f, 0.36f, 0.85f),
            border: 1,
            radius: 4,
            padH: 7,
            padV: 5));
        outer.AddChild(footerPanel);

        _traceFeedLabel = new Label
        {
            Text = "实时播报：等待下一次出手或触发…（青灯=成功，橙灯=未满足条件跳过，F2 可隐藏本面板）",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(0f, 36f),
        };
        _traceFeedLabel.AddThemeFontSizeOverride("font_size", 11);
        _traceFeedLabel.AddThemeColorOverride("font_color", new Color(0.70f, 0.94f, 0.80f));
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
        string packLabel = !string.IsNullOrWhiteSpace(def?.SourcePackId) ? def.SourcePackId : "运行时";
        _titleLabel.Text = $"{entity.DisplayName}  ({entity.DefId})";
        RefreshEntityHeaderMeta(entity, packLabel);
        RebuildEntityTree(world, entity);
    }

    public void InspectProjectile(ProjectileRecord proj)
    {
        _focusedEntityId = EntityId.None;
        _focusedProjectileId = proj.Id;
        _iconPreview.Visible = false;

        _titleLabel.Text = $"飞行中弹幕 {proj.Id}（第 {proj.PayloadDepth + 1} 层派生）";
        _metaLabel.Text = $"当前伤害 {proj.Damage:0.#} · 体型 ×{proj.Scale:0.##} · 剩余穿透 {proj.PierceRemaining} 次";
        RebuildProjectileTree(proj);
    }

    public void RefreshLiveMetricsAndTraces(World world, IReadOnlyList<NodeTraceEvent> traces)
    {
        float simDelta = MathF.Max(0f, world.SimTime - _lastSimTime);
        _lastSimTime = world.SimTime;

        Entity? focusedEntity = null;
        if (_focusedEntityId.IsValid && world.TryGetEntity(_focusedEntityId) is { } ent)
        {
            focusedEntity = ent;
            var def = world.GetActorDef(ent.DefId);
            RefreshEntityHeaderMeta(ent, def?.SourcePackId ?? "运行时");
        }
        else if (_focusedProjectileId.IsValid)
        {
            if (world.TryGetProjectile(_focusedProjectileId) is { } liveProj)
            {
                _metaLabel.Text = $"当前伤害 {liveProj.Damage:0.#} · 体型 ×{liveProj.Scale:0.##} · 剩余穿透 {liveProj.PierceRemaining} 次";
            }
            else
            {
                _metaLabel.Text = "该飞行弹幕已命中目标或消散";
            }
        }

        // Decay existing node glows strictly by SimTime (so Pause freezes the exact lit path!)
        if (simDelta > 0f)
        {
            foreach (var handle in _nodeCards.Values)
            {
                if (handle.GlowRemaining <= 0f) continue;
                handle.GlowRemaining = MathF.Max(0f, handle.GlowRemaining - simDelta);
                ApplyCardGlow(handle);
            }
        }

        // Light up newly traced nodes belonging to the focused actor with clear Chinese status badges
        for (int i = 0; i < traces.Count; i++)
        {
            var tr = traces[i];
            if (_focusedEntityId.IsValid && tr.OwnerEntity == _focusedEntityId)
            {
                EffectNode? matchedNode = null;
                if (_nodeCards.TryGetValue(tr.NodeId, out var handle))
                {
                    handle.GlowRemaining = 0.90f;
                    handle.LastSucceeded = tr.Succeeded;
                    matchedNode = handle.Node;
                    ApplyCardGlow(handle);
                }

                PushStatusMessage(EffectTreeNarrator.DescribeTraceFeedLine(world.SimTime, tr, matchedNode, focusedEntity));
            }
        }
    }

    private void RefreshEntityHeaderMeta(Entity entity, string packLabel)
    {
        int liveArmor = entity.ArmorLayers.Count(a => !a.IsDestroyed);
        string armorText = liveArmor > 0 ? $" · 护甲 {entity.ArmorLayers.Where(a => !a.IsDestroyed).Sum(a => a.CurrentHp):0}" : "";
        string status = "";
        if (entity.HasTag(EntityTags.Glitched)) status += " [已变异]";
        if (entity.HasTag(EntityTags.Frozen)) status += " [冰冻]";
        if (entity.HasTag(EntityTags.Slowed)) status += " [减速]";
        if (entity.HasTag(EntityTags.Burning)) status += " [灼烧]";
        if (entity.HasTag(EntityTags.Hasted)) status += " [加速]";
        _metaLabel.Text = $"扩展包:{packLabel} · 生命 {entity.CurrentHp:0}/{entity.Stats.Get(StatId.MaxHp):0}{armorText}{status}";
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

        // 0. Plain-Chinese Overview Box (always up-to-date after live edits/mutations!)
        AddSummaryCard("一句话看懂这个单位在干嘛", EffectTreeNarrator.SummarizeEntity(world, entity));

        // 1. Explicit-order Before Phases (with live ↑/↓ reorder controls)
        if (entity.Phases.Count > 0)
        {
            AddSectionHeader($"拦截改写规则（按顺序逐条执行，共 {entity.Phases.Count} 条）", new Color(0.98f, 0.76f, 0.28f));
            var ordered = entity.Phases.OrderBy(p => p.Order).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                AddPhaseRuleCard(world, entity, ordered[i], i, ordered.Count);
            }
        }

        // 2. Parameterized Behaviors
        if (entity.Behaviors.Count > 0)
        {
            AddSectionHeader($"基础行动模式（共 {entity.Behaviors.Count} 项）", new Color(0.56f, 0.90f, 0.64f));
            foreach (var b in entity.Behaviors)
            {
                AddInfoBadgeCard(EffectTreeNarrator.DescribeBehavior(b), new Color(0.11f, 0.19f, 0.15f), new Color(0.36f, 0.74f, 0.46f));
            }
        }

        // 3. Detailed Step-by-Step EffectNode Breakdown
        AddSectionHeader($"详细触发流程（共 {entity.Triggers.Count} 条链，点「换槽」可现场魔改）", new Color(0.42f, 0.92f, 0.98f));
        if (entity.Triggers.Count == 0)
        {
            AddInfoBadgeCard("该单位没有主动技能链 — 点击上方「局部变异」，就能立刻长出可执行的弹幕/场域连招！", new Color(0.13f, 0.16f, 0.22f), new Color(0.42f, 0.50f, 0.64f));
            return;
        }

        for (int t = 0; t < entity.Triggers.Count; t++)
        {
            var trig = entity.Triggers[t];
            AddTriggerHeader(entity, trig, t + 1);
            if (trig.Root != null)
            {
                AddEffectNodeCardRecursive(world, entity, trig.Root, parentNode: null, slotName: null, depth: 0);
            }
        }
    }

    private void RebuildProjectileTree(ProjectileRecord proj)
    {
        ClearTree();
        AddSummaryCard("这发飞行弹幕携带的效果", EffectTreeNarrator.SummarizeProjectile(proj));

        if (proj.Slots == null)
        {
            AddInfoBadgeCard("这发弹幕没有附加延迟或命中子载荷。", new Color(0.14f, 0.16f, 0.20f), new Color(0.35f, 0.40f, 0.48f));
            return;
        }

        AddSectionHeader("待触发载荷明细", new Color(0.95f, 0.52f, 0.98f));
        if (proj.Slots.OnTimer?.Effect != null)
        {
            string role = proj.OnTimerFired
                ? $"飞行 {proj.Slots.OnTimer.Delay:0.##} 秒后（已触发过）"
                : $"飞行 {proj.Slots.OnTimer.Delay:0.##} 秒后";
            AddReadOnlyNodeRecursive(proj.Slots.OnTimer.Effect, role, 0, proj.Damage);
        }
        if (proj.Slots.WhileFlying?.Effect != null)
        {
            AddReadOnlyNodeRecursive(proj.Slots.WhileFlying.Effect, $"飞行途中每 {proj.Slots.WhileFlying.Interval:0.##} 秒", 0, proj.Damage);
        }
        if (proj.Slots.OnHit != null)
        {
            AddReadOnlyNodeRecursive(proj.Slots.OnHit, "命中敌人时", 0, proj.Damage);
        }
        if (proj.Slots.OnExpire != null)
        {
            AddReadOnlyNodeRecursive(proj.Slots.OnExpire, "弹幕消散时", 0, proj.Damage);
        }
    }

    private void AddSummaryCard(string header, string body)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(
            new Color(0.10f, 0.16f, 0.23f, 0.98f),
            new Color(0.34f, 0.76f, 0.96f, 0.92f),
            border: 1,
            radius: 6,
            padH: 9,
            padV: 7,
            leftAccent: 4));

        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 4);
        panel.AddChild(col);

        var title = new Label { Text = $"✦ {header}" };
        title.AddThemeFontSizeOverride("font_size", 12);
        title.AddThemeColorOverride("font_color", new Color(0.56f, 0.96f, 1.0f));
        col.AddChild(title);

        var desc = new Label { Text = body, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        desc.AddThemeFontSizeOverride("font_size", 11);
        desc.AddThemeColorOverride("font_color", new Color(0.92f, 0.96f, 1.0f));
        col.AddChild(desc);

        _treeRoot.AddChild(panel);
    }

    private void AddSectionHeader(string text, Color color)
    {
        var lbl = new Label { Text = $"▸ {text}", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        lbl.AddThemeFontSizeOverride("font_size", 11);
        lbl.AddThemeColorOverride("font_color", color);
        _treeRoot.AddChild(lbl);
    }

    private void AddInfoBadgeCard(string text, Color bg, Color border)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(bg, border, border: 1, radius: 5, padH: 8, padV: 6));
        var lbl = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        lbl.AddThemeFontSizeOverride("font_size", 11);
        panel.AddChild(lbl);
        _treeRoot.AddChild(panel);
    }

    private void AddPhaseRuleCard(World world, Entity entity, PhaseRuleSpec phase, int orderedIdx, int total)
    {
        var panel = new PanelContainer();
        var baseBg = new Color(0.18f, 0.14f, 0.09f, 0.96f);
        var baseBorder = new Color(0.88f, 0.62f, 0.22f, 0.90f);
        var style = UiThemeHelper.MakeBox(baseBg, baseBorder, border: 1, radius: 5, padH: 8, padV: 6, leftAccent: 4);
        panel.AddThemeStyleboxOverride("panel", style);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        panel.AddChild(row);

        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        textCol.AddThemeConstantOverride("separation", 3);
        row.AddChild(textCol);

        var headRow = new HBoxContainer();
        textCol.AddChild(headRow);

        var head = new Label
        {
            Text = $"执行顺序 #{phase.Order} · {phase.Id}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        head.AddThemeFontSizeOverride("font_size", 12);
        head.AddThemeColorOverride("font_color", new Color(1.0f, 0.88f, 0.48f));
        headRow.AddChild(head);

        var badge = CreateLiveStatusBadge();
        headRow.AddChild(badge);

        var body = new Label { Text = EffectTreeNarrator.DescribePhasePlain(phase), AutowrapMode = TextServer.AutowrapMode.WordSmart };
        body.AddThemeFontSizeOverride("font_size", 11);
        body.AddThemeColorOverride("font_color", new Color(0.86f, 0.90f, 0.94f));
        textCol.AddChild(body);

        var handle = new NodeCardHandle
        {
            Style = style,
            StatusBadge = badge,
            Node = phase.Steps.FirstOrDefault(),
            BaseBg = baseBg,
            BaseBorder = baseBorder,
        };
        for (int s = 0; s < phase.Steps.Count; s++)
        {
            if (!string.IsNullOrWhiteSpace(phase.Steps[s].NodeId))
            {
                _nodeCards[phase.Steps[s].NodeId] = handle;
            }
        }

        if (total > 1)
        {
            var upBtn = new Button { Text = "↑", CustomMinimumSize = new Vector2(24f, 24f), Disabled = orderedIdx == 0, TooltipText = "调前执行顺序" };
            upBtn.Pressed += () => SwapPhaseOrder(world, entity, orderedIdx, orderedIdx - 1);
            row.AddChild(upBtn);

            var dnBtn = new Button { Text = "↓", CustomMinimumSize = new Vector2(24f, 24f), Disabled = orderedIdx == total - 1, TooltipText = "调后执行顺序" };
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

        if (ordered[idxA].Order == ordered[idxB].Order)
        {
            for (int k = 0; k < ordered.Count; k++) ordered[k].Order = (k + 1) * 10;
        }
        (ordered[idxA].Order, ordered[idxB].Order) = (ordered[idxB].Order, ordered[idxA].Order);
        RebuildEntityTree(world, entity);
        StructureEdited?.Invoke($"已调换顺序：{ordered[idxA].Id} ↔ {ordered[idxB].Id}（下次飞过立即生效）");
    }

    private void AddTriggerHeader(Entity entity, TriggerSpec trig, int index)
    {
        var bar = new PanelContainer();
        bar.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(
            new Color(0.11f, 0.18f, 0.27f, 0.96f),
            new Color(0.30f, 0.66f, 0.92f, 0.92f),
            border: 1,
            radius: 5,
            padH: 8,
            padV: 4));
        var lbl = new Label
        {
            Text = $"触发链 #{index} · {EffectTreeNarrator.DescribeTriggerHeadline(entity, trig)}",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        lbl.AddThemeFontSizeOverride("font_size", 11);
        lbl.AddThemeColorOverride("font_color", new Color(0.72f, 0.94f, 1.0f));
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
        indentBox.AddThemeConstantOverride("margin_left", Math.Min(depth, 4) * 12);
        _treeRoot.AddChild(indentBox);

        (Color bg, Color border) = GetNodePalette(node);
        var style = UiThemeHelper.MakeBox(bg, border, border: 1, radius: 5, padH: 8, padV: 6, leftAccent: 4);
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", style);
        indentBox.AddChild(card);

        var vcol = new VBoxContainer();
        vcol.AddThemeConstantOverride("separation", 3);
        card.AddChild(vcol);

        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 6);
        vcol.AddChild(topRow);

        var narrative = EffectTreeNarrator.DescribeNodeCard(node, entity);
        string rolePrefix = !string.IsNullOrWhiteSpace(slotName)
            ? $"↳ {EffectTreeNarrator.DescribeSlotRole(slotName, parentNode)}："
            : "";

        var titleLbl = new Label
        {
            Text = $"{rolePrefix}{narrative.Title}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        titleLbl.AddThemeFontSizeOverride("font_size", 12);
        titleLbl.AddThemeColorOverride("font_color", new Color(0.95f, 0.98f, 1.0f));
        topRow.AddChild(titleLbl);

        var statusBadge = CreateLiveStatusBadge();
        topRow.AddChild(statusBadge);

        if (parentNode != null && !string.IsNullOrWhiteSpace(slotName))
        {
            var cycleBtn = new Button
            {
                Text = "换槽",
                CustomMinimumSize = new Vector2(40f, 22f),
                TooltipText = "点击切换该分支挂载的效果（立即生效）",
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
                    StructureEdited?.Invoke($"已把「{EffectTreeNarrator.DescribeSlotRole(capturedSlot, parentNode)}」替换为：{preset.Name}");
                }
            };
            topRow.AddChild(cycleBtn);
        }

        if (!string.IsNullOrWhiteSpace(narrative.Detail))
        {
            var detailLbl = new Label
            {
                Text = narrative.Detail,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            detailLbl.AddThemeFontSizeOverride("font_size", 11);
            detailLbl.AddThemeColorOverride("font_color", new Color(0.76f, 0.85f, 0.92f));
            vcol.AddChild(detailLbl);
        }

        if (!string.IsNullOrWhiteSpace(node.NodeId))
        {
            _nodeCards[node.NodeId] = new NodeCardHandle
            {
                Style = style,
                StatusBadge = statusBadge,
                Node = node,
                BaseBg = bg,
                BaseBorder = border,
            };
        }

        foreach (var (childSlot, childNode) in node.EnumerateSlots())
        {
            if (childNode != null)
            {
                AddEffectNodeCardRecursive(world, entity, childNode, node, childSlot, depth + 1);
            }
        }
    }

    private void AddReadOnlyNodeRecursive(EffectNode node, string roleLabel, int depth, float projectileDamage)
    {
        var indentBox = new MarginContainer();
        indentBox.AddThemeConstantOverride("margin_left", Math.Min(depth, 4) * 12);
        _treeRoot.AddChild(indentBox);

        (Color bg, Color border) = GetNodePalette(node);
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", UiThemeHelper.MakeBox(bg, border, border: 1, radius: 5, padH: 8, padV: 6, leftAccent: 4));
        indentBox.AddChild(card);

        var vcol = new VBoxContainer();
        vcol.AddThemeConstantOverride("separation", 3);
        card.AddChild(vcol);

        var narrative = EffectTreeNarrator.DescribeNodeCard(node, owner: null, projectileDamage: projectileDamage);
        var titleLbl = new Label
        {
            Text = $"↳ {roleLabel}：{narrative.Title}",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        titleLbl.AddThemeFontSizeOverride("font_size", 12);
        vcol.AddChild(titleLbl);

        if (!string.IsNullOrWhiteSpace(narrative.Detail))
        {
            var detailLbl = new Label { Text = narrative.Detail, AutowrapMode = TextServer.AutowrapMode.WordSmart };
            detailLbl.AddThemeFontSizeOverride("font_size", 11);
            detailLbl.AddThemeColorOverride("font_color", new Color(0.76f, 0.85f, 0.92f));
            vcol.AddChild(detailLbl);
        }

        foreach (var (childSlot, childNode) in node.EnumerateSlots())
        {
            if (childNode != null)
            {
                AddReadOnlyNodeRecursive(childNode, EffectTreeNarrator.DescribeSlotRole(childSlot, node), depth + 1, projectileDamage);
            }
        }
    }

    private static Label CreateLiveStatusBadge()
    {
        var lbl = new Label { Text = "", Visible = false };
        lbl.AddThemeFontSizeOverride("font_size", 10);
        return lbl;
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
        float t = Math.Clamp(handle.GlowRemaining / 0.90f, 0f, 1f);
        Color glowBorder = handle.LastSucceeded ? new Color(0.28f, 1.0f, 0.94f) : new Color(1.0f, 0.74f, 0.24f);
        Color glowBg = handle.LastSucceeded ? new Color(0.14f, 0.40f, 0.44f, 1f) : new Color(0.36f, 0.25f, 0.10f, 1f);
        handle.Style.BorderColor = handle.BaseBorder.Lerp(glowBorder, t);
        handle.Style.BgColor = handle.BaseBg.Lerp(glowBg, t * 0.88f);

        if (handle.StatusBadge != null)
        {
            bool active = t > 0.08f;
            handle.StatusBadge.Visible = active;
            if (active)
            {
                handle.StatusBadge.Text = handle.LastSucceeded ? "✓ 刚触发" : "× 未生效";
                handle.StatusBadge.AddThemeColorOverride("font_color",
                    handle.LastSucceeded ? new Color(0.38f, 1.0f, 0.92f) : new Color(1.0f, 0.78f, 0.32f));
            }
        }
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
