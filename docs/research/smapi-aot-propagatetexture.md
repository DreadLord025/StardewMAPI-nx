# SMAPI AOT hazard: `CoreAssetPropagator.PropagateTexture` skipped (`Texture2D.CopyFromTexture` missing from compat MonoGame)

Status (2026-12-21): **root-caused and fixed** on branch `work/smapi-aot-fix` (base main `7fafb22`).
The defect was not generics, ILLink or interface dispatch: `mono-aot-cross` skipped
`CoreAssetPropagator.PropagateTexture` because the MonoGame compatibility DLL lacks
`Texture2D.CopyFromTexture(Texture2D)` (a MonoGame 3.8.0.1641 API), so the AOT compiler refused the
method body (`Unable to compile method ... Method not found: void Texture2D.CopyFromTexture(Texture2D)`).
The fix restores that API in `native/monogame-compat` (the same 3.8.0.1641-surface compat build that
already fixes Stardew Valley's own MonoGame references); the SMAPI DLL, SMAPI source/submodule and
game DLLs are unchanged. A mods `stage_aot.sh` run with the rebuilt compat DLL compiles
`StardewModdingAPI.dll` **12,886 / 12,887** (was 12,885 / 12,887 with 1 `Unable to compile method`)
with **0 `Unable to compile method` lines** and `PropagateTexture` emitted as AArch64 code.
Hardware re-test of return-to-title (no `An error occurred while propagating` lines) is the only
remaining check; no NRO/NSP was rebuilt here.

---

## 1. Symptom (real hardware, mods perf build)

Log: `%TEMP%\opencode\perf-hw1\SMAPI-latest.txt` (1,722 lines; same content in `launcher-20261221-210840.log`).

* **398** occurrences of one and the same error, in two bursts on returning to the title screen:

  | time | event |
  | --- | --- |
  | 19:14:01 | `setGameMode( 'titleScreenGameMode (0)' )` |
  | 19:14:02–19:14:05 | **198 errors**: `An error occurred while propagating changes to asset 'LooseSprites/Concessions' ...`, then `LooseSprites/birds`, `LooseSprites/daybg`, `LooseSprites/nightbg`, `Maps/MenuTiles`, … |
  | 19:14:05 | `Invalidated 414 asset names (...)`; `Propagated 42 core assets (Data/Achievements, Data/Achievements.ru-RU, Data/AudioChanges, ... Strings/StringsFromCSFiles)`; `Disconnected: ExitedToMainMenu` |
  | 19:14:56 | save reloaded (`setGameMode('playingGameMode')`), 19:15:11 `Context: loaded save 'asdfg_457557245'` |
  | 19:15:26–19:15:30 | second return to title: **200 errors**, `Invalidated 405 asset names (...)`, `Propagated 36 core assets (...)` |

* Error text (identical every time except the asset name):

  ```text
  [19:14:02 ERROR SMAPI] An error occurred while propagating changes to asset 'LooseSprites/Concessions'. Error details:
  ExecutionEngineException: Attempting to JIT compile method 'bool StardewModdingAPI.Metadata.CoreAssetPropagator:PropagateTexture (StardewModdingAPI.IAssetName,System.Collections.Generic.IList`1<StardewModdingAPI.Framework.ContentManagers.IContentManager>,bool)' while running in aot-only mode. See https://learn.microsoft.com/xamarin/ios/internals/limitations for more information.

     at StardewModdingAPI.Metadata.CoreAssetPropagator.Propagate(IList`1 contentManagers, IDictionary`2 assets, Boolean ignoreWorld, Dictionary`2& propagatedAssets, Boolean& changedWarpRoutes)
  ```

* **Every failing asset is a texture** (`LooseSprites/*`, `Maps/*`, `Characters/*`, `Portraits/*`,
  `TileSheets/*`, `TerrainFeatures/*`, `Buildings/*`, `Animals/*`, `Minigames/*`). Maps and non-texture
  assets propagate fine (`Propagated 36/42 core assets` = `Data/*`, `Fonts/*`, `Strings/*`).
* **No other AOT/missing-method hazard appears in any SMAPI log** in `%TEMP%\opencode` (searched
  `Attempting to JIT`, `MissingMethod`, `MissingField`, `TypeLoad`, `ExecutionEngine`, `aot-only`,
  `Could not load`, `Unable to compile`, `EntryPointNotFound`, `BadImageFormat`): all hits are the
  same 398 `PropagateTexture` lines in this one log. The only other `WARN`s are SMAPI's normal
  `--no-terminal` / disabled update-check / disabled blacklist-update notices.

## 2. Root cause

`CoreAssetPropagator.PropagateTexture` is an ordinary private instance method (not generic, not
virtual, not an interface method):
`external/Switch-Smapi/upstream/SMAPI/src/SMAPI/Metadata/CoreAssetPropagator.cs:194`, called at
`:97` from `Propagate` inside the per-asset `try/catch` (`:93-113`). It calls
`texture.CopyFromTexture(newTexture.Value)` at `:241`.

The AOT compiler log of the hardware build (`final-builds\mods\work\build\aot\logs\StardewModdingAPI.log`)
has the cause in one line — **it was never an ILLink/trimming or generics problem**:

```text
Unable to compile method 'bool StardewModdingAPI.Metadata.CoreAssetPropagator:PropagateTexture (StardewModdingAPI.IAssetName,System.Collections.Generic.IList`1<StardewModdingAPI.Framework.ContentManagers.IContentManager>,bool)' due to: 'Method not found: void Microsoft.Xna.Framework.Graphics.Texture2D.CopyFromTexture(Microsoft.Xna.Framework.Graphics.Texture2D)'.
Compiled: 12885/12887
```

Chain:

1. SMAPI 4.5.2 was compiled on desktop against Stardew's MonoGame **3.8.0.1641**, where
   `Texture2D.CopyFromTexture(Texture2D)` exists (verified with `ilspycmd` on
   `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\MonoGame.Framework.dll`:
   `GetData` + copy `width/height/ActualWidth/ActualHeight/TexelWidth/TexelHeight` + `SetData`).
2. The Switch runtime uses `native/monogame-compat/out/MonoGame.Framework.dll` (MonoGame 3.8.6.1
   sources + `monogame-stardew-compat.patch` restoring the 3.8.0.1641 surface). That build was
   validated with RefCheck against `Stardew Valley.dll`, `StardewValley.GameData.dll`, `xTile.dll`,
   `BmFont.dll` only — **SMAPI was not in the check list**, and `CopyFromTexture` was not among the
   24 restored members. MonoGame 3.8.6.1 has no `CopyFromTexture` (grep of the pinned source tree:
   0 hits).
3. `mono-aot-cross` compiles `Propagate` (call token to `PropagateTexture`, same assembly) but cannot
   compile `PropagateTexture` → the method exists in the trimmed metadata but has **no AOT code**.
4. At runtime, the AOT-compiled `Propagate` calls the uncompiled method; Mono AOT-only mode tries
   to JIT it and throws `ExecutionEngineException`. `Propagate`'s per-asset `catch (Exception ex)`
   logs it as `An error occurred while propagating changes to asset '<name>'` and continues with the
   next asset. `propagatedAssets[assetName]` is never set for the failed textures.

Why the earlier checks missed it:

* ILLink kept the method and its body: the trimmed `StardewModdingAPI.dll` is **byte-identical**
  before and after the fix (660,480 B, SHA-256 `7cc9abbf…e9ba`), the call is present, and
  `Propagate` is compiled. AOT does not fail the build for an uncompilable method; it only logs
  `Unable to compile method` into `logs/<module>.log` and drops the method.
* `native/monogame-compat/verify-refs.sh`/RefCheck did not check the prebuilt SMAPI DLL.
* The earlier Stardew-side compat check was for `Stardew Valley.dll` etc.; SMAPI's own MonoGame
  surface was never resolved (RefCheck against the old compat DLL: 39 type refs, 105 member refs,
  **1 missing member: `Texture2D::CopyFromTexture(Texture2D)`**).

The skipped-method count was not visible as a build failure either: `stage_aot.sh` only prints
`StardewModdingAPI.dll: compiled 12885/12887 (skipped 2)`.

## 3. Fix (minimal, root cause)

Restore the missing 3.8.0.1641 API in the existing compat MonoGame build:
`native/monogame-compat/patches/monogame-stardew-compat.patch` (Texture2D.cs section, after
`SetImageSize`) adds, with the exact 3.8.0.1641 implementation:

```csharp
/// <summary>
/// Copies the texture data and size from another texture (MonoGame 3.8.0.1641 API;
/// absent from MonoGame 3.8.6.1, implemented as in 3.8.0.1641).
/// </summary>
/// <param name="other">The texture to copy from.</param>
public void CopyFromTexture(Texture2D other)
{
    Color[] data = new Color[other.width * other.height];
    other.GetData(data);
    width = other.width;
    height = other.height;
    ActualWidth = other.ActualWidth;
    ActualHeight = other.ActualHeight;
    TexelWidth = other.TexelWidth;
    TexelHeight = other.TexelHeight;
    SetData(data);
}
```

`GetData`/`SetData` are the existing MonoGame 3.8.6.1 Native paths (`MGG.Texture_GetData`/
`MGG.Texture_SetData` P/Invokes already used by Stardew), no new P/Invoke, no `libmgruntime.a`
change. `TexelWidth`/`TexelHeight`/`width`/`height` are accessible inside the `Texture2D` class;
`ActualWidth`/`ActualHeight` are the compat-added properties.

Rebuilt DLL (`bash native/monogame-compat/build.sh`, `MONOGAME_COMPAT_CLEAN_SRC=1`, clean stages):

| | before | after |
| --- | --- | --- |
| `native/monogame-compat/out/MonoGame.Framework.dll` | 768,512 B `daf83eba53483ac80a55eb9b50bdfaba2ad90e925858f60c32a592d22f6ecb9b` | **768,512 B `bd2c83f84f6ea2fa6bf6214c97731acf62c9c157949f6350ceb22afe77942bbf`** |
| MVID | `63cb064a-8fa0-4b3f-812f-7c5025762461` | `b0cc9f39-ee21-4e82-b9f9-ad6e888b9003` |
| `patches/monogame-stardew-compat.patch` | 63,897 B `9b8c679b53ed1c86c935dfc0f68c6c5c41ba10e6e5c69c0996573ea8f5527209` | 64,639 B `90ba8596b991a7a9c4cac39c4335a64a79f9a566b10fd670e0d3d0aa6dc0fb97` |
| build result | 0 errors, 29 unique warnings | 0 errors, 29 unique warnings (same as upstream baseline) |

`verify-refs.sh` now also checks SMAPI by default when `external/Switch-Smapi` is populated
(`SMAPI_DLL` auto-added; or pass `--extra-ref PATH`), so this class of missing member is caught at
compat-build time instead of at runtime.

### Why not the other options

* **SMAPI source patch** (`CoreAssetPropagator.cs` manual GetData/SetData copy in `external/Switch-Smapi`,
  rebuild the no-JIT SMAPI DLL): would work but requires rebuilding and re-verifying the prebuilt
  submodule DLL plus the `use-managed-mod-content-images` GamePatcher rewrite on a new SHA, leaves
  `Texture2D.CopyFromTexture` missing for every mod compiled against desktop MonoGame, and keeps the
  compat DLL inconsistent with its own 3.8.0.1641 goal. Not needed; no SMAPI source or DLL change.
* **ILLink keep/root/generic descriptors, AOT flags/trampolines**: irrelevant — the method was
  already in the trimmed DLL; it failed because of a missing *referenced* member at AOT compile time.
* **GamePatcher IL rewrite of SMAPI**: more moving parts than restoring the API once in the compat
  source, and does not help other callers.

## 4. Verification (evidence)

All scratch under `%TEMP%\opencode\smapi-aot-fix\`; worktree `%TEMP%\opencode\wt-smapi-aot-fix`
(branch `work/smapi-aot-fix`).

### 4.1 Reference resolution (host, `RefCheck`, Mono.Cecil)

```bash
bash native/monogame-compat/verify-refs.sh \
  --extra-ref external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll
```

| target MonoGame DLL | assemblies | result |
| --- | --- | --- |
| old `daf83eba…` (main `out/`) | 4 game DLLs + prebuilt SMAPI | 135 type refs / 559 member refs; **1 missing member**: `Texture2D::CopyFromTexture(Texture2D) -> System.Void` in `StardewModdingAPI.dll` (exit 1) |
| new `bd2c83f8…` (worktree `out/`) | 4 game DLLs + prebuilt SMAPI | 135 type refs / 559 member refs; **missing: 0 types, 0 kind mismatches, 0 members** (exit 0) |

Extra run with new DLL over 8 assemblies (+ patched `aot-inputs/StardewModdingAPI.dll`, `NPCMapLocations.dll`,
`BakedMods.dll`): 194 type refs / 714 member refs, 0 missing. Log: `smapi-aot-fix\verify_refs.log`.

### 4.2 Real `stage_aot.sh` rebuild of the mods set (container `stardewmapi-nx-toolchain:20260219-rel3`)

Fresh workdir `smapi-aot-fix\aotrun\work`, 14 patched game inputs + `MonoGame.Framework.dll` replaced by
the new `bd2c83f8…`, extras = copy of `final-builds\mods\work\build\bake\aot-inputs` (9 files, patched SMAPI
`931,328 B 44d9695e…` etc.), same roots/libraries as the hardware build:

```bash
docker run --rm --platform linux/amd64 \
  -v "<worktree>:/repo:ro" -v "<aotrun>/work:/workdir" -e STARDEWMAPI_NX_WORKDIR=/workdir \
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /repo/scripts/stage_aot.sh \
    --workdir /workdir --clean --no-bcl-patch \
    --extra-assemblies-dir /workdir/build/bake/aot-inputs --extra-library-trim
