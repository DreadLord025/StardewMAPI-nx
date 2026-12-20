# Mono AOT trampoline pools in `scripts/stage_aot.sh`

**Status (2026-12-20): `scripts/stage_aot.sh` now passes validated trampoline pool sizes to `mono-aot-cross` and defaults the type 0 specific-trampoline pool to `ntrampolines=65536` (`AOT_TRAMPOLINES=65536`, override via `AOT_TRAMPOLINES` / `AOT_TRAMPOLINE_OPTIONS`). Verified end-to-end in `stardewmapi-nx-toolchain:20260219-rel3` with the retained compat-DLL patched managed set + staged Content: default AOT → `stage_link.sh` → NeXium 0.1.0 boots past the previous abort (`Ran out of trampolines of type 0 in 'romfs:/System.Private.CoreLib.dll' (limit 4096)` at `Data/Weapons.xnb`) and opens 51 Content XNBs through `Characters/Farmer/pants.xnb`, then stops at the already-known GPU OOM (`[null-deref] addr=0x4c` in `MGG_Texture_SetData` → `VmaAllocator_T::Map`, SGen assertion or null-pc) — no trampoline error. Default NRO 227,162,332 B SHA-256 `5f153efdef76b880714f56588bf69785c78adb56a4d113741b9185e69af3b539` (`version 0.1.0-tramp-default`). Minimum tested working value is 4608 (4096 still aborts at `Data/Weapons.xnb`); 5120, 6144, 8192, 16384, 32768 and 65536 all pass the same content load. The `hello.dll` e2e (AOT + link without hooks + NeXium boot) and the `System.Collections.dll` back-compat smoke still pass with the default flags.**

