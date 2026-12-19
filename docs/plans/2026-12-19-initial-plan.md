# StardewMAPI-nx — Implementation Plan (initial)

Date: 2026-12-19
Owner: Lead + parallel subagents

## Phase 0 — Scaffolding (this pass)

- [x] Clone repo, add `external/Switch-Smapi` submodule (pinned to fork commit c76f385).
- [x] Design doc (`docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md`).
- [ ] Root build config: `global.json` (.NET 11.0.101), `.gitignore`, `src/Directory.Build.props`.
- [ ] Solution `StardewMAPI-nx.sln` referencing all projects.
- [ ] Research reports: NeXium usage, mono-nx AOT, MonoGame Vulkan/NVK, SMAPI AOT,
      Switch assets/input, toolchain layout (parallel agents).
- [ ] Core library + tests (parallel agent).
- [ ] Analyzer library/CLI + tests (parallel agent).
- [ ] Plugin abstractions + SwitchSmapi plugin + CLI (parallel agent).
- [ ] Build scripts + wrappers (parallel agent).
- [ ] Multilingual README (EN/RU/UK/ZH), architecture, third-party notices (parallel agent).
- [ ] Integrate agents' work, build solution, run tests, fix cross-project APIs.

## Phase 1 — Host builder MVP

- [ ] `stardewmapi-nx doctor` covers .NET/Docker/WSL/submodule/game/emulator.
- [ ] `game inspect` on real Steam install (report version/files).
- [ ] `mods validate` on real mod set + dependency graph + JSON report.
- [ ] `analyze` integrates analyzer into CLI build plan.
- [ ] `plan`/`build --dry-run` emits build plan with plugin contributions.
- [ ] Tests for all core flows.

## Phase 2 — Runtime bring-up (Switch homebrew)

- [ ] Minimal Mono AOT NRO ("hello world") boots in NeXium via Windows-MCP test loop.
- [ ] MonoGame DesktopVK renderer backend + NVK `libvulkan.a` on Switch homebrew:
      640x360 clear + sprite + input + audio smoke test NRO.
- [ ] Desktop Stardew under Mono AOT (vanilla, no mods) to title screen in NeXium.
- [ ] Stub Steamworks/Galaxy; paths/saves on SD; 60 fps/audio/input checks.

## Phase 3 — SMAPI offline baking

- [ ] SMAPI 4.5.2 no-JIT fork: static mod list, pre-applied game patches.
- [ ] Offline Harmony scanner/applier (attributes, PatchAll, manual Patch analysis).
- [ ] Analyzer compatibility gates + user report.
- [ ] Trivial test mod baked and running (Entry + event + config).
- [ ] Real mod set (content-only, Harmony attribute patches), then broader testing.

## Phase 4 — Switch assets & polish

- [ ] Extract Switch controller glyphs/UI from user's own NSP; overlay pipeline.
- [ ] Joy-Con input mapping + rumble if supported.
- [ ] Packaging, release, docs, CI.

## Parallel agents (launched 2026-12-19)

1. NeXium emulator research → `docs/research/nexium.md`
2. mono-nx/terrabuilder toolchain research → `docs/research/mono-nx.md`
3. MonoGame Vulkan/NVK research → `docs/research/monogame-vulkan.md`
4. SMAPI AOT/no-JIT research → `docs/research/smapi-aot.md`
5. Switch assets/input research → `docs/research/switch-assets-input.md`
6. Core library + tests → `src/StardewMAPI.Nx.Core`, `tests/StardewMAPI.Nx.Core.Tests`
7. Analyzer → `src/StardewMAPI.Nx.Analyzer`, `.Analyzer.Cli`, tests
8. Plugins + CLI → `src/StardewMAPI.Nx.Plugins.*`, `src/StardewMAPI.Nx.Cli`
9. Build scripts → `scripts/`, `tools/`, `docs/research/toolchain-layout.md`
10. README multilingual + notices + architecture
