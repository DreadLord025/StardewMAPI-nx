# Hardware defect: no in-game audio on Switch (StardewMAPI-nx vanilla NRO, HOS 23.6.0 / UltraNX 3.1 R4)

**Status (2026-12-20): root cause found by code inspection, fixed in scratch copy
`C:\Users\DreadLord\AppData\Local\Temp\opencode\hw-audio\mgruntime`, verified
by relinking the full game and booting it in NeXium 0.1.0 (first non-zero
audio mix in the game log; mg-smoke2 still PASSes). Hardware retest with the
fixed NRO is the remaining step.** The defect is **not hardware-specific**: the
game produced an all-zero audio mix in NeXium too (the old NeXium game logs
never contain `audio: FIRST NON-ZERO MIX`; the NeXium kernel only emits that
line when a rendered mix frame peaks above 0.001, and mg-smoke2 does emit it).

---

## 1. Root cause

**`MGA_Buffer_InitializeXact()` in MonoGame v3.8.6.1's FAudio backend never
fills the `FAudioBuffer` descriptor of an XACT wave-bank sound**
(`native/monogame/faudio/MGA_faudio.cpp:449-478` in the pinned MonoGame source).
`MGA_Buffer` has `FAudioBuffer buffer = {};` (`MGA_faudio.cpp:46-54`) and every
other initializer fills it:

* `MGA_Buffer_InitializePCM` (`MGA_faudio.cpp:438-446`): `pAudioData`,
  `AudioBytes`, `LoopBegin`, `LoopLength`, `LoopCount` = 0, `pContext` = nullptr
* `MGA_Buffer_InitializeFormat` IEEE float (`MGA_faudio.cpp:332-339`) and
  MS-ADPCM (`MGA_faudio.cpp:384-391`) branches: same fields
* the XAudio2 implementation `MGA_Buffer_InitializeXact`
  (`native/monogame/xaudio/MGA_xaudio2.cpp:489-496`): same fields

The FAudio `MGA_Buffer_InitializeXact` only builds `format`, copies `data` and
computes `duration`; `buffer->buffer` stays all-zero. `MGA_Voice_Play`
(`MGA_faudio.cpp:657-663`) then copies that zeroed descriptor and submits it:
`pAudioData = nullptr`, `AudioBytes = 0`, `LoopBegin/LoopLength = 0`. For looped
cues `LoopCount` is set to `FAUDIO_LOOP_INFINITE`, and FAudio's
`FAudioSourceVoice_SubmitSourceBuffer` rejects it (`loopBegin >= playBegin +
playLength` -> `FAUDIO_E_INVALID_CALL`, return value ignored); for non-looped
cues FAudio queues an empty buffer and mixes silence. `MGA_Voice_SetBuffer`
also ignores `FAudio_CreateSourceVoice` errors behind `assert(result == 0)`
(`MGA_faudio.cpp:588`), compiled out by build.sh's `-DNDEBUG`.

The XACT duration was also wrong for ADPCM (it divided the compressed byte
count by `sampleRate * blockAlign`); fixed in the same patch.

### Why the game is silent while mg-smoke2 beeps

* mg-smoke2 plays a tone with the public PCM constructor
  (`SoundEffect(byte[], sampleRate, channels)` -> `MGA_Buffer_InitializePCM`),
  which fills `buffer->buffer`; it works.
* Stardew's audio is **100% XACT** (decompiled `Stardew Valley.dll`,
  `Game1.InitializeSounds`): `AudioEngine("Content/XACT/FarmerSounds.xgs")`,
  `WaveBank("Content/XACT/Wave Bank.xwb")`, `WaveBank("Content/XACT/Wave
  Bank(1.4).xwb")`, `SoundBank("Content/XACT/Sound Bank.xsb")`; every music
  track (`Game1.changeMusicTrack`: `soundBank.GetCue(track)` + `Play()`) and
  every SFX (`soundBank.PlayCue`) is an XACT cue whose wave comes from
  `WaveBank` -> `new SoundEffect(MiniFormatTag, ...)` ->
  `PlatformInitializeXact` -> `MGA_Buffer_InitializeXact`. `MediaPlayer`/`Song`
  is not used by Stardew.
