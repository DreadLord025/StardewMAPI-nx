# Switch assets & input research: PC vs Switch Stardew Valley glyphs, gamepad and rumble

> **Correction / update (2026-12-22, `work/switch-glyphs`, see [`switch-glyphs-overlay.md`](switch-glyphs-overlay.md)):**
> (1) The Switch band's glyph row is ordered by physical position `Y, B, A, X, −, +` at the same x slots as Xbox
> `X, A, B, Y, Back, Start`; a bare `+576` y-shift therefore shows Switch B where the game means A and Switch A
> where it means B under the port's Switch-label mapping (`a:b0, b:b1, x:b3, y:b2`). The `switch-controller-glyphs`
> pass now also swaps the A/B glyph x cells (`569↔541`, `570↔542` for y=260, 26/28 px rects) and patches
> `TooManyFarmsMenu.draw`'s direct `(542,260,26,26)` read to `(570,836,26,26)`. (2) In 1.6.15.24356 the emote and
> local-co-op join menus **do** call `Utility.controllerMapSourceRect`; the only direct `Game1.controllerMaps`
> reader is `TooManyFarmsMenu.draw`. (3) The desktop `ControllerMaps*.xnb` files already contain the Switch band;
> `StardewMAPI.Nx.SwitchAssets.Cli glyphs` now builds a local `--user-content` overlay (band 0 = Switch band with
> logical A/B swap, band 2 = physical Switch band, merged `ContentHashes.json`, report) without shipping assets.

Date: 2026-12-19
Scope: PC Steam Stardew Valley 1.6.15.24356 (`C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley`)
vs. the user's Switch NSPs (`Stardew Valley [0100E65002BB8000][v0].nsp`,
`Stardew Valley [0100E65002BB8800][v1310720].nsp`), plus libnx / devkitPro SDL2/SDL3 /
MonoGame gamepad input and rumble status for the homebrew port.

Everything below was read from the local PC install, the local devkitPro install
(`C:\UnityProjects\DevKitPro`), the NSP PFS0 headers (plaintext, no keys used) and public
sources (MonoGame, devkitPro SDL, libnx headers, Stardew wiki/DewPad research). No game
content was extracted from the NSPs: `hactool`/`hactoolnet`/`nxdt` are not installed on this
machine (see §3).

---

## 1. TL;DR — what to actually do

