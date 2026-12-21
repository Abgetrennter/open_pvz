// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;
using ProceduralGlitch.Core;

namespace OpenPvz.Godot;

/// <summary>
/// OpenPVZ v2 Studio Sandbox &amp; Deterministic Movie Capture Host.
/// Supports:
/// - Interactive card placement, custom uint32 glitch seed spawning, overlay toggles, transparency modes
/// - CLI flags: --studio-demo, --headless-smoke, --enable-classic-assets, --seed=HEX, --capture-seconds=N
/// </summary>
public partial class StudioMain : Node2D
{
    private const float FixedDt = World.Dt; // 100Hz = 0.01s
    private static readonly Vector2 LawnOrigin = new(56f, 114f);
    private const float SlotWidth = 78f;
    private const float LaneHeight = 88f;

    private World _world = null!;
    private EntityViewHost _viewHost = null!;
    private ProjectileMultiMeshRenderer _projectileRenderer = null!;
    private readonly List<PresentationEvent> _drainedEventsScratch = new(128);

    private Label _hudLabel = null!;
    private Label _tooltipLabel = null!;
    private TextureRect _glitchPreviewIcon = null!;

    private string _selectedCardDefId = "peashooter";
    private uint _activeGlitchSeed = 0x2026C0DEu;
    private GlitchCardRecord? _activeGlitchCard;
    private GlitchTransparencyMode _transparencyMode = GlitchTransparencyMode.Analyzed;
    private bool _peaSplitEnabled = true;
    private bool _heavyShotEnabled = true;
    private bool _paused;
    private float _speedMultiplier = 1.0f;
    private float _accumulator;
    private int _peakProjectiles;
    private int _glitchTriggersObserved;

    private bool _headlessSmokeMode;
    private bool _studioDemoMode;
    private bool _forceClassicAssets;
    private float _captureDurationSeconds = -1f;
    private int _waveSpawnCursor;

    public override void _Ready()
    {
        ParseCliArgs();

        _viewHost = new EntityViewHost
        {
            Name = "EntityViewHost",
            LawnOrigin = LawnOrigin,
            SlotWidth = SlotWidth,
            LaneHeight = LaneHeight,
        };
        AddChild(_viewHost);
        _viewHost.Initialize(_forceClassicAssets);

        _projectileRenderer = new ProjectileMultiMeshRenderer
        {
            Name = "ProjectileMultiMeshRenderer",
            LawnOrigin = LawnOrigin,
            SlotWidth = SlotWidth,
            LaneHeight = LaneHeight,
        };
        AddChild(_projectileRenderer);

        BuildStudioUi();
        ResetWorld(_activeGlitchSeed);

        if (_headlessSmokeMode)
        {
            RunHeadlessSmokeAndQuit();
        }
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

        _drainedEventsScratch.Clear();
        _world.DrainPresentationEvents(_drainedEventsScratch);
        for (int i = 0; i < _drainedEventsScratch.Count; i++)
        {
            if (_drainedEventsScratch[i].Kind == PresentationEventKind.GlitchFired)
            {
                _glitchTriggersObserved++;
            }
        }

        _viewHost.SyncFromWorld(_world, _drainedEventsScratch);
        _projectileRenderer.SyncFromWorld(_world);
        UpdateHudText();
        QueueRedraw();

        if (_captureDurationSeconds > 0f && _world.SimTime >= _captureDurationSeconds)
        {
            GD.Print($"[StudioCapture] Completed {_world.SimTime:0.00}s | hash=0x{_world.ComputeDeterministicHash():X16} | peakProj={_peakProjectiles} | glitchTriggers={_glitchTriggersObserved} | reanimBound={_viewHost.ReanimActorsBound}");
            GetTree().Quit(0);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mb)
        {
            Vector2 pos = mb.Position;
            int col = (int)MathF.Floor((pos.X - LawnOrigin.X) / SlotWidth);
            int lane = (int)MathF.Floor((pos.Y - LawnOrigin.Y) / LaneHeight);
            if (_world.Board.InBounds(lane, col))
            {
                _world.PlacePlant(_selectedCardDefId, lane, col, spendSun: false);
            }
        }
        else if (@event is InputEventKey { Pressed: true } key)
        {
            switch (key.Keycode)
            {
                case Key.Space: _paused = !_paused; break;
                case Key.R: ResetWorld(_activeGlitchSeed); break;
                case Key.G: RollNewGlitchCard(_activeGlitchSeed + 1u); break;
                case Key.Tab: CycleTransparencyMode(); break;
                case Key.Key1: _selectedCardDefId = "sunflower"; break;
                case Key.Key2: _selectedCardDefId = "peashooter"; break;
                case Key.Key3: _selectedCardDefId = "wallnut"; break;
                case Key.Key4: _selectedCardDefId = "torchwood"; break;
                case Key.Key5: _selectedCardDefId = _activeGlitchCard?.DefId ?? "peashooter"; break;
            }
        }
    }