* `Wave Bank.xwb` (460,453,688 B): 437 entries, **431 MS-ADPCM** (codec 2, 2 ch,
  ~44.1 kHz, format field `blockAlign` 48 -> MonoGame passes
  `(48 + 22) * 2 = 140` bytes/block, 128 sample frames/block, all lengths and
  loop lengths consistent) + 6 PCM. `Wave Bank(1.4).xwb`: 26 MS-ADPCM entries.
  `Sound Bank.xsb` (32,062 B): 377 simple + 56 complex cues, only event ids
  1 and 4, wave-bank names `Wave Bank` / `Wave Bank(1.4)` match the loaded
  banks — a Python mirror of `SoundBank`/`XactSound`/`XactClip` parses all of
  it without reaching a `NotImplementedException`/`NotSupportedException`.
* `Game1.InitializeSounds` catches all exceptions from the XACT setup and
  silently replaces the engine with `DummyAudioEngine`/`DummySoundBank`
  (`Game1.log` is `DefaultLogger(!releaseBuild = false, shouldWriteToLogFile:
  false)` — nothing is written anywhere). That path is *not* what happens here
  (the NeXium logs show `Wave Bank.xwb`, `Wave Bank(1.4).xwb` and
  `Sound Bank.xsb` all opened and the SDL device opened during `WaveBank`
  construction), but it explains why no error appeared in `launcher.log` or
  `ErrorLogs/`.

### Evidence that the game mix was always zero (also in NeXium)

* NeXium kernel `nexium-kernel/src/kernel/svc.rs` logs
  `audio: first push to sink ... mix_peak=... (frame 1)` and
  `audio: FIRST NON-ZERO MIX ... peak=...` when a rendered mix frame exceeds
  0.001.
* mg-smoke2 NeXium logs: `FIRST NON-ZERO MIX peak=0.3000 (frame 65)`
  (`mgruntime-rung2/final2`, `hw-audio/smoke-runs/fix1/nexium.log`).
* Old-game NeXium boots (v3 all runs, v4 final/split/title, v5 run1/3/4/5/6 and
  stock run1 — 70-240 s each at title screen) have `first push ... mix_peak=
  0.0000` and **no** `FIRST NON-ZERO MIX` line: `APU` mixed zero the whole time.
* Hardware logs (`bringup-hw1/sd/launcher.log`, `sd2/launcher.log`) contain no
  audio lines at all (the old code had none) and no managed exception; OS
  sounds are audible, so hardware output is fine.

---

## 2. mg-smoke2 vs the game: thread priority / period (secondary, also fixed)

The smoke NRO links `smoke/nx_audio_wrap.c` with
`-Wl,--wrap=SDL_OpenAudioDevice -Wl,--wrap=SDL_SetThreadPriority`; the game NRO
does not. The wrap does two things that the old game path lacked:

1. **Period**: FAudio asks SDL for a 10 ms period — `want.samples = want.freq /
   100` = 480 frames at 48 kHz (`FAudio_platform_sdl2.c:169`). On Switch the
   audren driver double-buffers one period (`SDL_switchaudio.c`), leaving ~5 ms
   per mix; the wrap opens with 1024 frames (~21 ms).
2. **Thread placement**: SDL's mixer thread sets
   `SDL_THREAD_PRIORITY_TIME_CRITICAL` (`SDL_audio.c:686`), but devkitPro SDL's
   Switch `SDL_SYS_SetThreadPriority` (`src/thread/pthread/SDL_systhread.c:197-
   209`) only maps `SDL_THREAD_PRIORITY_HIGH` to `0x2B`; TIME_CRITICAL falls
   into the `else` branch (`0x3B`, the preemptive band, lower priority than the
   game main thread at `0x2C`). The wrap moves TIME_CRITICAL/HIGH threads to
   core 2 at priorities `0x2A`/`0x2B` (the FACT thread's `HIGH` is not used by
   MonoGame's managed XACT, but SDL's mixer `TIME_CRITICAL` is).

**This was not the cause of total silence** — in NeXium the mixer thread ran
(thread snapshot: core 2, prio 59, waiting on the audren event) and still
produced zero because of the missing `FAudioBuffer` data. It *is* a real
underrun risk that mg-smoke2 needed on hardware, so the fix carries the
identical behaviour into `libSDL2.a` (no `--wrap`/launcher change needed):

