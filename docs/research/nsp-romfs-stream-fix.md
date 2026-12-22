# NSP RomFS content: `TitleContainer.OpenStream` devoptab fix + NSP rebuild

Status (2026-12-21): **compat patch + DLL rebuilt in Docker, NSP rebuilt and statically verified; hardware
launch pending.** Scratch root: `C:\Users\DreadLord\AppData\Local\Temp\opencode\nsp-content-root-fixed\`
(logs, manifests, validation + `verify-out\`); compat build scratch
`...\Temp\opencode\nsp-romfs-fix\`. Repo: `C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx` at
`e171867`; only `native/monogame-compat/patches/monogame-stardew-compat.patch` and this document were
touched (no commit/push, no SD/MTP/hardware access).

## Problem (real hardware, NSP with Content in RomFS)

Launcher log: `stardewmapi-nx: NSP romfs Content detected, ContentHashes.json already up to date on SD`,
`NSP romfs Mods detected...`, `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`, `GameRunner..ctor` root
`romfs:/Content`. First asset load failed:

```
Microsoft.Xna.Framework.Content.ContentLoadException: Failed loading asset 'Data\BigCraftables'.
 ---> ContentLoadException: Opening stream error.
 ---> System.ArgumentException: Invalid filename. TitleContainer.OpenStream requires a relative path.
      romfs:/Content/Data\BigCraftables.xnb
   at Microsoft.Xna.Framework.TitleContainer.OpenStream(String name)
   at Microsoft.Xna.Framework.Content.ContentManager.OpenStream(String assetName)
```

On the Native platform `ContentManager.OpenStream` (no `DESKTOPGL || WINDOWS`) passes
`Path.Combine(RootDirectory, assetName) + ".xnb"` = `romfs:/Content/Data\BigCraftables.xnb` to
`TitleContainer.OpenStream`, which rejects it as rooted and would otherwise run it through
`NormalizeRelativePath` (`new Uri("file:///" + ...)` — treats `romfs:` as a URI scheme and mangles it).
`MG.OpenRead(path)` → `MG_Asset_Open` → `fopen(path, "rb")` already resolves libnx devoptab paths once
`romfsInit()` ran (the launcher does).

## Fix (in `patches/monogame-stardew-compat.patch`, both files under `MonoGame.Framework/`)

`TitleContainer.cs` (all under `#if STARDEWMAPI_NX`, `#else` keeps upstream code):

* `OpenStream`: `var directPath = IsDirectPath(name);` — throw the rooted-path `ArgumentException` only
  when `!directPath && Path.IsPathRooted(name)`. `ContentProvider` block unchanged.
