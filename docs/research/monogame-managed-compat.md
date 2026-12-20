# MonoGame 3.8.6.1 → Stardew Valley 1.6.15 (3.8.0.1641) managed compatibility build

**Status (2026-12-20): DONE — the new `native/monogame-compat/out/MonoGame.Framework.dll` (766,976 B, SHA-256 `497b6c59…95e5d4d`) resolves 100 % of Stardew Valley 1.6.15.24356's MonoGame references (0 missing types, 0 class/valuetype mismatches, 0 missing members), the real AOT stage compiles `StardewValley.GameRunner..ctor` and all 24 previously MonoGame-skipped methods (`Stardew Valley.dll` 46,265/46,288, skipped 23 — the non-MonoGame baseline; 0 `Unable to compile method` lines), and a re-link with the existing temp link hooks succeeds with 0 undefined symbols (NRO 225,442,684 B, SHA-256 `541d8914…638e5e`, `.text` 102.37 MiB, ≈25.63 MiB CALL26 headroom).**

No game files were modified or copied into the repository; all scratch outputs live under
`C:\Users\DreadLord\AppData\Local\Temp\opencode\mg-compat\`. Repository changes are confined to the
new directory `native/monogame-compat/` (patch, build script, `.gitignore`, README, `tools/RefCheck`,
`verify-refs.sh`) and this report. `native/mgruntime/` (actively edited by another agent), `src/*`,
`scripts/*`, `.sln` and READMEs were not touched; nothing was committed or pushed. No native
library was rebuilt: `libmgruntime.a`, `libSDL2.a`, `libFAudio.a` are unchanged and the managed
patch adds **no** `[DllImport]` (every addition sits on the existing 172 `mgruntime` entry points).

---

## 1. Problem and inputs

`docs/research/vanilla-nro-bringup.md` §3.2: NeXium 0.1.0 booted the linked vanilla NRO into
`mono_jit_exec`, and `Program.Main` threw
`System.ExecutionEngineException: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()' while running in aot-only mode`.
`mono-aot-cross` had **skipped** `GameRunner..ctor` and 23 other methods (47 skipped vs 23 in the
unpatched spike) with `Unable to compile method '…' due to: 'Method not found: …'` because the
mgruntime-built `MonoGame.Framework.dll` is MonoGame **v3.8.6.1** (AssemblyVersion 3.8.3.1) while
Stardew Valley 1.6.15.24356 was compiled against desktop MonoGame **3.8.0.1641**
(`dd3a5f8fcf6177480fea5fcde4c397b1f69e478e`).

| Input | Bytes | SHA-256 |
| --- | ---: | --- |
| Desktop `MonoGame.Framework.dll` (3.8.0.1641, reference for the API surface) | 2,183,168 | `92e5423a…b7494de` |
| Previous mgruntime `MonoGame.Framework.dll` (3.8.6.1 Native, baseline) | 762,368 | `0883d1a2…9f62b95` |
| `Stardew Valley.dll` (desktop 1.6.15.24356, reference + AOT input) | 6,268,416 | `7f1e5b8e…26deaee` |
| Patched `Stardew Valley.dll` used for AOT (from `vanilla-e2e\work` GamePatcher output) | 5,390,848 | `98340d0f…22335a6e` |
| MonoGame v3.8.6.1 source tarball (`MonoGame/MonoGame` tag) | — | `dac6605f…1547c925` |
| Toolchain image | `stardewmapi-nx-toolchain:20260219-rel3` | — |
| Host | Windows, .NET SDK 11.0.101, Git Bash, Docker | — |

The 3.8.0.1641 implementation was read by decompiling the desktop DLL with `ilspycmd 11.2.0.10050`
into `mg-compat\decomp\` (scratch), and the exact Stardew call sites by decompiling the relevant
game types (`FrameworkExtensions`, `AudioCueModificationManager`, `AudioEngineWrapper`,
`AudioCategoryWrapper`, `SoundBankWrapper`, `DummySoundBank`, `CueWrapper`, `GameRunner`, `Options`,
`TitleMenu`, `Game1`) into `mg-compat\stardew-decomp\`.

---

## 2. Missing API inventory (full Cecil check, not just the AOT log)

The old AOT log (`vanilla-e2e\work\build\aot\logs\Stardew_Valley.log`) had 19
`Unable to compile method` lines and 18 `Could not load signature` lines. Because AOT stops at the
first failing member of a method, a full metadata resolution was needed: new
`native/monogame-compat/tools/RefCheck` (Mono.Cecil 0.11.6) resolves every `MonoGame.Framework`
type/member reference of `Stardew Valley.dll`, `StardewValley.GameData.dll`, `xTile.dll`,
`BmFont.dll` against a candidate `MonoGame.Framework.dll`, including a class-vs-valuetype check on
every type usage in signatures/base types/interfaces/locals/IL operands.

Baseline result against the mgruntime 3.8.6.1 DLL (`refcheck-baseline.txt`):

```text
RefCheck target: MonoGame.Framework 3.8.3.1 (MonoGame.Framework.dll)  MVID e392eb40-a01f-4dd6-924d-b1f006f64eaf
== Stardew Valley.dll
   distinct MonoGame type refs resolved/used:    72
   distinct MonoGame member refs resolved/used:  410
   missing types:   2
     MISSING TYPE   Microsoft.Xna.Framework.Audio.CueDefinition (not found in target)
     MISSING TYPE   Microsoft.Xna.Framework.Audio.OggStreamSoundEffect (not found in target)
   type kind mismatches (class vs valuetype): 1
     KIND MISMATCH  Microsoft.Xna.Framework.Audio.AudioCategory: referenced as class, target is valuetype
   missing members: 24
RefCheck result: ... across 4 assemblies; missing: 2 types, 1 kind mismatches, 24 members.
```

The other three assemblies had 0 missing. Sanity check: the desktop 3.8.0.1641 DLL resolves the
same surface with **0 missing types / 0 kind mismatches / 0 missing members** (96 types,
454 members across the 4 assemblies).

### 2.1 Type-level breaks

| Stardew reference | 3.8.6.1 state | Fix |
| --- | --- | --- |
| `Microsoft.Xna.Framework.Audio.AudioCategory` referenced as a **class** (field in `AudioCategoryWrapper`, ctor param, `callvirt SetVolume`) | changed to a **`struct`** in 3.8.6.1 | back to `public class AudioCategory : IEquatable<AudioCategory>` (this was the `Could not load signature of AudioCategoryWrapper:.ctor … Expected reference type but got type kind 17` AOT error; 17 = `ELEMENT_TYPE_VALUETYPE`) |
| `Microsoft.Xna.Framework.Audio.CueDefinition` (Stardew's `ISoundBank`/`SoundBankWrapper`/`DummySoundBank` use it) | removed in 3.8.6.1 | new public `CueDefinition` (`Audio/Xact/CueDefinition.cs`) |
| `Microsoft.Xna.Framework.Audio.OggStreamSoundEffect` (ctor `(string)`) | removed in 3.8.6.1 (was `#if DESKTOPGL` + NVorbis) | new public `OggStreamSoundEffect : SoundEffect` (`Audio/OggStreamSoundEffect.cs`), present for AOT/API; ctor throws `NotSupportedException` (no Vorbis decoder in Native; see §6) |
| `Microsoft.Xna.Framework.Audio.ReverbSettings` (return type of `GetReverbSettings`, indexer used by Stardew) | `internal class` in 3.8.6.1 | made `public class` (3.8.0.1641 was public); members already public |

### 2.2 Member-level breaks (24)

| # | Member referenced by Stardew (`MonoGame.Framework`) | Where implemented in the patched 3.8.6.1 source | Notes |
| ---: | --- | --- | --- |
| 1–2 | `Cue::get_Volume()/set_Volume(float)` | `Audio/Xact/Cue.cs` (`_cueVolume`, `UpdateSoundParameters()`) | 3.8.0.1641 semantics: cue multiplier applied on top of RPC volume |
| 3–4 | `Cue::get_Pitch()/set_Pitch(float)` | `Audio/Xact/Cue.cs` (`_cuePitch`) | added to RPC pitch and `XactSound` pitch |
| 5 | `Cue::get_IsPitchBeingControlledByRPC()` | `Audio/Xact/Cue.cs` | scans `_curSound?.RpcCurves` (or `_sounds[0]`) for `RpcParameter.Pitch`, bounds-checked |
| 6 | `AudioEngine::GetReverbSettings() -> ReverbSettings` | `Audio/Xact/AudioEngine.cs` | returns `_reverbSettings` (may be null) |
| 7 | `AudioEngine::GetCategoryIndex(string) -> int` | `Audio/Xact/AudioEngine.cs` | linear search over `_categories[i].Name`, `-1` if absent (exact 3.8.0.1641 logic) |
| 8 | `GameWindow::GetDisplayIndex() -> int` | `GameWindow.cs` (virtual, default 0) + `Platform/Native/GameWindow.Native.cs` (0) | single Switch `NWindow` display |
| 9 | `GameWindow::GetDisplayBounds(int) -> Rectangle` | same | display 0 → `GraphicsAdapter.DefaultAdapter.CurrentDisplayMode` size; otherwise `Rectangle.Empty` (3.8.0.1641 SDL returns `Rectangle.Empty` for invalid index) |
| 10 | `GameWindow::CenterOnDisplay(int) -> bool` | same | `true` iff index 0 (no-op: the full-screen NWindow cannot be moved); 3.8.0.1641 set `Position` from display bounds |
| 11 | `Game::add_Exiting(EventHandler<EventArgs>)` | `Game.cs` | 3.8.6.1 had changed the event to `EventHandler<ExitingEventArgs>`; event + `OnExiting(object, EventArgs)` restored to 3.8.0.1641 signature, exit loop raises `Exiting(this, EventArgs.Empty)` (no cancel) |
| 12 | `Texture2D::get_ActualWidth() -> int` | `Graphics/Texture2D.cs` | auto-property set in protected ctor + `Platform/Native/Texture2D.Native.cs` wrapping ctor |
| 13 | `Texture2D::get_ActualHeight() -> int` | same | same |
| 14 | `Texture2D::SetImageSize(int,int) -> void` | `Graphics/Texture2D.cs` | 3.8.0.1641 semantics: `ActualWidth=this.width; ActualHeight=this.height; this.width=width; this.height=height;` (`Width`/`Height` = content size); `CommonValidations` bounds now use `ActualWidth/ActualHeight` |
| 15 | `SpriteBatch::TextureTuckAmount` (static `float` field) | `Graphics/SpriteBatch.cs` | **not in the AOT log**: `GameRunner..ctor` sets it to `0.001f`; added field + `_TuckTextureCoordinates` at all 10 sprite/glyph texcoord computations (before flips), matching 3.8.0.1641; no-op when 0 |
| 16 | `SoundEffect::FromStream(Stream, bool) -> SoundEffect` | `Audio/SoundEffect.cs` | **not in the AOT log**: added overload `FromStream(Stream stream, bool vorbis = false)`; `vorbis=false` behaves like `FromStream(Stream)`; `vorbis=true` throws `NotSupportedException` (see §6) |
| 17 | `OggStreamSoundEffect::.ctor(string)` | `Audio/OggStreamSoundEffect.cs` | **not in the AOT log**: present so `AudioCueModificationManager.ApplyCueModification` compiles; throws `NotSupportedException` per above |
| 18 | `SoundBank::Exists(string) -> bool` | `Audio/Xact/SoundBank.cs` | `ArgumentNullException` on null/empty; `_cueDefinitions.ContainsKey(name)` (parsed cues + `AddCue`) |
| 19 | `SoundBank::AddCue(CueDefinition) -> void` | `Audio/Xact/SoundBank.cs` | attaches bank, stores definition, makes it playable via `ApplyCueDefinition` when `SetSound` was called |
| 20 | `SoundBank::GetCueDefinition(string) -> CueDefinition` | `Audio/Xact/SoundBank.cs` | throws `ArgumentException("There's no audio cue with ID '…'.")` if absent (3.8.0.1641 message) |
| 21 | `CueDefinition::.ctor() -> void` | `Audio/Xact/CueDefinition.cs` | empty definition (`name`, `OnModified`, `SetSound`) |
| 22 | `CueDefinition::name : string` | same | public field |
| 23 | `CueDefinition::OnModified : Action` | same | public field (invoked by Stardew after modifying an existing cue) |
| 24 | `CueDefinition::SetSound(SoundEffect[], int, bool, bool) -> void` | same + `Audio/Xact/XactSound.cs` | stores effects/category/loop/reverb; if attached to a bank, replaces the playable cue with a direct `XactSound(SoundEffect[], …)` |

How the `CueDefinition` path plays in 3.8.6.1 (whose internal model is `Dictionary<string, XactSound[]>`
instead of 3.8.0.1641's `Dictionary<string, CueDefinition>`):

* `SoundBank` now keeps `_cueDefinitions` populated for every parsed simple/complex cue and every
  `AddCue`; `Exists`/`GetCueDefinition` use it while `GetCue`/`PlayCue` keep using
  `_sounds`/`_probabilities`.
* `XactSound` gained a direct `SoundEffect[]` construction path used by `CueDefinition`: on `Play` it
  picks one effect, calls `SoundEffect.CreateInstance()`, sets `_isXAct = true`, `IsLooped`, pitch,
  volume, reverb mix, plays it, lazily registers itself in the `AudioCategory`, and disposes it on
  stop/update via `_streaming = true`. `UpdateState`/`UpdateCategoryVolume`/`SetCuePan`/`Pause`/`Resume`/
  `Stop` reuse the existing `_wave` branches unchanged.
* `Cue.UpdateRpcCurves()` was refactored to always compute the RPC values, store them in
  `_rpcVolume/_rpcPitch/_rpcReverbMix/_rpcFilter*`, and call
  `_curSound.UpdateState(engine, _cueVolume * rpcVolume, _cuePitch + rpcPitch, …)` (previously
  `UpdateState` was called only when the cue had RPC curves); `UpdateSoundParameters()` re-applies the
  same state when `Volume`/`Pitch` change. `Play()` receives the combined volume from
  `UpdateRpcCurves()` and `XactSound.Play` picks up the combined pitch through `_cuePitch`.

The desktop 3.8.0.1641 source also has `XactSoundBankSound`, `WaveBank.GetSoundEffect`, etc. Stardew
references none of them (verified by RefCheck: 96 types / 454 members are the complete set).

---

## 3. Patch and build pipeline

### 3.1 `native/monogame-compat/build.sh`

Same host-reexec pattern as `native/mgruntime/build.sh`:

1. Host: checks whether the live `native/mgruntime/patches/monogame-switch.patch` differs from the
   vendored snapshot (prints a NOTE, non-fatal), runs
   `docker run --rm --platform linux/amd64 -v <dir>:/work -w /work stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /work/build.sh`,
   verifies `out/MonoGame.Framework.dll` and prints size + SHA-256.
2. Container: downloads + SHA-256-verifies
   * MonoGame v3.8.6.1 tarball `dac6605f…1547c925`,
   * `StbImageSharp` submodule `0ec6394b…` tarball `24cfef12…`,
   * `StbImageWriteSharp` submodule `c14f96af…` tarball `bbd51c9f…`,
   into `.cache/` (git-ignored; warm cache reused).
3. Copies the pinned tree to `build/src/MonoGame-3.8.6.1`, normalizes `MonoGame.Framework/**/*.cs`
   CRLF→LF (the GitHub tarball mixes endings: `Game.cs`/`SoundEffect.cs` are CRLF, others LF; without
   normalization GNU patch 2.7.6 in the container rejects the hunks with *"different line endings"*),
   applies `patches/mgruntime/monogame-switch.patch` (vendored native snapshot, 5,007 B, SHA-256
   `4a4df192…db862f`, native-only — applied for parity with the `mgruntime` tree) and
   `patches/monogame-stardew-compat.patch` (44,162 B, SHA-256 `0cc868b3…20d9e4`), fails on any
   `.rej`.
4. `dotnet build build/src/MonoGame-3.8.6.1/MonoGame.Framework/MonoGame.Framework.Native.csproj -c Release`
   → `out/MonoGame.Framework.dll` + `out/MonoGame.Framework.dll.sha256`.

Patch source files changed (13 modified + 2 new, all under `MonoGame.Framework/`): `Game.cs`,
`GameWindow.cs`, `Platform/Native/GameWindow.Native.cs`, `Graphics/Texture2D.cs`,
`Platform/Native/Texture2D.Native.cs`, `Graphics/SpriteBatch.cs`, `Audio/SoundEffect.cs`,
`Platform/Native/SoundEffect.Native.cs`, `Audio/OggStreamSoundEffect.cs` (new),
`Audio/Xact/AudioCategory.cs`, `Audio/Xact/ReverbSettings.cs`, `Audio/Xact/AudioEngine.cs`,
`Audio/Xact/Cue.cs`, `Audio/Xact/XactSound.cs`, `Audio/Xact/SoundBank.cs`,
`Audio/Xact/CueDefinition.cs` (new). (`diff --strip-trailing-cr -ruN` stat: +590 / −35 lines,
excluding context. The patch adds no `DllImport`.)

### 3.2 Build result (container, final clean rebuild)

```text
[monogame-compat] dotnet: 11.0.101
[monogame-compat] sha256 ok: all pinned sources
[monogame-compat] patching MonoGame (patches/mgruntime/monogame-switch.patch)
patching file native/monogame/vulkan/MGG_Vulkan.cpp
patching file native/monogame/common/MG_Storage.cpp
patching file native/monogame/sdl/MGP_sdl.cpp
[monogame-compat] patching MonoGame (patches/monogame-stardew-compat.patch)
patching file MonoGame.Framework/Audio/OggStreamSoundEffect.cs
... (16 files, all clean, no rejects)
[monogame-compat] dotnet build MonoGame.Framework.Native.csproj -c Release
[monogame-compat] build ok: 0 errors, 29 unique warnings (upstream baseline: 29)
[monogame-compat] built: out/MonoGame.Framework.dll (766976 bytes)
[monogame-compat] sha256: 497b6c590c80095e09ed6a0af2b947822b5c597761889f5abc09dcee695e5d4d
```

| Output | Bytes | SHA-256 |
| --- | ---: | --- |
| `native/monogame-compat/out/MonoGame.Framework.dll` | 766,976 | `497b6c590c80095e09ed6a0af2b947822b5c597761889f5abc09dcee695e5d4d` |
| `native/monogame-compat/out/MonoGame.Framework.dll.sha256` | 89 | `34bd8b17…935724f` |

* Assembly: `MonoGame.Framework, Version=3.8.3.1, Culture=neutral, PublicKeyToken=null`, MVID
  `ff0324aa-9fb9-4e55-98b0-dcae02c73214`; unprefixed size 762,368 B (baseline) → 766,976 B (+4,608 B).
* Warnings: 29 unique, identical set to the unpatched 3.8.6.1 Native build (all upstream CS1591/
  CS0169/CS0067/CS8500 etc.; 0 new warnings; XML docs added for every new public member).
* Reproducibility: a second `MONOGAME_COMPAT_CLEAN_SRC=1 bash native/monogame-compat/build.sh`
  produced the same SHA-256. A host-direct `dotnet build` of the same tree produced the same size
  but a different hash (PE debug directory embeds the PDB path; e.g. `8c376f24…` for
  `mg-compat\freshstage2`), so reproducibility is tied to the container path `/work/build/src/...`.
* `bash -n` clean for `build.sh` and `verify-refs.sh`; `tools/RefCheck` builds with 0 warnings
  (`TreatWarningsAsErrors`).

---

## 4. Verification

### 4.1 Reference resolution (Cecil)

Command (host):

```bash
bash native/monogame-compat/verify-refs.sh
# -> builds tools/RefCheck into build/refcheck and runs RefCheck.dll against out/MonoGame.Framework.dll
```

Results (`mg-compat\refcheck-*.txt`):

| Target `MonoGame.Framework.dll` | Types (4 asm) | Members | Missing types | Kind mismatches | Missing members | Exit |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| mgruntime 3.8.6.1 baseline (`0883d1a2…`) | 94 | 454 | 2 | 1 | 24 | 1 |
| **compat out (`497b6c59…`)** | **96** | **454** | **0** | **0** | **0** | **0** |
| desktop 3.8.0.1641 (`92e5423a…`, sanity) | 96 | 454 | 0 | 0 | 0 | 0 |

Out DLL signature spot-check via `ilspycmd -il`:
`AudioCategory` = `.class public auto ansi … extends System.Object`,
`ReverbSettings` / `CueDefinition` = public classes, `OggStreamSoundEffect` = public class extending
`SoundEffect`; `RefCheck` resolved `Game::add_Exiting(EventHandler`1<EventArgs>)`,
`GameWindow::GetDisplayIndex()/GetDisplayBounds(int)/CenterOnDisplay(int)`,
`Texture2D::get_ActualWidth/get_ActualHeight/SetImageSize`, `Cue::get/set_Volume/get/set_Pitch/
get_IsPitchBeingControlledByRPC`, `CueDefinition`, `SoundBank::AddCue/Exists/GetCueDefinition`,
`AudioEngine::GetReverbSettings/GetCategoryIndex`, `SpriteBatch::TextureTuckAmount`,
`SoundEffect::FromStream(Stream,bool)` and `OggStreamSoundEffect::.ctor(string)` with exact
signatures.

### 4.2 AOT stage before / after (real `scripts/stage_aot.sh`)

Workdir `mg-compat\aot-work\` = copy of `vanilla-e2e\work\build\patch\game\managed` (243 DLLs,
patched `Stardew Valley.dll` `98340d0f…`) with only `MonoGame.Framework.dll` replaced by
`native/monogame-compat/out/MonoGame.Framework.dll` (`497b6c59…`). Command:

```powershell
docker run --rm --platform linux/amd64 `
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/mg-compat/aot-work:/workdir" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir `
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir
```

Exit 0, wall 128.7 s (`stage_aot_compat.log`); ILLink: 71 DLLs, 13,317 ms, 164 warnings, 0 errors
(same warning set/distribution as baseline), selected roots 14/243. RomFS validation: 71/71
SHA-256 + MVID matched.

| Assembly | Baseline compiled/total (skipped) | Compat compiled/total (skipped) | Baseline `.text` | Compat `.text` |
| --- | --- | --- | ---: | ---: |
| `Stardew Valley.dll` | 46,241 / 46,288 (**47**) | **46,265 / 46,288 (23)** | 24,943,848 B | 24,997,776 B |
| `MonoGame.Framework.dll` | 12,203 / 12,281 (78) | 12,237 / 12,315 (78) | 4,106,160 B | 4,115,368 B |
| `StardewValley.GameData.dll` | 3,958 / 3,958 (0) | 3,958 / 3,958 (0) | 1,440,872 B | 1,440,872 B |
| `xTile.dll` | 3,432 / 3,432 (0) | 3,432 / 3,432 (0) | 1,349,144 B | 1,349,144 B |
| **Totals (71 modules)** | **231,775 / 232,595 (820)** | **231,833 / 232,629 (796)** | **96,534,144 B** | **96,597,280 B** |

* Objects: 356,291,160 B → 356,445,776 B (+154,616 B); trimmed DLL bytes 15,471,104 → 15,475,712;
  AOT time 103,338 → 93,656 ms.
* `Stardew Valley.dll` skipped count dropped by exactly **24** (47 → 23): the 23 remaining are the
  pre-existing non-MonoGame baseline skips (the unpatched 3.8.0.1641 spike also had 23); the 24 extra
  skips from the run were all MonoGame API mismatches.
* `mg-compat\aot-work\build\aot\logs\Stardew_Valley.log`: `Compiled: 46265/46288`, **0** lines
  containing `Unable to compile method`, `Could not load signature` or `Could not resolve` (baseline:
  19 + 18 lines).
* AArch64 symbols in `aot-work\build\aot\obj\Stardew_Valley.o` (`aarch64-none-elf-nm`): `0x389d80 t
  StardewValley_GameRunner__ctor` (real code symbol, not only a PLT stub) and real code for every
  previously skipped method: `GameRunner___ctorb__11_1_object_System_EventArgs` (`0x38cf40`),
  `Game1_InitializeSounds`, `Game1__update`, `Options_setWindowedOption`, `TitleMenu_update`,
  `CueWrapper_get_Volume/set_Volume/get_Pitch/set_Pitch/get_IsPitchBeingControlledByRPC`,
  `SoundBankWrapper_Exists/GetCueDefinition/AddCue`, `AudioEngineWrapper_GetCategoryIndex`,
  `AudioCueModificationManager_ApplyCueModification_string` (`0xe967c0`), `DummySoundBank_GetCue`,
  `FrameworkExtensions_GetElementCount/GetActualWidth/GetActualHeight/SetContentSize`,
  `AudioCategoryWrapper__ctor`.

### 4.3 Optional: re-link with the existing temp link hooks

The new AOT workdir was linked with the unmodified `vanilla-e2e\repo-snapshot` scripts and the same
temp hooks as the previous run (`/workdir/build/link-extra/aot-method-tables.specs` + `link_stubs.c`,
`/workdir/build/patch/native-stubs/pinvoke_stubs.c`, `/inputs/turbo/stubs/switch_elf_stubs.c`,
`/inputs` from `vanilla-e2e\inputs`, `--version 0.1.0-vanilla-e2e-compat`). Exit 0, 78.8 s
(`stage_link_compat.log`).

| Artifact | Baseline | Compat |
| --- | --- | --- |
| `StardewMAPI-nx.nro` | 225,352,060 B, `6f5313e4…f861e11` | **225,442,684 B, `541d8914ff8589c358d848428404cda2fb72854bf748e2082448e66e5d638e5e`** |
| `StardewMAPI-nx.elf` | 360,078,576 B | 360,190,528 B, `631743d5…8f939c2` |
| ELF size (text/data/bss/dec) | 177,316,775 / 634,616 / 2,675,000 / 180,626,391 | 177,405,191 / 634,616 / 2,676,280 / 180,716,087 |
| `.text` | 107,266,992 B (102.30 MiB) | **107,345,456 B** (`0x665b630`, 102.37 MiB) |
| `.mono_aot_method_tables` | 1,002,484 B | 1,002,612 B (`0xf4c74`) |
| `.rodata` | 67,731,616 B | 67,755,776 B (`0x409df00`) |
| `nm -u` undefined symbols | 0 | **0** |
| `build.log` warnings/errors | 0 | **0** |
| AOT module symbols | 71 | 71 |

CALL26 headroom: 128 MiB (134,217,728 B) − 107,345,456 B = **26,872,272 B ≈ 25.63 MiB** (baseline
25.70 MiB; the compat managed additions cost 78,464 B of `.text`). Because `nm -u` is 0, every
P/Invoke in the newly compiled methods resolved against the existing `libmgruntime.a`/stubs —
consistent with the patch adding no `DllImport`.

### 4.4 Optional: NeXium 0.1.0 boot of the re-linked NRO

Using `vanilla-e2e\boot_nexium.ps1 -Nro <compat NRO> -DataRoot mg-compat\nexium-data -WaitSeconds 45
-Tag compat1` (isolated data root, migrated `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` deleted):
the emulator reached SDL/Vulkan device initialization on NVK (`Found 15 Vulkan instance extensions`,
`- VK_NN_vi_surface`, `Selected GPU: NVIDIA Tegra X1 (GM20B)`, `[nvk] ZCULL …`), i.e. `GameRunner..ctor`
returned and `Game.Run()`/graphics device creation ran (the previous NRO failed at
`GameRunner..ctor` before any graphics init). It then terminated through the known masked-exception
path: `StardewValley.Program.handleException` → `Program.WriteLog` → `GetLocalAppDataFolder` →
`Environment.GetFolderPath` Debug.Fail (`Unable to get home directory: System.IO.IOException: error`,
the Debug mono-nx CoreLib `src/native` HOME issue owned by another agent). The emulator log contains
**0** `ExecutionEngineException` lines; process exited via `svcExitProcess` after 5,241,000,000 cycles
/ 2,660 SVCs (`nexium-compat1.log` 197,634 B, `launcher-compat1.log` 4,096 B; scratch
`mg-compat\nexium-data\logs\nexium-20261220-032149.log`). The original exception behind
`handleException` stays hidden until the HOME fix lands.

---

## 5. Remaining gaps and notes

1. **`OggStreamSoundEffect` / Vorbis**: the type and `SoundEffect.FromStream(Stream, bool)` exist
   with 3.8.0.1641 signatures so every Stardew method compiles, but the ctor / `vorbis: true` throw
   `NotSupportedException` (MonoGame 3.8.6.1 Native has no Vorbis decoder; `OggStreamSoundEffect`
   was `#if DESKTOPGL` + NVorbis in 3.8.0.1641). This only affects modded `Data/AudioChanges` entries
   with `.ogg` file paths or `StreamedVorbis = true`; vanilla `Content` has no `.ogg`/`.wav` files
   (XACT `.xwb/.xsb/.xgs` only, and `Data/AudioChanges.xnb` is 334 B compressed / 944 B payload).
   Stardew catches per-file load exceptions and logs an error. Implementing it would need a native
   OGG decode path (e.g. `minivorbis.h` as in `MGM.cpp`) + a `libmgruntime.a` rebuild.
2. **`Game.Exiting` cancellation**: restored to `EventHandler<EventArgs>` (3.8.0.1641) and the
   3.8.6.1 `ExitingEventArgs.Cancel` path was removed; `ExitingEventArgs` remains in the assembly.
3. **`AudioCategory` is a class again** (3.8.0.1641); 3.8.6.1-specific consumers compiled against a
   struct would break, irrelevant for Stardew 1.6.15. `ReverbSettings` public matches 3.8.0.1641.
4. **`GameWindow` display API** models one display (index 0). `GetDisplayBounds(0)` returns the
   current adapter display mode (1280×720 / 1920×1080 depending on docked state at init) or the
   window client size; `CenterOnDisplay` is a no-op returning `index == 0`.
5. **`SpriteBatch.TextureTuckAmount`** applies the same 0.001-texel tuck as 3.8.0.1641 at all ten
   texcoord sites; expect negligible visual change on Vulkan, but parity is restored.
6. **23 remaining AOT skips in `Stardew Valley.dll`** are the pre-existing non-MonoGame baseline
   skips (same 23 as the unpatched 3.8.0.1641 spike); none is a MonoGame signature failure.
7. **Other blockers from earlier research are unchanged**:
   * `src/native` HOME/`Environment.GetFolderPath` Debug.Fail (masks the first real exception in
     `Program.handleException`) — next boot step after this fix;
   * Content root (`romfs:/Content` absent in the RomFS; staged `Content/` must be redirected or
     packaged, see `vanilla-nro-bringup.md` §4.3);
   * XNB reader type-creator activation (all 3,550 PC XNBs use 3.8.0.1641-qualified reader strings)
     and the `Effects/ShadowRemoveMG3.8.0.xnb` MGFX v9/OpenGL rebuild (`xnb-effects-audit.md`);
   * dynamic `XmlSerializer` generation, `Netcode.NetRefTypes`, `Expression.Compile` remnants;
   * temp-only link workarounds (method-table linker script/specs + 105 BCL-native stubs) still live
     only in `vanilla-e2e\work\build\link-extra\`, not in `scripts/`/`src/native`;
   * `Newtonsoft.Json.dll` absent in 1.6.15 (optional companion).
8. **AOT/link `MonoGame.Framework.dll` trimmed counts** rose (12,281 → 12,315 total, 12,203 → 12,237
   compiled) because ILLink keeps the methods that are now reachable through resolved Stardew
   references (Cue/AudioEngine/SoundEffect/Texture2D/GameWindow/etc.); skipped in MonoGame stays 78
   (same baseline set).

---

## 6. How to use it / next step

```bash
bash scripts/stage_patch.sh --workdir <work> ... \
  --monogame-dll "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx/native/monogame-compat/out/MonoGame.Framework.dll"
```

(`stage_patch.sh` records it as `monogame.mode = "replaced"` and generates the same
`mgruntime`-real-library native-stub policy because the file imports from `mgruntime`; 172 real
`mgruntime` entry points remain.) Then the normal `stage_aot.sh` → `stage_link.sh` → NeXium boot.
`libmgruntime.a`/`libSDL2.a`/`libFAudio.a` from `native/mgruntime` need no changes. After the
`src/native` HOME fix, re-run prepare → patch (with this DLL) → AOT → link → boot to expose the next
failure (expected around Content root/XNB loading per `vanilla-nro-bringup.md` §4.3 and
`xnb-effects-audit.md`).

---

## 7. Evidence trail

| Item | Path |
| --- | --- |
| Compatibility patch | `native/monogame-compat/patches/monogame-stardew-compat.patch` (44,162 B, SHA-256 `0cc868b3b4ae22eee22edd1f84dce42a54aa4287a1b5dada7702bf865520d9e4`) |
| Vendored mgruntime native patch | `native/monogame-compat/patches/mgruntime/monogame-switch.patch` (5,007 B, SHA-256 `4a4df192700b552a47c997a8187de98566e5c85989eebae076e564b800db862f`, snapshot 2026-12-20) |
| Build script / verify script / RefCheck | `native/monogame-compat/{build.sh,verify-refs.sh,tools/RefCheck/{RefCheck.csproj,Program.cs}}` |
| Built DLL + SHA | `native/monogame-compat/out/MonoGame.Framework.dll` (766,976 B, `497b6c590c80095e09ed6a0af2b947822b5c597761889f5abc09dcee695e5d4d`), `.sha256` |
| Docker build logs | `mg-compat\docker-build.log`, `mg-compat\docker-build2.log` (clean rebuild) |
| RefCheck outputs | `mg-compat\refcheck-baseline.txt`, `mg-compat\refcheck-compat.txt`, `mg-compat\refcheck-desktop-380.txt`, `mg-compat\verify-refs-out.txt` |
| 3.8.0.1641 decompile / Stardew decompile | `mg-compat\decomp\`, `mg-compat\stardew-decomp\` (scratch; no game files in repo) |
| AOT workdir + log + manifest | `mg-compat\aot-work\build\aot\` (`aot-manifest.json`, `logs\Stardew_Valley.log` 0 failures), `mg-compat\stage_aot_compat.log` |
| Link workdir + logs | `mg-compat\aot-work\build\link\{StardewMAPI-nx.nro,StardewMAPI-nx.elf,link-manifest.json,build.log}`, `mg-compat\stage_link_compat.log`, `mg-compat\aot-work\check_link.sh` |
| NeXium boot logs | `mg-compat\nexium-data\logs\nexium-20261220-032149.log`, `mg-compat\nexium-compat1.log`, `mg-compat\launcher-compat1.log`, `mg-compat\boot-compat1.out.txt` |
| Scratch working tree | `mg-compat\work\MonoGame-3.8.6.1\` (edited), `mg-compat\src\` (pristine), `mg-compat\freshstage2\` (patch-apply + build test), `mg-compat\patchbase\` |
