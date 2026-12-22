# Switch controller glyphs: Desktop/Switch content research + local overlay pipeline

Date: 2026-12-22
Branch: `work/switch-glyphs` (based on `14f5e9e`, isolated worktree)
Scope: plan item 115 — Switch controller glyphs/UI overlay pipeline without shipping game assets or using real
hardware. Host tooling and tests only; no full AOT/NSP build, no NSP extraction, no keys read or printed.

Related: [`switch-assets-input.md`](switch-assets-input.md) (§4–§6, with a correction note), [`game-patcher.md`](game-patcher.md),
[`nsp-implementation.md`](nsp-implementation.md), [`mod-content-images.md`](mod-content-images.md).

---

## 1. TL;DR

1. **Switch glyphs are already inside the desktop 1.6.15 `Content/LooseSprites/ControllerMaps*.xnb` sheet.**
   Each of the 12 localized XNBs decodes to one **841×1152 Color (RGBA8) Texture2D** with four 288-row bands:
   Xbox (0–287), PlayStation (288–575), **Switch (576–863)**, PlayStation circle-confirm (864–1151).
   No NSP extraction is required for the default path.
2. **The naive `+576` band shift showed the wrong A/B labels under the port's Switch-label mapping.**
   The Switch band's six-glyph row is laid out by **physical position**: `Y, B, A, X, −, +`
   (left, bottom, right, top, minus, plus), while the Xbox row is `X, A, B, Y, Back, Start` at the same
   x positions. Band cells are 28 px at x = 513/541/569/597/625/653; glyph pixels are 26×26 at
   x = 514/542/570/598/626/654, y = 260–285 (band-local). The port maps SDL `a:b0, b:b1, x:b3, y:b2`
   (Switch labels: A = confirm, B = cancel, Y = use tool, X = craft), so:
   - logical **A** (Xbox slot x=541/542) must draw Switch **A**, which is at Switch-band slot x=569/570;
   - logical **B** (Xbox slot x=569/570) must draw Switch **B**, which is at Switch-band slot x=541/542;
   - X (x=513), Y (x=597), Back→minus (x=625), Start→plus (x=653) keep the same x.
3. **Call sites (1.6.15.24356).** `StardewValley.Utility.controllerMapSourceRect(Rectangle)` returns its
   argument unchanged. All callers except one go through it:
   `ButtonTutorialMenu` `(512+which*84, 0, 84, 218)`, `BobberBar` `(681, 0, 96, 138)`,
   `AbigailGame` `(681, 157, 160, 96)` (tutorial/help art), `LocalCoopJoinMenu` `(653, 260, 28, 28)` (Start)
   and `(569, 260, 28, 28)` (logical B/cancel), `EmoteMenu` `(625, 260, 28, 28)` (Back). The only direct
   `Game1.controllerMaps` read is `TooManyFarmsMenu.draw`: `(542, 260, 26, 26)` (logical A) from band 0.
   Earlier notes said the emote/co-op menus read the sheet directly; they do not.
4. **Two complementary fixes, both implemented:**
   - **GamePatcher `switch-controller-glyphs` (IL, no asset change):** `controllerMapSourceRect` now shifts
     y by +576 and swaps the A/B glyph x positions for glyph-row rects (y=260, 26/28 px);
     `TooManyFarmsMenu.draw`'s direct rect is redirected from `(542,260,26,26)` to
     `(570, 836, 26, 26)` (Switch band A glyph).
   - **Local asset overlay (recommended, covers direct readers even without IL):** new
     `StardewMAPI.Nx.SwitchAssets.Cli glyphs` reads the user's desktop `Content`, builds a fresh
     `--user-content` directory with uncompressed `LooseSprites/ControllerMaps*.xnb` + a merged
     `ContentHashes.json`, and writes a JSON report. Band 0 becomes the Switch band with the logical
     A/B cells swapped; band 2 stays the physical-order Switch band for the `+576` pass. Bands 1/3 and all
     non-glyph art stay desktop. Optionally `--switch-content <dir>` uses the user's own extracted Switch
     `ControllerMaps*.xnb` band 2 for both bands (validated 841×1152 Color, same layout; rejected otherwise).
