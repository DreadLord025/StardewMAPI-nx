# StardewMAPI-nx — agent working rules

Mandatory (user, 2026-12-21): **maximize parallel delegation to subagents** to speed up the project.
Whenever remaining tasks are independent (especially when they touch non-overlapping files), launch them
concurrently instead of sequentially, and keep working on non-overlapping tasks while agents run.
Isolate agents that would touch shared files/projects (git worktree or temp copy). Only hardware tests
(single console/SD slot/user), heavy builds (AOT, NSP, Docker) and dependent integration steps stay serial.

Project constraints:
- Code/docs in English; README in EN/RU/UK/ZH (Russian user communication).
- Never commit game files, `prod.keys` or Nintendo SDK/BRUTE/game assets; keys live outside the repo
  (local copy `%TEMP%\opencode\switch-keys\prod.keys`).
- Shared working tree: stage/commit explicit paths only; in-progress agents' files may transiently break builds.
- Hardware tests run on real Switch V2 (Mariko, UltraNX/DBI MTP/hbmenu) and NeXium emulator on Windows;
  clean SD test artifacts after each run.
- **SD data layout (user rule, 2026-12-21):** all runtime data on the Switch SD card lives under
  `/switch/StardewMAPI-nx/` (`sdmc:/switch/StardewMAPI-nx/`): `home/` (saves, config, ErrorLogs), `logs/`,
  `home/.cache` (`TMPDIR`), `Content/ContentHashes.json` (manifest mirror), `Mods/`, `smapi-internal/`,
  alongside the NRO/NSP (`sdmc:/switch/StardewMAPI-nx.nro`). The one-shot
  `tmp/`, `official-save-data/`, `saves-import/` staging folders are created lazily and removed after
  the startup save import (`saves-import/` is kept only when it has failed/unimported user files).
  Never scatter data under `sdmc:/stardew/`. The native launcher, `SwitchHostPaths`, Baking, Packaging, GamePatcher
  (`SdContentRoot`), CLI, stage scripts and tests must all use the `/switch/StardewMAPI-nx` root.
- Plan: `docs/plans/2026-12-19-initial-plan.md`; research/evidence: `docs/research/*.md`.
