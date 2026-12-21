// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;
using ProceduralGlitch.Core;

namespace OpenPvz.Godot;

/// <summary>
/// OpenPVZ v2.1 Composable Stage &amp; Deterministic Movie Capture Host:
/// - Pure-asset PackLoader (merges public packs/ + optional local_packs/ &amp; local_extensions/)
/// - Continuous 2.5D stage with optional classic 5x9 reference grid + classic PvZ1 backdrop when mounted
/// - Clickable actor/projectile focus -&gt; standalone ChainInspectorPanel (dockable on right, F2 collapsible, Window pop-out)
/// - CLI flags: --headless-smoke, --studio-demo, --enable-classic-assets, --hide-inspector, --seed=HEX, --capture-seconds=N
/// </summary>
public partial class StudioMain : Node2D
{
    private const float FixedDt = World.Dt; // 100Hz = 0.01s
    private const float ViewportWidth = 1280f;
    private const float StageAreaWidth = 860f;
    private const float StageTopY = 48f;
    private const float StageHeight = 568f;
    private static readonly Vector2 StageOrigin = new(55f, 126f);
    private const float SlotWidth = 81f;
    private const float SlotHeight = 93f;

    private Node2D _stageRoot = null!;
    private StageBackdropCanvas _stageBackdrop = null!;
    private EntityViewHost _viewHost = null!;
    private ProjectileMultiMeshRenderer _projectileRenderer = null!;

    private CanvasLayer _hudLayer = null!;
    private Control _topBar = null!;
    private Label _hudLabel = null!;
    private Control _bottomDock = null!;
    private HBoxContainer _cardBar = null!;
    private Button _overlayToggleBtn = null!;
    private Button _pauseBtn = null!;
    private Button _inspectorToggleBtn = null!;
    private ChainInspectorPanel _inspector = null!;
    private Window? _inspectorPopoutWindow;

    private MergedContentCatalog _catalog = null!;
    private StageDef _stageDef = null!;
    private World _world = null!;

    private readonly List<PresentationEvent> _drainedEvents = new(128);
    private readonly List<NodeTraceEvent> _drainedTraces = new(256);
    private readonly List<string> _cardDefIds = new();
    private readonly Dictionary<string, Button> _cardButtons = new(StringComparer.Ordinal);

    private string _selectedCardDefId = "chaos:void_weaver";
    private uint _activeGlitchSeed = 0x2026C0DEu;
    private uint _mutationCounter = 1u;
    private GlitchActorBundle? _activeGlitchBundle;
    private bool _overlayEnabled = true;
    private bool _inspectorVisible = true;
    private bool _paused;
    private float _speedMultiplier = 1.0f;
    private float _accumulator;
    private int _peakProjectiles;
    private int _nodeTracesObserved;
    private int _waveSpawnCursor;
    private (int Row, int Col) _hoveredCell = (-1, -1);

    private bool _headlessSmokeMode;
    private bool _studioDemoMode;
    private bool _enableLocalPacks;
    private bool _hideInspectorArg;
    private float _captureDurationSeconds = -1f;

    public override void _Ready()
    {
        ParseCliArgs();
        _inspectorVisible = !_hideInspectorArg;

        string projectRoot = ProjectSettings.GlobalizePath("res://");
        _catalog = PackLoader.LoadFromProjectRoot(projectRoot, includeLocalPrivate: _enableLocalPacks);
        for (int i = 0; i < _catalog.Diagnostics.Count; i++)
        {
            GD.PushWarning($"[PackLoader] {_catalog.Diagnostics[i]}");
        }
        _stageDef = _catalog.Stages.TryGetValue("pvz1:grass_5x9", out var st)
            ? st
            : (_catalog.Stages.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).FirstOrDefault() ?? new StageDef());

        _stageRoot = new Node2D { Name = "StageRoot" };
        AddChild(_stageRoot);

        _stageBackdrop = new StageBackdropCanvas(this) { Name = "StageBackdrop", ZIndex = -10 };
        _stageRoot.AddChild(_stageBackdrop);

        _viewHost = new EntityViewHost
        {
            Name = "EntityViewHost",
            StageOrigin = StageOrigin,
            SlotWidth = SlotWidth,
            SlotHeight = SlotHeight,
        };
        _stageRoot.AddChild(_viewHost);
        _viewHost.InitializeFromCatalog(_catalog);

