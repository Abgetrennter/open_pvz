# Repository Guidelines — OpenPVZ (v2.1)

## Project Positioning & License

OpenPVZ is a Godot 4.6 (.NET) + pure C# open, composable PVZ-like deterministic stage & rule engine licensed under **`GPL-3.0-or-later`** (see [LICENSE](LICENSE)). The game-agnostic `src/ProceduralGlitch.Core/` library is additionally marked **`MIT`** (see [src/ProceduralGlitch.Core/LICENSE](src/ProceduralGlitch.Core/LICENSE)) for cross-project reuse.

- **Core Focus**: Maintain a **recognizable classic PvZ combat/visual baseline** aligned with binary-verified errata while prioritizing **continuous 2.5D composable `EffectNode` trees, pure-asset cross-pack merging, TMTRAINER/Noita-style procedural emergence, live `ChainInspectorPanel` inspection, and deterministic `--write-movie` studio capture**.
- **Explicit Non-Goals (Current Phase)**: 1:1 reproduction of 50-level adventure campaign/shop/almanac/save systems, script/DLL plugin hosts inside content packs, free-canvas blueprint IDEs, or committing any private/copyrighted assets into this repository.
- **v1 Archive**: The prior GDScript Mechanic-first architecture is permanently preserved at git tag `archive/v1-mechanic-first`.

## Document Map & Truth Precedence

| Information Type | Single Source of Truth | Maintenance Rule |
|---|---|---|
| Repo coding, architecture & review rules | [AGENTS.md](AGENTS.md) | Long-lived contracts only; no dynamic counts or commit hashes |
| Public overview & quickstart | [README.md](README.md) | Sync on major architectural changes; never duplicate volatile counts |
| Architectural decisions | [wiki/decisions/README.md](wiki/decisions/README.md) | Append-only ADRs; see ADR-009 & ADR-010 for v2/v2.1 architecture |
| Validation & Godot project config | `project.godot` · `OpenPvz.sln` · `tools/validation_scenarios.json` | Machine-readable manifests |

**Truth Precedence**: C# / GDScript code, `packs/*.json`, & `OpenPvz.sln` / `project.godot` > actual `dotnet test` & Godot validation outputs > `wiki/decisions/` > historical `wiki/` & `plans/`.

## Project Structure

- `src/ProceduralGlitch.Core/`: Pure `netstandard2.1` C# library (zero Godot dependency, MIT) — split `LogicRng`/`VisualRng`, score-budget + ~5% chaos-bypass + 75% `CHAIN` generator, UTF-8 fake corrupt text, and 8×8 slice recipe.
- `src/OpenPvz.Core/`: Pure `net8.0` C# 100Hz deterministic simulation kernel (zero Godot dependency, zero hardcoded species) — continuous 2.5D `StageGrid`, polymorphic `EffectNode` tree & `EffectExecutor`, additive `ΣΔv` `DynamicsSpec`, explicit-order `Before`/`After` `EventPipeline`, `Buff & Aura`, pure-asset `PackLoader`, and isomorphic `GlitchTreeGenerator`.
- `packs/`: Public 100% pure-asset content packs (`pvz1_core/`, `chaos_demo/`) defining actors, stages, overlays, and placeholder visual maps via JSON.
- `src/OpenPvz.Godot/`: Godot 4.6 (.NET) read-only presentation & studio shell (`VisualAssetCatalog`, `GlitchAtlasBuilder`, `ProjectileMultiMeshRenderer`, `EntityViewHost`, `ChainInspectorPanel`, `UiThemeHelper`, `StudioMain`).
- `scripts/visual/reanim/`: Preserved GDScript native Reanim playback runtime for zero-reimport compatibility with externally mounted private visual packs.
- `tools/`: Validation runners, doc/guardrail checks (`check_public_extension_release_guardrails.ps1`), and offline `reanim_importer/`.
- `tests/OpenPvz.Tests/`: Fast `dotnet test` xUnit suite covering pack merge semantics, explicit `Before` ordering, additive dynamics, `de-pvz` errata, recursive `EffectNode` slots, and high-volume procedural glitch chaos stress runs.

## Build, Test, and Development Commands

From a warm worktree slot (`worktrees/openpvz/wt-N`), using PowerShell 7:

```powershell
dotnet build OpenPvz.sln
dotnet test tests/OpenPvz.Tests/OpenPvz.Tests.csproj
pwsh -NoProfile -File tools/run_validation.ps1
pwsh -NoProfile -File tools/run_all_validations.ps1
pwsh -NoProfile -File tools/check_docs_health.ps1
pwsh -NoProfile -File tools/check_public_extension_release_guardrails.ps1
```

Public validation MUST pass with `mount=none` (no private assets mounted).

## Architecture, Determinism & Code Taste

- **Strict Logic/View Separation**: `OpenPvz.Core` and `ProceduralGlitch.Core` MUST NEVER reference `Godot.*`. Presentation/audio/UI only read snapshots, `PresentationEvent[]`, and `NodeTraceEvent[]`, and consume `VisualRng` independently.
- **Engine Atoms × Pure-Asset Packs**: New universal mechanics belong in `OpenPvz.Core`; content packs (`packs/`, `local_packs/`, `local_extensions/`) remain pure JSON + media assets with zero executable code.
- **Single Unified Syntax**: Hand-authored Pack JSON, cross-pack overlays, live UI edits, and procedural glitch trees all operate on the exact same `EffectNode` / `PhaseRuleSpec` / `DynamicsSpec` representation.
- **Safety Invariants**: Preserve payload depth cap, sync recursion depth cap, per-tick node evaluation budget, entity/projectile/zone caps, and `EntityTags.ProtectedFromGlitch` on critical mechanisms.
- **Clean-Room & Asset Isolation**: Never copy decompiled or non-commercial source into `open_pvz/`. Never commit or hardcode private pack paths (`local_packs/` or `local_extensions/`) as mandatory dependencies.
- **Two Hats (`Tidy First`)**: Keep modules compact and single-purpose; land structural cleanups separately from behavior changes.
