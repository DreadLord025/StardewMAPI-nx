# `native/monogame-compat` — Stardew Valley 1.6.15-compatible `MonoGame.Framework.dll`

**Status: DONE (2026-12-20; SMAPI `Texture2D.CopyFromTexture` added 2026-12-21).** Builds a managed
`MonoGame.Framework.dll` from pinned MonoGame **v3.8.6.1** sources with the 3.8.0.1641 API surface
that Stardew Valley 1.6.15.24356 (and SMAPI 4.5.2 / baked mods) was compiled against.
`Stardew Valley.dll` resolves **100 %** of its MonoGame references (96 types / 454 members, 0
missing, 0 class-vs-valuetype mismatches), `mono-aot-cross` compiles **46,265 / 46,288** Stardew
methods (was 46,241 / 46,288; skipped 47 → 23) with **0** MonoGame-related skips and
`StardewValley.GameRunner..ctor` compiled, and a re-link with the same temp link hooks succeeds
with **0 undefined symbols**. The prebuilt `StardewModdingAPI.dll` (39 types / 105 members) also
resolved only `Texture2D.CopyFromTexture(Texture2D)` as missing; that method is now restored
(`docs/research/smapi-aot-propagatetexture.md`), so SMAPI's `CoreAssetPropagator.PropagateTexture`
is AOT-compiled instead of being skipped and throwing `ExecutionEngineException` at runtime.

Full report: [`docs/research/monogame-managed-compat.md`](../../docs/research/monogame-managed-compat.md).

The compatibility and performance patches add no extra `libmgruntime.a` symbols beyond the one
added by `patches/monogame-vorbis-audio.patch`: `MGA_Buffer_InitializeVorbis`, implemented in
`native/mgruntime/patches/monogame-vorbis-and-depth-clear.patch` (the already-linked `minivorbis`
decoder). Rebuild `native/mgruntime` so `libmgruntime.a` exports it; all other added APIs sit on the
existing `mgruntime` P/Invoke entry points.

---

## Contents