* `prepare_audiospec` forces 1024 frames on `__SWITCH__` (override
  `NX_AUDIO_SAMPLES`, 256..8192) — same default as the wrapper.
* `SDL_SYS_SetThreadPriority` `__SWITCH__` branch: TIME_CRITICAL -> core 2,
  `0x2A`; HIGH -> core 2, `0x2B` (override `NX_AUDIO_CORE`, 0..2); LOW/NORMAL
  keep the old `0x3B`.
* `SWITCHAUDIO_OpenDevice` logs the opened device.

`smoke/nx_audio_wrap.c` is unchanged; in mg-smoke2 its wrapper still overrides
the call (`requested 480` -> `1024 frames` log line unchanged) and the SDL
delay is idempotent.

---

## 3. Fix

Scratch copy for all edits/builds:
`C:\Users\DreadLord\AppData\Local\Temp\opencode\hw-audio\mgruntime`
(repo `native/mgruntime` untouched except this doc).

### 3.1 Patches / build changes to apply to the repo `native/mgruntime`

1. **New** `patches/monogame-faudio-xact.patch`
   (sha256 `ecb8210c39019db3ce179234bedbf257e6a1bd14319ab8c8dca236ca6e5ec074`):
   * `MGA_Buffer_InitializeXact`: after the data copy, fill the `FAudioBuffer`:
     `pAudioData = buffer->data`, `AudioBytes = length`, `LoopBegin =
     loopStart`, `LoopLength = loopLength`, `LoopCount = 0`, `Flags = 0`,
     `pContext = nullptr`.
   * correct MS-ADPCM duration:
     `samplesPerBlock = ((blockAlignment / channels) - 6) * 2`,
     `duration = (length / blockAlignment) * samplesPerBlock * 1000 / sampleRate`
     (for Wave Bank.xwb entry 0: 21,654 ms instead of 169 ms); other codecs keep
     the old formula.
   * diagnostics to stdout (flushed): system-create failure codes + success
     (`mg-audio: FAudio system created: ...`), first XACT buffer
     (`mg-audio: XACT buffer initialized: ...`), `FAudio_CreateSourceVoice`
     failure (instead of a compiled-out assert), `SubmitSourceBuffer`
     failures (once) and first successful play
     (`mg-audio: first voice play ok: ...`).
2. **Updated** `patches/sdl2-audio.patch`
   (sha256 `97251c736211d0261a9ec1c016d64e1dbd13b96ffa4ef65f5156298b4b22aa57`):
   keeps the previous bounded-wait hunks in `SWITCHAUDIO_PlayDevice` and adds
   the `__SWITCH__` changes in `src/audio/SDL_audio.c` (`prepare_audiospec`),
   `src/audio/switch/SDL_switchaudio.c` (device-open log) and
   `src/thread/pthread/SDL_systhread.c` (core 2, `0x2A`/`0x2B`).
3. **`build.sh`** (`hw-audio/out/build.sh.diff`): include
   `patches/monogame-faudio-xact.patch` in `MG_PATCH_HASH`, the patching echo
   and the `patch -p1` apply line after `monogame-vma-errors.patch`. The SDL
   patch hash stamp already covers `sdl2-audio.patch` and forces an SDL2
   rebuild. `libFAudio.a` is unchanged (no FAudio source change).

### 3.2 Built / relinked artifacts (`...\opencode\hw-audio\out\`)

| Artifact | Bytes | SHA-256 |
|---|---:|---|
| `libmgruntime.a` | 10,385,958 | `997819f258e2cb7dddb5173b176b139e9c65a320f95e789aa4e82289ea1c70c2` |
| `libSDL2.a` | 9,508,934 | `f36a99547a0fac39624528b9f18fced1b53be8f16b6261f112e985413ddd59d7` |
| `libFAudio.a` (unchanged) | 1,771,018 | `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` |
| `mg-smoke2.nro` | 77,732,148 | `91ab548693af3ba9e7ec58734f950bda45cc418078efbafab8f3bba6167084c8` |
| `StardewMAPI-nx-audiofix.nro` (full game, relinked) | 234,905,296 | `8fd88031660709330dfc74d33cd7f389008422cecc27014555edade160fd1dad` |
| patches | — | same hashes as above |