No game files were copied into the repository and no commit/push was made. Only `scripts/stage_aot.sh`, `scripts/README.md` and this new document were touched. All scratch work is under `C:\Users\DreadLord\AppData\Local\Temp\opencode\trampolines\` (copied from `bringup-v3/` and `mg-compat/`; the originals were only read).

---

## 1. Mono trampoline pools and `--aot=` options (source evidence)

`mono-aot-cross` (`--aot=<options>`) emits fixed-size trampoline pools into the AOT image of **corlib only** (`System.Private.CoreLib`). Upstream `dotnet/runtime` `src/mono/mono/mini/aot-compiler.c` guards the "Emit trampolines which are numerous" loop (the `for (ntype …) for (i < acfg->num_trampolines[ntype]) arch_emit_*_trampoline (…)` block) with `if (mono_is_corlib_image (acfg->image->assembly->image))`, and `aot-runtime.c` `get_numerous_trampoline()` uses `MonoAotModule *amodule = get_mscorlib_aot_module ()` ("Currently, we keep all trampolines in the mscorlib AOT image"). This matches the measurement in §4: only `System.Private.CoreLib.o` changes size when `ntrampolines` changes.

Runtime exhaustion is a fatal `g_error()` in `mono/mini/aot-runtime.c`:

```c
if (amodule->trampoline_index [tramp_type] == amodule->info.num_trampolines [tramp_type]) {
    g_error ("Ran out of trampolines of type %d in '%s' (limit %d)\n",
             tramp_type, image ? image->name : MONO_ASSEMBLY_CORLIB_NAME,
             amodule->info.num_trampolines [tramp_type]);
}
```

`g_error` → `abort()` → libnx `_exit` → `__libnx_exit` (the same exit path observed in `vanilla-nro-bringup-v3.md` §3.2; the mono-nx rel-3 binary's message template also appends the `MONOTOUCH_TRAMPOLINES_ERROR` string).

Pool types (`mono/mini/aot-runtime.h`) and defaults (`mono/mini/aot-compiler.c` `init_options()`):

| Type | Enum | `--aot=` pool option | Mono default | Emitted pool / use |
| ---: | --- | --- | ---: | --- |
| 0 | `MONO_AOT_TRAMP_SPECIFIC` | `ntrampolines=` | 4096 | specific trampolines (`mono_aot_create_specific_trampoline`: jump/JIT/delegate invoke etc.) — the pool exhausted in Stardew |
| 1 | `MONO_AOT_TRAMP_STATIC_RGCTX` | `nrgctx-trampolines=` | 4096 | static rgctx invoke trampolines (`mono_aot_get_static_rgctx_trampoline`) |
| 2 | `MONO_AOT_TRAMP_IMT` | `nimt-trampolines=` | 512 | interface method table trampolines (`get_numerous_trampoline (MONO_AOT_TRAMP_IMT, …)`) |
| 3 | `MONO_AOT_TRAMP_GSHAREDVT_ARG` | `ngsharedvt-trampolines=` | 512 | gsharedvt arg trampolines |
| 4 | `MONO_AOT_TRAMP_FTNPTR_ARG` | `nftnptr-arg-trampolines=` | 128 | function-pointer arg trampolines (only when `MONO_ARCH_HAVE_FTNPTR_ARG_TRAMPOLINE`) |
| 5 | `MONO_AOT_TRAMP_UNBOX_ARBITRARY` | `nunbox-arbitrary-trampolines=` | 256 | only with `interp` + `full` mode (0 for this build) |
| — | (not a `MONO_AOT_TRAMP_NUM` pool) | `nrgctx-fetch-trampolines=` | 128 | lazy rgctx-fetch trampolines (`nrgctx_fetch_trampolines`) |

Upstream parsing (`aot-compiler.c`, `mono_parse_aot_options`) is `str_begins_with (arg, "ntrampolines=") → opts->ntrampolines = atoi (arg + strlen ("ntrampolines="))` (same for the other pools). **`atoi()` means a bad value is silent**: `ntrampolines=abc` becomes 0, and a negative value becomes a huge `guint32` count in the emit loop. That is why `stage_aot.sh` validates every trampoline option (positive decimal integer 1..1048576, known pool name) before doing any work.

Source checked on 2026-12-20: `dotnet/runtime` `main` `src/mono/mono/mini/{aot-runtime.h,aot-runtime.c,aot-compiler.c}` (raw.githubusercontent.com); the mono-nx rel-3 SDK ships only `dotnet_runtime/src/mono/System.Private.CoreLib`, not the Mono sources. The rel-3 `mono-aot-cross` binary's `strings`/help output matches the same option names (`ntrampolines=`, `nrgctx-trampolines=`, `nrgctx-fetch-trampolines=`, `nimt-trampolines=`, `ngsharedvt-trampolines=`, `nftnptr-arg-trampolines=`, `nunbox-arbitrary-trampolines=`) and error template; the fork may differ in minor details, and the options were exercised for real (`ntrampolines`, `nrgctx-trampolines`, `nimt-trampolines`) in the smoke test below.

### Cost model (measured, linear)

Changing only `ntrampolines` from the 4096 base to N changes:

- AOT `System.Private.CoreLib.o`: `(N - 4096) × 124` B (`(N - 4096) × 28` B of `.text`, plus 96 B/entry of other object data);
- total AOT objects (all 71 modules): same delta (no other module grows);
- linked ELF `.text`: `(N - 4096) × 28` B; linked ELF `.bss`: `(N - 4096) × 16` B (two 8-byte GOT slots per specific trampoline, zero-initialised and only touched as used); `.rodata`, `.data.rel.ro`, `.data`, `.got` unchanged;
- NRO file: ≈ `(N - 4096) × 28` B (e.g. 65536 vs 4096: +1,719,648 B; `.text` delta +1,720,320 B minus a small section-alignment difference).

At `ntrampolines=65536` vs the 4096 baseline: AOT objects +7,618,560 B, AOT `.text` +1,720,320 B, ELF `.text` +1,720,320 B, ELF `.bss` +983,040 B, NRO 225,442,684 → 227,162,332 B (+1,719,648 B, +0.76 %).

---

## 2. Options in `scripts/stage_aot.sh`

Where the option goes: inside the single `--aot=` comma-separated string, before `outfile=` and `tool-prefix=` (verified with the rel-3 `mono-aot-cross` in all runs below):

```text
mono-aot-cross --path=/workdir/build/aot/trimmed --path=<SDK CoreLib> --path=<SDK net9.0 framework> \
  --aot=full,static,direct-icalls,direct-pinvoke,ntrampolines=65536,outfile=<obj>.pending,tool-prefix=aarch64-none-elf- \
  <trimmed-dll>