| Path | Purpose |
| --- | --- |
| `build.sh` | Host re-exec in `stardewmapi-nx-toolchain:20260219-rel3`; downloads + SHA-256-verifies MonoGame v3.8.6.1 and the two StbSharp submodule sources, stages into `build/src/`, applies the patches, runs `dotnet build MonoGame.Framework.Native.csproj -c Release` → `out/MonoGame.Framework.dll` + `.sha256`. |
| `patches/monogame-stardew-compat.patch` | **The compatibility patch** (64,639 B, SHA-256 `90ba8596…fb97` after the `CopyFromTexture` addition; 63,897 B `9b8c679b…7209` before it): 13 modified + 2 new files under `MonoGame.Framework/`. |
| `patches/monogame-stardew-hotpath.patch` | **CPU hot-path optimizations** (`docs/research/fps-hotpaths.md`; 6,471 B; applied after the compat patch): (1) `Graphics/SpriteBatcher.cs` + `Platform/Native/GraphicsDevice.Native.cs`: SpriteBatch flushes call a new internal `GraphicsDevice.DrawSpriteBatch(VertexPositionColorTexture[], int)` that binds one shared static 16-bit quad index buffer (built + uploaded once per device) instead of re-uploading the identical `SpriteBatcher._index` array through the dynamic index buffer on every texture flush; (2) `Graphics/Effect/SpriteEffect.cs`: `OnApply()` only calls `EffectParameter.SetValue` when the transform matrix actually changed, so unchanged SpriteBatch Begin/End pairs no longer re-mark the constant buffer dirty. No public API change. |
| `patches/monogame-asset-load.patch` | **Asset-load prefetch & payload cache** (`docs/research/asset-load-perf.md`; 44.8 KB; applied after the hotpath patch): new `Content/XnbPrefetch.cs` (background XNB decompression worker + bounded decompressed-payload cache + read-only Tbin tilesheet header scan, env switches `STARDEWMAPI_XNB_PREFETCH` / `STARDEWMAPI_XNB_CACHE_MB` / `STARDEWMAPI_XNB_PREFETCH_LOG`) and a hook in `Content/ContentManager.cs::GetContentReaderFromXnb` that reuses a ready/cached payload instead of creating an `LzxDecoderStream`/`Lz4DecoderStream`. Driven by `LoadPrefetch.Start()` in the regenerated `ContentReaders.dll`; no GamePatcher pass, no new `[DllImport]`, no public API break. |
| `patches/monogame-stardew-hotpath2.patch` | **CPU hot-path optimizations, phase 2** (`docs/research/fps-hotpaths-phase2.md`; 3,804 B, SHA-256 `7f24fd5a8d2ff141aefd8b549bcee232d601407d74cdfe56d2cc92e06d67ca86`; applied after `hotpath`): `Platform/Native/VertexBuffer.Native.cs` + `Platform/Native/IndexBuffer.Native.cs`: `PlatformSetData<T>(…, T[] data, …)` pins the caller array with a `fixed` pointer instead of `GCHandle.Alloc`/`AddrOfPinnedObject`/`Free` on every dynamic buffer upload (one pin-handle allocation + free removed per `SpriteBatch` vertex flush; the same bytes/offset/discard flag reach `MGG.Buffer_SetData`). No public API change. |
| `patches/monogame-stardew-hotpath3.patch` | **Draw hot-path optimizations, phase 3** (`docs/research/fps3-draw.md`; 20,606 B, SHA-256 `4db9475cd4f28cf3c87e22b2b2c480604822691ff70429e648f8cc782e63d4d0`; applied last, after `hotpath2`/`asset-load`/`audio-lazy`/`content-eviction`/`catchup`): (1) `Graphics/SpriteBatcher.cs` + `SpriteBatchItem.cs`: in-place introspective sort of the batch items comparing the float `SortKey` directly (quicksort with median-of-three, insertion sort <= 16, heapsort fallback at 2*log2(n)) instead of `Array.Sort<T>` -> `Comparer<T>.Default` -> `CompareTo` -> `float.CompareTo`; `STARDEWMAPI_MG_FASTSORT=0|off|false` restores the upstream `Array.Sort`. (2) `Platform/Native/GraphicsDevice.Native.cs` + `Platform/Native/VertexBuffer.Native.cs`: `DrawSpriteBatch` streams through a dedicated `_spriteVertexBuffer` with an unvalidated `fixed`-pointer upload (`SetSpriteBatchData`, 24-byte `VertexPositionColorTexture` stride) instead of hashing the declaration + probing `_userVertexBuffers` and going through generic `SetData` validation on every flush. (3) `Graphics/Shader/ConstantBuffer.cs` + `ConstantBufferCollection.cs`: `SetConstantBuffers` skips the native `SetConstantBuffer` P/Invoke when the same clean constant buffer is already bound for the stage (the engine uploads/binds it again for every `SpriteBatch` flush even when the SpriteEffect matrix did not change). (4) `Graphics/Effect/EffectPass.cs`: sampler parameters resolved once per pass instead of an `EffectParameters[name]` dictionary lookup on every `Apply`. (5) `Graphics/Effect/SpriteEffect.cs`: the `TransformMatrix * projection` multiply is cached until `TransformMatrix` or the viewport changes. No public API change; host-built DLL 796,160 B, SHA-256 `7bce64922d8b8b821bc962681af89bae620f2801a4c88a232ec4d4d495ee52f6` (see `docs/research/fps3-draw.md` §5). |
| `tests/SortCheck/` | Host self-check for the hotpath3 `SpriteBatcher.SortBatchItems` sort: `dotnet run --project native/monogame-compat/tests/SortCheck -c Release -- <path to MonoGame.Framework.dll>` loads the built DLL by reflection and verifies 108 sort cases (sizes 0..4096; random/duplicates/all-equal/sorted/reversed/two-values) + `SpriteBatchItem.CompareTo`, printing `SortCheck PASS`. |
| `patches/monogame-vorbis-audio.patch` | **Ogg Vorbis audio + depth/stencil defaults** (applied after `monogame-asset-load.patch`): adds `MGA_Buffer_InitializeVorbis` P/Invoke (`Audio.Interop.cs`) and `PlatformInitializeVorbis` (`SoundEffect.Native.cs`); `SoundEffect.FromStream(Stream, bool vorbis)` now decodes Ogg Vorbis via the mgruntime `minivorbis` decoder (also routes `OggS` streams on the 1-arg `FromStream`/`FromFile` paths) and `OggStreamSoundEffect(string)` validates the file and decodes lazily on first playback; `GraphicsDeviceManager` defaults to `Depth24Stencil8` and skips a device reset when only the depth/stencil format changes between non-None formats (both map to the swapchain D24S8 attachment). Requires the rebuilt `native/mgruntime` `libmgruntime.a` (`monogame-vorbis-and-depth-clear.patch`). |
| `patches/monogame-stardew-catchup.patch` | **Bounded fixed-step catch-up** (`docs/research/fps2-update-lod.md`; 5,057 B, SHA-256 `e3320e71…3a89`; applied after `monogame-content-eviction.patch`): `Game.cs::Tick` fixed-step loop stops catch-up `DoUpdate` steps once the time spent in this Tick reaches a DoUpdate budget (default 8 ms, `STARDEWMAPI_MG_CATCHUP_BUDGET_MS`) or a hard step cap (default 32, `STARDEWMAPI_MG_CATCHUP_MAX`), then drops the leftover whole-step backlog to `< TargetElapsedTime` so an expensive gameplay Update cannot force 3–4 Updates per Draw (render FPS 12–19 → ~50–60); cheap loading Updates still catch up. `STARDEWMAPI_MG_CATCHUP=0` disables (upstream behaviour). No public API change. |
| `patches/monogame-content-eviction.patch` | **Content-cache eviction support** (`docs/research/memory-content-cache.md`; 15,215 B, SHA-256 `9ee044c8…9354`; applied after `monogame-audio-lazy.patch`): new `Content/ContentEviction.cs` (main-thread disposal queue `EnqueueFinalized`/`Pump` for textures finalized by the GC: `Platform/Native/Texture.Native.cs` `Dispose(false)` now queues the texture instead of calling `MGG_Texture_Destroy` on the GC finalizer thread, which would touch the render thread's non-thread-safe deferred-destroy queue; explicit `Dispose()` is unchanged) and new `Content/ContentManager.Eviction.cs` (partial `ContentManager`: `LoadedAssetCount`, `SelectIdleAssets(Type, ICollection<string>, IList<string>, int, out int)` for idle/FIFO candidate selection, `EvictUnreferencedAssets(IList<string>, Type)` that removes candidates from `loadedAssets`/`disposableAssets`, runs one blocking GC and restores every entry still referenced outside the cache (weak-reference test); unreferenced entries stay removed and reload through the normal load pipeline). No public API break; callers: `StardewMAPI.Nx.ModContent.ContentCacheTuning` (GamePatcher `content-cache` pass). |
| `effects/` | Reconstructed `ShadowRemove.fx` (pixel-shader-only; semantics of the PC `ShadowRemoveMG3.8.0.xnb`), `wrap-effect-xnb.py` and the committed Vulkan overlay `effects/overlay/Effects/ShadowRemoveMG3.8.0.xnb` (1,416 B XNB, MGFX v11 profile 80, `loadableByDesktopVk3861=True`). Regenerate with `bash scripts/build_effect_overlay.sh` (needs `dotnet-mgfxc 3.8.6.1`). `stage_nsp.sh` / `stage_package.sh` merge `effects/overlay` automatically before `--user-content` and refresh `ContentHashes.json` MD5s. |
| `patches/monogame-runtime-fixes.patch` | **Managed-runtime audit fixes** (applied last, after `hotpath3`): thread-safe `ContentEviction`/`ContentManager` eviction locks + restored `disposableAssets` ownership, localized tilesheet protection, `Game.Tick` always pumps finalized texture/audio handles (independent of the GamePatcher hook) and sleeps in the fixed-step wait loop on Native, `SpriteEffect` matrix cache fix, `Texture2D.CopyFromTexture`/`GetColorData` use `ActualWidth/ActualHeight`, `ReadOnlyAssetStream.Read` offset/bounds validation, `DynamicSoundEffectInstance.SubmitBuffer` offset validation, `XnbPrefetch`/`Lz4BlockDecoder` bounds/race/stale-stamp/budget fixes, audio lazy-load UAF guards (weak instance registry + rebind on play, serialized eviction, accurate Vorbis PCM budget, finalizer deferred release for `SoundEffect`/`SoundEffectInstance`/`DynamicSoundEffectInstance`/`Song`/`OcclusionQuery`, `WaveBank` stream/`using`/lock fixes). |
| `patches/mgruntime/monogame-switch.patch` | Vendored snapshot (5,007 B, SHA-256 `4a4df192…db862f`, 2026-12-20) of `native/mgruntime/patches/monogame-switch.patch` (MonoGame Ms-PL, native Switch fixes). Applied for parity with the `mgruntime` staged tree; it touches only `native/monogame/**` and does **not** affect the managed DLL. **Sync note:** `build.sh` prints a NOTE on the host when the live `native/mgruntime/patches/monogame-switch.patch` differs from this snapshot. The SDL2 patches (`sdl2-vulkan.patch`, `sdl2-audio.patch`) apply to the SDL2 tree and are not needed by this managed-only build. |
| `verify-refs.sh` | Host-only verification: builds `tools/RefCheck` and resolves all MonoGame references of `Stardew Valley.dll`, `StardewValley.GameData.dll`, `xTile.dll`, `BmFont.dll` (plus the prebuilt SMAPI DLL when `external/Switch-Smapi` is populated, or `--extra-ref PATH`...) against `out/MonoGame.Framework.dll` (or `--dll PATH`). |
| `tools/RefCheck/` | Small Mono.Cecil 0.11.6 console tool (net11.0) that performs the reference resolution + class/valuetype kind check. |
| `.gitignore` | Ignores `.cache/`, `build/`, `out/`, `tools/RefCheck/{bin,obj}/`. |

## Build

```bash
bash native/monogame-compat/build.sh
```

* Output: `native/monogame-compat/out/MonoGame.Framework.dll` —
  **794,112 B**, SHA-256 **`4a26e47e7505373840e7db69df6282d05e13b49c22963289ee6c374aa6c1ae79`**
  (all patches incl. `monogame-content-eviction.patch` + `monogame-stardew-catchup.patch`; container build 2026-12-26, 0 errors, 31 unique warnings; before catch-up: 793,088 B `d2e4d1449ee3195f9480e4d82c55290b9630865dd1f3198edd63aaf850149bde`; before content-eviction: 786,944 B `31a013d1a76759bcfcf939eb71239d8e3eb58c8dd7e8438aad05e34c2eae041b`),
  (compat + `monogame-stardew-hotpath.patch` + `monogame-stardew-hotpath2.patch`; with `hotpath` only:
  769,024 B `ce915a768538da61ee300b327ee73a5e0206cb8a438b1a94bd7ea2ba9b70fe2c`; compat + `CopyFromTexture`
  only: 768,512 B `bd2c83f84f6ea2fa6bf6214c97731acf62c9c157949f6350ceb22afe77942bbf`),
  assembly `MonoGame.Framework, Version=3.8.3.1` (MonoGame tag 3.8.6.1), MVID `cc24bad2-2b43-402f-b0ce-b307a045a26c`.
* Build result: **0 errors, 31 unique warnings** — upstream baseline 29 (documentation-only) plus 2 CS8500 on
  the new `fixed (void* … = data)` lines of `hotpath2` (the same warning the pre-existing `Span<T>` overload in
  `VertexBuffer.PlatformSetData` already emits); no other new warnings from the patches.
* Pinned inputs (SHA-256 verified): MonoGame v3.8.6.1 `dac6605f…7c925`, StbImageSharp
  `0ec6394b…` `24cfef12…`, StbImageWriteSharp `c14f96af…` `bbd51c9f…`.
* Reproducibility: `MONOGAME_COMPAT_CLEAN_SRC=1 bash native/monogame-compat/build.sh` twice in the
  container produced the identical SHA-256 above (clean rebuild ≈ 20 s with warm `.cache/dl`). The
  hash is path-dependent (PE debug directory stores the PDB path), so a host-direct build of the
  same sources has the same size but a different SHA-256.
* Note: the GitHub v3.8.6.1 tarball mixes CRLF and LF files, so `build.sh` normalizes staged
  `MonoGame.Framework/**/*.cs` to LF before applying patches; this is what lets the LF unified diff
  apply cleanly with both Debian GNU patch 2.7.6 (container) and MSYS2 patch 2.8.1 (host).

## Verification

```bash
bash native/monogame-compat/verify-refs.sh
# 96 MonoGame type refs and 454 MonoGame member refs across 4 assemblies (+ the prebuilt
# StardewModdingAPI.dll when external/Switch-Smapi is populated: 135 type refs / 559 member
# refs across 5 assemblies);
# missing: 0 types, 0 kind mismatches, 0 members.   (exit 0)
```

* SMAPI (2026-12-21, `docs/research/smapi-aot-propagatetexture.md`): the prebuilt
  `StardewModdingAPI.dll` has 39 MonoGame type refs / 105 member refs; against `daf83eba…` its only
  missing member was `Microsoft.Xna.Framework.Graphics.Texture2D::CopyFromTexture(Texture2D)`
  (`mono-aot-cross` then skipped `CoreAssetPropagator.PropagateTexture` with `Unable to compile
  method ... Method not found: Texture2D.CopyFromTexture`). With the restored method:
  `verify-refs.sh --extra-ref <SMAPI dll>` reports 0 missing across 5 assemblies, and a mods
  `stage_aot.sh` run compiles `StardewModdingAPI.dll` **12,886/12,887 (skipped 1)** — was
  12,885/12,887 with the `Unable to compile method` line — and `MonoGame.Framework.dll`
  **12,281/12,359** (was 12,280/12,358); `Compiled: 12886/12887` with 0 `Unable to compile`
  lines, `PropagateTexture` emitted (1,964 B of AArch64 code).

* Baseline (the previous `mgruntime` 3.8.6.1 DLL, `0883d1a2…`): **2 missing types**
  (`CueDefinition`, `OggStreamSoundEffect`), **1 kind mismatch** (`AudioCategory`: referenced as
  class, target is valuetype), **24 missing members**. Desktop MonoGame 3.8.0.1641 resolves the
  same 96 types / 454 members with 0 missing, proving the checker.
* Real AOT stage (`scripts/stage_aot.sh`, container, patched `Stardew Valley.dll` + this DLL):
  `Stardew Valley.dll` **46,265/46,288 (skipped 23)** vs 46,241/46,288 (skipped 47) before; 0
  `Unable to compile method` / `Could not load signature` lines (was 19 + repeated signature
  errors); `StardewValley_GameRunner__ctor` is a real AOT symbol (`0x389d80`); totals
  **231,833/232,629 (skipped 796)** vs 231,775/232,595 (skipped 820); `.text` 96,597,280 B vs
  96,534,144 B. See the research report for the full table.
* Re-link with the temp `vanilla-e2e` hooks (method-table script/specs + BCL stubs):
  `StardewMAPI-nx.nro` 225,442,684 B, SHA-256 `541d8914…638e5e`, **0 undefined symbols**,
  `.text` 107,345,456 B (102.37 MiB, ~25.63 MiB CALL26 headroom).
* Optional NeXium 0.1.0 boot of that NRO: reaches SDL/Vulkan device init (previously failed at
  `GameRunner..ctor`), then stops in the known `Program.handleException` → `GetLocalAppDataFolder`
  → `Environment.GetFolderPath` Debug.Fail (`src/native` HOME issue, owned elsewhere); **0**
  `ExecutionEngineException` lines.

## How to use it in the vanilla pipeline

```bash
bash scripts/stage_patch.sh --workdir <work> ... \
    --monogame-dll "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx/native/monogame-compat/out/MonoGame.Framework.dll"
```

`stage_patch.sh` replaces the desktop 3.8.0.1641 `MonoGame.Framework.dll` with this DLL, generates
the same 172-`mgruntime`-real-library native-stub policy, and the existing `stage_aot.sh` /
`stage_link.sh` run unchanged. `libmgruntime.a`/`libSDL2.a`/`libFAudio.a` from `native/mgruntime`
stay as they are. Next: re-run the full vanilla prepare → patch → AOT → link → NeXium boot after
the `src/native` HOME fix lands.

## Patch summary (which source files change)

MonoGame 3.8.6.1 → Stardew 1.6.15 (3.8.0.1641) compatibility; all paths under `MonoGame.Framework/`:

| File | Change |
| --- | --- |
| `Game.cs` | `Exiting` event back to `EventHandler<EventArgs>` (3.8.0.1641); `OnExiting(object, EventArgs)`; exit path raises `Exiting(this, EventArgs.Empty)` without cancellation. |
| `GameWindow.cs`, `Platform/Native/GameWindow.Native.cs` | `GetDisplayIndex()` (0), `GetDisplayBounds(int)` (display 0 → adapter current mode, else `Empty`), `CenterOnDisplay(int)` (true iff index 0) — virtual on `GameWindow`, overridden in `NativeGameWindow`. |
| `Graphics/Texture2D.cs`, `Platform/Native/Texture2D.Native.cs` | Public `ActualWidth`/`ActualHeight`, `SetImageSize(int,int)` (3.8.0.1641 semantics: save allocated size, set content size), `CopyFromTexture(Texture2D)` (3.8.0.1641 implementation: `GetData` + size fields + `SetData`), initialized in both constructors; data validation bounds use `ActualWidth/ActualHeight`. |
| `Graphics/SpriteBatch.cs` | Public static field `TextureTuckAmount` and `_TuckTextureCoordinates` applied at all 10 sprite/glyph texcoord sites (before flips), matching 3.8.0.1641. Stardew sets `0.001f` in `GameRunner..ctor`. |
| `Audio/SoundEffect.cs`, `Platform/Native/SoundEffect.Native.cs` | Unsealed `SoundEffect` + protected parameterless ctor; added `FromStream(Stream, bool vorbis = false)` overload (`vorbis=true` throws `NotSupportedException` — no Vorbis decoder in the Native backend). |
| `Audio/OggStreamSoundEffect.cs` **(new)** | Public `OggStreamSoundEffect : SoundEffect` with `(string)` ctor; validates the `.ogg` header and decodes lazily on first playback through `MGA_Buffer_InitializeVorbis` (mgruntime `minivorbis`) into a FAudio PCM buffer. |
| `Audio/Xact/AudioCategory.cs` | **`struct` → `class`** (3.8.0.1641 was a reference type; 3.8.6.1's struct breaks precompiled field/by-ref callers — the `Expected reference type but got type kind 17` AOT error). Members/volume array kept. |
| `Audio/Xact/ReverbSettings.cs` | Made `public` (3.8.0.1641 public; returned by `AudioEngine.GetReverbSettings`). |
| `Audio/Xact/AudioEngine.cs` | Added `GetReverbSettings()` and `GetCategoryIndex(string)`. |
| `Audio/Xact/Cue.cs` | Added cue-level `Volume`, `Pitch`, `IsPitchBeingControlledByRPC`, RPC state fields and `UpdateSoundParameters()`; `UpdateRpcCurves()` now combines cue+RPC volume/pitch and applies `UpdateState` (also for 0-RPC cues). |
| `Audio/Xact/XactSound.cs` | Added direct `SoundEffect[]` construction path (`CueDefinition.SetSound`): picks an effect, `CreateInstance()`, `_isXAct=true`, loop/volume/pitch/reverb, lazy category registration, disposal via `_streaming`. |
| `Audio/Xact/SoundBank.cs` | Added `Dictionary<string,CueDefinition>`, registration for parsed cues, `AddCue(CueDefinition)`, `GetCueDefinition(string)`, `Exists(string)`, `ApplyCueDefinition`; direct cues replace `_sounds`/`_probabilities`. |
| `Audio/Xact/CueDefinition.cs` **(new)** | Public `CueDefinition` (`name`, `OnModified`, `instanceLimit`, `limitBehavior`, `LimitBehavior`, ctors, virtual `SetSound(SoundEffect, int, bool, bool)` / `SetSound(SoundEffect[], int, bool, bool)`). |

## Known gaps / notes

* Ogg Vorbis decoding is implemented on the rebuilt `native/mgruntime` `libmgruntime.a`
  (`patches/monogame-vorbis-and-depth-clear.patch`: `MGA_Buffer_InitializeVorbis` over the
  already-linked `minivorbis` decoder, plus the `MGG_GraphicsDevice_Clear` zero-attachment guard).
  `SoundEffect.FromStream(stream, vorbis: true)` decodes eagerly; `OggStreamSoundEffect(string)`
  validates the header at construction and decodes the whole file to PCM on first playback
  (streamed cues keep no memory until played; there is no incremental streaming decoder).
  `Content/Effects/ShadowRemoveMG3.8.0.xnb` is overlaid by `effects/overlay` (see table above).
* `Game.Exiting` no longer supports 3.8.6.1's `ExitingEventArgs.Cancel` (the 3.8.0.1641 event is
  `EventHandler<EventArgs>`). `ExitingEventArgs` type itself is still present.
* `GameWindow` display API models the single Switch display (index 0).
* Not addressed here (other research items): XNB reader type-creator activation, effect XNB
  rebuild (`Effects/ShadowRemoveMG3.8.0.xnb`), dynamic `XmlSerializer`, `NetRefTypes` /
  `Expression.Compile`, `src/native` HOME fix, the 105 BCL-native link stubs and the CALL26
  method-table linker script (still temp-only in `vanilla-e2e`).
* Licences: MonoGame (Ms-PL, `LICENSE.txt` in the MonoGame tree), StbImageSharp /
  StbImageWriteSharp (MIT/public domain per upstream), Mono.Cecil (MIT, NuGet package for
  RefCheck), vendored `monogame-switch.patch` from `native/mgruntime` (MonoGame Ms-PL).