* Path normalization: `directPath ? name.Replace('\\', '/') : NormalizeRelativePath(name)` (sequential
  assets use `\`, so `Data\BigCraftables` becomes `Data/BigCraftables`).
* Open: `stream ??= directPath ? PlatformOpenStreamDirect(safeName) : PlatformOpenStream(safeName);`
  (null still becomes `FileNotFoundException(name, null)`; `ContentProvider.OpenReadStream` still runs
  first when a provider is set).
* `OpenStreamNoException`: same direct-path handling (return `null` only for non-direct rooted/empty
  names; direct paths open via `PlatformOpenStreamDirect`).

`Platform/Native/TitleContainer.Native.cs` (new `#if STARDEWMAPI_NX` block):

* `IsDirectPath(string)` — true for `Path.IsPathRooted(name)` and for Switch devoptab roots
  (`name.Length >= 3 && name[1] == ':' && (name[2] == '/' || name[2] == '\\')` → `romfs:/`, `sdmc:/`,
  `nand:/`, `X:\`, ...).
* `PlatformOpenStreamDirect(string normalizedName)` — `try { return MG.OpenRead(normalizedName); } catch { return null; }`.
  No `MGP.Platform_MakePath(Location, ...)` prefix (that is only right for relative paths);
  `ReadOnlyAssetStream` throws `FileNotFoundException` when `MG_Asset_Open` returns 0, which the caller
  converts to its own `FileNotFoundException` as before.

No new P/Invoke, no `libmgruntime.a` change, no assembly API change (still
`MonoGame.Framework, Version=3.8.3.1`); `ContentReaders.dll` `f5387c8f…` still binds.

Patch: **63,897 B**, SHA-256 `9b8c679b53ed1c86c935dfc0f68c6c5c41ba10e6e5c69c0996573ea8f5527209`
(was 59,117 B; +124 lines: 2 new file sections, 6 hunks). Applies cleanly after
`patches/mgruntime/monogame-switch.patch` (24/24 files, 0 rejects).

New `native/monogame-compat/out/MonoGame.Framework.dll`: **768,512 B**, SHA-256
**`daf83eba53483ac80a55eb9b50bdfaba2ad90e925858f60c32a592d22f6ecb9b`** (was 768,000 B `b294607d…`),
`dotnet build -c Release`: 0 errors, 29 unique warnings (upstream baseline 29).

### Static verification of the DLL (IL)

`nsp-romfs-fix\iltool` (System.Reflection.Metadata IL decoder; log
`nsp-romfs-fix\logs\il-titlecontainer.txt`), on the compat DLL and on the **trimmed DLL extracted from
the final NSP** (`nsp-content-root-fixed\verify-out\il-titlecontainer-trimmed-from-nsp.txt`):

* `TitleContainer.OpenStream` (254 B IL): calls `IsDirectPath`, `Path.IsPathRooted`,
  `NormalizeRelativePath`, `String.Replace`, `PlatformOpenStream`, `PlatformOpenStreamDirect`
  (both open calls present under the branch).
* `TitleContainer.OpenStreamNoException` (79 B IL): `IsDirectPath`, `IsPathRooted`,
  `NormalizeRelativePath`, `Replace`, `PlatformOpenStream`, `PlatformOpenStreamDirect`.
* `TitleContainer.IsDirectPath` (67 B IL): `IsNullOrEmpty`, `IsPathRooted`, `get_Length`, 3× `get_Chars`.
* `TitleContainer.PlatformOpenStreamDirect` (16 B IL): `call .MG::OpenRead`.

## NSP rebuild (serial Docker stages, `stardewmapi-nx-toolchain:20260219-rel3`, repo `:ro`)

Predecessor prepare reused (`nsp-content-root\work\build\prepare` copied: 3,809 files / 671,195,405 B,
`prepare.json` `459066d8…`, Content 3,561 files / 561,626,710 B). Inputs: `libmgruntime.a` 10,411,160 B
`79f6d7e2…`, `libSDL2.a` 9,526,540 B `6baa65de…`, `libFAudio.a` 1,771,018 B `5ce9607c…`, turbo
`libvulkan.a` + `stubs/switch_elf_stubs.c`, `vulkan-headers`, `hacbrewpack` v3.05; CLIs from repo
`bin/Release/net11.0` at HEAD `e171867` (GamePatcher.Cli `09fb6dba…`, Patcher.Cli `06ffe6d5…`,
NativeStubs `fc8449f2…`).

| Stage | Wall | Key results |
|---|---:|---|
| patch `--clean --content-root romfs:/Content --monogame-dll <new> --content-readers cr-out\ContentReaders.dll` | 38 s | **12 applied, 1 skipped (`disable-newtonsoft-dynamic-delegates`), 0 unsupported**; `nsp-content-root` Applied; MonoGame swapped `daf83eba…` (768,512 B); ContentReaders installed `f5387c8f…`; p/invoke stubs 2,963 (`c507a953…`); `Stardew Valley.dll` 5,391,360 B `42ffaf84…` (unchanged pass output); `patch.json` `831400c3…`, `contentRoot {mode:"romfs", root:"romfs:/Content"}` |
| aot `--bcl-patch --clean` | 214 s | BCL patch applied `85ba52b7… -> f35d1dc1…` (auto, SDK restored); ILLink 19.8 s, 0 errors (169 warnings); **72 modules, 235,617 / 236,413 methods compiled (796 skipped)**, objects 380,688,504 B, **.text 104,224,536 B**; 72/72 SHA-256 + MVID matched; aot-manifest `06f43e04…` |
| link `--clean --version 0.1.0-nsp-romfs` (hooks above) | 124 s | build.log 0 warnings / 0 errors; NRO **234,924,488 B `bc9dd5039c3d6799cc6cb4d6888e0e2888086d0bfc6d3a42fbfc21f1064c06f4`**; ELF 371,640,248 B `d0133c7e…`; RomFS 74 files / 47,551,668 B; link-manifest `b1ef8e0c…` |
| nsp (`--version 0.1.0-nsp-romfs`, `--icon` = original Switch icon, `--keep-work`) | 148 s (build 133 s, hacbrewpack 33 s) | Content embedded **3,561 files / 561,626,710 B**; RomFS **3,635 files / 609,178,378 B**; validation `passed` |

### Artifact

| Item | Value |
|---|---|
| NSP | `nsp-content-root-fixed\out\StardewMAPI-nx-0.1.0-nsp-romfs.nsp` (copy: `...\Temp\opencode\unified\StardewMAPI-nx-0.1.0-nsp-romfs.nsp`) |
| Bytes | **678,626,520** |
| SHA-256 | **`3dce029499bc1ac6ae328ad609817939a5437332abe33a5fdcb385efdae51381`** |
| Manifest | `out\nsp-manifest.json` (5,880 B, sha256 `372688d7aa457c59db75a93b5f2c929f8ddd1d6c1140910d7cedfe80328187a6`), `contentRoot.patchMode=romfs`, `patchRoot=romfs:/Content`, `envVar=STARDEWMAPI_NX_CONTENT_ROOT`, `sdManifestMirror=sdmc:/stardew/Content/ContentHashes.json` |
| PFS0 | 3 NCAs (header 216): `95126603e7499698abe33ea982365ad9.nca` 199,680 B (Control), `e1e563651174ef1fbe08ccf842e12a2f.nca` 678,422,528 B (Program), `0ee7f01b2a4a835ae7b4af76c2442a4a.cnmt.nca` 4,096 B (Meta) |

## Icon — extracted from the original Switch NSP (not the Steam exe icon)

Source: `C:\Users\DreadLord\Downloads\Nintendo\Stardew Valley [0100E65002BB8000][v0].nsp` (921,195,344 B,
title ID `0100e65002bb8000`, Control NCA `947c6ed675ac0b628f3aeeb5fd21ac0d.nca`, SDK 3.5.0.0). The
toolchain's hactool 1.4.0 has no `--nacp/--icon`, so the Control NCA RomFS was extracted
(`--romfsdir`) and its bundled `icon_AmericanEnglish.dat` (all 8 language `icon_*.dat` are byte-identical)
taken as-is. Saved outside the repo: `%TEMP%\opencode\nsp-icon\switch-original-icon-256.jpg` (also
`nsp-content-root-fixed\icon\…`), passed to `stage_nsp.sh --icon`.

* Original Switch icon JPEG: **90,062 B**, 256×256 (SOF0, 3 components), SHA-256
  **`ff757b7abb187d3aa819b46461bdc261264b8351d8d1dfc4e7550ef4765e15ab`**.
* Extracted from the new NSP's Control NCA RomFS: `icon_AmericanEnglish.dat` 90,062 B `ff757b7a…` —
  **exact byte match**. (NACP layout matches the original NSP: `control.nacp` 16,384 B `5cf43a54…` with
  title `StardewMAPI-nx`, icon carried as `icon_AmericanEnglish.dat` in the Control RomFS, no embedded
  JPEG in `control.nacp`.)
* Note: the official icon contains EXIF (`FF E1 Exif`), so `stage_nsp.sh` prints its EXIF warning; it is
  the exact official console icon and is used unchanged (the original NSP ships the same file).
* Extracted artifacts: `nsp-content-root-fixed\verify-out\control\{control.nacp,icon_AmericanEnglish.dat}`.
* Update 2026-12-22: this official icon is now the repo default `scripts/nsp/icon-256.jpg`, with only its
  255-byte APP1 EXIF segment (length field 0x00FD) removed losslessly (89,807 B, SHA-256
  `210f7314027b1b9442bf0fe56ca0dca94ebd14f94c3aa7628c58e35691642f26`; decoded 256×256 pixels identical
  to the 90,062 B official file, so `stage_nsp.sh` no longer prints the EXIF warning). Re-extracted with
  hactool 1.4.0 in the toolchain image from the same NSP's Control NCA `947c6ed6….nca` (`--romfsdir`).

## Independent verification of the published NSP (`scripts\verify_nsp.sh` + `verify_hashes.sh`)

* hactool 1.4.0 PFS0/NCAs: Program NCA NCA3, Title ID `0100535444570000`, SDK 0.12.17.0, `NPDM Signature (GOOD)`,
  `IVFC Level 0..5 (GOOD)`, `Hash Table (GOOD)`, `Superblock Hash (GOOD)` (Fixed-Key/ACID signatures `FAIL`
  expected: unsigned homebrew NSP); Control/Meta NCA3, IVFC GOOD.
* Program NCA RomFS extracted (rc=0): **3,635 files / 609,178,378 B**, Content **3,561 files / 561,626,710 B**;
  file-list parity vs staged sources **FILELIST MATCH (3,635 entries)** (`verify-out\verify-romfs-filelist.diff` 0 B);
  40/40 sampled Content files hash-identical to Steam-prepared Content; key hashes:
  `Content/ContentHashes.json` `8143aa31…`, `Content/XACT/Wave Bank.xwb` `5ef10988…`,
  `Content/Data/Objects.xnb` `f29fcd49…`, `Content/Data/BigCraftables.xnb` `e0e23b64…`,
  `Content/Effects/ShadowRemoveMG3.8.0.xnb` `8a42e74c…`.
* RomFS managed/AOT files match staged link RomFS byte-for-byte: `MonoGame.Framework.dll` (trimmed)
  764,928 B **`38ca39d12d8a9deaf829e5660b06597dff000237b76e4ce73e18c9f3d6b6941a`**, `Stardew Valley.dll`
  5,388,288 B `8aec5f46…`, `ContentReaders.dll` 176,640 B `05ae5b16…`, `StardewValley.GameData.dll`
  73,728 B `09b6f79c…`, `System.Private.Xml.dll` `c1f8a9f6…`, `icudt77l.dat` `310d9b2c…`, `aot_config.ini` `81c65224…`.
  The trimmed `MonoGame.Framework.dll` extracted from the NSP carries the new IL (see above).
* Patched `Stardew Valley.dll` (UTF-16LE #US heap): `STARDEWMAPI_NX_CONTENT_ROOT` ×1, `romfs:/Content` ×1,
  `/stardew/Content` ×1 → env gate intact.
* `exefs/main` (NSO0, 67,704,065 B `073c820c…`): `STARDEWMAPI_NX_CONTENT_ROOT` ×1, `romfs:/Content` ×2,
  `NSP romfs %s detected, mirrored to SD` ×1, `/switch/StardewMAPI-nx` ×1; launcher log lines
  `NSP romfs Content detected` ×3, `ContentHashes.json already up to date on SD` ×1 (unchanged).

## Hardware test steps (coordinator)

1. Install `%TEMP%\opencode\unified\StardewMAPI-nx-0.1.0-nsp-romfs.nsp` via DBI MTP (`5: SD Card install` or
   `6: NAND install`; unsigned → sys-patch required).
2. With `/stardew/Content` absent or renamed, launch the home-menu tile (icon should be the official
   Stardew Valley Switch icon). Expect title screen and farm load from `romfs:/Content`; no
   `TitleContainer.OpenStream requires a relative path` / `Failed loading asset 'Data\BigCraftables'`.
3. `sdmc:/switch/StardewMAPI-nx/launcher.log`: `stardewmapi-nx: NSP romfs Content detected,
   ContentHashes.json ... on SD`; only `ContentHashes.json` appears on SD under `/stardew/Content` .
4. Check saves, audio/XACT, rumble (`mg-audio:`, `mg-rumble:`), and that an NRO/SD-Content boot still
   loads `sdmc:/stardew/Content` (relative/SD path behavior unchanged).

## Risks / open items

* Hardware is the final test: `MG.OpenRead` (`fopen`) is proven for `romfs:` in the launcher;
  `System.IO.File.OpenRead` on Switch is untested and was not used. `sdmc:`/other devoptab and absolute
  `/...` paths go through the same direct branch (libnx default-device semantics; untested on hardware).
* The icon's EXIF comes from the official NSP asset; if Horizon ever ignores it, the same control NCA
  layout as the original NSP is used, so it should behave identically.
* **SD layout rule drift:** `AGENTS.md` (updated during this task) mandates all runtime data under
  `sdmc:/switch/StardewMAPI-nx/`, never `sdmc:/stardew/`. This NSP was built from repo `e171867`, whose
  launcher still mirrors `ContentHashes.json` to `sdmc:/stardew/Content/ContentHashes.json`
  (`LAUNCHER_CONTENT_DIR_SD`) and whose `nsp-content-root` pass returns `/stardew/Content` for SD
  Content; logs/saves already use `sdmc:/switch/StardewMAPI-nx/`. Migrating those two paths is outside
  this task's file scope (launcher + GamePatcher pass) and must be done in a follow-up rebuild.
* `native/monogame-compat/README.md` still lists the old DLL hash `497b6c59…` (not edited; out of scope).