5. **`--user-content` works end to end for both packaging paths.**
   `stardewmapi-nx build` now forwards `--user-content` to `stage_package.sh` (SD payload) as well as to the
   NSP stage; `SdPayloadBuilder` (`PayloadBuildOptions.UserContentDirs`) and `Packaging.Cli --user-content`
   merge overlay dirs in order (later wins) with `ContentHashes.json` updated by the glyph tool. Safe default:
   no overlay → unchanged desktop Content + IL pass; overlay absent → nothing written; bad sheet/geometry →
   hard error, no partial output.

---

## 2. Content research and evidence

### 2.1 Sheet geometry (real desktop Content, read-only)

All 12 files `Content/LooseSprites/ControllerMaps.xnb` + locales
(`de-DE es-ES fr-FR hu-HU it-IT ja-JP ko-KR pt-BR ru-RU tr-TR zh-CN`) decode with the new
`StardewMAPI.Nx.Xnb.XnbTexture2D`:

| Check | Result |
|---|---|
| XNB header | platform `w`, version 5, flags `0x81` (HiDef + LZX) for all 12 |
| Decompressed payload | 3,875,505 B (RGBA 841×1152×4 = 3,875,328 B + 177 B reader/table/header) |
| Surface format | `0` = Color (RGBA8), 1 mip level |
| File sizes on disk | 47,152–77,514 B (base `ControllerMaps.xnb` 48,368 B) |
| Band 0 SHA-256 (base, first 16 hex) | `C2AF020AE49E92A8` |
| Band 2 SHA-256 (base, first 16 hex) | `FCC553A608088F66` |
| Glyph row | 6 glyphs, 26×26 px at y=260–285, 1 px margins in 28 px cells starting x=513,541,569,597,625,653 |

Visual check of the base sheet glyph rows (temp extraction, not committed):
band 0 = `X A B Y [Back] [Menu]`; band 2 = `Y B A X − +`.

### 2.2 Code paths (`Stardew Valley.dll` 1.6.15.24356, SHA-256 `7f1e5b8e…deaee`)

Decompiled sources (temp copy) and IL inspect of the real DLL:

| Site | Rect / behavior | Band handling |
|---|---|---|
| `StardewValley.Utility.controllerMapSourceRect(Rectangle)` | returns `xboxSourceRect` (`ldarg.0; ret`) | patched by pass 7 |
| `StardewValley.Menus.ButtonTutorialMenu.draw` | `(512 + which*84, 0, 84, 218)` via helper | tutorial art → +576 |
| `StardewValley.Menus.BobberBar.draw` | `(681, 0, 96, 138)` via helper | fishing help art → +576 |
| `StardewValley.Minigames.AbigailGame.draw` | `(681, 157, 160, 96)` via helper | arcade help art → +576 |
| `StardewValley.Menus.LocalCoopJoinMenu.draw` | `(653, 260, 28, 28)` via helper; `(569, 260, 28, 28)` via helper | glyphs: Start→plus; logical B→Switch B (`569→541`) |
| `StardewValley.Menus.EmoteMenu.draw` | `(625, 260, 28, 28)` via helper | glyph Back→minus (x unchanged) |
| `StardewValley.Menus.TooManyFarmsMenu.draw` | **direct** `b.Draw(Game1.controllerMaps, dest, new Rectangle(542, 260, 26, 26), White)` inside `if (options.gamepadControls)` | logical A → needs Switch A `(570, 836, 26, 26)` |

Runtime mapping in `native/mgruntime/patches/monogame-switch.patch`:
`Switch Controller,a:b0,b:b1,x:b3,y:b2,back:b11,start:b10,…` (Switch labels). With this mapping
`Buttons.A` = physical Switch A (right), `Buttons.B` = physical Switch B (bottom), `Buttons.X` = physical
Switch Y (left), `Buttons.Y` = physical Switch X (top); A/B are the only swapped glyph labels.

Keyboard/mouse prompts: Stardew draws them from `Cursors`/`Strings` text and only uses
`ControllerMaps` when `Options.gamepadControls` is true (the Switch build has no keyboard/mouse gamepad
mode enabled by default; `CheckGamepadMode` turns gamepad controls on when a pad is connected). No
keyboard/mouse glyph assets live in `ControllerMaps`; the overlay does not touch `Cursors` or strings.

---

## 3. Implementation

### 3.1 `XnbTexture2D` (`src/StardewMAPI.Nx.Xnb/XnbTexture2D.cs`)

