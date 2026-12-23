# Hardware run 3 — .NET 10 LTS default build verified on Switch V2 (2026-12-23)

Logs: `launcher-20261223-023229.log` (595,178 B), `SMAPI-latest.txt` (7,413 B); local copies in
`build-final/hw-logs4/` (not in the repo). NSP: `StardewMAPI-nx-1.00.nsp` (705,364,184 B, sha256
`d43bd917…`), built from `main` with the .NET 10 LTS default toolchain (`sdk-release-net10`, image
`stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`), `--llvm --aot-dedup --extra-library-trim`
(Full AOT inputs, 14 DLL), CALL26 method-table co-location, `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par`,
the async launcher log writer (`threadStart` fix), `fps-profile` without `GC.GetTotalMemory`
(now `allocDelta` from `GC.GetTotalAllocatedBytes`), launcher build-info lines and SD staging cleanup.

## Result

| Item | Value |
|---|---|
| Boot | clean, no errors/warnings in SMAPI log (mod + save loaded) |
| First load | **12.7 s** (`load.begin`→`load.done` = 12,708 ms): file read 43 ms, JSON 4,889 ms, newgame 3,513 ms (`addlocations` 2,812 ms, farm 640 ms), locations 3,850 ms (`characters` 3,457 ms), tail 340 ms |
| Reload (return to title → load) | **9.5 s** (`getLoadEnumerator` 9.49 s; log marks 9,508 ms): JSON 3,962 ms, newgame 1,679 ms (`addlocations` **1,383 ms**), locations 3,646 ms (`characters` 3,197 ms), tail 143 ms |
| FPS (fps-profile, in-world) | typical `avg=16667 µs` = **60.0 fps**; median worst frame 18.1 ms (the former 70 ms 1 Hz stall is gone); 37/183 windows >22 ms, mostly at loads/GC; `allocDelta` works (33–423 MB during load, 0 idle); g0 ≈0.3/s, g1 6× in ~3 min |
| Save | < 1 s (reported by user) |
| Mod | `NPC Map Locations 3.5.2` loaded; map UI works |
| Input / haptics | system OSK opens for text fields (animal naming); rumble works |
| Cache narrowing | `Propagated 0 core assets.`, `Invalidated 2 asset names` (only the mod's ru-RU assets) |
| xnb-prefetch | `jobs=230 decoded=223 … decodeMs=1126 batchMs=1152 retainedKB=4057`; `addlocations` 2.81 s → 1.38 s on reload |
| SD cleanup | `switch-saves: cleanup: official-save-data=removed, saves-import=absent, tmp=absent`; `ContentHashes.json already up to date on SD` |

## Build-info lines in the launcher log

```text
stardewmapi-nx: log writer thread started (prio 0x2F)
stardewmapi-nx: build info: launcher StardewMAPI-nx 1.00
stardewmapi-nx: build info: mono-nx SDK sdk-release-net10 (Release, commit 675bcfb6bc62d63283e5f3e8db0e21371b683973)
stardewmapi-nx: build info: Mono runtime 10.0.16.0 (42.42.42.42424) (dotnet_runtime commit 3d517975063c2f0ef9ba5beb3a73a25500339fd5)
stardewmapi-nx: build info: .NET runtime unknown (System.Private.CoreLib.dll, dotnet_runtime commit 3d517975063c2f0ef9ba5beb3a73a25500339fd5)
stardewmapi-nx: build info: MonoGame compat 3.8.3.1 (sha256 ab7b18143da734762d896ec901ae51c6db6cd79ec0ca5b60ba471f2a92b27055)
stardewmapi-nx: build info: SDL2 2.28.5
stardewmapi-nx: build info: FAudio 25.9.0
stardewmapi-nx: build info: turbo-switch-vulkan 2.0 (Turbo v10 (non-diag), Mesa 26.2.3), Vulkan headers 1.3.296
stardewmapi-nx: build info: libnx 4.12.0-1
stardewmapi-nx: env MONO_GC_PARAMS=nursery-size=16m,minor=simple-par
```

`.NET runtime unknown`: the staged net10 CoreLib version string is `10.0.16-dev`, which the
stage_link `strings|awk` filter rejected; commit `511a6e4` accepts a `-suffix` (resolved locally to
`10.0.16-dev`).

## LZ4 XNB transcode — on-device failure and fix (pending hardware re-test)

The earlier `--lz4-xnb` NSP (855,375,576 B, `42efe653…`) failed at `LoadContent` on the first asset:
`ContentLoadException: Failed loading asset 'Data\BigCraftables' … Could not load Data/BigCraftables asset!`
(ReadAsset returned null: the LZ4-decoded stream's first byte was 0). Host verification showed the offline
transcoder output is byte-exact for all 3,541 compressed XNBs (including `Data/BigCraftables`) with both
our decoder and MonoGame's `Lz4DecoderStream` (also bytewise/small reads). The runtime path used MonoGame's
`Lz4DecoderStream` goto state machine, which misbehaved on the Switch (Mono LLVM AOT).

Fix (`work/lz4-fix`, merged): compat MonoGame `ContentManager.GetContentReaderFromXnb` now decodes the
LZ4 block with a new bounded single-pass `Lz4BlockDecoder` (also used by `XnbPrefetch`) into a
`MemoryStream`, throws a descriptive `ContentLoadException` on malformed data, and never relies on
`Lz4DecoderStream`; compat DLL rebuilt (`11675ff2…`, 785,920 B). CLI `--lz4-xnb` /
`--lz4-xnb-categories` and a GUI checkbox were added (default off). Test NSP `StardewMAPI-nx-1.00-lz4.nsp`
(855,385,304 B, sha256 `9e1ccb4b…`) is on the SD next to the working `1.00` build for validation.
**Verified on hardware 2026-12-23**: the fixed build boots, loads and saves normally with stable
60 fps; measurements and trade-off are in `docs/research/lz4-xnb-transcode.md`.
