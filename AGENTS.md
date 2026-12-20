# Repository Guidelines — OpenPVZ

## Project Positioning & License

OpenPVZ is a Godot 4.x / GDScript open, composable PVZ-like rule engine licensed under **`GPL-3.0-or-later`** (see [LICENSE](LICENSE)).

- **Core Focus**: Maintain a **recognizable classic PvZ combat/audio baseline** (faithful enough not to break immersion) while prioritizing **plug-and-play extension packs (`extensions/<pack>/`) for emergent rule combinations, error-tech spectacles, and deterministic video studio capture**.
- **Explicit Non-Goals (Current Phase)**: 1:1 frame-exact reproduction of every original minigame/almanac/shop/50-level adventure campaign, public end-user packaging/tutorials, or committing any private/copyrighted assets into this repository.

## Document Map & Truth Precedence

| Information Type | Single Source of Truth | Maintenance Rule |
|---|---|---|
| Repo coding, architecture & review rules | [AGENTS.md](AGENTS.md) | Long-lived contracts only; no dynamic counts or commit hashes |
| Public overview, autoloads & license | [README.md](README.md) | Sync on major architecture/autoload changes; defer dynamic counts to manifests |
| Current status & active architecture | [wiki/01-overview/23-当前阶段与实现路线.md](wiki/01-overview/23-当前阶段与实现路线.md) · [wiki/index.md](wiki/index.md) | Do not hand-copy volatile scenario/file counts or commit hashes |
| Architectural decisions | [wiki/decisions/README.md](wiki/decisions/README.md) | Append-only ADRs; supersede rather than rewrite history |
| Frozen Mechanic families | `scripts/core/defs/combat_mechanic.gd` (`ALLOWED_FAMILIES`) | Code is authority; changes require an ADR |
| Autoloads & validation scenarios | `project.godot` · `tools/validation_scenarios.json` | Machine-readable manifests; docs reference rather than duplicate |
| Active drafts & cold historical archives | `plans/` · `plans/archive/` | `plans/archive/` is cold read-only history; exclude from hot search |

**Truth Precedence**: Code & `.tres` / `project.godot` manifests > actual Godot validation reports > `wiki/` > `plans/` > `plans/archive/`.

## Project Structure & Module Organization

`scripts/` contains runtime systems; `autoload/` provides registries and services; `data/combat/` stores `.tres` Resource-based content; `scenes/` contains gameplay, showcases, and validation scenes; `extensions/` holds public packs; `tools/` holds validation and guardrail scripts; `wiki/` holds current documentation. Read the nearest directory-level `AGENTS.md` before editing a module.

## Build, Test, and Development Commands

Open `project.godot` in Godot; F6 runs a selected scene. From the working checkout (in `pvz-ws`, an allocated warm worktree slot `worktrees/openpvz/wt-N`), using PowerShell 7:

```powershell
godot --editor --path .
pwsh -NoProfile -File tools/run_validation.ps1 -Scenario "res://scenes/validation/<scenario>.tres"
pwsh -NoProfile -File tools/run_all_validations.ps1 -MaxParallel 8
pwsh -NoProfile -File tools/check_docs_health.ps1
pwsh -NoProfile -File tools/check_public_extension_release_guardrails.ps1
```

Public validation batches exclude `local_private` and MUST pass with no private asset pack mounted (`mount=none`).

## Coding Style, Architecture & Code Taste

- **Style**: UTF-8, tab indentation in GDScript, `PascalCase` classes, `snake_case` functions/files, `StringName` identifiers, `.tres` Resources with exported properties.
- **Unique Authoring Pipeline**: Preserve `CombatArchetype + CombatMechanic[] -> MechanicCompiler -> RuntimeSpec -> EntityFactory`. Avoid entity-specific `if` branches in `BattleManager`, `EntityFactory`, or `EffectRegistry`. Extensions use `RegistryBase + RegistryConfig + ContributorDef` and NEVER override `core.*`.
- **Determinism & Isolation**: Use `DebugService`, deterministic 100Hz simulation time (`GameState`), and seeded randomness; presentation/audio/UI must NEVER mutate combat outcomes. Never hardcode `preload("res://local_extensions/...")` or absolute host paths.
- **Two Hats (`Tidy First`) & Anti-Bloat**: Default to minimal feature/fix edits; reject speculative abstractions, 1:1 shallow pass-through wrappers, over-defensive catch-all branches, and milestone grab-bag filenames (`*Batch*`, `*P1*`, `*Misc*`). When concrete duplication or module bloat hits, land a behavior-preserving `tidy:`/`refactor:` commit passing Quick validation before adding new behavior.
- **Clean-Room License Hygiene**: Never copy code from decompiled repositories or non-commercial projects into this repository. Follow [wiki/05-governance/contributor-guide.md](wiki/05-governance/contributor-guide.md) for detailed constraints.

## Testing, Commits & Workspace Boundaries

- Anchor validation scenarios on stable combat semantics, protocol invariants, and regressions—not brittle UI strings or private call ordering. Register scenarios in `tools/validation_scenarios.json` and distinguish automated headless results from visual checks.
- Use scoped commit prefixes (`feat(scope):`, `fix(scope):`, `tidy(scope):`, `docs(scope):`, `governance:`). Keep commits within one repository.
- In `pvz-ws`, the main `open_pvz/` checkout is read-only; edit in fixed warm worktree slots (`worktrees/openpvz/wt-1..wt-3`). Workspace-level agent skills live exclusively in the private governance root `pvz-ws/.agents/skills/`.