1. **Switch button glyphs are already in the PC game files.** `Content/LooseSprites/ControllerMaps.xnb`
   is one 841x1152 texture containing **four 288-pixel bands**: Xbox (y 0-287), PlayStation
   (y 288-575), **Switch (y 576-863)**, PlayStation-circle-confirm (y 864-1151). The PC game
   only ever draws band 0 because `StardewValley.Utility.controllerMapSourceRect(Rectangle)`
   returns its argument unchanged. All 12 localized variants (`ControllerMaps.<locale>.xnb`)
   have the same layout (decompressed size 3,875,505 B ≈ 841*1152*4 + 177 B header).
   - **Asset-only route**: overlay `LooseSprites/ControllerMaps.xnb` (+ 11 locale files) where
     band 0 (rows 0-287) is replaced by the file's own Switch band (rows 576-863); the Switch
     band's 6-glyph row sits at the same relative spot (x=513, y=260, six 28x28 glyphs), so
     the glyph row follows automatically. No code change, works in every locale. Needs an
     XNB Texture2D writer (unpack PNG → edit → repack XNB, platform `w`, version 5).
   - **Build-time IL route**: patch `Utility.controllerMapSourceRect` to return
     `new Rectangle(x, y + 576, w, h)` (Switch band). Keeps the original XNB, works per
     locale, but check any call site that draws `controllerMaps` directly instead of going
     through `controllerMapSourceRect` (the emote menu and local co-op join menu draw the
     glyph row at x=513, y=260 of the first band per DewPad's research).
   - Use the user's own NSP dump only to confirm/official-compare the asset, never to ship
     content. `ContentHashes.json` (MD5 per file) should be refreshed for overridden files.
2. **Gamepad detection on Switch homebrew is the main input risk, not Stardew.**
   MonoGame's SDL backend (`GamePad.SDL.cs`) uses the **SDL_GameController** API
   (`SDL_GameControllerOpen`, `SDL_GameControllerRumble`, `SDL_GameControllerHasRumble`), but
   devkitPro **SDL2 2.28.5**'s Switch joystick driver exposes only a raw joystick
   (`SWITCH_JoystickGetGamepadMapping` returns `SDL_FALSE`, GUID derived from the name
   `"Switch Controller"`). Without a mapping, `SDL_IsGameController(0)` is false and
   MonoGame's `GamePad` will never see a controller. Register a mapping at runtime
   (`SDL_GameControllerAddMapping` with the GUID from `SDL_JoystickGetDeviceGUID(0)`) or via
   `SDL_GAMECONTROLLERCONFIG` before SDL init (mapping string in §5.3).
   devkitPro SDL3 3.4 has a built-in mapping, but MonoGame 3.8 uses SDL2.
3. **Button semantics**: Stardew code is written for Xbox positions:
   `Buttons.A` = Check/confirm (bottom), `Buttons.B` = Cancel (right), `Buttons.X` = Use Tool
   (left), `Buttons.Y` = Crafting/journal (top). Official Switch labels are
   A(right)=Check, B(bottom)=Cancel, Y(left)=Use Tool, X(top)=Crafting. For the official
   Switch feel (and to match the Switch glyph band) map SDL `a:b0,b:b1,x:b3,y:b2` (no swap:
   joystick buttons 0/1/2/3 are literally `HidNpadButton_A/B/X/Y`). The Xbox-position
   alternative is `a:b1,b:b0,x:b3,y:b2` (what SDL3's built-in Switch mapping does).
4. **Rumble** will not work through stock MonoGame + devkitPro SDL2 even after a mapping is
   added: the SDL2 Switch driver reports no rumble capability (`GetCapabilities` returns 0 →
   `SDL_GameControllerHasRumble()` false → `GamePadCapabilities.HasLeftVibrationMotor` false),
   its `SWITCH_JoystickRumbleTriggers` returns `SDL_Unsupported()` (MonoGame's
   `PlatformSetVibration` ANDs `Rumble(...) == 0 && RumbleTriggers(...) == 0`), its amplitude
   is wrongly set to `320.0f` instead of 0..1, and it initializes vibration handles only for
   `HidNpadIdType_No1 + i` (never `HidNpadIdType_Handheld`). Implement rumble with a small
   libnx HID bridge (`hidInitializeVibrationDevices` + `hidSendVibrationValues`, §6), or patch
   the SDL2 Switch driver. `hidSendVibrationGcErmCommand` is only for GameCube controllers
   (`HidVibrationDeviceType_GcErm`), not Joy-Con/Pro Controller.
5. **NSP tooling**: both NSPs exist (base v0 = 921,195,344 B; update v1310720 = 703,008,592 B,
   which is the 1.6.15.13 update that must be merged over the base). `prod.keys` exists at
   `C:\Users\DreadLord\.switch\prod.keys` (15,791 B, 254 keys, keygens 0x00-0x16), but no
   extraction tool is installed. Commands and caveats are in §3.

---

## 2. PC Steam install: Content inventory and XNB format

### 2.1 Inventory (`...\Steam\steamapps\common\Stardew Valley\Content`)

Totals: **3,561 files, 561,626,710 bytes** — 3,550 `.xnb`, 5 `.fnt`, 2 `.xwb`, 1 `.xsb`,
1 `.xgs`, 1 `.mgfxo`, 1 `.json` (`ContentHashes.json`).

| Folder | Files | XNB | Bytes |
|---|---:|---:|---:|
| Animals | 43 | 43 | 96,822 |
| Buildings | 47 | 47 | 162,952 |
| Characters | 872 | 872 | 3,350,538 |
| Data | 851 | 851 | 3,487,668 |
| Effects | 3 | 2 | 2,131 |
| Fonts | 55 | 50 | 21,287,585 |
| LooseSprites | 156 | 156 | 7,417,062 |
| Maps | 563 | 563 | 20,082,542 |
| Minigames | 53 | 53 | 3,467,984 |
| Portraits | 101 | 101 | 331,668 |
| Strings | 732 | 732 | 2,691,460 |
| TerrainFeatures | 38 | 38 | 131,252 |
| TileSheets | 41 | 41 | 1,104,080 |
| VolcanoLayouts | 1 | 1 | 23,990 |
| XACT | 4 | 0 | 497,745,846 |

Non-XNB files:

- `XACT\Wave Bank.xwb` 460,453,688 B; `XACT\Wave Bank(1.4).xwb` 37,258,692 B;
  `XACT\Sound Bank.xsb` 32,062 B; `XACT\FarmerSounds.xgs` 1,404 B.
- `Fonts\{Chinese,Japanese,Korean,Russian}.fnt`, `Fonts\Chinese_round\Chinese.fnt`
  (bitmap-font descriptors paired with `Fonts\*Font*.xnb` sprite fonts).
- `Effects\ShadowRemove.mgfxo` 962 B (precompiled MonoGame shader for DesktopGL).
- `ContentHashes.json` 243,130 B, 3,560 entries: `{"Animals/BabyBlue Chicken.xnb":"B63CF4...","..."}`
  — **uppercase MD5 hex** of each file (verified: `md5(LooseSprites/Cursors.xnb)` =
  `58937C3B4F53AF1E5293C8399C110F01` matches the manifest). The game loads this in
  `LocalizedContentManager.EnsureManifestInitialized()` (`Stardew Valley.dll` logs
  "Successfully loaded ContentHashes.json containing N file(s)"). Overlay builds that change
  a Content file should update the corresponding MD5 (or the manifest goes stale).
- Top-level folders: `Animals Buildings Characters Data Effects Fonts LooseSprites Maps
  Minigames Portraits Strings TerrainFeatures TileSheets VolcanoLayouts XACT`.
- `Data` contains **no controller-specific file** (67 non-localized XNB: Objects, Tools,
  Shops, ...). `Strings` contains 31 non-localized XNB including `UI.xnb` (17,596 B),
  `StringsFromCSFiles.xnb` (30,330 B), `StringsFromMaps.xnb`, and locale variants
  (`Strings\UI.<locale>.xnb` x11).

### 2.2 XNB headers and compression on PC

Header layout (MonoGame `ContentManager.GetContentReaderFromXnb`):

```
offset 0  : 'X' 'N' 'B'
offset 3  : platform byte   ('w' Windows, 'd' DesktopGL, 'S' Nintendo Switch, 'V' DesktopVK, ...)
offset 4  : version (5)
offset 5  : flags  bit0 0x01 = HiDef, 0x40 = LZ4, 0x80 = LZX
offset 6  : uint32 total file size (header included)
offset 10 : uint32 decompressed size (only when compressed; payload starts at 14; else payload at 10)
```

MonoGame's constants (fetched from MonoGame `develop` `ContentManager.cs`):
`ContentCompressedLzx = 0x80`, `ContentCompressedLz4 = 0x40`; for LZX it uses
`LzxDecoderStream(stream, decompressedSize, compressedSize=xnbLength-14)`, for LZ4
`Lz4DecoderStream(stream)`.

Measured across all 3,550 PC XNB files:

- platform: `w` 3,549; `d` 1 (`Effects\ShadowRemoveMG3.8.0.xnb`).
- version: `5` (all).
- flags: **`0x81` (HiDef + LZX) 3,541**; `0x01` (HiDef, uncompressed) 8; `0x00` 1.
- declared size at offset 6 equals actual file size for every file (0 mismatches).
- 3,550 XNB on disk = 59,965,897 B; sum of declared decompressed sizes = 898,732,360 B
  (~15x expansion; typical for sprite atlases/serialized dictionaries).
- Uncompressed XNBs (flags 0x01, platform `w`): `Characters/Farmer/skinColors.xnb`,
  `Characters/Grandpa.xnb`, `Fonts/SmallFont.{fr-FR,ru-RU,tr-TR}.xnb`,
  `Fonts/SpriteFont1.{fr-FR,ru-RU,tr-TR}.xnb`. The single `d`/0x00 file is
  `Effects/ShadowRemoveMG3.8.0.xnb` (707 B, uncompressed).
- The game's `MonoGame.Framework.dll` is `3.8.0.1641+dd3a5f8...` and contains both
  `LzxDecoderStream` and `Lz4DecoderStream` type names (and no runtime LZ4-compressed content).
  `Stardew Valley.dll` is `1.6.15.24356`.

Key controller/UI XNB headers (disk bytes / flags / decompressed bytes):

| File | Disk B | Flags | Decompressed B |
|---|---:|---|---:|
| `LooseSprites/ControllerMaps.xnb` (and 11 locales) | 48,368 (base) | 0x81 | 3,875,505 |
| `LooseSprites/Cursors.xnb` (+11 locales) | 288,582 | 0x81 | 6,353,073 |
| `LooseSprites/Cursors2.xnb` | 19,714 | 0x81 | 327,857 |
| `LooseSprites/Cursors_1_6.xnb` (+ `ru-RU`) | 85,460 | 0x81 | 1,048,753 |
| `Minigames/TitleButtons.xnb` (+11 locales) | 36,210 | 0x81 | 1,048,177 |
| `Minigames/Xb1ProfileButton.xnb` (+11 locales) | 2,170 | 0x81 | 126,577 |
| `LooseSprites/LanguageButtons.xnb` | 14,208 | 0x81 | 760,209 |
| `Strings/UI.xnb` (+11 locales) | 17,596 | 0x81 | 50,567 |
| `Strings/StringsFromCSFiles.xnb` | 30,330 | 0x81 | 90,600 |
| `Strings/StringsFromMaps.xnb` | 10,632 | 0x81 | 24,894 |
| `LooseSprites/textBox.xnb` | 408 | 0x81 | 37,041 |
| `LooseSprites/chatBox.xnb` | 1,382 | 0x81 | 403,377 |
| `LooseSprites/font_bold.xnb` | 8,666 | 0x81 | 303,281 |

`3,875,505 - 841*1152*4 (= 3,875,328) = 177` bytes of XNB/Texture2D header — consistent with
`ControllerMaps` being a single 841x1152 RGBA Texture2D (confirms the geometry reported by
DewPad's measurements of 1.6.15).

Note: `repo:src/StardewMAPI.Nx.SwitchAssets/XnbInspector.cs` already implements this header
parsing (`FlagLzx 0x80`, `FlagLz4 0x40`, `FlagHiDef 0x01`, platform guess `'S'` = Switch) —
the numbers above are the live PC baseline for its tests/fixtures. Switch's 1.6.15.13 build
uses at least one **LZ4** XNB (`Content/Effects/ShadowRemove.xnb`, per the public
BananaNative game profile), so expect `0x40`/`0x41` flags on the Switch side.

---

## 3. Switch NSPs: what exists, what is missing, how to extract and diff

### 3.1 Machine findings (2026-12-19)

| Item | Result |
|---|---|
| `C:\Users\DreadLord\Downloads\Nintendo\Stardew Valley [0100E65002BB8000][v0].nsp` | exists, 921,195,344 B, SHA-256 `61c5d8323c4a6e760d3c5d981d81793660df5ce003cc8b25837f14e74c4538c3` |
| `C:\Users\DreadLord\Downloads\Nintendo\Stardew Valley [0100E65002BB8800][v1310720].nsp` | exists, 703,008,592 B, SHA-256 `8d18042203946e7f6a86e330f2bd28e44a31b17bf346e70340e6725c49f4aca5` |
| `C:\Users\DreadLord\.switch\prod.keys` | **exists**, 15,791 B, 254 `name = hex` entries. Keygens 0x00-0x16 for `titlekek_*`, `key_area_key_application/ocean/system_*`, `master_key_*`, `package2_key_*`; `header_key`, `aes_kek_generation_source` present. No `.switch\title.keys`, `console.keys` seen. |
| `hactool`, `hactoolnet`, `nxdt_rw_poc`/`nxdt`, `4nxci`, `nsz`, `SwitchToolbox`, `xdelta3` | **not installed** (not on PATH; `where /R` over Downloads, Desktop, Documents, Program Files, DevKitPro found none). `nxdt_rw_poc` is the console-side NXDumpTool NRO (PC companion is `nxdt_host`), not a PC extractor. |
| local devkitPro | `C:\UnityProjects\DevKitPro` (libnx 4.12.0, devkitA64, portlibs SDL2 2.28.5 + SDL3 3.4.0, libnx examples incl. `hid\vibration`). |

No extraction was attempted: the keys file is present but the decryption/extraction tools
are missing, and downloading or building third-party binaries is out of scope for this task.

### 3.2 NSP container contents (read from plaintext PFS0 headers, no keys)

Both NSPs are PFS0 archives with 6 entries. Ticket rights IDs are `0100e65002bb8000...0003`
(base) and `0100e65002bb8800...0003` (update), i.e. both use common tickets.

`Stardew Valley [0100E65002BB8000][v0].nsp` (921,195,344 B):

| Entry | Size (B) | Likely content |
|---|---:|---|
| `0100e65002bb80000000000000000003.tik` | 704 | ticket (common) |
| `0100e65002bb80000000000000000003.cert` | 1,792 | cert chain |
| `6dedbca3597fc40a7134aaf229dcf56e.cnmt.nca` | 3,584 | Meta (CNMT) |
| `1650ab6235ae16751ca5e220b414c3f1.nca` | 920,256,512 | **Program NCA** (ExeFS + RomFS, base v0) |
| `947c6ed675ac0b628f3aeeb5fd21ac0d.nca` | 823,296 | Control NCA (icon/NACP) — confirm with hactool |
| `47499eec0d5baf210c0b9206ac04b273.nca` | 109,056 | Manual/Legal NCA — confirm with hactool |

`Stardew Valley [0100E65002BB8800][v1310720].nsp` (703,008,592 B):

| Entry | Size (B) | Likely content |
|---|---:|---|
| `0100e65002bb88000000000000000003.tik` | 704 | ticket (common) |
| `0100e65002bb88000000000000000003.cert` | 1,792 | cert chain |
| `9acc01211dd5530b34c593d4f0810e0f.cnmt.nca` | 8,192 | Meta (CNMT) |
| `d11817aed845099f66eac23f95545d78.nca` | 700,355,072 | **Program NCA (patch/update)** |
| `af613c75def9d2c18ac87388426a2f9c.nca` | 2,476,032 | Control NCA — confirm |
| `99636bbd132fcd13853be957a1c1ac42.nca` | 166,400 | Meta/Manual — confirm |

Version facts: `v1310720` = `0x140000` (Nintendo title version 20.0.0) = Stardew **1.6.15.13**
(public console version history: released 18 Feb 2026, equivalent to PC 1.6.15; title ID
`0100E65002BB8000`). The base NSP is the launch `v0` (2017), so the update is a **patch
partition (delta relative to v0)** — it cannot be read as a full game tree by itself. The
useful target is **merged base v0 + update v1310720 = 1.6.15.13 RomFS/ExeFS**.

### 3.3 Extraction procedure (when tools are available)

Get `hactool` (SciresM; builds on Windows via MinGW) and, preferably also, `hactoolnet`
(LibHac 0.19+; better with update/patch NCAs and BKTR sparse FS) from their releases into a
work folder **outside the repo** (e.g. `%TEMP%\switch\`). hactool auto-loads
`%USERPROFILE%\.switch\prod.keys` when `-k` is omitted; otherwise pass
`-k "%USERPROFILE%\.switch\prod.keys"`. Keep all `prod.keys`/`title.keys`/NCA/NSP outputs out
of the repository (`.gitignore` already excludes `prod.keys`, `title.keys`, `*.nca`, `*.nsp`,
`game_dump/`, `stardew_dump/`, `switch_dump/`).

```powershell
$W = "$env:TEMP\stardew-switch-extract"
$keys = "$env:USERPROFILE\.switch\prod.keys"
$base = "C:\Users\DreadLord\Downloads\Nintendo\Stardew Valley [0100E65002BB8000][v0].nsp"
$upd  = "C:\Users\DreadLord\Downloads\Nintendo\Stardew Valley [0100E65002BB8800][v1310720].nsp"
New-Item -ItemType Directory -Force $W | Out-Null

# 1) Unpack the NSP containers (PFS0: plaintext; no keys needed)
hactool -t pfs0 --outdir="$W\base_pfs0" "$base"
hactool -t pfs0 --outdir="$W\upd_pfs0"  "$upd"

# 2) Identify each NCA (prints "Content Type: Program | Meta | Control | Manual | Legal")
hactool -k "$keys" --disablekeywarns "$W\base_pfs0\1650ab6235ae16751ca5e220b414c3f1.nca"
hactool -k "$keys" --disablekeywarns "$W\upd_pfs0\d11817aed845099f66eac23f95545d78.nca"
# (repeat for the small NCAs to label Control/Manual/Meta)

# 3) Title keys: the 16-byte key stored at offset 0x180 of each <rights-id>.tik
#    (e.g. 0100e65002bb80000000000000000003.tik and ...bb8800...0003.tik).
#    Read it privately; never print it, paste it into the repo, or put it in logs.
#    hactool --titlekey / hactoolnet --titlekey take the 32 hex chars (the encrypted titlekey
#    from the ticket; hactool decrypts it with titlekek_* from prod.keys).
#    Identical option: write "<rights-id>=<titlekey>" lines to %TEMP%\title.keys.

# 4) Extract the base Program NCA (base v0): ExeFS + RomFS, and save a decrypted base NCA
#    that the update extraction needs as --basenca
hactool -k "$keys" --disablekeywarns --titlekey=<base_tik_0x180> `
  --exefsdir="$W\out\v0\ExeFS" --romfsdir="$W\out\v0\RomFS" --plaintext="$W\out\v0\program_plain.nca" `
  "$W\base_pfs0\1650ab6235ae16751ca5e220b414c3f1.nca"

# 5) Extract the update Program NCA merged over the base (=> full 1.6.15.13 tree)
hactool -k "$keys" --disablekeywarns --titlekey=<upd_tik_0x180> `
  --basenca="$W\out\v0\program_plain.nca" `
  --exefsdir="$W\out\v1.6.15.13\ExeFS" --romfsdir="$W\out\v1.6.15.13\RomFS" `
  "$W\upd_pfs0\d11817aed845099f66eac23f95545d78.nca"
```

hactoolnet equivalents (LibHac):

```powershell
hactoolnet -t pfs0 --outdir="$W\base_pfs0" "$base"
hactoolnet -t pfs0 --outdir="$W\upd_pfs0"  "$upd"
# --basenca points at the base Program NCA (hactoolnet reads it directly; no plaintext copy needed)
hactoolnet -k "$keys" --titlekey <upd_tik_0x180> -t nca --basenca "$W\base_pfs0\1650ab6235ae16751ca5e220b414c3f1.nca" `
  --romfsdir="$W\out\v1.6.15.13\RomFS" --exefsdir="$W\out\v1.6.15.13\ExeFS" `
  "$W\upd_pfs0\d11817aed845099f66eac23f95545d78.nca"
# hactoolnet also reads keys/title keys from %USERPROFILE%\.switch\{prod,title}.keys if -k/--titlekeys omitted.
```

Caveats for extraction:

- **Key generation**: local `prod.keys` covers keygens 0x00-0x16 only. If an NCA was signed with a
  higher keygen, hactool prints `Invalid NCA header! Are keys correct?` or missing
  `titlekek_XX`/`key_area_key_application_XX`. Do not hunt for leaked keys — regenerate
  `prod.keys` from your own console (Lockpick_RCM) and retry.
- **Patch/update NCA**: newer update NCAs can be BKTR/sparse or fail in old hactool
  (`Invalid BKTR layout!`). Prefer hactoolnet/LibHac 0.19+ (or nstool) for the update; always
  pass `--basenca` so the merged RomFS is complete.
- **Verify before diffing**: `hactool --listromfs` (hactoolnet `--listromfs`) on the update
  Program NCA should show the 1.6.15.13 file tree; check `RomFS` top level (expected
  `Content/...` matching the PC layout; confirm actual root name after extraction).
- **Legal**: these NSPs are the user's own dump; extraction and overlay must stay local, and
  the repository/release archives must contain no game files, NCAs, tickets or keys.

### 3.4 Diffing Switch RomFS against PC `Content`

Goal: find files only on Switch, only on PC, size differences, and same-path content changes,
then prioritise `controller/glyph/cursor/button/switch/gamepad/strings/loosesprites` candidates
(`StardewMAPI.Nx.SwitchAssets/AssetPathHeuristics.cs` already classifies those tokens).

Method:

1. Normalise relative paths to forward slashes, lowercase for matching, strip a leading
   `Content/` if the RomFS wrapper adds one (compare `RomFS` top-level dirs against
   `Content` dirs).
2. Compare the PC baseline (3,560 hashed entries in `ContentHashes.json`: **MD5, uppercase**) to
   SHA-256/MD5 hashes of the Switch RomFS files. Size equality is a cheap first pass; hash
   when sizes match or when both are XNB.
3. For same-path XNB pairs whose raw bytes differ, compare **headers** (platform char,
   version, flags, decompressed size from `XnbInspector`): PC is all `w`/v5/`0x81` LZX;
   Switch likely `S` (0x53) and may be LZ4 (`0x40`) or uncompressed — a raw-byte difference
   may be only container/platform/compression, not art. Decompress both (MonoGame
   `LzxDecoderStream`/`Lz4DecoderStream`, StardewXnbHack, xnbcli) and compare decompressed
   payloads; for Texture2D decode to pixels before concluding there is an art change.
4. Expected findings to investigate first:
   - `Content/LooseSprites/ControllerMaps.xnb` (+ locale variants): does the Switch dump carry
     the same 841x1152 four-band sheet, a Switch-only band layout, or different size/art
     (e.g. Switch 2 mouse-mode strings)?
   - `LooseSprites/Cursors*.xnb`, `Minigames/TitleButtons.xnb`, `Minigames/Xb1ProfileButton.xnb`,
     `LooseSprites/LanguageButtons.xnb` (Switch-specific icons?).
   - `Strings/UI.xnb` and `Strings/StringsFromCSFiles.xnb` (platform wording/keys, e.g.
     `Options_GamepadMode*`, Switch button names, "Mouse Mode (Nintendo Switch 2 Edition)").
   - `Effects/*`: PC has `ShadowRemoveMG3.8.0.xnb` (platform `d`); Switch has
     `ShadowRemove.xnb` (LZ4) — **do not** copy shaders cross-platform.
   - `Fonts/*`, `XACT/*`: PC has extra 1.4 wave bank (`Wave Bank(1.4).xwb`) and `.fnt`
     files; Switch has XACT (`Content/XACT`, ~0.48 GB per public profile) — audio assets are
     not part of the glyph overlay.
5. Record results as JSON (`switch-only`, `pc-only`, `changed`, `identical`, per-file hashes
   and XNB headers) in the build workspace (git-ignored), not in the repo.

Reference diff script (run after extraction; reads only, writes a JSON report to the workspace):

```python
# python diff_content.py <switch_romfs_dir> <pc_content_dir> <out.json>
import hashlib, json, os, struct, sys

def walk(root):
    out = {}
    for dp, _, fs in os.walk(root):
        for f in fs:
            p = os.path.join(dp, f)
            rel = os.path.relpath(p, root).replace('\\', '/')
            if rel.lower().startswith('content/'):
                rel = rel[len('content/'):]
            out[rel.lower()] = (rel, p, os.path.getsize(p))
    return out

def md5(p):
    h = hashlib.md5()
    with open(p, 'rb') as fh:
        for c in iter(lambda: fh.read(1 << 20), b''): h.update(c)
    return h.hexdigest().upper()

def xnb(p):
    with open(p, 'rb') as fh: h = fh.read(14)
    if h[:3] != b'XNB': return None
    flags = h[5]
    dec = struct.unpack('<I', h[10:14])[0] if flags & 0xC0 else struct.unpack('<I', h[6:10])[0]
    return {'platform': chr(h[3]), 'version': h[4], 'flags': f'0x{flags:02X}', 'decompressed': dec}

sw = walk(sys.argv[1]); pc = walk(sys.argv[2]); out = {'switch_only': [], 'pc_only': [], 'changed': [], 'identical': 0}
for k in sorted(sw.keys() - pc.keys()): out['switch_only'].append(sw[k][0])
for k in sorted(pc.keys() - sw.keys()): out['pc_only'].append(pc[k][0])
for k in sorted(sw.keys() & pc.keys()):
    if md5(sw[k][1]) == md5(pc[k][1]): out['identical'] += 1; continue
    out['changed'].append({'path': sw[k][0], 'sw_size': sw[k][2], 'pc_size': pc[k][2],
                           'sw_xnb': xnb(sw[k][1]), 'pc_xnb': xnb(pc[k][1])})
json.dump(out, open(sys.argv[3], 'w', encoding='utf-8'), indent=2)
print({k: (len(v) if isinstance(v, list) else v) for k, v in out.items()})
```

(`ContentHashes.json` gives PC MD5s in one file; for Switch files compute MD5 the same way,
and only run the expensive decompression/pixel comparison for `changed` XNB pairs.)

---

## 4. How PC Stardew handles controller glyphs, prompts and gamepad mode

### 4.1 `LooseSprites/ControllerMaps` sheet

- Loaded in `Game1` (`Game1.controllerMaps = content.Load("LooseSprites\\ControllerMaps")`).
- One Texture2D, **841 x 1152 px** (decompressed XNB 3,875,505 B = 841*1152*4 + 177 B
  header), rendered as four stacked 288-row bands in this order:
  **0: Xbox (y 0-287), 1: PlayStation (y 288-575), 2: Switch (y 576-863),
  3: PlayStation with Circle-to-confirm (y 864-1151)**.
- Each band holds the controls tutorial, fishing/arcade help screens and a row of **six
  28x28 button glyphs at x=513, y=260** (relative to the band; used by the emote menu and the
  local co-op join menu). Glyph order differs by band: Xbox/PlayStation band = X, A, B, Y,
  Back, Start; **Switch band = Y, B, A, X, − (minus), + (plus)** (Switch labels).
- In the Switch band the game art labels Check as Switch **A**, Cancel as **B**, Use Tool as
  **Y**, Crafting as **X**.
- `StardewValley.Utility.controllerMapSourceRect(Rectangle xboxSourceRect)` simply returns
  `xboxSourceRect` (verified in both 1.6 and 1.5.6 decompiled `Utility.cs`), and the PC game
  only ever draws band 0. The newer bands (Switch, PS circle-confirm) are shipped dead data
  in the PC sheet. (Source for geometry/band order: DewPad `docs/RESEARCH.md`, measured on
  1.6.15 build 24356; cross-checked here with the PC XNB sizes.)
- 12 files: `LooseSprites/ControllerMaps.xnb` plus `.de-DE .es-ES .fr-FR .hu-HU .it-IT
  .ja-JP .ko-KR .pt-BR .ru-RU .tr-TR .zh-CN`. Localized sheets differ in the text baked into
  the tutorial/help art — apply any band copy per locale file, do not paste the English
  Switch band into localized sheets.

### 4.2 Gamepad mode / prompt switching (`Stardew Valley.dll`, `default_options`)

- `Options.GamepadModes` = `Auto`, `ForceOn`, `ForceOff`; serialized as
  `<gamepadMode>Auto</gamepadMode>` in `%APPDATA%\StardewValley\startup_preferences` and in
  `%APPDATA%\StardewValley\default_options` (`<Options>` XML).
- `Game1.CheckGamepadMode` sets `Options.gamepadControls` (bool, persisted in the options XML,
  default `false`): in Auto a pad button/stick/trigger turns it on and mouse/keyboard input or
  a disconnect turns it off; ForceOn/ForceOff pin it. This flag decides whether the game draws
  controller prompts / uses controller-style menus.
- Related option fields seen in `default_options` / DLL metadata: `rumble` (default `true`;
  wiki: "Controller Rumble — Default checked, inactive without controller"), `gamepadControls`,
  `showPlacementTileForGamepad`, `stowingMode` (`Off`; triggers `Strings\UI:Options_StowingMode_GamepadOnly`).
- UI strings referenced by the DLL (in `Content/Strings/UI.xnb` + locales):
  `Strings\UI:Options_GamepadMode`, `Options_GamepadMode_Auto`, `Options_GamepadMode_ForceOn`,
  `Options_GamepadMode_ForceOff`, `Options_GamepadStyleMenus`, `Options_StowingMode_GamepadOnly`.
  Also the literal `Playing on Controller` and `Game1.cursor_gamepad_pointer` (gamepad pointer
  icon, in `Cursors`).
- The game reads buttons from MonoGame `GamePadState` (`Game1.currentPadState` /
  `oldPadState`), `Buttons.A` = action/confirm, `Buttons.X` = use tool, `Buttons.Y` = menu,
  `Buttons.B` = cancel, triggers = toolbar/tabs, shoulders = shift toolbar; menus get
  `receiveGamePadButton(Buttons)`.
- `Minigames/Xb1ProfileButton.xnb` (+11 locales) is an Xbox One-specific profile-button icon
  (probably only used when an Xbox account is linked); check whether the Switch dump has a
  replacement or simply lacks it.
- The DLL metadata also contains `SetVibration` (MonoGame `GamePad.SetVibration` memberref)
  alongside the `rumble` option — PC rumble goes through MonoGame's gamepad vibration path.

### 4.3 Overlaying Switch glyphs — two concrete routes

**Route A — asset overlay (no code patch)**: for each of the 12 `ControllerMaps*.xnb`, decode
the XNB to RGBA 841x1152, copy rows 576-863 (Switch band) into rows 0-287, re-encode XNB
(platform `w`, version 5; keep dimensions; flag 0x81 LZX or 0x01 uncompressed are both valid
for the PC MonoGame loader). Then also update `ContentHashes.json` for those 12 paths. If the
Switch dump's `ControllerMaps` differs in art/size, use the dump's Switch band (or whole
sheet) as the source instead — after checking the size/layout, since a size change breaks
the hard-coded 841x1152/glyph coordinates.

**Route B — offline IL patch (no asset repack)**: patch `StardewValley.Utility.controllerMapSourceRect`
to `return new Rectangle(xboxSourceRect.X, xboxSourceRect.Y + 576, xboxSourceRect.Width,
xboxSourceRect.Height);` (Switch band). Verify every reader of `Game1.controllerMaps` goes
through `controllerMapSourceRect`; the glyph row at (513, 260) in the emote / local-co-op join
menus is the known place to double-check (if it reads the texture directly, either patch its
Y offset or overlay only those SpriteBatch draw calls' coordinates, or do Route A for the
glyph row).

**Route A is independent of code and is the lowest-risk first step.** Both routes depend on
the input mapping in §5 being consistent with the labels shown (Switch layout: A=Check,
B=Cancel, Y=Use Tool, X=Craft).

Other paths worth diffing/overriding only if the NSP diff shows a Switch-specific version:
`LooseSprites/Cursors*.xnb` (+locales), `Minigames/TitleButtons.xnb` (+locales),
`Minigames/Xb1ProfileButton.xnb` (+locales), `LooseSprites/LanguageButtons.xnb`,
`Strings/UI.xnb` (+locales), `Strings/StringsFromCSFiles.xnb`. Do not overlay `Effects/*`,
`Fonts/*` or `XACT/*` cross-platform without verifying container/MGFX compatibility.

---

## 5. Switch homebrew input

### 5.1 libnx 4.12.0 pad API (local: `C:\UnityProjects\DevKitPro\libnx\include\switch\runtime\pad.h`)

```c
padConfigureInput(u32 max_players, u32 style_set);      // once at startup
PadState pad; padInitializeDefault(&pad);               // No1 + Handheld
// or padInitializeAny(&pad) / padInitialize(&pad, HidNpadIdType_No1)
padUpdate(&pad);                                        // once per frame
u64 held = padGetButtons(&pad), down = padGetButtonsDown(&pad), up = padGetButtonsUp(&pad);
HidAnalogStickState l = padGetStickPos(&pad, 0), r = padGetStickPos(&pad, 1);
bool hh = padIsHandheld(&pad); bool connected = padIsConnected(&pad);
u32 styles = padGetStyleSet(&pad);                      // HidNpadStyleTag bitfield
```

`padConfigureInput(8, HidNpadStyleSet_NpadStandard)` selects Pro Controller, Handheld,
JoyDual, JoyLeft, JoyRight. Analog stick values are signed `-0x7FFF..0x7FFF` (`JOYSTICK_MIN/MAX`),
**Y up = positive** (`HidAnalogStickState { s32 x, y; }`).

`HidNpadButton` bit layout (`hid.h`; note the physical positions differ from Xbox names):

| Bit | libnx name | Physical Switch button |
|---:|---|---|
| 0 | `HidNpadButton_A` | right face button ("A") |
| 1 | `HidNpadButton_B` | bottom face button ("B") |
| 2 | `HidNpadButton_X` | top face button ("X") |
| 3 | `HidNpadButton_Y` | left face button ("Y") |
| 4 / 5 | `StickL` / `StickR` | stick clicks |
| 6 / 7 | `L` / `R` | shoulders |
| 8 / 9 | `ZL` / `ZR` | triggers |
| 10 / 11 | `Plus` / `Minus` | + / − |
| 12-15 | `Left Up Right Down` | D-pad |
| 16-23 | `StickL{Left,Up,Right,Down}`, `StickR...` | stick pseudo-buttons |
| 24-27 | `LeftSL/LeftSR/RightSL/RightSR` | single Joy-Con SL/SR |

### 5.2 devkitPro SDL2 2.28.5 Switch joystick driver (local `portlibs\switch\lib\libSDL2.a`, source: `devkitPro/SDL` branch `switch-sdl-2.28`, `src/joystick/switch/SDL_sysjoystick.c`)

- 8 devices (`JOYSTICK_COUNT 8`), named **`"Switch Controller"`**, GUID =
  `SDL_CreateJoystickGUIDForName("Switch Controller")` (a name-derived GUID, not USB VID/PID).
- pad 0 = `padInitializeDefault` (No1 + Handheld); pads 1-7 = `HidNpadIdType_No1 + i`.
  `padConfigureInput(8, HidNpadStyleSet_NpadStandard)`; `hidSetNpadJoyHoldType(Horizontal)`.
  On pad type/style change it opens the system controller-support applet
  (`hidLaShowControllerSupportForSystem`).
- Raw joystick buttons (index → `HidNpadButton`):
  `0 A, 1 B, 2 X, 3 Y, 4 StickL, 5 StickR, 6 L, 7 R, 8 ZL, 9 ZR, 10 Plus, 11 Minus,
  12 Left, 13 Up, 14 Right, 15 Down, 16-19 StickL Left/Up/Right/Down,
  20-23 StickR Left/Up/Right/Down, 24 LeftSL, 25 LeftSR, 26 RightSL, 27 RightSR`.
  Axes: 0 left X, 1 left Y (negated so SDL convention: down = positive), 2 right X, 3 right Y
  (negated). No hats.
- Single Joy-Con mappings: left (`Down,Left,Right,Up, BIT31,BIT31, BIT31,BIT31, LeftSL,LeftSR,
  StickL,Minus, ...`), right (`X,A,Y,B, ..., RightSL,RightSR, StickR,Plus, ...`).
- **`SWITCH_JoystickGetGamepadMapping` returns `SDL_FALSE`** → SDL does not recognize any of
  these joysticks as a GameController until a mapping is added for that GUID.
- Rumble: `SWITCH_JoystickRumble(joystick, low, high)` (no duration handling in-driver) sets
  `amp_low = amp_high = (low == 0 ? 0.0f : 320.0f)` and
  `freq_low = low==0 ? 160.0f : low/204.0f`, `freq_high = high==0 ? 320.0f : high/204.0f`,
  then `hidSendVibrationValues(&handles[id], &values, 1)`. `RumbleTriggers` returns
  `SDL_Unsupported()`. `GetCapabilities` returns `0`. Vibration handles are initialized as
  `hidInitializeVibrationDevices(&handles, 1, HidNpadIdType_No1 + i, pad_style)` (one handle,
  never `HidNpadIdType_Handheld`).
- Local `pkgconfig/sdl2.pc`: **SDL2 2.28.5** (`-D__SWITCH__`, libnx, EGL/GLES).

### 5.3 devkitPro SDL3 3.4.0 Switch driver (`portlibs\switch\lib\libSDL3.a`, branch `switch-sdl-3.4`)

- Adds `SWITCH_JoystickGetGamepadMapping` returning a built-in mapping with **A/B and X/Y
  swapped** ("as they are when swapped, i.e. what everything else expects… matches the old SDL2
  port"): `a:b1, b:b0, x:b3, y:b2`, `back:b11, start:b10, leftstick:b4, rightstick:b5,
  leftshoulder:b6, rightshoulder:b7, dpup:b13, dpdown:b15, dpleft:b12, dpright:b14,
  leftx:a0, lefty:a1, rightx:a2, righty:a3, lefttrigger:b8, righttrigger:b9`.
- `SWITCH_JoystickOpen` sets `SDL_PROP_JOYSTICK_CAP_RUMBLE_BOOLEAN = true`; instance IDs are
  `device_index + 1`.
- Rumble math is the same as SDL2 (`amp = 320.0f` when active, frequency = value/204,
  trigger rumble unsupported) — still not a clean amplitude mapping.
- MonoGame 3.8 (including `DesktopVK`) targets SDL2, so the SDL3 driver only matters if the
  port upgrades its SDL layer.

### 5.4 What MonoGame does (PC `MonoGame.Framework.dll` 3.8.0.1641; MonoGame `develop` `Platform/Input/GamePad.SDL.cs`)

- `InitDatabase()` loads the embedded `gamecontrollerdb.txt` resource and calls
  `SDL_GameControllerAddMappingsFromRW` (the DLL contains that DB; entries are PC VID/PID
  mappings — none matches the Switch driver's name-derived GUID).
- `AddDevice(int deviceId)` → `Sdl.GameController.Open(deviceId)` — driven by SDL
  **controller** add events; a plain SDL joystick is invisible to MonoGame `GamePad`.
- `PlatformGetCapabilities`: `DisplayName = SDL_GameControllerName`,
  `HasLeftVibrationMotor = HasRightVibrationMotor = SDL_GameControllerHasRumble(dev) != 0`.
- `PlatformSetVibration`: `SDL_GameControllerRumble(dev, 65535*left, 65535*right, uint.MaxValue) == 0
  && SDL_GameControllerRumbleTriggers(dev, 65535*leftTrigger, 65535*rightTrigger, uint.MaxValue) == 0`.
- SDL2 2.28.5 `SDL_GameControllerRumble` → `SDL_JoystickRumble` → driver `Rumble` directly (no
  capability check in SDL); `SDL_JoystickHasRumble`/`SDL_GameControllerHasRumble` check
  `driver->GetCapabilities() & SDL_JOYCAP_RUMBLE`, which the SDL2 Switch driver returns 0 for.
  `SDL_JoystickRumble` returns whatever the driver returns; trigger rumble returns -1
  (`SDL_Unsupported`) on Switch, so MonoGame's `PlatformSetVibration` returns `false` even if
  the main rumble call succeeded.

Consequences for the port with stock devkitPro SDL2 + MonoGame 3.8:

1. `GamePad.GetState`/`GetCapabilities` report no controller unless a GameController mapping
   exists for the `"Switch Controller"` GUID.
2. `GamePadCapabilities.HasLeft/RightVibrationMotor` are `false` (game may gate rumble on
   them).
3. `GamePad.SetVibration` returns `false` (trigger rumble unsupported); even the main rumble
   amplitude is wrong (see §6).

### 5.5 Fix: register a mapping (before MonoGame/SDL initializes gamepads)

Add the mapping either via the `SDL_GAMECONTROLLERCONFIG` environment variable (comma/newline
separated mapping strings, read by SDL at init) from the NRO launcher before SDL init, or call
`SDL_GameControllerAddMapping()` before MonoGame touches `GamePad` (SDL2 re-evaluates existing
joysticks and emits controller-added events when a mapping is added):

```c
#include <SDL2/SDL.h>
char guid[33], map[512];
SDL_JoystickGetGUIDString(SDL_JoystickGetDeviceGUID(0), guid, sizeof(guid));
/* Switch-label mapping (matches the Switch glyph band: A=Check, B=Cancel, Y=Use Tool, X=Craft) */
snprintf(map, sizeof(map),
  "%s,Switch Controller,a:b0,b:b1,x:b3,y:b2,back:b11,start:b10,"
  "leftshoulder:b6,rightshoulder:b7,leftstick:b4,rightstick:b5,"
  "lefttrigger:b8,righttrigger:b9,dpup:b13,dpdown:b15,dpleft:b12,dpright:b14,"
  "leftx:a0,lefty:a1,rightx:a2,righty:a3,",
  guid);
SDL_GameControllerAddMapping(map);
```

- **Switch-label mapping (recommended, pairs with the Switch band)**: `a:b0, b:b1, x:b3, y:b2`
  (SDL "a" → joystick 0 = `HidNpadButton_A` = right face = Switch A = Stardew Check;
  "b" → joystick 1 = Switch B = Stardew Cancel; "x" → joystick 3 = Switch Y = Stardew Use
  Tool; "y" → joystick 2 = Switch X = Stardew Crafting; back = Minus (11) = journal;
  start = Plus (10); shoulders = L/R; triggers = ZL/ZR).
- **Xbox-position mapping (SDL3-driver default / "position" muscle memory)**: `a:b1, b:b0,
  x:b3, y:b2` — bottom button (Switch B) confirms; this does NOT match the Switch glyph band
  (it would need Xbox-position glyph labels).

Registry/launcher options: if adding the mapping from the launcher is impractical, an
`--overlay`/shim inside the NRO startup (same native code that sets up paths/audio) is enough;
no change to game DLLs is required. If a future MonoGame/SDL build consumes a custom
`gamecontrollerdb-user.txt`, the same line can be shipped there (GUID must still be computed
at runtime or precomputed from `SDL_CreateJoystickGUIDForName("Switch Controller")`).

`Back`/`Start` mapping notes: Stardew handles `Buttons.Back` (sort in menus, journal outside)
and `Buttons.Start` (game menu/close) — mapping Minus→back and Plus→start matches the Switch
labels shown in the Switch band glyph row (`…, −, +`). `Buttons.BigButton` (Guide) is not
mapped on Switch (SDL3 mapping sets guide none); Stardew does not need it.

### 5.6 Alternative input route (if MonoGame SDL GamePad proves unreliable)

Use the launcher (or a small native shim linked into the NRO) to poll libnx `pad`/HID directly
and feed MonoGame's input state (or patch MonoGame's `GamePad.SDL.cs` to fall back to raw
`SDL_Joystick` API when `SDL_IsGameController` is false). The raw joystick indices and button
layout above are stable and known; a MonoGame fork could open `SDL_JoystickOpen` + map the 28
buttons/4 axes itself, which removes the mapping/GUID dependency entirely. For NeXium, the
mapping route is still needed unless the emulator injects a standard controller.

---

## 6. Rumble on Switch homebrew

### 6.1 PC side

- `Options.rumble` exists (default `true`, shown as "Controller Rumble" in Options; inactive
  without a controller). `Stardew Valley.dll` contains the `SetVibration` member reference
  (`Microsoft.Xna.Framework.Input.GamePad.SetVibration`) and MonoGame `GamePad.SDL.cs`
  implements `PlatformSetVibration` via `SDL_GameControllerRumble` + `RumbleTriggers` (see
  §5.4). So the game's rumble call reaches MonoGame's `GamePad.SetVibration` with the
  `rumble` option gating it.

### 6.2 libnx 4.12.0 HID vibration API (local `libnx\include\switch\services\hid.h`)

Types:

```c
typedef union HidVibrationDeviceHandle { u32 type_value; struct { u32 npad_style_index:8, player_number:8, device_idx:8, pad:8; }; } HidVibrationDeviceHandle;
typedef struct HidVibrationValue { float amp_low; float freq_low; float amp_high; float freq_high; } HidVibrationValue;
typedef enum { HidVibrationDeviceType_Unknown=0, HidVibrationDeviceType_LinearResonantActuator=1, HidVibrationDeviceType_GcErm=2 } HidVibrationDeviceType;
typedef enum { HidVibrationGcErmCommand_Stop=0, HidVibrationGcErmCommand_Start=1, HidVibrationGcErmCommand_StopHard=2 } HidVibrationGcErmCommand;
```

Functions (`hid.h` lines 2063-2151):

- `Result hidInitializeVibrationDevices(HidVibrationDeviceHandle *handles, s32 total_handles, HidNpadIdType id, HidNpadStyleTag style);`
  — "Gets and initializes vibration handles". `total_handles` may be 2 only for
  `NpadFullKey` (Pro Controller), `NpadHandheld`, `NpadJoyDual`, `NpadHandheldLark`,
  `NpadSystem`, `NpadSystemExt` (returns 2 handles: left Joy-Con, right Joy-Con). Use 1 for
  single Joy-Con/GC/others.
- `Result hidSendVibrationValue(HidVibrationDeviceHandle handle, const HidVibrationValue *value);`
- `Result hidSendVibrationValues(const HidVibrationDeviceHandle *handles, const HidVibrationValue *values, s32 count);`
  — sends `values[i]` to `handles[i]`; "only needed when sending new VibrationValue(s)".
- `Result hidGetActualVibrationValue(HidVibrationDeviceHandle handle, HidVibrationValue *out);`
- `Result hidGetVibrationDeviceInfo(HidVibrationDeviceHandle handle, HidVibrationDeviceInfo *out);`
- `Result hidSendVibrationGcErmCommand(HidVibrationDeviceHandle handle, HidVibrationGcErmCommand cmd);`
  — **GameCube controllers only** (`HidVibrationDeviceType_GcErm`, style `NpadGc`); for those
  devices use this instead of `hidSendVibrationValue/Values` (per header notes).
- `Result hidGetActualVibrationGcErmCommand(HidVibrationDeviceHandle handle, HidVibrationGcErmCommand *out);`
- `Result hidPermitVibration(bool flag);` / `Result hidIsVibrationPermitted(bool *flag);`
- `Result hidBeginPermitVibrationSession(void);` / `Result hidEndPermitVibrationSession(void);` (4.0.0+; forced-permitted session)
- `Result hidIsVibrationDeviceMounted(HidVibrationDeviceHandle handle, bool *flag);` (7.0.0+)

`HidVibrationValue`: `amp_low`/`amp_high` 0.0..1.0 (1.0 = max), `freq_low`/`freq_high` in Hz
(Joy-Con LRAs ~80-320 Hz low band, ~160-640 Hz high band; the libnx example uses 10 Hz/10 Hz
for a test, and the canonical "stop" value is all-zero amps with `freq_low = 160.0f`,
`freq_high = 320.0f`).

Reference: `C:\UnityProjects\DevKitPro\examples\switch\hid\vibration\source\main.c` — inits
`hidInitializeVibrationDevices(handles[0], 2, HidNpadIdType_Handheld, HidNpadStyleTag_NpadHandheld)`
and `hidInitializeVibrationDevices(handles[1], 2, HidNpadIdType_No1, HidNpadStyleTag_NpadJoyDual)`,
holds R to vibrate via `hidSendVibrationValues(handles[target], values, 2)`, and stops with the
zeroed/160/320 value.

### 6.3 Recommended rumble bridge for the port

Do not rely on stock MonoGame→SDL2 rumble on Switch. Instead expose a tiny native bridge
from the launcher (or patched SDL2 driver) and route MonoGame `GamePad.SetVibration` (or
Stardew's `Options.rumble` call site) to it:

```c
#include <switch.h>
static HidVibrationDeviceHandle s_handles[2];
static HidVibrationValue s_values[2];
static HidNpadIdType s_id; static u32 s_style; static int s_count;

static Result rumble_init(HidNpadIdType id, HidNpadStyleTag style) {
    s_id = id; s_style = style;
    s_count = (style & (HidNpadStyleTag_NpadFullKey | HidNpadStyleTag_NpadHandheld |
                        HidNpadStyleTag_NpadJoyDual)) ? 2 : 1;
    return hidInitializeVibrationDevices(s_handles, s_count, id, style);
}
static void rumble_play(float left /*0..1*/, float right /*0..1*/) {
    HidVibrationValue v = { .amp_low = (left + right) * 0.5f, .freq_low = 160.0f,
                            .amp_high = (left + right) * 0.5f, .freq_high = 320.0f };
    s_values[0] = s_values[1] = v;
    hidSendVibrationValues(s_handles, s_values, s_count);
}
static void rumble_stop(void) {
    HidVibrationValue stop = { .amp_low = 0.0f, .freq_low = 160.0f,
                               .amp_high = 0.0f, .freq_high = 320.0f };
    s_values[0] = s_values[1] = stop;
    hidSendVibrationValues(s_handles, s_values, s_count);
}
/* setup: padConfigureInput(1, HidNpadStyleSet_NpadStandard); padInitializeDefault(&pad);
   after padUpdate(): bool hh = padIsHandheld(&pad);
   rumble_init(hh ? HidNpadIdType_Handheld : HidNpadIdType_No1,
               hh ? HidNpadStyleTag_NpadHandheld : padGetStyleSet(&pad));  // re-init on style change
   check hidIsVibrationPermitted(&ok) / hidIsVibrationDeviceMounted() before sending; hide the
   "Controller Rumble" option when no device is mounted. */
```

Notes / pitfalls:

- Re-initialize handles when controller style changes (docked/undocked, Joy-Con ↔ Pro,
  disconnect/reconnect); a handle is tied to `(id, style)`, and a stale handle fails silently
  or returns an error.
- `hidSendVibrationValues` only needs to be called when the value changes; always send the
  zero-amplitude `{0,160,0,320}` stop when rumble ends or when the game is unfocused.
- Handheld mode needs `HidNpadIdType_Handheld` + `HidNpadStyleTag_NpadHandheld` (2 handles);
  the stock SDL2 driver never does this.
- If instead patching devkitPro SDL2's `src/joystick/switch/SDL_sysjoystick.c`: fix
  `SWITCH_JoystickGetCapabilities` to return `SDL_JOYCAP_RUMBLE`, make
  `SWITCH_JoystickRumbleTriggers` return 0, set `amp_*` to `amp = value/65535.0f` (0..1) and
  derive frequencies sensibly (e.g. `freq_low`/`freq_high` 160/320 Hz or mapped from the
  values), init 2 handles for handheld/full-key/joy-dual, and pass both handles to
  `hidSendVibrationValues`.
- MonoGame `GamePad.SetVibration(playerIndex, leftMotor, rightMotor)` is separate from
  trigger vibration; make the native shim's triggers a no-op returning success so
  `PlatformSetVibration`'s `&&` succeeds.

---

## 7. Caveats and open questions

- **Do not redistribute** game files, NCAs, tickets, `prod.keys`, title keys or an NSP-derived
  overlay. The overlay step must run locally from the user's own PC install + own Switch dump
  and write only to the git-ignored workspace/packaging output.
- **Keys file coverage**: `~/.switch/prod.keys` here only has keygens up to 0x16. The update
  NSP (1.6.15.13, Feb 2026) may need newer titlekek/key_area keys; if extraction fails with
  invalid header/missing key, regenerate keys on the user's console (do not source them
  elsewhere).
- **No extraction tool installed**: `hactool`/`hactoolnet`/`nxdt` were not found; all Switch
  asset statements beyond PFS0 headers come from public version information and the PC side,
  not from decrypted Switch content. Validate the Switch dump's `ControllerMaps` size/layout
  after extraction before assuming it matches PC (especially if the dump includes Switch 2
  edition changes).
- **ControllerMaps geometry/band facts** come from DewPad's measured research on 1.6.15 build
  24356 (third-party, consistent with PC decompressed size 3,875,505 B = 841x1152x4 + 177);
  re-verify after unpacking the XNB (e.g. StardewXnbHack/PNG) before relying on exact y
  offsets in shipped code.
- **Controller mapping GUID**: `"Switch Controller"` GUID is derived by
  `SDL_CreateJoystickGUIDForName` and can change if SDL renames the device or a different
  SDL build is used; always compute it at runtime (`SDL_JoystickGetDeviceGUID(0)`), never
  hard-code a 32-hex GUID from a blog post.
- **Single Joy-Con / handheld**: SDL2 driver's single-Joy-Con mapping uses face buttons as
  D-pad (left) or rotated face buttons (right); Stardew gamepad-style menus expect the full
  button set, so single-Joy-Con play may be limited. Left+Right Joy-Con (JoyDual/handheld)
  works as a full pad.
- **Controller-support applet**: the SDL2/SDL3 Switch driver calls
  `hidLaShowControllerSupportForSystem` when pad style/type changes; verify this behaves in
  NeXium and on hardware (it may require the applet service in the NRO's NPDM/session).
- **MonoGame version**: MonoGame `develop` `GamePad.SDL.cs` was checked; the PC install is
  `3.8.0.1641` which has the same SDL symbols (`SDL_GameControllerHasRumble`,
  `SDL_GameControllerRumble`, `SDL_GameControllerRumbleTriggers`). If the port upgrades
  MonoGame/SDL, re-check `PlatformSetVibration` and the SDL driver mapping behavior (SDL3
  already maps A/B and X/Y swapped).
- **PC `ContentHashes.json`**: overridden files leave stale MD5s; refresh them in the
  packaged overlay (and verify whether `LocalizedContentManager` logs mismatches in a
  multiplayer/integrity context).
- **Strings localization**: any Switch-specific `Strings/UI` or `StringsFromCSFiles` keys are
  unverified; the PC DLL references `Options_GamepadMode*`, `Options_GamepadStyleMenus`,
  `Options_StowingMode_GamepadOnly` in `Strings\UI`. Diff the Switch dump's strings before
  overriding.

---

## 8. Evidence index (paths and commands used)

- PC Content inventory/XNB stats: Python walk of
  `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content` (3,561 files,
  3,550 XNB; platform/version/flags counts; declared vs real size; decompressed sizes from
  offset 10; MD5 vs `ContentHashes.json`).
- `MonoGame.Framework.dll` 3.8.0.1641: `ProductVersion 3.8.0.1641+dd3a5f8...`; strings
  `LzxDecoderStream`, `Lz4DecoderStream`, `SDL_GameControllerHasRumble`,
  `SDL_GameControllerRumble`, `SDL_GameControllerRumbleTriggers`, embedded
  `gamecontrollerdb.txt`.
- `Stardew Valley.dll` 1.6.15.24356: UTF-16 literals `LooseSprites\ControllerMaps`,
  `Strings\UI:Options_GamepadMode{,_Auto,_ForceOn,_ForceOff}`, `Options_GamepadStyleMenus`,
  `Options_StowingMode_GamepadOnly`, `Playing on Controller`, `ContentHashes.json`,
  `Utility.controllerMapSourceRect` (decompiled 1.6 Utility.cs), `Game1.controllerMaps`
  (decompiled Game1.cs), metadata names `GamepadModes`, `rumble`, `SetVibration`,
  `cursor_gamepad_pointer`.
- `%APPDATA%\StardewValley\{default_options,startup_preferences}`: `<gamepadMode>Auto</gamepadMode>`,
  `<gamepadControls>false</gamepadControls>`, `<rumble>true</rumble>`,
  `<showPlacementTileForGamepad>true</showPlacementTileForGamepad>`.
- NSP PFS0 listings read directly from the two NSP files (magic `PFS0`, 6 entries each);
  SHA-256 of both NSPs computed with Python.
- `C:\Users\DreadLord\.switch\prod.keys`: 254 key names, keygen range 0x00-0x16 (names only,
  values not read/printed).
- Local devkitPro: `C:\UnityProjects\DevKitPro\libnx\include\switch\services\hid.h`
  (lines 1422-1445, 2063-2151, 517-536), `...\libnx\include\switch\runtime\pad.h`,
  `...\examples\switch\hid\vibration\source\main.c`,
  `...\portlibs\switch\lib\pkgconfig\sdl2.pc` (SDL2 2.28.5), `sdl3.pc` (SDL3 3.4.0),
  `libSDL2.a`/`libSDL3.a` symbol/string scan, `include\SDL2\SDL_{gamecontroller,joystick,hints}.h`.
- Public sources fetched: MonoGame `develop` `MonoGame.Framework/Content/ContentManager.cs`
  and `Platform/Input/GamePad.SDL.cs`; `devkitPro/SDL` branches `switch-sdl-2.28` and
  `switch-sdl-3.4` `src/joystick/switch/SDL_sysjoystick.c` and SDL 2.28 `SDL_joystick.c` /
  `SDL_gamecontroller.c`; `hactool` README (flags), hactoolnet usage; Stardew wiki
  Options / Console Version History; DewPad `docs/RESEARCH.md`
  (github.com/Kkthnx-Stardew/DewPad); BananaNative `0100E65002BB8000/game.tsv` (Switch
  1.6.15.13 = v1310720, LZ4 `Effects/ShadowRemove.xnb`, pad-only input).
- Related repo code (not modified): `src/StardewMAPI.Nx.SwitchAssets/XnbInspector.cs`
  (header parsing), `AssetPathHeuristics.cs` (Switch-asset filename heuristics).