```

New/changed knobs (environment, also documented in `--help`):

| Variable | Meaning | Default |
| --- | --- | --- |
| `AOT_TRAMPOLINES` | Type 0 pool size → `ntrampolines=<N>` | `65536` when **unset**; explicitly set empty (`AOT_TRAMPOLINES=`) omits `ntrampolines=` entirely (mono's 4096) |
| `AOT_TRAMPOLINE_OPTIONS` | Extra comma-separated `name=value` pool sizes, e.g. `nrgctx-trampolines=8192,nimt-trampolines=1024` | unset |
| `AOT_FLAGS` | Base flags; may still contain trampoline tokens such as `ntrampolines=65536` (back-compat with the temp v3 invocation) | `full,static,direct-icalls,direct-pinvoke` |

Merge/validation rules (all checked before SDK/input work, exit status `1`):

- Allowed pool names: `ntrampolines`, `nrgctx-trampolines`, `nimt-trampolines`, `ngsharedvt-trampolines`, `nftnptr-arg-trampolines`, `nrgctx-fetch-trampolines`, `nunbox-arbitrary-trampolines`. Any token containing `trampoline` in `AOT_FLAGS` is treated as a pool option and validated (the unrelated mono option `nopagetrampolines` passes through); non-trampoline options remain opaque pass-through as before.
- Values must be decimal digits, `1..1048576` (upper bound `AOT_TRAMPOLINE_MAX`; `0`, negative, non-numeric, overflow and empty values are rejected with exit 1).
- The built-in default (`ntrampolines=65536`, source `default`) can be overridden by any explicit source. Two **explicit** sources with different values for the same pool are an error (`AOT_TRAMPOLINES` vs `AOT_FLAGS`, `AOT_TRAMPOLINE_OPTIONS` vs either); identical duplicates are accepted and emitted once. `AOT_TRAMPOLINE_OPTIONS=ntrampolines=<N>` also overrides the default when `AOT_TRAMPOLINES` is unset.
- Emitted pool tokens are appended to the non-trampoline base flags in canonical order (`ntrampolines`, `nrgctx-trampolines`, `nimt-trampolines`, `ngsharedvt-trampolines`, `nftnptr-arg-trampolines`, `nrgctx-fetch-trampolines`, `nunbox-arbitrary-trampolines`), even when the same option was written inline in `AOT_FLAGS`, so it is never passed twice.

Logs (`[stage_aot]` lines):

```text
[stage_aot] AOT flags: full,static,direct-icalls,direct-pinvoke
[stage_aot] AOT trampoline pools (--aot): ntrampolines=65536 [default]
[stage_aot] AOT flags effective: full,static,direct-icalls,direct-pinvoke,ntrampolines=65536
```

`--dry-run` prints the effective `--aot=` string with the pool tokens included.

Manifest (`stardewmapi-nx.aot/1`, from the verified default run):

```json
"aotFlags": "full,static,direct-icalls,direct-pinvoke,ntrampolines=65536",
"aotFlagsRaw": "full,static,direct-icalls,direct-pinvoke",
"flags": {
  "raw": "full,static,direct-icalls,direct-pinvoke",
  "list": ["full", "static", "direct-icalls", "direct-pinvoke"],
  "effective": "full,static,direct-icalls,direct-pinvoke,ntrampolines=65536",
  "effectiveList": ["full", "static", "direct-icalls", "direct-pinvoke", "ntrampolines=65536"],
  "full": true, "static": true, "directIcalls": true, "directPinvoke": true, "interp": false
},
"trampolines": {
  "options": ["ntrampolines=65536"],
  "poolSizes": {"ntrampolines": 65536},
  "poolSources": {"ntrampolines": "default"},
  "monoDefaults": {
    "ntrampolines": 4096, "nrgctx-trampolines": 4096, "nimt-trampolines": 512,
    "ngsharedvt-trampolines": 512, "nftnptr-arg-trampolines": 128,
    "nrgctx-fetch-trampolines": 128, "nunbox-arbitrary-trampolines": 256
  },
  "cliDefaultSpecificTrampolines": 65536,
  "maxPoolSize": 1048576,
  "env": {"AOT_TRAMPOLINES": {"set": false, "value": null},
          "AOT_TRAMPOLINE_OPTIONS": {"set": false, "value": null}}
}
```

`aotFlags` is now the **effective** `--aot=` options string (previously it echoed `AOT_FLAGS`); the raw environment value is kept in `aotFlagsRaw` and `flags.raw`, and the raw token list in `flags.list`. `trampolines.env.AOT_TRAMPOLINES` records `{set: true, value: ""}` when the default is explicitly disabled and `{set: true, value: "N"}` when overridden. A dynamic `notes[0]` entry summarizes the pools and the cost. All manifests produced were parsed with `json.load` / `ConvertFrom-Json`.

---

## 3. Chosen default and rationale

**Default: `ntrampolines=65536`** (`AOT_TRAMPOLINES` unset → `ntrampolines=65536`, source `default`).

- 4096 (mono default) aborts after 8 Data XNBs at `Data/Weapons.xnb` (`vanilla-nro-bringup-v3.md` §3.2; reproduced there with `limit 4096`).
- The current content load (51 XNBs + XACT wave banks + `GameRunner`/NVK/XNB reader activation, until the GPU OOM at `Characters/Farmer/pants.xnb`) passes from 4608 upward, i.e. it consumes roughly 4.1k–4.6k specific trampolines today.
- 65536 is ~14× that observed demand. The content load still stops at the GPU OOM before the rest of `Game1.LoadContent` (the remaining XNBs — maps, portraits, dialogue, effects, sounds — and gameplay/save/reflection paths have unknown trampoline demand), so a large margin is cheap insurance: the full cost is +1.72 MB `.text`, +0.98 MB `.bss` (demand-zero, only pages touched as trampolines are allocated) and +7.62 MB AOT objects (+2.1 % of 364 MB) / +1.72 MB NRO (+0.76 % of 227 MB) — negligible next to the ~500 MB managed audio and ~287 MB GPU allocations in the OOM accounting, and well inside the ~24–27 MB CALL26 `.text` headroom.
- 16384 (3.5× observed; +344 KB `.text`/NRO, +197 KB `.bss`, +1.52 MB objects) is the cheaper alternative if `.text`/NRO size ever becomes critical, and 4608 is the smallest tested value that works today.
- The other pools (`nrgctx-trampolines` 4096, `nimt-trampolines` 512, `ngsharedvt-trampolines` 512, `nftnptr-arg-trampolines` 128, `nrgctx-fetch-trampolines` 128, `nunbox-arbitrary-trampolines` 256) were **not** exhausted during this load, so their mono defaults are kept. If one is hit, the runtime message names the type number and limit; map it with the §1 table and raise the matching option through `AOT_TRAMPOLINE_OPTIONS` (e.g. `AOT_TRAMPOLINE_OPTIONS=nrgctx-trampolines=8192`). No evidence for changing them was observed.

---

## 4. Per-value results (vanilla compat-DLL AOT → link → NeXium content boot)

Method (all runs): my own copy of the retained patched managed set (`bringup-v3/work/build/patch/game/managed`: `Stardew Valley.dll` `98340d0f…`, `MonoGame.Framework.dll` `497b6c59…`, `pinvoke_stubs.c` `a892757a…`) and of the staged Content (`3,561` files, `561,627,419` B copied from `bringup-v3/nexium-data/sdmc/stardew/Content`). Each value: `stage_aot.sh --workdir /workdir` in `stardewmapi-nx-toolchain:20260219-rel3` (with `AOT_TRAMPOLINES=N`; the 65536 row used the script default with no trampoline env), then `stage_link.sh` with the documented vanilla hooks (`MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`, `DEFAULT_ASSEMBLY`, `LAUNCHER_LOG`, `EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c`) and the temp `svc_io_redirect=true` overlay `aot_config.ini` (copied from `bringup-v3/work-ntramp/build/prepare/overlay/romfs/aot_config.ini`) so managed stdout/stderr appears in the NeXium log. Repo state for every link: HEAD `1e7adbe`, working-tree `src/native` unchanged until after the last link (other agents' `io_util.c` edit landed at 05:47 local, after all links). Boot: NeXium 0.1.0 `nexium.exe <nro>`, isolated `NEXIUM_DATA_ROOT`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, fresh `logs/nexium-*.log` per run, own PID killed after the `Emulation complete` marker, `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` removed before/after.

ALL AOT runs compiled `231,833 / 232,629` methods (796 skipped), 71/71 RomFS MVID+SHA matched, 71 modules; link: 71 objects, 0 undefined, romfs 73 files.

| `ntrampolines` | source | AOT objects (B) | Δ objects | AOT `.text` (B) | CoreLib `.text` (B) | NRO (B) | ELF `.text` (B) | ELF `.bss` (B) | XNBs opened | NeXium result |
| ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| 4096 | v3 baseline (retained; separate link, `f546c9b1…`) | 356,445,776 | 0 | 96,597,280 | 14,082,504 | 225,442,684 | 107,329,520 | 2,673,672 | 8 | **FAIL**: `Ran out of trampolines of type 0 in 'romfs:/System.Private.CoreLib.dll' (limit 4096)` at `Data/Weapons.xnb` |
| 4608 | `AOT_TRAMPOLINES=4608` | 356,509,264 | +63,488 | 96,611,616 | 14,096,840 | 225,458,396 | 107,343,856 | 2,681,864 | 51 | PASS: through `Characters/Farmer/pants.xnb`, then GPU OOM (`addr=0x4c`, SGen assertion) |
| 5120 | `AOT_TRAMPOLINES=5120` | 356,572,752 | +126,976 | 96,625,952 | 14,111,176 | 225,470,684 | 107,358,192 | 2,690,056 | 51 | PASS: then GPU OOM (null-pc halt) |
| 6144 | `AOT_TRAMPOLINES=6144` | 356,699,728 | +253,952 | 96,654,624 | 14,139,848 | 225,499,356 | 107,386,864 | 2,706,440 | 51 | PASS: then GPU OOM (SGen assertion) |
| 8192 | `AOT_TRAMPOLINES=8192` | 356,953,680 | +507,904 | 96,711,968 | 14,197,192 | 225,556,700 | 107,444,208 | 2,739,208 | 51 | PASS: then GPU OOM (SGen assertion) |
| 16384 | `AOT_TRAMPOLINES=16384` | 357,969,488 | +1,523,712 | 96,941,344 | 14,426,568 | 225,786,076 | 107,673,584 | 2,870,280 | 51 | PASS: then GPU OOM (SGen assertion) |
| 32768 | `AOT_TRAMPOLINES=32768` | 360,001,104 | +3,555,328 | 97,400,096 | 14,885,320 | 226,244,828 | 108,132,336 | 3,132,424 | 51 | PASS: then GPU OOM (null-pc halt) |
| 65536 | **default** (no trampoline env) | 364,064,336 | +7,618,560 | 98,317,600 | 15,802,824 | 227,162,332 | 109,049,840 | 3,656,712 | 51 | PASS: then GPU OOM (SGen assertion) |

Every PASS row hit the identical GPU OOM signature (`[null-deref] addr=0x4c` three times per run, `x3=0xa14000` at the second one, i.e. the `Characters/Farmer/pants.xnb` staging upload `MGG_Texture_SetData` → `VmaAllocator_T::Map`), ending either in `* Assertion at ... sgen-alloc.c:409` (4608, 6144, 8192, 16384, 65536) or in a `[null-pc] halting emulation for diagnosis` (5120, 32768) — the same two downstream endings as v3 runs 3/4. Zero `Ran out of trampolines` occurrences in any PASS run. 4096 fails at 8 XNBs, 4608 is the smallest tested value that completes the 51-XNB load, so the observed demand at the `pants.xnb` point lies in `(4096, 4608]`.

The 65536 sizes match the v3 temp `ntrampolines=65536` AOT (`bringup-v3/work-ntramp/build/aot`: total objects 364,064,336 B, `.text` 98,317,600 B, CoreLib object 58,877,544 B / `.text` 15,802,824 B); only the linked NRO SHA differs because the build `--version` string differs (`0.1.0-tramp-default` here vs `0.1.0-bringup-v3-ntramp-diagnostic`; v3 NRO 227,162,332 B `f8d0492170d35ab6c6e93cedd9024766cb7988609e439d6dfd59b628cb5ef570`). AOT object SHA-256s differ between workdir paths (paths are embedded in the objects), sizes/totals are identical.

### NRO artifacts (my temp runs)

| `ntrampolines` | NRO bytes | NRO SHA-256 |
| ---: | ---: | --- |
| 4608 | 225,458,396 | `b3ce37fb66afa6c30f3124f67fe2567682eb7e135bc75f795917a20302ba720a` |
| 5120 | 225,470,684 | `f6ea75483521a10c89a1f6507a236c29a9578c529869072dd7ee0d6de9cced96` |
| 6144 | 225,499,356 | `82883e34d79f7a4da5ba39dba349510293f01fbd85de9061912a942cd8be4129` |
| 8192 | 225,556,700 | `55ccb68f27baa4cd94ba5ac71fa24fd9992e69bfce96418071f443063a7e34e0` |
| 16384 | 225,786,076 | `0c208a845c582f1591ee5d0f77f839f7e7c26a4757ce1f9d3c319bd54911b048` |
| 32768 | 226,244,828 | `e71db929de2363ffa4a7d5a656f0738dada93905c169aa42c3270de6d2d72ded` |
| 65536 (default) | 227,162,332 | `5f153efdef76b880714f56588bf69785c78adb56a4d113741b9185e69af3b539` |
| 65536 (`hello.dll`, no hooks, version `0.1.0-hello-tramp`) | 63,184,580 | `9a9a7f69c3cf4730aea0436f33a5465ad901516dd76c8da0f0ac702b62b2ce4e` |

---

## 5. Exact commands

Validation/dry-run matrix (inside the image; `/tests/test_aot_flags.sh`, uses `--assemblies-dir /opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64 --assemblies System.Collections.dll --dry-run`):

```sh
docker run --rm --platform linux/amd64 \
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/trampolines:/workdir" \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/trampolines/scripts:/tests:ro" \
  stardewmapi-nx-toolchain:20260219-rel3 bash /tests/test_aot_flags.sh