- Decodes single-mip `SurfaceFormat.Color` `Texture2D` XNB (LZX, LZ4 and uncompressed) into RGBA8 bytes,
  preserving the original reader-table/header prefix. Rejects non-Texture2D primaries, non-Color formats,
  multi-mip textures, size mismatches and trailing bytes with `Result` errors.
- `WithPixels(...)` validates the buffer length; `EncodeUncompressed()` writes platform `w`, XNB v5,
  flags `0x01` (HiDef, uncompressed) using the preserved prefix — no LZX encoder needed. Desktop MonoGame
  loads uncompressed 0x01 XNBs (the PC install already has 8 such files).
- Raw payload decompression was factored into `XnbDocument.DecompressPayload` and shared.

### 3.2 Overlay builder (`src/StardewMAPI.Nx.SwitchAssets/ControllerGlyphsOverlay.cs` + CLI `glyphs`)

```powershell
# Default: desktop Content only; no NSP extraction needed. Output must be outside the repo.
dotnet run --project src/StardewMAPI.Nx.SwitchAssets/Cli -c Release -- glyphs `
  --content "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content" `
  --output  "%TEMP%\opencode\switch-glyphs-overlay"
# -> <output>/LooseSprites/ControllerMaps*.xnb (unchanged names), <output>/ContentHashes.json
#    <output>.controller-glyphs.json (manifest/report; lives outside <output>)
```

Pipeline per sheet (`ControllerMaps.xnb` first, then locale files sorted):
1. Decode desktop XNB; require 841×1152, Color, single mip.
2. Source Switch band = desktop rows 576–863, or when `--switch-content <extracted-Content-dir>` has the
   same relative file, decode and validate that too and use **its** rows 576–863 (same four-band layout
   assumption, hard-validated; malformed/short/different-size Switch sheets fail instead of falling back).
3. Build pixels: band 0 = source Switch band rows 0–287, then swap the two 28 px glyph cells
   (x=541..568 ↔ x=569..596, y=260..285) so logical A sits at x=542 and logical B at x=570; band 2 = source
   Switch band in physical order (row 576+0..287); bands 1/3 and non-glyph band-0 pixels stay desktop.
   - Why both layouts: direct readers (no IL) read band 0 → logical layout; the `+576` IL pass reads
     band 2 with A/B x-remap → physical layout. With both overlay and pass, every draw path shows the
     right Switch label; with overlay alone (if pass disabled), direct reads and helper reads also show it.
4. Encode with `EncodeUncompressed()`, round-trip decode and verify pixels/header.
5. Merge MD5s into a **copy** of the desktop `ContentHashes.json` (all 3,560 entries preserved; overridden
   `LooseSprites/ControllerMaps*.xnb` entries replaced with uppercase MD5 of the generated XNB).
6. Report JSON (`schemaVersion` 1, camelCase, root fields: `layout`, `contentDirectory`,
   `switchContentDirectory?`, `outputDirectory`, sheet/band/glyph geometry, `slotRemap`, `files[]` with
   source, sizes, SHA-256/MD5, logical/physical glyph-row hashes and `band2FromSwitchContent`,
   `contentHashesEntryCount`, `contentHashesSha256`, `warnings`) is written next to the overlay, not inside
   it, so `--user-content` copies only Content files.

Safety/validation:
- Refuses output/report inside a Content source directory, report inside the overlay, or output/report
  inside any git work tree (prevents accidentally staging game-derived assets in the repository).
- Refuses non-empty output unless `--force`; all source validation and generation happens before the
  output directory is cleared/written.
- No game files, keys or assets are compiled into the tool, tests or repository; tests use synthetic
  841×1152 XNBs generated in code.

### 3.3 GamePatcher pass `switch-controller-glyphs` (updated)

`src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SwitchControllerGlyphsPass.cs`:
- `Utility.controllerMapSourceRect`: body replaced (`2 → 66` instructions) with locals `x`, `y`:
  `y = rect.Y + 576`; for rects with `Y == 260` and `Width`/`Height` in `{26, 28}`:
  `x 569→541` (B cell), `541→569` (A cell), `570→542` (B interior), `542→570` (A interior); returns
  `new Rectangle(x, y, Width, Height)`. Non-glyph rects, including tutorial panels with matching x values,
  only shift Y.