        _projectileRenderer = new ProjectileMultiMeshRenderer
        {
            Name = "ProjectileMultiMeshRenderer",
            StageOrigin = StageOrigin,
            SlotWidth = SlotWidth,
            SlotHeight = SlotHeight,
        };
        _stageRoot.AddChild(_projectileRenderer);

        BuildStudioUi();
        ResetWorld(_activeGlitchSeed);
        ApplyInspectorVisibilityLayout();

        if (_headlessSmokeMode)
        {
            RunHeadlessSmokeAndQuit();
        }
    }

    public override void _ExitTree()
    {
        UiThemeHelper.ReleaseCachedResources();
    }

    public override void _Process(double delta)
    {
        if (_headlessSmokeMode) return;

        if (!_paused)
        {
            _accumulator += (float)delta * _speedMultiplier;
            int safetySteps = 0;
            while (_accumulator >= FixedDt && safetySteps < 20)
            {
                _accumulator -= FixedDt;
                StepSimulationOnce();
                safetySteps++;
            }
        }

        _drainedEvents.Clear();
        _drainedTraces.Clear();
        _world.DrainPresentationEvents(_drainedEvents);
        _world.DrainNodeTraces(_drainedTraces);
        _nodeTracesObserved += _drainedTraces.Count;

        _viewHost.SyncFromWorld(_world, _drainedEvents, _drainedTraces);
        _projectileRenderer.SyncFromWorld(_world);
        _inspector.RefreshLiveMetricsAndTraces(_world, _drainedTraces);
        UpdateHudText();
        _stageBackdrop.QueueRedraw();

        if (_captureDurationSeconds > 0f && _world.SimTime >= _captureDurationSeconds)
        {
            GD.Print($"[StudioCapture] Completed {_world.SimTime:0.00}s | packs={_catalog.LoadedPacks.Count} | hash=0x{_world.ComputeDeterministicHash():X16} | peakProj={_peakProjectiles} | traces={_nodeTracesObserved} | reanimBound={_viewHost.ReanimActorsBound}");
            GetTree().Quit(0);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseMotion mm)
        {
            UpdateHoveredCell(mm.Position);
        }
        else if (@event is InputEventMouseButton { Pressed: true } mb)
        {
            if (mb.ButtonIndex == MouseButton.Left)
            {
                HandleStageLeftClick(mb.Position);
            }
            else if (mb.ButtonIndex == MouseButton.Right)
            {
                TryPlaceSelectedCardAtScreen(mb.Position);
            }
        }
        else if (@event is InputEventKey { Pressed: true, Echo: false } key)
        {
            switch (key.Keycode)
            {
                case Key.Space: TogglePause(); break;
                case Key.R: ResetWorld(_activeGlitchSeed); break;
                case Key.G: RollNewGlitchSeed(_activeGlitchSeed + 1u); break;
                case Key.F2: ToggleInspectorVisible(); break;
                case Key.Key1: SelectCardByIndex(0); break;
                case Key.Key2: SelectCardByIndex(1); break;
                case Key.Key3: SelectCardByIndex(2); break;
                case Key.Key4: SelectCardByIndex(3); break;
                case Key.Key5: SelectCardByIndex(4); break;
                case Key.Key6: SelectCardByIndex(5); break;
                case Key.Key7: SelectCardByIndex(6); break;
            }
        }
    }

    private void UpdateHoveredCell(Vector2 screenPos)
    {
        Vector2 local = screenPos - _stageRoot.Position;
        if (local.X < 0f || local.X > StageAreaWidth || local.Y < StageTopY || local.Y > StageTopY + StageHeight)
        {
            _hoveredCell = (-1, -1);
            return;
        }
        Vec3 wPos = _viewHost.ScreenToWorld(local);
        var (r, c) = _world.Stage.PosToCell(wPos);
        _hoveredCell = _world.Stage.InGridBounds(r, c) ? (r, c) : (-1, -1);
    }

    private void HandleStageLeftClick(Vector2 screenPos)
    {
        Vector2 local = screenPos - _stageRoot.Position;
        if (local.X < 0f || local.X > StageAreaWidth || local.Y < StageTopY || local.Y > StageTopY + StageHeight) return;

        // 1. If paused, check clicking a flying projectile first for mid-flight inspection!
        if (_paused)
        {
            ProjectileRecord? bestProj = null;
            float bestD2 = 24f * 24f;
            for (int i = 0; i < _world.Projectiles.Count; i++)
            {
                var p = _world.Projectiles[i];
                if (!p.Alive) continue;
                Vector2 ps = _projectileRenderer.ToScreen(p.Pos);
                float d2 = ps.DistanceSquaredTo(local);
                if (d2 <= bestD2)
                {
                    bestD2 = d2;
                    bestProj = p;
                }
            }
            if (bestProj != null)
            {
                _viewHost.SelectedEntityId = EntityId.None;
                _inspector.InspectProjectile(bestProj);
                return;
            }
        }

        // 2. Check clicking an existing actor on stage -> focus it in ChainInspectorPanel!
        Entity? hitEntity = null;
        float bestEntityD2 = 34f * 34f;
        for (int i = 0; i < _world.Entities.Count; i++)
        {
            var e = _world.Entities[i];
            if (!e.Alive) continue;
            Vector2 es = _viewHost.WorldToScreen(e.Pos);
            float d2 = es.DistanceSquaredTo(local);
            if (d2 <= bestEntityD2)
            {
                bestEntityD2 = d2;
                hitEntity = e;
            }
        }
        if (hitEntity != null)
        {
            if (hitEntity.Kind == EntityKind.Collectible)
            {
                _world.CollectSun(hitEntity.Id);
                return;
            }
            FocusEntityInInspector(hitEntity);
            return;
        }

        // 3. Empty grid cell -> place selected card and immediately focus it!
        TryPlaceSelectedCardAtScreen(screenPos);
    }

    private void TryPlaceSelectedCardAtScreen(Vector2 screenPos)
    {
        Vector2 local = screenPos - _stageRoot.Position;
        Vec3 wPos = _viewHost.ScreenToWorld(local);
        var (row, col) = _world.Stage.PosToCell(wPos);
        if (!_world.Stage.InGridBounds(row, col)) return;

        var placed = _world.PlaceActorOnGrid(_selectedCardDefId, row, col, spendSun: false);
        if (placed != null)
        {
            FocusEntityInInspector(placed);
        }
    }

    private void FocusEntityInInspector(Entity entity)
    {
        _viewHost.SelectedEntityId = entity.Id;
        Texture2D? icon = null;
        if (entity.HasTag(EntityTags.Glitched) && _viewHost.GlitchPresentations.TryGetValue(entity.DefId, out var pres))
        {
            icon = _viewHost.BuildGlitchCardIcon(pres);
        }
        _inspector.InspectEntity(_world, entity, icon);
    }

    private void StepSimulationOnce()
    {
        _world.StepTick();
        if (_world.Projectiles.Count > _peakProjectiles)
        {
            _peakProjectiles = _world.Projectiles.Count;
        }

        if ((_studioDemoMode || _headlessSmokeMode) &&
            _stageDef.Wave.Pool.Count > 0 &&
            _stageDef.Wave.IntervalTicks > 0 &&
            _world.TickIndex % _stageDef.Wave.IntervalTicks == 0 &&
            _waveSpawnCursor < _stageDef.Wave.MaxSpawns)
        {
            int row = _waveSpawnCursor % _world.Stage.Rows;
            string zDef = _stageDef.Wave.Pool[_waveSpawnCursor % _stageDef.Wave.Pool.Count];
            _world.SpawnActorAtPos(zDef, new Vec3(_stageDef.Wave.SpawnX, row + 0.5f, 0f));
            _waveSpawnCursor++;
        }
    }

    private void ResetWorld(uint glitchSeed)
    {
        _world = new World(rootSeed: glitchSeed, rows: _stageDef.Rows, cols: _stageDef.Cols);
        _catalog.ApplyToWorld(_world, installDefaultOverlays: _overlayEnabled);

        _viewHost.ClearAllViews();
        _viewHost.GlitchPresentations.Clear();
        _peakProjectiles = 0;
        _nodeTracesObserved = 0;
        _waveSpawnCursor = 0;

        // 1. Spawn stage lane mechanisms (e.g. lawn mowers) strictly from StageDef
        if (!string.IsNullOrWhiteSpace(_stageDef.LaneMechanismDefId))
        {
            for (int r = 0; r < _world.Stage.Rows; r++)
            {
                _world.SpawnActorAtPos(_stageDef.LaneMechanismDefId, new Vec3(-0.32f, r + 0.5f, 0f), emitEvents: false);
            }
        }

        // 2. Roll two deterministic procedural glitch trees & register them into world
        RollNewGlitchSeed(glitchSeed, rebuildCards: false);
        var secondGlitch = GlitchTreeGenerator.GenerateAndRegister(_world, glitchSeed ^ 0x5A5A1234u, GlitchSafetyTier.Standard);
        _viewHost.GlitchPresentations[secondGlitch.DefId] = secondGlitch.Presentation;

        // 3. Place StageDef initial actors
        Entity? voidWeaver = null;
        for (int i = 0; i < _stageDef.InitialPlacements.Count; i++)
        {
            var p = _stageDef.InitialPlacements[i];
            Entity? spawned = p.Col >= 0
                ? _world.PlaceActorOnGrid(p.DefId, p.Row, p.Col, spendSun: false)
                : _world.SpawnActorAtPos(p.DefId, new Vec3(p.X, p.Y, 0f));
            if (spawned != null && spawned.DefId == "chaos:void_weaver") voidWeaver = spawned;
        }

        // Add our two procedural glitch actors right into the showcase formation!
        Entity? primaryGlitch = _activeGlitchBundle != null ? _world.PlaceActorOnGrid(_activeGlitchBundle.DefId, 2, 2, spendSun: false) : null;
        _world.PlaceActorOnGrid(secondGlitch.DefId, 3, 2, spendSun: false);

        // 4. Spawn StageDef initial zones (e.g. ice field + haste pad)
        for (int i = 0; i < _stageDef.InitialZones.Count && i < _stageDef.InitialZonePositions.Count; i++)
        {
            var zNode = _stageDef.InitialZones[i];
            var xy = _stageDef.InitialZonePositions[i];
            if (xy.Length < 2) continue;
            var zCtx = new EffectEvalContext
            {
                Team = Team.Neutral,
                Origin = new Vec3(xy[0], xy[1], 0f),
            };
            _world.SpawnZone(zNode, zCtx);
        }

        // 5. Initial wave on stage so tick 1 immediately bursts into action
        if (_stageDef.Wave.Pool.Count > 0)
        {
            string z0 = _stageDef.Wave.Pool[0];
            string z1 = _stageDef.Wave.Pool[1 % _stageDef.Wave.Pool.Count];
            string z2 = _stageDef.Wave.Pool[2 % _stageDef.Wave.Pool.Count];
            _world.SpawnActorAtPos(z0, new Vec3(7.6f, 0.5f, 0f));
            _world.SpawnActorAtPos(z2, new Vec3(8.1f, 1.5f, 0f));
            _world.SpawnActorAtPos(z1, new Vec3(7.4f, 2.5f, 0f));
            _world.SpawnActorAtPos(z1, new Vec3(7.2f, 3.5f, 0f));
            _world.SpawnActorAtPos(z2, new Vec3(8.2f, 4.5f, 0f));
        }

        RebuildCardBar();
        _selectedCardDefId = _activeGlitchBundle?.DefId ?? "chaos:void_weaver";
        HighlightSelectedCardButton();

        Entity? defaultFocus = voidWeaver ?? primaryGlitch ?? _world.Entities.FirstOrDefault(e => e.Kind == EntityKind.Plant);
        if (defaultFocus != null)
        {
            FocusEntityInInspector(defaultFocus);
        }
    }

    private void RollNewGlitchSeed(uint seed, bool rebuildCards = true)
    {
        _activeGlitchSeed = seed;
        _activeGlitchBundle = GlitchTreeGenerator.GenerateAndRegister(_world, seed, GlitchSafetyTier.Standard);
        _viewHost.GlitchPresentations[_activeGlitchBundle.DefId] = _activeGlitchBundle.Presentation;
        _selectedCardDefId = _activeGlitchBundle.DefId;

        if (rebuildCards)
        {
            RebuildCardBar();
            HighlightSelectedCardButton();
            _inspector.PushStatusMessage($"已抽取新错误树种子: 0x{seed:X8} ({_activeGlitchBundle.ActorDef.DisplayName})");
        }
    }

    private void ToggleOverlay()
    {
        _overlayEnabled = !_overlayEnabled;
        foreach (var kv in _catalog.Overlays.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (_overlayEnabled) _world.InstallOverlay(kv.Value);
            else _world.RemoveWorldBuffsBySource($"overlay:{kv.Value.Id}");
        }
        if (_overlayToggleBtn != null)
        {
            _overlayToggleBtn.Text = _overlayEnabled ? "叠加包:开" : "叠加包:关";
        }
        _inspector.PushStatusMessage(_overlayEnabled ? "已开启全部全局叠加包" : "已关闭全部全局叠加包");
    }

    private void TogglePause()
    {
        _paused = !_paused;
        if (_pauseBtn != null) _pauseBtn.Text = _paused ? "继续(Space)" : "暂停(Space)";
    }

    private void ToggleInspectorVisible()
    {
        _inspectorVisible = !_inspectorVisible;
        ApplyInspectorVisibilityLayout();
    }

    private void ApplyInspectorVisibilityLayout()
    {
        if (_inspectorPopoutWindow != null)
        {
            _inspectorPopoutWindow.Visible = _inspectorVisible;
            _stageRoot.Position = new Vector2((ViewportWidth - StageAreaWidth) * 0.5f, 0f);
            PositionHudForStageOffset(_stageRoot.Position.X);
        }
        else
        {
            _inspector.Visible = _inspectorVisible;
            float offsetX = _inspectorVisible ? 0f : (ViewportWidth - StageAreaWidth) * 0.5f;
            _stageRoot.Position = new Vector2(offsetX, 0f);
            PositionHudForStageOffset(offsetX);
        }

        if (_inspectorToggleBtn != null)
        {
            _inspectorToggleBtn.Text = _inspectorVisible ? "隐藏节点树(F2)" : "显示节点树(F2)";
        }
    }

    private void PositionHudForStageOffset(float offsetX)
    {
        if (_topBar != null) _topBar.Position = new Vector2(6f + offsetX, 4f);
        if (_bottomDock != null) _bottomDock.Position = new Vector2(6f + offsetX, 620f);
    }

    private void ToggleInspectorPopout()
    {
        if (_inspectorPopoutWindow == null)
        {
            _hudLayer.RemoveChild(_inspector);
            _inspectorPopoutWindow = new Window
            {
                Title = "OpenPVZ v2.1 链式节点树检视器",
                Size = new Vector2I(430, 720),
                Position = new Vector2I(120, 80),
                MinSize = new Vector2I(340, 420),
                WrapControls = false,
            };
            _inspectorPopoutWindow.CloseRequested += DockInspectorBack;
            AddChild(_inspectorPopoutWindow);

            _inspector.Position = Vector2.Zero;
            _inspector.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            _inspectorPopoutWindow.AddChild(_inspector);
            _inspector.SetPoppedOutState(true);
            ApplyInspectorVisibilityLayout();
        }
        else
        {
            DockInspectorBack();
        }
    }

    private void DockInspectorBack()
    {
        if (_inspectorPopoutWindow == null) return;
        _inspectorPopoutWindow.RemoveChild(_inspector);
        _inspectorPopoutWindow.QueueFree();
        _inspectorPopoutWindow = null;

        _inspector.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        _inspector.Position = new Vector2(866f, 6f);
        _inspector.Size = new Vector2(408f, 708f);
        _hudLayer.AddChild(_inspector);
        _inspector.SetPoppedOutState(false);
        ApplyInspectorVisibilityLayout();
    }

    private void HandleMutateEntity(EntityId entityId)
    {
        var e = _world.TryGetEntity(entityId);
        if (e == null) return;
        string summary = GlitchTreeGenerator.MutateActorInPlace(e, _activeGlitchSeed ^ (_mutationCounter++ * 0x9E3779B9u));
        FocusEntityInInspector(e);
        _inspector.PushStatusMessage($"原地变异成功: {summary}");
    }

    private void HandleExportEntityJson(EntityId entityId)
    {
        var e = _world.TryGetEntity(entityId);
        if (e == null) return;
        string json = GlitchTreeGenerator.ExportEntityAsActorJson(e);
        string outDir = Path.Combine(ProjectSettings.GlobalizePath("res://"), "artifacts", "exported");
        Directory.CreateDirectory(outDir);
        string safeName = e.DefId.Replace(':', '_').Replace('/', '_') + $"_e{e.Id.Value}.json";
        string outPath = Path.Combine(outDir, safeName);
        File.WriteAllText(outPath, json);
        _inspector.PushStatusMessage($"已导出 Pack JSON → artifacts/exported/{safeName}");
    }

    private void SelectCardByIndex(int index)
    {
        if (index < 0 || index >= _cardDefIds.Count) return;
        _selectedCardDefId = _cardDefIds[index];
        HighlightSelectedCardButton();
    }

    private void HighlightSelectedCardButton()
    {
        foreach (var kv in _cardButtons)
        {
            bool active = string.Equals(kv.Key, _selectedCardDefId, StringComparison.Ordinal);
            kv.Value.AddThemeStyleboxOverride("normal", UiThemeHelper.MakeBox(
                active ? new Color(0.14f, 0.36f, 0.44f) : new Color(0.14f, 0.17f, 0.23f),
                active ? new Color(0.32f, 0.96f, 0.96f) : new Color(0.30f, 0.38f, 0.48f),
                border: active ? 2 : 1,
                radius: 4,
                padH: 7,
                padV: 4));
        }
    }

    private void RebuildCardBar()
    {
        if (_cardBar == null) return;
        foreach (Node ch in _cardBar.GetChildren()) ch.QueueFree();
        _cardDefIds.Clear();
        _cardButtons.Clear();

        // Populate plant cards dynamically from merged packs (plus active glitch tree!)
        foreach (var kv in _catalog.Actors.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            if (kv.Value.ParseKind() != EntityKind.Plant) continue;
            AddCardButton(kv.Value.Id, kv.Value.DisplayName, icon: null);
        }

        if (_activeGlitchBundle != null)
        {
            var icon = _viewHost.BuildGlitchCardIcon(_activeGlitchBundle.Presentation);
            AddCardButton(_activeGlitchBundle.DefId, $"变异:{_activeGlitchBundle.ActorDef.DisplayName}", icon);
        }
    }

    private void AddCardButton(string defId, string label, Texture2D? icon)
    {
        int hotkey = _cardDefIds.Count + 1;
        _cardDefIds.Add(defId);

        var btn = new Button
        {
            Text = $"[{hotkey}] {label}",
            ExpandIcon = false,
            CustomMinimumSize = new Vector2(0f, 34f),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        btn.AddThemeFontSizeOverride("font_size", 11);
        if (icon != null)
        {
            var smallImg = icon.GetImage();
            smallImg.Resize(22, 22, Image.Interpolation.Nearest);
            btn.Icon = ImageTexture.CreateFromImage(smallImg);
        }
        btn.Pressed += () =>
        {
            _selectedCardDefId = defId;
            HighlightSelectedCardButton();
        };
        _cardBar.AddChild(btn);
        _cardButtons[defId] = btn;
    }

    private void BuildStudioUi()
    {
        _hudLayer = new CanvasLayer { Name = "StudioHud" };
        AddChild(_hudLayer);

        var theme = UiThemeHelper.GetStudioTheme();

        // Top slim status bar (aligned above stage)
        var topPanel = new PanelContainer
        {
            Position = new Vector2(6f, 4f),
            Size = new Vector2(848f, 40f),
            Theme = theme,
        };
        _hudLayer.AddChild(topPanel);
        _topBar = topPanel;

        _hudLabel = new Label
        {
            Text = "OpenPVZ v2.1 Composable Stage",
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
        };
        _hudLabel.AddThemeFontSizeOverride("font_size", 12);
        topPanel.AddChild(_hudLabel);

        // Bottom interactive dock (actor cards + director controls)
        var dockPanel = new PanelContainer
        {
            Position = new Vector2(6f, 620f),
            Size = new Vector2(848f, 94f),
            Theme = theme,
        };
        _hudLayer.AddChild(dockPanel);
        _bottomDock = dockPanel;

        var dockVBox = new VBoxContainer();
        dockVBox.AddThemeConstantOverride("separation", 6);
        dockPanel.AddChild(dockVBox);

        _cardBar = new HBoxContainer();
        _cardBar.AddThemeConstantOverride("separation", 5);
        dockVBox.AddChild(_cardBar);

        var ctrlRow = new HBoxContainer();
        ctrlRow.AddThemeConstantOverride("separation", 6);
        dockVBox.AddChild(ctrlRow);

        foreach (float spd in new[] { 0.2f, 0.5f, 1.0f, 2.0f })
        {
            float captured = spd;
            var sBtn = new Button { Text = $"{spd:0.#}x", CustomMinimumSize = new Vector2(46f, 28f) };
            sBtn.AddThemeFontSizeOverride("font_size", 11);
            sBtn.Pressed += () => _speedMultiplier = captured;
            ctrlRow.AddChild(sBtn);
        }

        _pauseBtn = new Button { Text = "暂停(Space)", CustomMinimumSize = new Vector2(88f, 28f) };
        _pauseBtn.AddThemeFontSizeOverride("font_size", 11);
        _pauseBtn.Pressed += TogglePause;
        ctrlRow.AddChild(_pauseBtn);

        var resetBtn = new Button { Text = "重置(R)", CustomMinimumSize = new Vector2(64f, 28f) };
        resetBtn.AddThemeFontSizeOverride("font_size", 11);
        resetBtn.Pressed += () => ResetWorld(_activeGlitchSeed);
        ctrlRow.AddChild(resetBtn);

        _overlayToggleBtn = new Button { Text = "叠加包:开", CustomMinimumSize = new Vector2(96f, 28f) };
        _overlayToggleBtn.AddThemeFontSizeOverride("font_size", 11);
        _overlayToggleBtn.Pressed += ToggleOverlay;
        ctrlRow.AddChild(_overlayToggleBtn);

        _inspectorToggleBtn = new Button { Text = "隐藏节点树(F2)", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _inspectorToggleBtn.AddThemeFontSizeOverride("font_size", 11);
        _inspectorToggleBtn.Pressed += ToggleInspectorVisible;
        ctrlRow.AddChild(_inspectorToggleBtn);

        // Standalone ChainInspectorPanel docked on right
        _inspector = new ChainInspectorPanel
        {
            Name = "ChainInspectorPanel",
            Position = new Vector2(866f, 6f),
            Size = new Vector2(408f, 708f),
        };
        _inspector.PopoutToggleRequested += ToggleInspectorPopout;
        _inspector.MutateEntityRequested += HandleMutateEntity;
        _inspector.RollGlitchSeedRequested += () => RollNewGlitchSeed(_activeGlitchSeed + 1u);
        _inspector.ExportJsonRequested += HandleExportEntityJson;
        _inspector.StructureEdited += msg => _inspector.PushStatusMessage(msg);
        _hudLayer.AddChild(_inspector);
    }

    private void UpdateHudText()
    {
        if (_hudLabel == null) return;
        string modeTag = _viewHost.AssetCatalog.HasPrivateVisualsLoaded ? "CLASSIC-ASSETS" : "PUBLIC";
        string pauseTag = _paused ? " [暂停]" : $" [{_speedMultiplier:0.#}x]";
        _hudLabel.Text =
            $"OpenPVZ v2.1 [{modeTag}]{pauseTag}  包:{_catalog.LoadedPacks.Count}  t={_world.SimTime:0.00}s  演员:{_world.Entities.Count}  弹幕:{_world.Projectiles.Count}(峰{_peakProjectiles})  场域:{_world.Zones.Count}  | 左键选中/种植  右键种植";
    }

    private void RunHeadlessSmokeAndQuit()
    {
        ulong startMs = Time.GetTicksMsec();
        for (int i = 0; i < 600; i++)
        {
            StepSimulationOnce();
            _drainedEvents.Clear();
            _drainedTraces.Clear();
            _world.DrainPresentationEvents(_drainedEvents);
            _world.DrainNodeTraces(_drainedTraces);
            _nodeTracesObserved += _drainedTraces.Count;
        }
        _viewHost.SyncFromWorld(_world, Array.Empty<PresentationEvent>(), Array.Empty<NodeTraceEvent>());
        _projectileRenderer.SyncFromWorld(_world);
        ulong elapsedMs = Time.GetTicksMsec() - startMs;

        GD.Print($"[OpenPvz.Godot.HeadlessSmoke] OK | ticks={_world.TickIndex} | elapsedMs={elapsedMs} | packs={_catalog.LoadedPacks.Count} | entities={_world.Entities.Count} | peakProj={_peakProjectiles} | traces={_nodeTracesObserved} | reanimBound={_viewHost.ReanimActorsBound} | hash=0x{_world.ComputeDeterministicHash():X16}");
        GetTree().Quit(0);
    }

    private void ParseCliArgs()
    {
        foreach (string arg in OS.GetCmdlineUserArgs())
        {
            if (arg == "--headless-smoke") _headlessSmokeMode = true;
            else if (arg == "--studio-demo") _studioDemoMode = true;
            else if (arg == "--enable-classic-assets") _enableLocalPacks = true;
            else if (arg == "--hide-inspector") _hideInspectorArg = true;
            else if (arg.StartsWith("--seed=", StringComparison.OrdinalIgnoreCase))
            {
                string raw = arg["--seed=".Length..].Replace("0x", "", StringComparison.OrdinalIgnoreCase);
                if (uint.TryParse(raw, System.Globalization.NumberStyles.HexNumber, null, out uint parsed))
                {
                    _activeGlitchSeed = parsed;
                }
            }
            else if (arg.StartsWith("--capture-seconds=", StringComparison.OrdinalIgnoreCase))
            {
                if (float.TryParse(arg["--capture-seconds=".Length..], System.Globalization.CultureInfo.InvariantCulture, out float secs))
                {
                    _captureDurationSeconds = secs;
                }
            }
        }
    }

    internal void DrawStageBackdrop(CanvasItem canvas)
    {
        // Full 16:9 dark studio canvas backdrop
        canvas.DrawRect(new Rect2(-ViewportWidth, 0f, ViewportWidth * 3f, 720f), new Color(0.06f, 0.08f, 0.11f));

        var stageRect = new Rect2(0f, StageTopY, StageAreaWidth, StageHeight);
        Texture2D? bgTex = _viewHost.AssetCatalog.TryGetTexture(_stageDef.BackgroundVisualId);

        if (bgTex != null && bgTex.GetWidth() >= 1100)
        {
            // Authentic PvZ1 1400x600 classic lawn cropped cleanly into the 860x568 stage region!
            canvas.DrawTextureRectRegion(bgTex, stageRect, new Rect2(200f, 0f, 860f, 600f));
        }
        else if (bgTex != null)
        {
            canvas.DrawTextureRect(bgTex, stageRect, tile: false);
        }
        else
        {
            // Clean public-mode stylized lawn backdrop + pathway + sidewalk
            canvas.DrawRect(stageRect, new Color(0.10f, 0.15f, 0.11f));
            canvas.DrawRect(new Rect2(0f, StageOrigin.Y, StageOrigin.X, _world.Stage.Rows * SlotHeight), new Color(0.28f, 0.27f, 0.25f));
            canvas.DrawRect(new Rect2(StageOrigin.X + _world.Stage.Cols * SlotWidth, StageOrigin.Y, StageAreaWidth - (StageOrigin.X + _world.Stage.Cols * SlotWidth), _world.Stage.Rows * SlotHeight), new Color(0.32f, 0.30f, 0.27f));

            for (int r = 0; r < _world.Stage.Rows; r++)
            {
                for (int c = 0; c < _world.Stage.Cols; c++)
                {
                    var rect = new Rect2(StageOrigin.X + c * SlotWidth, StageOrigin.Y + r * SlotHeight, SlotWidth, SlotHeight);
                    Color grass = (r + c) % 2 == 0 ? new Color(0.24f, 0.56f, 0.25f) : new Color(0.20f, 0.50f, 0.22f);
                    canvas.DrawRect(rect, grass);
                }
            }
        }

        // Optional subtle reference grid overlay + crisp hovered cell cursor
        if (_stageDef.ShowReferenceGrid)
        {
            Color gridCol = bgTex != null ? new Color(1f, 1f, 1f, 0.08f) : new Color(1f, 1f, 1f, 0.12f);
            for (int r = 0; r <= _world.Stage.Rows; r++)
            {
                float y = StageOrigin.Y + r * SlotHeight;
                canvas.DrawLine(new Vector2(StageOrigin.X, y), new Vector2(StageOrigin.X + _world.Stage.Cols * SlotWidth, y), gridCol, 1f);
            }
            for (int c = 0; c <= _world.Stage.Cols; c++)
            {
                float x = StageOrigin.X + c * SlotWidth;
                canvas.DrawLine(new Vector2(x, StageOrigin.Y), new Vector2(x, StageOrigin.Y + _world.Stage.Rows * SlotHeight), gridCol, 1f);
            }
        }

        if (_hoveredCell.Row >= 0 && _hoveredCell.Col >= 0)
        {
            var hoverRect = new Rect2(
                StageOrigin.X + _hoveredCell.Col * SlotWidth + 2f,
                StageOrigin.Y + _hoveredCell.Row * SlotHeight + 2f,
                SlotWidth - 4f,
                SlotHeight - 4f);
            canvas.DrawRect(hoverRect, new Color(0.30f, 0.98f, 0.92f, 0.14f), filled: true);
            canvas.DrawRect(hoverRect, new Color(0.35f, 0.98f, 0.94f, 0.72f), filled: false, width: 2f);
        }
    }

    private sealed partial class StageBackdropCanvas : Node2D
    {
        private readonly StudioMain _owner;
        public StageBackdropCanvas(StudioMain owner) => _owner = owner;
        public override void _Draw() => _owner.DrawStageBackdrop(this);
    }
}