```

Observed: default → `ntrampolines=65536 [default]`, effective `...,ntrampolines=65536`, exit 0; `AOT_FLAGS=...,ntrampolines=32768` → `ntrampolines=32768 [AOT_FLAGS]`, effective once, exit 0; `AOT_TRAMPOLINES=16384` → `ntrampolines=16384 [AOT_TRAMPOLINES]`, exit 0; `AOT_TRAMPOLINE_OPTIONS=nrgctx-trampolines=8192,nimt-trampolines=1024` → three pools, exit 0; `AOT_TRAMPOLINES=` → `none (mono defaults)`, exit 0; `AOT_TRAMPOLINES=65536` + `AOT_FLAGS=...,ntrampolines=65536` → accepted, exit 0. Rejected with exit 1: `AOT_TRAMPOLINES=abc`, `AOT_TRAMPOLINES=0`, `AOT_FLAGS=full,static,ntrampolines=abc`, `AOT_TRAMPOLINE_OPTIONS=bogus=1`, and the conflicting pair `AOT_TRAMPOLINES=32768` vs `AOT_FLAGS=full,static,direct-icalls,direct-pinvoke,ntrampolines=65536` (error text e.g. `conflicting ntrampolines values: 65536 (from AOT_FLAGS) vs 32768 (from AOT_TRAMPOLINES); set it in only one place`).

Vanilla AOT (repeat per N; add `-e AOT_TRAMPOLINES=N` for the non-default rows; the default row omits it):

```sh
docker run --rm --platform linux/amd64 \
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/trampolines/work:/workdir" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir
```

Vanilla link (out-dir per variant):

```sh
docker run --rm --platform linux/amd64 \
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/trampolines/work:/workdir" \
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/trampolines/inputs:/inputs:ro" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir \
  -e MGRUNTIME_LIB_DIR=/inputs/mgruntime -e MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include \
  -e VULKAN_LIB_DIR=/inputs/turbo/lib -e VULKAN_HEADERS_DIR=/inputs/vulkan-headers \
  -e "DEFAULT_ASSEMBLY=/Stardew Valley.dll" -e "LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log" \
  -e "EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c" \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --out-dir /workdir/build/link-default --version 0.1.0-tramp-default