    public override void _Draw()
    {
        // Clean checkered lawn backdrop + cell Buff indicators (Ice Trail blue / Speed Pad amber).
        DrawRect(new Rect2(0f, 0f, 800f, 600f), new Color(0.11f, 0.16f, 0.12f));
        for (int lane = 0; lane < _world.Board.Lanes; lane++)
        {
            for (int col = 0; col < _world.Board.Columns; col++)
            {
                var rect = new Rect2(LawnOrigin.X + col * SlotWidth, LawnOrigin.Y + lane * LaneHeight, SlotWidth, LaneHeight);
                bool even = (lane + col) % 2 == 0;
                Color grass = even ? new Color(0.24f, 0.56f, 0.24f) : new Color(0.20f, 0.50f, 0.21f);
                DrawRect(rect, grass);

                var cell = _world.Board.GetCell(lane, col);
                foreach (var b in cell.Buffs)
                {
                    if (b.BuffId == "terrain.ice_trail")
                    {
                        DrawRect(rect.Grow(-4f), new Color(0.55f, 0.85f, 1.0f, 0.45f));
                    }
                    else if (b.BuffId == "terrain.speed_pad")
                    {
                        DrawRect(rect.Grow(-6f), new Color(1.0f, 0.78f, 0.20f, 0.42f));
                    }
                }
            }
        }
    }

    private void StepSimulationOnce()
    {
        _world.StepTick();
        if (_world.Projectiles.Count > _peakProjectiles)
        {
            _peakProjectiles = _world.Projectiles.Count;
        }

        // Studio demo wave pacing: spawns rhythmic classic & dolphin waves across all 5 lanes.
        if ((_studioDemoMode || _headlessSmokeMode) && _world.TickIndex % 95 == 0 && _waveSpawnCursor < 18)
        {
            int lane = _waveSpawnCursor % _world.Board.Lanes;
            string zDef = (_waveSpawnCursor % 3) switch
            {
                0 => "basic_zombie",
                1 => "conehead_zombie",
                _ => "dolphin_rider",
            };
            _world.SpawnUnit(zDef, lane, x: 8.65f);
            _waveSpawnCursor++;
        }
    }

    private void ResetWorld(uint glitchSeed)
    {
        _world = new World(rootSeed: glitchSeed, lanes: 5, columns: 9, maxRecursionDepth: 1, maxTriggersPerTick: 32);
        ClassicUnitCatalog.RegisterAll(_world);
        ClassicUnitCatalog.SpawnAllLawnMowers(_world);
        if (_peaSplitEnabled) ClassicUnitCatalog.InstallPeaSplitOverlay(_world);
        if (_heavyShotEnabled) ClassicUnitCatalog.InstallHeavyShotOverlay(_world);

        _viewHost.ClearAllViews();
        _viewHost.GlitchPresentations.Clear();
        _peakProjectiles = 0;
        _glitchTriggersObserved = 0;
        _waveSpawnCursor = 0;

        RollNewGlitchCard(glitchSeed);
        var secondGlitch = ProceduralGlitchAdapter.RegisterGlitchUnit(_world, glitchSeed ^ 0x5A5A1234u, GlitchSafetyTier.Standard);
        _viewHost.GlitchPresentations[secondGlitch.DefId] = secondGlitch.Presentation;

        // Seed an immediately playable / capture-ready studio formation.
        var sun = _world.PlacePlant("sunflower", 1, 0);
        if (sun != null) ClassicUnitCatalog.AttachHasteAura(sun, radiusSlots: 1.6f);
        _world.PlacePlant("peashooter", 1, 1);
        _world.PlacePlant("torchwood", 1, 3);
        _world.PlacePlant("wallnut", 1, 5);

        _world.PlacePlant("peashooter", 2, 1);
        if (_activeGlitchCard != null) _world.PlacePlant(_activeGlitchCard.DefId, 2, 2);
        _world.PlacePlant("torchwood", 2, 4);

        _world.PlacePlant(secondGlitch.DefId, 3, 2);
        _world.PlacePlant("snow_pea", 0, 1);
        _world.PlacePlant("peashooter", 4, 1);

        ClassicUnitCatalog.ApplyIceTrail(_world, lane: 0, startCol: 4, endCol: 7);
        ClassicUnitCatalog.ApplySpeedPad(_world, lane: 4, col: 5);

        // Initial wave on the lawn so tick 1 already has action.
        _world.SpawnUnit("basic_zombie", 0, 7.6f);
        _world.SpawnUnit("dolphin_rider", 1, 8.1f);
        _world.SpawnUnit("conehead_zombie", 2, 7.4f);
        _world.SpawnUnit("basic_zombie", 3, 7.9f);
        _world.SpawnUnit("dolphin_rider", 4, 8.3f);

        _selectedCardDefId = _activeGlitchCard?.DefId ?? "peashooter";
    }