- `TooManyFarmsMenu.draw` (when the type/method is present): finds the single
  `ldloca; ldc.i4 542; ldloc y; ldc.i4.s 26; ldc.i4.s 26; {call|newobj} Rectangle::.ctor` pattern, changes
  `542 → 570`, inserts `ldc.i4 576; add` after the y load.
- Idempotent: second apply skips with no changes and bit-identical output. Recognizes the old 12-instruction
  y+576-only body so an already-patched output can be upgraded. If `TooManyFarmsMenu` is absent (older/synthetic
  fixture), only the helper is patched and a detail notes it. If the type/method exists with an unexpected rect
  shape, the pass returns `Unsupported` before committing any edit.
- With the overlay's band-2 source swapped, the pass draws the user's Switch art at physical slots with
  A/B x-remapped; with no overlay it draws the desktop Switch band correctly.

### 3.4 Packaging/CLI `--user-content`

- `PayloadBuildOptions.UserContentDirs` + `SdPayloadBuilder`: validates each dir exists, rejects overlap
  with output Content, merges files over base Content by relative path (case-insensitive on Windows,
  ordinal on Unix; later dir wins), emits a `stage-user-content` plan stage, lists overlays in
  `BUILD-REPORT.md`, and computes final file counts/bytes from the merged map.
- `StardewMAPI.Nx.Packaging.Cli package --user-content <dir>` repeatable.
- `stardewmapi-nx build --user-content <dir>` now forwards resolved dirs to `stage_package.sh` (SD payload)
  in addition to the existing NSP-stage forwarding (`NspSupport.BuildStage`); `--user-content` help text
  updated. `stage_package.sh` / `stage_nsp.sh` already merged user overlays after prepared Content and
  `patch/content-overlay`.

---

## 4. Using your own Switch dump (optional)

Default `glyphs --content <desktop Content>` already produces the complete Switch overlay from desktop
assets. To use artwork from your own console dump, extract your own NSP locally (outside the repo, e.g.
`%TEMP%\switch-dump`), never commit/copy keys, and pass the merged `Content` directory:

```powershell
# Requires hactool/hactoolnet (not installed on this machine at task time); see switch-assets-input.md §3.3.
# Keys are read-only (%TEMP%\opencode\switch-keys\prod.keys); never print or commit key values.
hactoolnet -t pfs0 --outdir="$W\base_pfs0" "<your base NSP>"
hactoolnet -t pfs0 --outdir="$W\upd_pfs0"  "<your update NSP>"
# Extract base Program NCA, then update Program NCA with --basenca into $W\out\v1.6.15.13\RomFS (ExeFS optional).
# Point --switch-content at the extracted Content directory (contains LooseSprites\ControllerMaps*.xnb).
dotnet run --project src/StardewMAPI.Nx.SwitchAssets/Cli -c Release -- glyphs `
  --content "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content" `
  --switch-content "%TEMP%\switch-dump\out\v1.6.15.13\RomFS\Content" `
  --output "%TEMP%\opencode\switch-glyphs-overlay"