```

NeXium boot (PowerShell harness `trampolines/scripts/boot_nexium.ps1`, own copy; isolated data root, svc-log overlay in the NRO):

```powershell
$env:NEXIUM_DATA_ROOT = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\trampolines\nexium-data'
$env:NEXIUM_DIAG = 'lite'
$env:NEXIUM_LOG_LEVEL = 'debug'
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\boot_nexium.ps1 `
  -Nro work\build\link-default\StardewMAPI-nx.nro `
  -DataRoot nexium-data -OutDir boot -Tag default -WaitSeconds 45
```

The harness waits for foreign `nexium` processes (another agent's run) before starting, removes `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` before/after, polls the newest `nexium-data/logs/nexium-*.log` for `Emulation complete`, stops only its own PID, copies the log to `boot/nexium-<tag>.log`, and extracts `OutputDebugString`, XNB `OpenFile` lines and error lines.

Hello e2e (no hooks, own overlay `aot_config.ini` copied from the earlier hello run: `default_assembly = /hello.dll`, `file_io_redirect = sdmc:/switch/StardewMAPI-nx/hello-link.log`, `exit_process_on_end = true`):

```sh
docker run --rm --platform linux/amd64 -v ".../StardewMAPI-nx:/repo:ro" -v ".../trampolines/hello-work:/workdir" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir --assemblies-dir /repo/native/hello/App/bin/Debug/net9.0 --assemblies hello.dll
docker run --rm --platform linux/amd64 -v ".../StardewMAPI-nx:/repo:ro" -v ".../trampolines/hello-work:/workdir" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir -e DEFAULT_ASSEMBLY=/hello.dll \
  -e LAUNCHER_LOG=sdmc:/switch/StardewMAPI-nx/hello-link.log stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version 0.1.0-hello-tramp