    private void RollNewGlitchCard(uint seed)
    {
        _activeGlitchSeed = seed;
        _activeGlitchCard = ProceduralGlitchAdapter.RegisterGlitchUnit(_world, seed, GlitchSafetyTier.Standard);
        _viewHost.GlitchPresentations[_activeGlitchCard.DefId] = _activeGlitchCard.Presentation;
        if (_glitchPreviewIcon != null)
        {
            _glitchPreviewIcon.Texture = _viewHost.BuildGlitchCardIcon(_activeGlitchCard.Presentation);
        }
        RefreshTooltip();
    }

    private void CycleTransparencyMode()
    {
        _transparencyMode = (GlitchTransparencyMode)(((int)_transparencyMode + 1) % 3);
        RefreshTooltip();
    }

    private void RefreshTooltip()
    {
        if (_tooltipLabel == null || _activeGlitchCard == null) return;
        _tooltipLabel.Text = $"[{_transparencyMode}] " + ProceduralGlitchAdapter.FormatCardTooltip(_activeGlitchCard, _transparencyMode);
    }

    private void BuildStudioUi()
    {
        var canvas = new CanvasLayer { Name = "StudioHud" };
        AddChild(canvas);

        var topBar = new PanelContainer { Position = new Vector2(10f, 6f), Size = new Vector2(780f, 96f) };
        canvas.AddChild(topBar);

        var hbox = new HBoxContainer();
        topBar.AddChild(hbox);

        _glitchPreviewIcon = new TextureRect
        {
            CustomMinimumSize = new Vector2(64f, 64f),
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        };
        hbox.AddChild(_glitchPreviewIcon);

        var vText = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        hbox.AddChild(vText);

        _hudLabel = new Label { Text = "OpenPVZ v2 Studio" };
        _hudLabel.AddThemeFontSizeOverride("font_size", 12);
        vText.AddChild(_hudLabel);

        _tooltipLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _tooltipLabel.AddThemeFontSizeOverride("font_size", 11);
        vText.AddChild(_tooltipLabel);
    }

    private void UpdateHudText()
    {
        if (_hudLabel == null) return;
        string modeTag = _viewHost.AssetCatalog.ClassicAssetsActive ? "CLASSIC-REANIM" : "PUBLIC";
        _hudLabel.Text =
            $"OpenPVZ v2 [{modeTag}] t={_world.SimTime:0.00}s | E={_world.Entities.Count} P={_world.Projectiles.Count}(max {_peakProjectiles}) | Glitch={_glitchTriggersObserved} | [1-5]卡 [G]新种 [Tab]透明 [Space]停";
    }

    private void RunHeadlessSmokeAndQuit()
    {
        ulong startMs = Time.GetTicksMsec();
        for (int i = 0; i < 600; i++)
        {
            StepSimulationOnce();
            _drainedEventsScratch.Clear();
            _world.DrainPresentationEvents(_drainedEventsScratch);
            for (int j = 0; j < _drainedEventsScratch.Count; j++)
            {
                if (_drainedEventsScratch[j].Kind == PresentationEventKind.GlitchFired)
                {
                    _glitchTriggersObserved++;
                }
            }
        }
        _viewHost.SyncFromWorld(_world, Array.Empty<PresentationEvent>());
        _projectileRenderer.SyncFromWorld(_world);
        ulong elapsedMs = Time.GetTicksMsec() - startMs;

        GD.Print($"[OpenPvz.Godot.HeadlessSmoke] OK | ticks={_world.TickIndex} | elapsedMs={elapsedMs} | entities={_world.Entities.Count} | peakProj={_peakProjectiles} | glitchTriggers={_glitchTriggersObserved} | reanimBound={_viewHost.ReanimActorsBound} | hash=0x{_world.ComputeDeterministicHash():X16}");
        GetTree().Quit(0);
    }

    private void ParseCliArgs()
    {
        foreach (string arg in OS.GetCmdlineUserArgs())
        {
            if (arg == "--headless-smoke") _headlessSmokeMode = true;
            else if (arg == "--studio-demo") _studioDemoMode = true;
            else if (arg == "--enable-classic-assets") _forceClassicAssets = true;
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
}