`out/include` unchanged. Exported `MGA_*/MGM_*/MGP_*/MGG_*/MGI_*` text symbols
of `libmgruntime.a` are identical to the previous build (155, none added or
removed).

The full game NRO was relinked with the existing bringup-v5 AOT objects
(72 modules) using `scripts/stage_link.sh` with
`MGRUNTIME_LIB_DIR` pointing at the new libraries (temp copies:
`hw-audio/game-work`, `hw-audio/inputs`; link manifest in
`hw-audio/out/logs/game-link-manifest.json`). It uses the hardware
`aot_config.ini` (`file_io_redirect = sdmc:/stardew/logs/launcher.log`,
`exit_process_on_end = true`). The old hw2 NRO had been linked with
`bringup-v5/inputs/mgruntime/libmgruntime.a` = 10,348,718 B
`da307a49...` (not the repo `out/` build `d5cf996d...`).

---

## 4. Verification (NeXium 0.1.0)

1. **Build**: container build of the scratch copy succeeded; SDL2 rebuilt with
   the new patch (9,508,934 B), libmgruntime recompiled (no new warnings; the
   four old unused-variable/sign-compare warnings remain in `MGA_faudio.cpp`
   elsewhere), smoke NRO rebuilt.
2. **mg-smoke2 regression** (`hw-audio/smoke-runs/fix1`, log copy in
   `hw-audio/out/logs/smoke-fix1-*.log`): `PASSED managed Main end rc=0`,
   300 frames drawn, `SPRITE: texture readback ... (ok)`,
   `AUDIO: FAudio ... state=Playing`, `AUDIO: frame 30 voice state=Playing`,
   NeXium `FIRST NON-ZERO MIX peak=0.3000 (frame 65)`, 0 error lines. New lines
   in the SD log: `mg-audio: SDL switch audio device opened: 48000 Hz, 2 ch,
   1024 frames (period 4096 bytes, S16)` (from `libSDL2.a`) plus the unchanged
   wrapper lines `SDL_OpenAudioDevice ... 1024 frames (requested 480)` /
   `thread mixer -> core 2 priority 0x2A (rc=0x0/0x0)`.