```

Validation: each supplied Switch sheet must decode as a 841×1152 Color single-mip Texture2D; its band 2
(rows 576–863) is used for bands 0 and 2 (assuming the same four-band layout as desktop). If a locale file
is missing from the Switch dump, that locale falls back to the desktop sheet's built-in Switch band and a
warning is recorded. This task did **not** decrypt/extract any NSP; no extraction tools are installed here.

---

## 5. Integration steps (coordinator)

1. **Build the tools** (no full AOT/NSP needed):
   ```powershell
   dotnet build src\StardewMAPI.Nx.Xnb\StardewMAPI.Nx.Xnb.csproj -c Release
   dotnet build src\StardewMAPI.Nx.SwitchAssets\Cli\StardewMAPI.Nx.SwitchAssets.Cli.csproj -c Release
   dotnet build src\StardewMAPI.Nx.GamePatcher\Cli\StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release
   ```
2. **Generate the overlay locally** (outside the repo):
   `StardewMAPI.Nx.SwitchAssets.Cli glyphs --content "<Steam>\Content" --output "<workdir>\glyph-overlay"`
   (add `--switch-content "<your extracted Switch Content>"` if desired). Keep `glyph-overlay/` and its
   report out of git/releases; regenerate from the user's own Content on each machine/build.
3. **Patch/AOT/link** as usual. `stage_patch.sh` applies the updated `switch-controller-glyphs` pass by
   default. No new flags are needed there.
4. **Package / NSP** with the overlay:
   ```powershell
   # SD payload via orchestrator (forwards --user-content to stage_package.sh) or directly:
   stardewmapi-nx build ... --user-content "<workdir>\glyph-overlay"
   bash scripts/stage_package.sh --workdir "<workdir>" --nro "<link>\StardewMAPI-nx.nro" --out-dir "<out>" --user-content "<workdir>\glyph-overlay"

   # NSP via orchestrator or directly:
   stardewmapi-nx build ... --nsp --user-content "<workdir>\glyph-overlay"
   stardewmapi-nx nsp ... --user-content "<workdir>\glyph-overlay"
   bash scripts/stage_nsp.sh --workdir "<workdir>" --out-dir "<out>" --user-content "<workdir>\glyph-overlay"
   ```
   Merge order remains `prepare/game/Content → prepare/overlay/content → patch/content-overlay →
   --user-content...`; the generated `ContentHashes.json` (complete 3,560-entry manifest with 12 updated
   MD5s) lands last and replaces the base manifest. Verify in package/NSP output that
   `Content/LooseSprites/ControllerMaps.xnb` is ~3,875,515 B (uncompressed) and `ContentHashes.json` has
   the new MD5. `nsp-manifest.json`/`package` manifests need no schema change.
5. Without the overlay everything still builds and the IL pass alone draws correct Switch glyphs for all
   `controllerMapSourceRect` callers and `TooManyFarmsMenu`; the overlay is the recommended complete route
   because it also covers any future/unpatched direct reader and keeps band 0 consistent.

---

## 6. Hardware / emulator checklist

Build with the overlay (and updated pass) and test on NeXium and real hardware:

1. **Boot/smoke:** game reaches title/gameplay with no missing-texture/asset errors in `launcher.log` or
   `SMAPI-latest.txt`; no `ContentHashes.json` mismatch/integrity warnings; log shows Content loaded from
   `romfs:/Content` (NSP) or `/switch/StardewMAPI-nx/Content` (SD).
2. **Gamepad controls active:** connect/press a pad; `Options.gamepadControls` on (`Playing on Controller`);
   confirm input mapping still matches labels: Switch A (right) confirms, B (bottom) cancels, Y (left) uses
   tool, X (top) opens crafting/menu, Minus journal/back, Plus menu/start.
3. **Glyph row / button hints:**
   - Tutorial panel (first-time / help screens that use `ButtonTutorialMenu` art) shows Switch art
     (`Y/B/A/X/−/+` hardware, no Xbox/PS glyphs).
   - Fishing help panel (`BobberBar`) and arcade help (`AbigailGame`) show Switch art.
   - Local co-op join menu (`LocalCoopJoinMenu` on the title screen): Start prompt shows Switch `+`,
     back/cancel prompt shows Switch **B** (not Switch A). This is the `569→541` remap.
   - Emote menu (`EmoteMenu`): back prompt shows Switch `−` (minus).
   - "Too many farms" dialog (`TooManyFarmsMenu`, when `gamepadControls` is true): confirm icon shows Switch
     **A** (not Xbox A and not Switch B).
   - Any controller hints in menus/dialogs show Switch A/B/X/Y, L/R, ZL/ZR, +/−, D-pad where applicable; no
     Xbox/PlayStation labels.
4. **Direct-read/overlay sanity:** because the overlay makes band 0 and band 2 both Switch art, toggling
   the IL pass off or on should still show Switch glyphs everywhere; verify no double-swap (A still A, B
   still B).
5. **Keyboard/mouse prompts:** with keyboard/mouse input in Auto mode (`gamepadControls` false), normal
   keyboard/mouse prompts appear unchanged; plugging a pad switches to controller prompts (Switch art, no
   missing textures). Text entry uses the existing Switch OSK path (see `switch-osk` work).
6. **Locales (optional spot-check):** switch game language (e.g. de-DE/ja-JP) and open a tutorial/help
   panel; localized sheet still shows Switch glyphs (glyph row art is language-independent; tutorial text
   comes from that locale's sheet).
7. **No overlay fallback:** build without `--user-content`; same glyph checks 3a–3d should still pass with
   the updated IL pass alone (except an unpatched future direct reader).

---

## 7. Verification evidence

All commands run in the isolated worktree; real Content/DLL reads were read-only, outputs live under
`C:\Users\DreadLord\AppData\Local\Temp\opencode\switch-glyphs-probe\` (never committed).

- **Desktop sheet decode (real Content):** 12/12 `ControllerMaps*.xnb` decode 841×1152 Color, w/v5/0x81;
  probe lists band hashes and glyph row pixel runs (26 px glyphs, 28 px cells, y 260–285).
- **Real overlay generation (temp):**
  `StardewMAPI.Nx.SwitchAssets.Cli glyphs --content "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content" --output "%TEMP%\opencode\switch-glyphs-probe\overlay"`
  → 12 sheets, each 3,875,515 B uncompressed (w/v5/0x01), `ContentHashes.json` 3,560 entries, 12/12 MD5s
  match generated files, report `overlay.controller-glyphs.json` written next to overlay. Visual check of
  decoded overlay glyph rows: band 0 = `Y A B X − +`; band 2 = `Y B A X − +`.
  `--switch-content` pointed at the same desktop Content succeeds and reports `source: switch-content-band`
  with identical output bytes.
- **Real GamePatcher apply (temp):**
  `StardewMAPI.Nx.GamePatcher.Cli apply --game-dir "<Steam game>" --output-dir "%TEMP%\opencode\switch-glyphs-probe\patched" --pass switch-controller-glyphs --json ...`
  → 1 applied, 0 skipped, 0 unsupported; `controllerMapSourceRect` 2→66 instr; `TooManyFarmsMenu.draw`
  98→100 instr; input `Stardew Valley.dll` unchanged (`7f1e5b8e…deaee`, 6,268,416 B); output 5,394,432 B
  SHA-256 `6b6c6345…a8e6`, `verified=True`; ILSpy check of patched `draw` shows `ldc.i4 570; ldloc.2;
  ldc.i4 576; add; ldc.i4.s 26; ldc.i4.s 26; call Rectangle::.ctor`.
- **Host tests** (Release): exact counts in commit message:
  - `StardewMAPI.Nx.Xnb.Tests` — 82 passed (new `XnbTexture2DTests`: 12).
  - `StardewMAPI.Nx.SwitchAssets.Tests` — 65 passed (new overlay tests 3 + CLI glyphs test).
  - `StardewMAPI.Nx.GamePatcher.Tests` — 182 passed (new `SwitchControllerGlyphsPassTests`: 3 + updated
    glyph behavior/IL expectations; real-DLL test passes).
  - `StardewMAPI.Nx.Packaging.Tests` — 31 passed (new `Build_UserContentOverlays_MergeInOrderAndWinPerRelativePath`,
    `Build_MissingUserContentDirectory_ReturnsError`).
  - `StardewMAPI.Nx.Cli.Tests` — 124 passed (new `Build_UserContent_ForwardsOverlayToPackageStage`).
  - Full solution `dotnet test StardewMAPI-nx.sln -c Release --no-build`: **14 test assemblies, 1,422 passed, 0 failed**
    (`Xnb 82, Core 98, Analyzer 47, NativeStubs 70, SwitchAssets 65, ContentReaders 64, ModContent 312, Packaging 31,
    Patcher 34, Gui.Core 182, Proxies 53, GamePatcher 182, Baking 78, Cli 124`).
- **No full AOT/NSP build, no NSP extraction, no keys accessed/printed, no game assets committed.**

---

## 8. Risks / limitations

- **Uncompressed overlay size:** each generated sheet is 3.88 MB (vs 47–77 KB compressed); 12 locales add
  ~46.5 MB to the SD payload/NSP. Acceptable for a local user-generated overlay; compressing would need an
  LZX encoder and gives no functional benefit.
- **Assumes desktop/Switch `ControllerMaps` layout is the same 841×1152 four-band sheet.** The tool
  validates dimensions/format for `--switch-content` and fails on other shapes; if the official Switch XNB
  is laid out differently (unverified — no NSP extraction here), omit `--switch-content` and use the
  desktop sheet's own Switch band. Re-diff the user's dump before relying on `--switch-content`.
- **A/B remap assumes the port's Switch-label SDL mapping** (`a:b0,b:b1,x:b3,y:b2`). If mapping is changed
  to Xbox-position semantics (`a:b1,b:b0`), A/B glyphs would be inverted; keep the mapping or add a
  layout option later (not implemented; YAGNI).
- **GamePatcher direct-read patch is shape-specific** to 1.6.15.24356 `TooManyFarmsMenu.draw`; a game update
  with different IL makes the pass report `Unsupported` (fail visible in `patch.json`) rather than silently
  patching wrong. The overlay's band-0 logical remap covers direct readers independently.
- **`ContentHashes.json` formatting** is reserialized compact UTF-8 (single line + newline); entry count and
  MD5 semantics are preserved (243,129 B vs base 243,130 B due to trailing newline). The game only reads
  the manifest for asset existence (`LocalizedContentManager`), not hashing XNBs at startup.
- **Hardware/emulator visual check not run in this task** (no device/NeXium run; user asleep). NeXium can
  verify boot/load and title-screen local co-op prompts; the menu-specific prompts need manual UI drive
  or hardware. No missing texture should occur because the overlay only replaces existing XNB paths.
- **Real-mod/gameplay keyboard prompts** were not exhaustively enumerated; `ControllerMaps` contains only
  controller art, and keyboard/mouse prompts are separate `Cursors`/string assets (not modified).

---

## 9. Files

**Added**
- `src/StardewMAPI.Nx.Xnb/XnbTexture2D.cs`
- `src/StardewMAPI.Nx.SwitchAssets/ControllerGlyphsOverlay.cs`
- `tests/StardewMAPI.Nx.Xnb.Tests/XnbTexture2DTests.cs`
- `tests/StardewMAPI.Nx.SwitchAssets.Tests/ControllerGlyphsOverlayTests.cs`
- `tests/StardewMAPI.Nx.GamePatcher.Tests/SwitchControllerGlyphsPassTests.cs`
- `tests/StardewMAPI.Nx.GamePatcher.Tests/Fixtures/FixtureGlyphDirectRead/` (`FixtureGlyphDirectRead.csproj`,
  `GlyphDirectRead.cs`)
- `docs/research/switch-glyphs-overlay.md` (this file)

**Modified**
- `src/StardewMAPI.Nx.Xnb/XnbDocument.cs` (shared payload decompression helper)
- `tests/StardewMAPI.Nx.Xnb.Tests/SyntheticXnb.cs` (texture pixels overload)
- `src/StardewMAPI.Nx.SwitchAssets/StardewMAPI.Nx.SwitchAssets.csproj` (references Xnb project)
- `src/StardewMAPI.Nx.SwitchAssets/Cli/CliApp.cs` (`glyphs` command/help)
- `tests/StardewMAPI.Nx.SwitchAssets.Tests/CliAppTests.cs` (`glyphs` CLI test)
- `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SwitchControllerGlyphsPass.cs` (A/B remap + direct read)
- `tests/StardewMAPI.Nx.GamePatcher.Tests/`: `ApplyTests.cs`, `ScanTests.cs`, `CatalogAndJsonTests.cs`,
  `PatchedBehaviorTests.cs`, `TestWorkspace.cs`, `StardewMAPI.Nx.GamePatcher.Tests.csproj`
- `src/StardewMAPI.Nx.Packaging/SdPayloadBuilder.cs`, `Models/PayloadBuildOptions.cs`,
  `Cli/Program.cs`; `tests/StardewMAPI.Nx.Packaging.Tests/PayloadBuilderTests.cs`
- `src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs`, `HelpText.cs`;
  `tests/StardewMAPI.Nx.Cli.Tests/BuildOrchestrationTests.cs`
- `docs/research/switch-assets-input.md` (correction note), `docs/plans/2026-12-19-initial-plan.md` (item 115),
  `docs/research/game-patcher.md` (update note), `README.md`, `README.ru.md`, `README.uk.md`, `README.zh.md`
  (same structural glyph bullet + research link in all four), `scripts/README.md` (`--user-content` overlay and
  `glyphs` CLI reference)
- `docs/ARCHITECTURE.md` intentionally left unchanged on this branch to avoid merge conflicts with concurrent
  ARCHITECTURE edits; its pass-table row still says `switch-controller-glyphs` (+576 band) and can be updated
  after merge to `(+576 band, A/B glyph x-remap, direct TooManyFarmsMenu.draw)`.

**Not touched:** no game/NSP assets, keys, external submodule commits, full AOT/NSP scripts (beyond docs),
no main branch edits.
