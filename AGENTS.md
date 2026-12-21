# Repository Guidelines — OpenPVZ (v2)

## Project Positioning & License

OpenPVZ is a Godot 4.6 (.NET) + pure C# open, composable PVZ-like deterministic rule engine licensed under **`GPL-3.0-or-later`** (see [LICENSE](LICENSE)). The game-agnostic `src/ProceduralGlitch.Core/` library is additionally marked **`MIT`** (see [src/ProceduralGlitch.Core/LICENSE](src/ProceduralGlitch.Core/LICENSE)) for cross-project reuse.

- **Core Focus**: Maintain a **recognizable classic PvZ combat/visual baseline** aligned with binary-verified errata while prioritizing **composable rule overlays, TMTRAINER-style procedural glitch emergence, and deterministic `--write-movie` studio capture**.
- **Explicit Non-Goals (Current Phase)**: 1:1 reproduction of 50-level adventure campaign/shop/almanac/save systems, public end-user packaging/tutorials, or committing any private/copyrighted assets into this repository.
- **v1 Archive**: The prior GDScript Mechanic-first architecture is permanently preserved at git tag `archive/v1-mechanic-first`.

## Document Map & Truth Precedence

| Information Type | Single Source of Truth | Maintenance Rule |
|---|---|---|
| Repo coding, architecture & review rules | [AGENTS.md](AGENTS.md) | Long-lived contracts only; no dynamic counts or commit hashes |
| Public overview & quickstart | [README.md](README.md) | Sync on major architectural changes; never duplicate volatile counts |
| Architectural decisions | [wiki/decisions/README.md](wiki/decisions/README.md) | Append-only ADRs; see ADR-009 for v2 architecture |
| Validation & Godot project config | `project.godot` · `OpenPvz.sln` · `tools/validation_scenarios.json` | Machine-readable manifests |

**Truth Precedence**: C# / GDScript code & `OpenPvz.sln` / `project.godot` > actual `dotnet test` & Godot validation outputs > `wiki/decisions/` > historical `wiki/` & `plans/`.

## Project Structure

- `src/ProceduralGlitch.Core/`: Pure `netstandard2.1` C# library (zero Godot dependency, MIT) — split `LogicRng`/`VisualRng`, score-budget + ~5% chaos-bypass + 75% `CHAIN` generator, UTF-8 fake corrupt text, 8×8 slice recipe, and anti-avalanche dispatcher.
- `src/OpenPvz.Core/`: Pure `net8.0` C# 100Hz deterministic simulation kernel (zero Godot dependency) — 4 core primitives (`World`, `PropertySet`, `Buff & Aura`, `Before/After EventPipeline & RuleRuntime`), 8-kind entity universe, classic benchmark units, and native `ProceduralGlitchAdapter`.
- `src/OpenPvz.Godot/`: Godot 4.6 (.NET) read-only four-channel presentation & studio shell (`VisualAssetCatalog`, `GlitchAtlasBuilder`, `ProjectileMultiMeshRenderer`, `EntityViewHost`, `StudioMain`).
- `scripts/visual/reanim/`: Preserved GDScript native Reanim playback runtime for zero-reimport compatibility with externally mounted `classic_original_assets`.
- `tools/`: Validation runners, doc/guardrail checks, and offline `reanim_importer/`.
- `tests/OpenPvz.Tests/`: Fast `dotnet test` xUnit suite covering determinism, `de-pvz` errata, overlays, and high-volume procedural glitch chaos stress runs.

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

- **Strict Logic/View Separation**: `OpenPvz.Core` and `ProceduralGlitch.Core` MUST NEVER reference `Godot.*`. Presentation/audio/UI only read snapshots and `PresentationEvent[]` and consume `VisualRng` independently.
- **No Dual-Track Hacks**: Classic units, non-destructive cross-pack overlays, and procedural glitch seeds all run through the same 4 primitives (`World`, `PropertySet`, `Buff & Aura`, `Before/After EventPipeline`).
- **Safety Invariants**: Preserve `RecursionDepth < MaxRecursionDepth`, `TriggersThisTick < MaxTriggersPerTick`, entity/projectile caps with graceful degradation, and `EntityTags.ProtectedFromGlitch` on Lawn Mowers and critical mechanisms.
- **Clean-Room & Asset Isolation**: Never copy decompiled or non-commercial source into `open_pvz/`. Never commit or hardcode `local_extensions/classic_original_assets` as a mandatory dependency.
- **Two Hats (`Tidy First`)**: Keep modules compact and single-purpose; land structural cleanups separately from behavior changes.