3. **Full game relink + NeXium boot** (`hw-audio/boot-game`, logs in
   `hw-audio/out/logs/launcher-audiofix1.log` and `nexium-audiofix1.log`):
   3,000 frames presented in 60 s, 0 error lines, and:

   ```text
   mg-audio: SDL switch audio device opened: 48000 Hz, 2 ch, 1024 frames (period 4096 bytes, S16)
   mg-audio: thread mixer -> core 2 priority 0x2A
   mg-audio: FAudio system created: 2 ch @ 48000 Hz
   mg-audio: XACT buffer initialized: codec=0x2 2 ch 44103 Hz blockAlign=140 bytes=1044540 loop=0+955008 dur=21654ms
   mg-audio: first voice play ok: data=0x4241a62a0 bytes=603960 loop=0+552192 x255
   ...
   [13:54:07.317] [ INFO] [nexium_kernel::kernel::svc] audio: FIRST NON-ZERO MIX -> peak=0.0012 pushed=480/240 (frame 1755)
   ```

   The old game NRO never produced that `FIRST NON-ZERO MIX` line in any NeXium
   run. The 0.0012 peak is the first audible frame of the music-volume ramp
   (`Game1.changeMusicTrack` lowers/raises `musicPlayerVolume` in 0.01 steps
   from 0). The first played voice was a looping 603,960-byte / 552,192-sample
   ADPCM wave (12.52 s at 44,103 Hz; wave-bank entries 343/355). A Python
   MS-ADPCM decode of Wave Bank.xwb entry 0 (blocks of 140 B, 128 sample
   frames, FAudio's coefficients) yields peak 1.98 / RMS 0.61 — non-zero music
   data.

---

## 5. What the coordinator should do

### Option A (fastest): deploy the pre-relinked NRO

1. Copy `C:\Users\DreadLord\AppData\Local\Temp\opencode\hw-audio\out\StardewMAPI-nx-audiofix.nro`
   (234,905,296 B, SHA-256 `8fd88031660709330dfc74d33cd7f389008422cecc27014555edade160fd1dad`)
   to the SD card as `sdmc:/switch/StardewMAPI-nx/StardewMAPI-nx.nro` (title
   takeover / hbmenu), replacing the old hw2 NRO.
2. Launch; wait at title screen ~20 s and enter a save briefly.
3. Read `sdmc:/stardew/logs/launcher.log` (file_io_redirect). Expected, after
   the NVK lines:

   ```text
   mg-audio: SDL switch audio device opened: 48000 Hz, 2 ch, 1024 frames (period 4096 bytes, S16)
   mg-audio: thread mixer -> core 2 priority 0x2A
   mg-audio: FAudio system created: 2 ch @ 48000 Hz
   mg-audio: XACT buffer initialized: codec=0x2 2 ch <rate> Hz blockAlign=140 bytes=<n> loop=0+<n> dur=<n>ms
   mg-audio: first voice play ok: data=0x... bytes=... loop=0+<n> x255
   ```

   Expected audible result: title-screen music, then in-game music/ambience
   and menu/step/UI SFX at the saved volumes (music 0.75, sound 1, ambient
   0.75, footstep 0.9, `startMuted false`). If something is wrong, the log
   will now say where: `mg-audio: FAudioCreate/FAudio_CreateMasteringVoice/
   FAudioCreateReverb/FAudio_CreateSubmixVoice failed: 0x...`,
   `mg-audio: FAudio_CreateSourceVoice failed: 0x...`, or
   `mg-audio: SubmitSourceBuffer failed: 0x...`. (`ErrorLogs/` still should not
   be created; the unrelated save XML crash is out of scope.)

### Option B: apply the patches to the repo and relink yourself

1. Copy `hw-audio/out/monogame-faudio-xact.patch` into
   `native/mgruntime/patches/`; replace `native/mgruntime/patches/sdl2-audio.patch`;
   apply `hw-audio/out/build.sh.diff` (3 edit points in `build.sh`:
   `MG_PATCH_HASH`, patch echo, apply line).
2. Rebuild: `bash native/mgruntime/build.sh` (or copy `hw-audio/out/` libs
   directly into the `MGRUNTIME_LIB_DIR` used for the game link:
   `libmgruntime.a`, `libSDL2.a`, `libFAudio.a` + existing headers).
3. Relink the game with `scripts/stage_link.sh` as in
   `docs/research/vanilla-nro-bringup-v5.md` §4 (bringup-v5 AOT objects,
   `MGRUNTIME_LIB_DIR` -> the new libs, same env vars,
   `--version 0.1.0-bringup-v5-audiofix`), then deploy the resulting
   `StardewMAPI-nx.nro` and check `launcher.log` as in Option A.

Optional README update (not done: only this doc is edited in the repo):
mention the new `patches/monogame-faudio-xact.patch` and the extended
`sdl2-audio.patch` in `native/mgruntime/README.md` and refresh the artifact
hashes there.

---

## 6. Remaining uncertainties

* No hardware boot has been performed with the fixed NRO yet; NeXium proves the
  mix is non-zero and the smoke proves the thread/period setup is audible on
  the user's Switch, but actual in-game sound quality (pitch, loops, loudness)
  must be confirmed on the console.
* NeXium only logs the first non-zero mix frame (`peak=0.0012`), not the steady
  state peak; the later mix level was not measured in NeXium (code path:
  ADPCM decode -> FAudio voice volume from XACT categories, `musicCategory`
  ramps to 0.75).
* The SDL2 thread-priority/period patch is carried over from the hardware-
  verified mg-smoke2 wrap (`core 2`, `0x2A`, 1024 frames). If in-game audio is
  still choppy, the remaining terrabuilder wraps not ported here
  (`audout`/`audrenWaitFrame` frame-count reduction, pause/close wraps) would
  be the next place to look (see `monogame-smoke-ladder.md` §8).
* Stardew's silent `InitializeSounds` catch-to-Dummy fallback is a general
  trap for future failures (no log anywhere); this fix does not touch managed
  code (the AOT inputs are unchanged), so a future XACT init failure would
  still be invisible except for the missing `mg-audio:` success lines.