```

Result: **81/81 modules ok**, ILLink 81 DLLs 0 errors, 0 `Unable to compile method` lines in any
module log. (`--no-bcl-patch` was used for this check only; the 7-method `System.Private.Xml.dll`
delta below is that, not this fix. The regular perf build uses `--bcl-patch`.)

| module | HF build (`aot-manifest.json` in `final-builds\mods\...`) | this run (`smapi-aot-fix\aotrun\...`) | delta |
| --- | --- | --- | --- |
| `StardewModdingAPI.dll` | 12,885 / 12,887 (skipped 2), `Unable to compile method ... PropagateTexture`, .text 4,778,768 B, obj 20,426,072 B, trimmed `7cc9abbf…` | **12,886 / 12,887 (skipped 1), 0 `Unable to compile`**, .text **4,780,872 B**, obj 20,432,720 B, trimmed `7cc9abbf…` (identical) | **+1 compiled** (PropagateTexture), +2,104 B .text, +6,648 B obj |
| `MonoGame.Framework.dll` | 12,280 / 12,358 (skipped 78), .text 4,123,440 B, obj 16,128,136 B, trimmed 764,928 B `44b1800c…` | **12,281 / 12,359** (skipped 78), .text **4,123,904 B**, obj 16,129,448 B, trimmed 764,928 B `263484d4…` (contains `CopyFromTexture`) | +1 method (CopyFromTexture), +464 B .text, +1,312 B obj |
| `Stardew Valley.dll`, `BakedMods.dll`, `NPCMapLocations.dll` | 46,470/46,493, 2,766/2,766, 5,722/5,722 | identical (trimmed SHA-256 unchanged) | 0 |
| `System.Private.Xml.dll` | 14,905 / 14,905 | 14,897 / 14,897 | −8 only because `--no-bcl-patch` was used here |

New module logs: `smapi-aot-fix\aotrun\work\build\aot\logs\StardewModdingAPI.log`:

```text
Mono Ahead of Time compiler - compiling assembly /workdir/build/aot/trimmed/StardewModdingAPI.dll
...
Compiled: 12886/12887
```

Verbose `mono-aot-cross -v` on the same trimmed SMAPI (`smapi-aot-fix\verbose\verbose.log`, 12,886
`converting method` / 12,886 `emitted`):

```text
converting method bool StardewModdingAPI.Metadata.CoreAssetPropagator:PropagateTexture (StardewModdingAPI.IAssetName,System.Collections.Generic.IList`1<StardewModdingAPI.Framework.ContentManagers.IContentManager>,bool)
Method bool StardewModdingAPI.Metadata.CoreAssetPropagator:PropagateTexture (...) emitted at 0x401fdb50 to 0x401fe2fc (code length 1964)
```

The single remaining skip in SMAPI (`12887 - 12886 = 1`) is a silent, non-error skip (no
`Unable to compile method` line; `PropagateTexture` is compiled) — same class of benign skip as
MonoGame's 78 / Stardew's 23; it was 2 before the fix and the only logged failure was `PropagateTexture`.

Expected full-pipeline deltas with `--bcl-patch` (same inputs as the HF perf build): SMAPI
280,280 → **280,282 / 281,079** (skipped 797), `.text` 121,506,944 → **121,509,512 B (+2,568 B)**,
objects +7,960 B; trimmed RomFS `MonoGame.Framework.dll` changes SHA only (same size). This is well
inside the 2.53 MiB CALL26 headroom and the 2.0 MiB-below-256 MiB NRO margin.

Runtime causality is established by the AOT log, not yet by a new hardware run: the hardware error
string is exactly the method `mono-aot-cross` reported it could not compile, that method is now the
one method added to the compiled count, and its body (and `MonoGame.Framework.dll`'s only code
change) is the restored `CopyFromTexture`.

## 5. Gameplay / performance impact of the bug (evidence in the HF log)

* **When it fires:** only when SMAPI propagates core assets — here on returning to the title screen /
  exiting to the main menu (`setGameMode('titleScreenGameMode')`, 19:14:01 and 19:15:26). No such
  errors occur during loading, playing or saving in the 1,722-line log.
* **In-game gameplay/FPS:** not affected directly. The errors fire for ~3 s during the return-to-title
  asset invalidation (398 × exception formatting/file logging). After each burst the game logs
  `Invalidated 405–414 asset names`, reloads the title and the next save load completes normally
  (19:14:56–19:15:11 and 19:15:45–19:16:12, `NPC Map Locations loaded asset ...`), with no further
  error lines.
* **What is lost while broken:** `PropagateTexture` never runs for textures, so (a) in-place texture
  copies into cached `Texture2D`s are skipped — the game falls back to SMAPI's invalidation/reload
  path (`Invalidated 405+ asset names`), and (b) the `changed`-gated texture side effects are skipped:
  farmer sprite reset (`Characters/Farmer/farmer_base*`, `UpdatePlayerSprites`), tool sheet reset
  (`TileSheets/Tools` → `Game1.ResetToolSpriteSheet`), building paint-mask refresh. On the title
  screen `ignoreWorld=true` limits this to cached texture replacement, so reloaded saves were fine.
  If the same method is reached mid-game (a mod invalidating/editing a texture with
  `ignoreWorld=false`), texture edits would not propagate in place and farmer/tool/paint-mask
  updates would be skipped, with one logged error per texture asset. With the fix the method is AOT
  code, so both in-place copies and side effects work.

## 6. Integration / rebuild notes (maintainers)

No SMAPI DLL rebuild, no submodule commit, no GamePatcher change, no new trampolines/stubs.

1. Merge branch `work/smapi-aot-fix` into main (3 files + this doc:
   `native/monogame-compat/patches/monogame-stardew-compat.patch`,
   `native/monogame-compat/verify-refs.sh`, `native/monogame-compat/README.md`,
   `docs/research/smapi-aot-propagatetexture.md`).
2. Rebuild the compat DLL (git-ignored output): `bash native/monogame-compat/build.sh`
   (`MONOGAME_COMPAT_CLEAN_SRC=1` re-stages because the patch hash changed). Expect
   `out/MonoGame.Framework.dll` 768,512 B SHA-256 `bd2c83f8…42bbf`; optional check
   `bash native/monogame-compat/verify-refs.sh` → 0 missing incl. SMAPI.
3. Normal mods rebuild (same sequence as `EVIDENCE-perf.md`; other agents do the heavy builds):
   `stage_patch.sh ... --monogame-dll native/monogame-compat/out/MonoGame.Framework.dll` (the DLL must
   be picked up in `patch/game/managed/MonoGame.Framework.dll`; hash `bd2c83f8…`) → `stage_bake.sh`
   (unchanged) → `stage_aot.sh --bcl-patch --extra-assemblies-dir <bake>/aot-inputs --extra-library-trim`
   → `stage_link.sh` → `stage_nsp.sh` / `stage_package.sh`. Check `aot/logs/StardewModdingAPI.log`
   has no `Unable to compile method` line and `Compiled: 12886/12887`; `aot-manifest.json` totals
   should match the expected delta in §4.2.
4. Hardware verification: load a save, return to title / exit to main menu (twice, as in the
   failing log), then grep `SMAPI-latest.txt` for `An error occurred while propagating` and
   `Attempting to JIT` (expect 0) and `Propagated .* core assets` (texture names such as
   `LooseSprites/Concessions`, `Maps/MenuTiles` should now appear in the propagated set / no error
   block before `Invalidated`). Optionally test an in-game texture invalidation with a mod
   (`ignoreWorld=false`: farmer sprite / tool sheet / paint mask refresh).
5. Vanilla builds also carry the new `MonoGame.Framework.dll` (same compat DLL); no behaviour change
   for the game itself (extra `CopyFromTexture` method is unused unless called).

## 7. Files / scratch index

| Item | Path |
| --- | --- |
| Branch / worktree | `work/smapi-aot-fix` @ `%TEMP%\opencode\wt-smapi-aot-fix` (base main `7fafb22`) |
| Changed in branch | `native/monogame-compat/patches/monogame-stardew-compat.patch`, `native/monogame-compat/verify-refs.sh`, `native/monogame-compat/README.md`, `docs/research/smapi-aot-propagatetexture.md` |
| Hardware evidence (read-only inputs) | `%TEMP%\opencode\perf-hw1\SMAPI-latest.txt`, `%TEMP%\opencode\perf-hw1\launcher-20261221-210840.log` |
| HF build AOT log/manifest (old) | `%TEMP%\opencode\final-builds\mods\work\build\aot\logs\StardewModdingAPI.log`, `...\aot-manifest.json` |
| Fixed run AOT log/manifest (new) | `%TEMP%\opencode\smapi-aot-fix\aotrun\work\build\aot\logs\StardewModdingAPI.log`, `...\aot-manifest.json`, `stage_aot_fix.log` |
| Verbose AOT proof | `%TEMP%\opencode\smapi-aot-fix\verbose\verbose.log` (PropagateTexture `0x401fdb50–0x401fe2fc`, 1,964 B) |
| RefCheck before/after | `%TEMP%\opencode\smapi-aot-fix\verify_refs.log`, `smapi-aot-fix\refcheck\` |
| Compat build log / new DLL | `%TEMP%\opencode\wt-smapi-aot-fix\native\monogame-compat\out\MonoGame.Framework.dll` (`bd2c83f8…`), `%TEMP%\opencode\smapi-aot-fix\build_compat.log` |
