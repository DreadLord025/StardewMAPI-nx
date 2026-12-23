# NSP mod-data mirror (RomFS → SD), progress overlay and first-run cost

Status: **implemented 2026-12-23** in the native launcher (`src/native/main.c`,
`src/native/overlay.c/.h`); hardware-verified pending a boot of the rebuilt
`1.00-bigpack` NSP.

## Why the mirror exists

In an NSP build the mod **code** is AOT-compiled into the NRO, while mod **data**
(manifest.json, content.json, images, maps, i18n) is embedded in the Program NCA
RomFS at `romfs:/Mods` and `romfs:/smapi-internal`. The baked catalog still gives every
mod `DirectoryPath = /switch/StardewMAPI-nx/Mods/<folder>` (POSIX SD path,
`SwitchHostPaths.ModsPath`), because:

- SMAPI, ContentPatcher and mods read their files through managed `System.IO`
  (`File.ReadAllText/OpenRead`, content-pack assets, `config.json`); on this Mono
  port managed paths resolve on the SD device (`sdmc:`), while `romfs:/` is wired to
  the native libnx `fopen` used by MonoGame's content manager (so game `Content` is
  read straight from `romfs:/Content` with only `ContentHashes.json` mirrored);
- mod folders must be **writable** (`config.json`, `config.user.json`,
  `SMAPI-config.json` live on SD and are preserved by the mirror), and users may
  keep extra SD files/mods — the mirror never deletes SD files not in the RomFS.

So the launcher mirrors `romfs:/smapi-internal` and `romfs:/Mods` to the SD card
before Mono starts. For small packs (NPCMapLocations, one CP pack) this is 19–23
files and instant. The 137-mod pack is **15,967 files / 627 MB** (9,042 files after
the first partially completed boot before it was aborted).

## What went wrong on the first big-pack boot

`launcher-20261223-132643.log` ended right after
`NSP romfs smapi-internal detected, mirrored to SD (...)` and never reached the
`Mods` completion line: the black screen was the first-time mirror copy still
running (the SD `Mods` folder held ~9,042 of the 15,967 files when inspected
later), with no progress output and no per-file logging. It was not a crash.

## Launcher changes (2026-12-23)

- **Progress overlay** (`overlay.c/.h`): native framebuffer screen via the libnx
  console renderer (`PrintConsole.renderer->drawChar`, no stdout dependency — the
  launcher log keeps owning stdout/stderr through its devoptab redirect). Shown
  when the Mods mirror is large (>200 files or >8 MiB): title `StardewMAPI-nx`,
  `Copying mod data to the SD card...`, 68-char ASCII bar with percent,
  `N / M files   x.x / y.y MiB   mm:ss`, note "First run only...". Updated at most
  every 120 ms (plus inside `launcher_copy_file` per 128 KiB chunk); torn down
  (`consoleExit`) before Mono starts.
- **Progress in the launcher log** every ~3 s:
  `romfs Mods mirror progress: N/M files, X/Y bytes, elapsed=...ms`, plus start and
  completion lines with copied/unchanged/user_kept/failed counts.
- **Error screen**: if any copy fails, the overlay shows an error page with the
  failure count and the first failed path/errno; user chooses A = continue anyway
  or + = exit. The first 16 failed paths are logged with errno.
- **Skip on later boots**: after a complete mirror (`failed == 0`) the launcher
  writes `sdcard:/switch/StardewMAPI-nx/Mods/.stardewmapi-mirror-id` containing
  `v1 <16-hex signature>`; the signature is an order-independent XOR hash over the
  `romfs:/Mods` tree (relative path + file size). On the next boot a scan of the
  RomFS tree computes the same signature (cheap metadata walk, no reads) and, if
  it matches and the SD folder exists, the mirror is skipped entirely
  (`NSP romfs Mods detected, SD mirror up to date (...)`). A rebuilt NSP with a
  different Mods tree changes the signature and re-mirrors (unchanged files are
  compared bytewise, user configs kept).
- **Faster copy**: `launcher_copy_file` uses a static 128 KiB buffer instead of
  16 KiB (fewer fsdev write round-trips).

The same `romfs:/Content/ContentHashes.json` mirror and `smapi-internal` mirror are
unchanged; those are tiny and do not show the overlay.