# then boot hello-work/build/link/StardewMAPI-nx.nro with the same harness (Tag hello, 25 s)
```

`hello-link.log` (after boot): `stardewmapi-nx: mono_jit_exec`, `Hello from StardewMAPI-nx Mono AOT!`, `HELLO_AOT_NX_MARKER`, `Are we on switch? True`, `Runtime: 9.0.3`, `Sum of squares 1..10 = 385`, `stardewmapi-nx: managed Main returned`, `Terminating application`. NeXium acknowledged the applet exit but kept the guest in the applet-exit sleep loop; the harness killed its own PID after 25 s (no other `nexium` process left, migrated NRO removed).

Back-compat smoke: `stage_aot.sh --assemblies-dir <SDK net9.0-libnx framework dir> --assemblies System.Collections.dll --aot-dir /workdir/build/aot-smoke` with defaults → 5 trimmed DLLs / 5 objects, CoreLib 22,948/23,322, manifest JSON valid. With `AOT_TRAMPOLINES=8192 AOT_TRAMPOLINE_OPTIONS=nrgctx-trampolines=8192,nimt-trampolines=1024` → `mono-aot-cross` accepted the combined `--aot=full,static,direct-icalls,direct-pinvoke,ntrampolines=8192,nrgctx-trampolines=8192,nimt-trampolines=1024,outfile=...,tool-prefix=...`, compiled 22,948/23,322 (CoreLib object 34,458,552 B, `.text` 9,235,704 B), manifest `poolSizes {"ntrampolines":8192,"nrgctx-trampolines":8192,"nimt-trampolines":1024}`.

---

## 6. NeXium evidence excerpt (default `ntrampolines=65536` run, `boot/nexium-default.log`)

```text
[05:38:51.176] ... IFileSystem.OpenFile path="/stardew//Content/Data/Weapons.xnb" ...
[05:38:51.201] ... IFileSystem.OpenFile path="/stardew//Content/Data/Achievements.xnb" ...
[05:38:52.040] ... IFileSystem.OpenFile path="/stardew//Content/LooseSprites/Cursors.xnb" ...
[05:38:53.182] ... IFileSystem.OpenFile path="/stardew//Content/Maps/springobjects.xnb" ...
[05:38:53.636] ... IFileSystem.OpenFile path="/stardew//Content/TileSheets/weapons.xnb" ...
[05:38:53.647] ... IFileSystem.OpenFile path="/stardew//Content/Characters/Farmer/hairstyles.xnb" ...
[05:38:53.672] ... IFileSystem.OpenFile path="/stardew//Content/Characters/Farmer/shirts.xnb" ...
[05:38:53.756] ... IFileSystem.OpenFile path="/stardew//Content/Characters/Farmer/pants.xnb" ...
[05:38:54.082] [ERROR] [nexium_cpu::dynarmic] [null-deref] addr=0x4c size=1 val=0x0 pc=0x10622ac20 lr=0x10622ac30 sp=0x800ffee00 x0=0x4041d7d90 x1=0x0 x2=0x800ffee88 x3=0x0 x4=0x0 x5=0x0
[05:38:54.083] [ERROR] [nexium_cpu::dynarmic] [null-deref] addr=0x4c size=1 val=0x0 pc=0x106220664 lr=0x1062207ac sp=0x800ffeda0 x0=0x80 x1=0x0 x2=0x0 x3=0xa14000 x4=0x800ffedd8 x5=0x0
[05:38:54.083] [ERROR] [nexium_cpu::dynarmic] [null-deref] addr=0x4c size=1 val=0x0 pc=0x10622ac58 lr=0x10622ac64 sp=0x800ffee00 x0=0x4041d7d90 x1=0x0 x2=0x0 x3=0x0 x4=0x0 x5=0x0
[05:38:54.084] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: * Assertion at /mono-nx/dotnet_runtime/src/mono/mono/sgen/sgen-alloc.c:409, condition `*p == NULL' not met
[05:38:54.089] [ INFO] [nexium_runner::boot] Emulation complete: 22043000000 cycles, 6006 SVCs
```

The 51 opened files are: 20 `Data/*.xnb` (`BigCraftables, Objects, Crops, Characters, Pants, Shirts, Tools, Weapons, Achievements, Buildings, FarmAnimals, FloorsAndPaths, FruitTrees, Locations, LocationContexts, Pets, NPCGiftTastes, CraftingRecipes, CookingRecipes, JukeboxTracks`), 10 `LooseSprites/*.xnb` (`Concessions, birds, daybg, nightbg, shadow, Cursors, Cursors2, Cursors_1_6, Giftbox, ControllerMaps`), 5 `LooseSprites/Lighting/*.xnb`, 3 `Maps/*.xnb` (`MenuTiles, MenuTilesUncolored, springobjects`), 10 `TileSheets/*.xnb` (`animations, Objects_2, bobbers, crops, emotes, debris, Craftables, rain, BuffsIcons, weapons`) and 3 `Characters/Farmer/*.xnb` (`hairstyles, shirts, pants`). No `OutputDebugString: Ran out of trampolines` line appears in any PASS run (the 4096 baseline log in `bringup-v3/boot/nexium-run2-svc.log` has it right after `Data/Weapons.xnb`).

---

## 7. Remaining limits and TODOs

- **Trampoline demand is structural.** The consumption comes from the reflection XNB reader path (`ContentTypeReaderManager` reflection constructor + `ReflectiveReader<T>` closures/`PropertyInfo.SetValue`); activating readers via `ContentTypeReaderManager.AddTypeCreator` (another agent's `ContentReaders` work, `docs/research/xnb-effects-audit.md`) should cut specific-trampoline use substantially and may allow lowering `AOT_TRAMPOLINES` later. Re-measure after that lands and after the GPU OOM is fixed.
- **Unknown demand past the OOM.** `Characters/Farmer/pants.xnb` is where the GPU OOM stops the load; the rest of `Game1.LoadContent`, gameplay, save loading, effects and mods were not reached. 65536 is a headroom choice (~14× the observed ~4.1–4.6k), not a measured maximum. If a future run hits `Ran out of trampolines of type N` (type 0 → `ntrampolines`, 1 → `nrgctx-trampolines`, 2 → `nimt-trampolines`, 3 → `ngsharedvt-trampolines`, 4 → `nftnptr-arg-trampolines`, 5 → `nunbox-arbitrary-trampolines`), raise the matching value through `AOT_TRAMPOLINES` / `AOT_TRAMPOLINE_OPTIONS`.
- **Other pools untested for exhaustion.** Only type 0 was hit; the other five pools keep mono defaults. Raising them also grows CoreLib (both code and GOT slots), so only raise what the runtime error names.
- **Cost.** Higher `ntrampolines` grows CoreLib `.text` (28 B/trampoline in NRO), `.bss` (16 B/trampoline) and AOT objects (124 B/trampoline); 65536 costs +1.72 MB `.text`/NRO, +0.98 MB `.bss`, +7.62 MB objects vs 4096. This is small relative to the current GPU/guest OOM budget but not free.
- **`--aot-dir` path caveat (pre-existing).** The link workaround `src/native/aot-method-tables.ld` matches `*/aot/obj/*.o`; run with the default `<workdir>/build/aot` or keep an `aot` path component. All runs here used `/workdir/build/aot`.
- **Manifest key change.** `aotFlags` now holds the effective `--aot=` options (including trampoline pools); tooling that wants the raw `AOT_FLAGS` must read `aotFlagsRaw` / `flags.raw`.
- **Mono source provenance.** Defaults/option names were read from upstream `dotnet/runtime` `main` (the SDK ships no Mono sources) and cross-checked against the rel-3 `mono-aot-cross` strings/behavior; the mono-nx fork's exact source revision was not available in the image.

## 8. Scratch layout / reproduction artifacts

`C:\Users\DreadLord\AppData\Local\Temp\opencode\trampolines\`: `inputs/` (copy of `bringup-v3/inputs`: mgruntime, turbo/libvulkan.a, vulkan-headers, cli), `work/` (`build/patch/game/managed` + `patch/native-stubs` copied from `bringup-v3`, `build/prepare/overlay/romfs/aot_config.ini` with `svc_io_redirect = true`, `build/aot` + `build/link-<N>/` per variant), `hello-work/` (hello AOT/link), `nexium-data/` (copied Content + isolated data root), `boot/` (`nexium-<N>.log` per variant + `nexium-hello.log`), `logs/` (`aot-<N>.log`, `link-<N>.log`, `stage_*`, `aot-manifest-<N>.json`, `boot-<N>.out.txt`, `smoke*-aot-manifest.json`), `scripts/` (`boot_nexium.ps1`, `test_aot_flags.sh`, `sections.sh`), `mono-src/` (fetched upstream `aot-runtime.c`, `aot-runtime.h`, `aot-compiler.c`, `main.c`).

No `nexium` process was left running by these runs; the migrated `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` was removed; no SD card/MTP path was touched; no game files were added to the repository.

---

## 9. Hardware follow-up: IMT pool exhausted at world creation (2026-12-20)

First real-hardware run of the vanilla v5 NRO (Switch V2, HOS 23.6.0, handheld) booted to the title
screen, then crashed when creating a new world (`ErrorLogs` absent; `launcher.log` line 49):

```text
Ran out of trampolines of type 2 in 'romfs:/System.Private.CoreLib.dll' (limit 512)
```

Type 2 is `MONO_AOT_TRAMP_IMT` -> `nimt-trampolines`, whose mono default is 512. `scripts/stage_aot.sh`
now ships built-in defaults for every pool (explicit `AOT_FLAGS` tokens or `AOT_TRAMPOLINE_OPTIONS`
still override them):

| Pool | mono default | new default |
| --- | ---: | ---: |
| `ntrampolines` (type 0, specific) | 4096 | 65536 (unchanged) |
| `nrgctx-trampolines` (type 1) | 4096 | 16384 |
| `nimt-trampolines` (type 2) | 512 | 65536 |
| `ngsharedvt-trampolines` (type 3) | 512 | 4096 |
| `nftnptr-arg-trampolines` (type 4) | 128 | 2048 |
| `nrgctx-fetch-trampolines` | 128 | 2048 |
| `nunbox-arbitrary-trampolines` (type 5) | 256 | 4096 |

Measured cost for the vanilla 72-module build (`stage_aot.sh`): objects 369,770,096 -> 380,645,736 B
(+10.9 MB), AOT `.text` 99,793,016 -> 104,216,376 B (+4.42 MB), NRO 229,932,752 -> **234,897,104 B**
(SHA-256 `18d79caa27c44f4f17c63bdea2faa7b7fb1fe938142fdbdbb1e2252b1d9ed8cd`, hardware config
`file_io_redirect`). AOT methods unchanged (235,556/236,352). The manifest `trampolines.poolSizes` and
`poolSources` record every pool as `default`. Hardware retest of world creation pending.
