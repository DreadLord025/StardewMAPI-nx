# Harmony + LLVM AOT fix and 40-100 mod scaling (CALL26, SaveSerialization, bake)

Status: **implemented and fixture-verified** (branch `work/harmony-llvm`, commit `c45477e`, merged
with `main` @ `340e816` in `a22c16a`; no full-game AOT/NSP build run). The Harmony fix is verified
by a real `stage_aot.sh --llvm --aot-dedup` + `stage_link.sh` fixture run (10 modules) and a
NeXium 0.1.0 boot; the scaling safeguards and the SaveSerialization/bake changes are verified with
host benchmarks and unit tests. A full game build with a real Harmony-using mod and hardware are
still pending (see section 7). The host scratch directory used for the benchmarks/evidence
(`%TEMP%\opencode\harmony-llvm-research`) was removed by a host temp cleanup after the runs; the
committed tests reproduce the fixture checks.

Scope: `scripts/stage_aot.sh`, `scripts/stage_link.sh`, `src/native/Makefile` (comment only),
`src/StardewMAPI.Nx.SaveSerialization/SaveJsonGenerator.cs`, `src/StardewMAPI.Nx.SaveSerialization/Cli/Program.cs`,
new `tests/native/harmony_llvm_fallback_check.sh`, new `tests/StardewMAPI.Nx.SaveSerialization.Tests/`,
`StardewMAPI-nx.sln`, this doc and the limitation note in `docs/research/harmony-stub-facade.md`.

---

## 0. TL;DR

1. **Harmony under `--llvm` works now**: `0Harmony.dll` (and any module whose file name starts with a
   digit) is compiled per module with the **standard Mono AOT backend** (no `-llvm.o` sidecar) while
   all other modules keep LLVM. `stage_aot.sh` detects it automatically, records the fallback in
   `aot-manifest.json` (`llvm.fallbackModules`, per-module `aotBackend`/`llvmFallbackReason`,
   `aot-llvm-fallback.tsv`), and still runs the LLVM dedup pool over **all** trimmed DLLs (dedup-ed
   methods are emitted as `aot_instances_*`, so a digit-named module's value-type generics pool
   safely). A compile that fails with the same GNU-as digit-symbol error (assembly metadata name
   differs from the file name) is retried with the standard backend. `stage_link.sh` validates the
   mixed main-object/sidecar set against `llvm.fallbackModules` and links it unchanged.
2. **Fixture proof**: `tests/native/harmony_llvm_fallback_check.sh` builds `0Harmony.dll` (with a
   `Box<T>` value-type generic), `Mod.dll`, `hello.dll` and an `InnerAlias.dll` whose metadata name is
   `0Inner`, runs `stage_aot --llvm --aot-dedup` + `stage_link`, then negative link checks. All pass;
   the linked NRO boots in NeXium and prints
   `HARMONY_LLVM_FALLBACK_OK result=43 box=42 last=fixture.mod|FixtureMod.Target::Run()|prefix|FixtureMod.Patch:Prefix`
   (standard-backend `0Harmony.dll` + LLVM `Mod.dll`/`hello.dll` + LLVM dedup container holding
   `0Harmony`'s `Box<int>` instance).
3. **CALL26 budget at 40-100 mods**: with `--llvm --aot-dedup --extra-library-trim` the fixed stack is
   **60.4 MB AOT `.text`** (measured, NPCMapLocations build) leaving ~62.5 MB conservative headroom.
   A typical small code mod costs **0.25-0.8 MB `.text`** (NPCMapLocations: 0.25 MB LLVM+dedup pass 1
   vs 2.15 MB standard AOT). Estimated fit: **40-100 mods fit while the average mod stays under
   ~0.50 MB** (100 mods: 0.3 MB avg -> ~31 MiB headroom; 0.5 MB avg -> ~11.5 MiB tight; 0.62 MB avg
   -> 0). Heavy mods and each bundled third-party library not in `mod-extras-library.txt` consume
   budget like a module (e.g. Mono.Cecil/Markdig ~1.5-3 MB each). `stage_aot.sh` now logs and
   records a `budget` estimate (warning at <12 MiB, critical at <4 MiB) with the largest extra
   modules, and `stage_link.sh` measures the real ELF `.text` + `.mono_aot_method_tables` and writes
   a `call26` block with measured headroom/status (warn at <8 MiB / over).
4. **SaveSerialization scales linearly and is fast**: 100 synthetic mods with 2 save-data subclasses
   each -> 482 types (+200), 17,781 members (+10,000), 13.75 MB generated source, **0.56 s**
   generator, 7.6 s build, 2.99 MB `SaveSerialization.dll` (from 1.55 MB at 0 mods; ~+2.6 MB estimated
   AOT `.text` at 100 such mods). Fixed: `--mod` duplicate entries, same-file-name helper assemblies
   being dropped, native DLLs probed as mod assemblies, duplicate public types indexed/warned,
   O(models x types) derived-type scan replaced by an indexed BFS (byte-identical output), and
   result/CLI stats. 5 new unit tests.
5. **Bake/catalog/proxies/patcher at 100 mods**: linear and fast (Patcher `plan` 0.28 s, baking
   catalog + API-proxy scan 2.13 s for 100 mods; duplicate UniqueID is a hard error, directory
   collisions handled). Remaining caveat: `stage_bake.sh`/`stage_aot.sh` dedup extra inputs by
   **file name** only, so two mods bundling different assemblies with the same file name keep only
   the first (see section 6.3).

---

## 1. Root cause of the 0Harmony + LLVM failure (evidence)

Mono LLVM AOT static-link mode names per-method symbols `<assembly-name>_<type>_<method>`, not
`mono_aot_...`:

- `src/mono/mono/mini/aot-compiler.c`: `get_assembly_prefix()` returns the raw assembly name;
  `mono_aot_get_method_name()` (static-link branch) returns
  `g_strdup_printf ("%s_%s", llvm_acfg->assembly_name_sym, debug_sym)` where
  `assembly_name_sym = mono_fixup_symbol_name ("", get_assembly_prefix (image), "")`.
  `mono_fixup_symbol_name` (`src/mono/mono/metadata/native-library.c`) keeps `[0-9A-Za-z]` verbatim,
  maps `_ . - + < >` to `_` and other bytes to `_XX_`; a **leading digit is kept**.
- The LLVM sidecar (`<module>-llvm.o`) defines `0Harmony_HarmonyLib_Harmony_PatchAll`; the main
  object's `.data.rel.ro` `method_addresses` table emitted by `mono-aot-cross` contains
  `bl 0Harmony_HarmonyLib_Harmony_PatchAll`, and GNU as rejects any symbol starting with a digit.

Reproduced directly in the toolchain image with a 3.5 KB synthetic `0Harmony.dll`
(`harmony-llvm-research/exp1.sh`, source `exp1`-era scratch):

```
/scratch/out/obj/0Harmony/tmp/temp.s:26: Error: unexpected characters following instruction at operand 1 -- `bl 0Harmony_Fixture_F_Add_int_int'
/scratch/out/obj/0Harmony/tmp/temp.s:27: Error: unexpected characters following instruction at operand 1 -- `bl 0Harmony_Fixture_F_Run'
AOT of image /scratch/out/inputs/0Harmony.dll failed.   (Compiled: 9/9)
```

The same assembly with the standard backend succeeds (`Linking symbol: 'mono_aot_module_0Harmony_info'`,
symbols prefixed `mono_aot_...`), and a module named `Other.dll` compiles under LLVM. The earlier
full-build failure (final-builds evidence v2) was the same error on `0Harmony_Microsoft_CodeAnalysis_EmbeddedAttribute__ctor`
etc., and is why `stage_bake.sh` already ships `0Harmony.dll` only when a mod references
`0Harmony`/`HarmonyLib` (commit `e4482cc`). That skip remains unchanged and still applies to
non-Harmony builds; Harmony-using mods now go through the fallback below.

### 1.1 Options considered

| Option | Verdict |
|---|---|
| (a) per-module standard-backend fallback for digit-leading modules | **Chosen.** Local, no runtime/linker change, verified end-to-end; only the affected module loses LLVM codegen. |
| (b) sanitize/escape LLVM symbol names | Rejected: names are baked into both the `llc` object and the main object's `method_addresses` asm by `mono-aot-cross`; would need an SDK/mono rebuild (or fragile binary/asm post-processing) and a matching linker symbol alias. |
| (c) rename the `0Harmony` assembly | Rejected: changes assembly identity/version binding for every Harmony-using mod and SMAPI's runtime bridge lookup (`"HarmonyLib.HarmonyRuntimeBridge, 0Harmony"`). |

### 1.2 Dedup pool with a digit-named module (verified safe)

The LLVM dedup pool pass (`--llvm ... dedup-include=aot-instances.dll`) still runs over **all**
trimmed DLLs including fallback modules. Deduplicated value-type generic instances are emitted into
the container with an `aot_instances_` prefix regardless of origin, so no digit-leading symbol is
produced. Verified directly in the toolchain image (`harmony-llvm-research/exp2.sh`): a synthetic
`0Harmony.dll` defining `Box<T>` plus `Other.dll` using `Box<int>` gave
`Adding 2 dedup-ed methods. Compiled: 7/7`; `nm aot-instances.dll-llvm.o` shows
`aot_instances_Fixture_Box_1_T_INT_Get` / `..._ctor_T_INT` and no `0Harmony_*` symbol. The fixture
test asserts the same with `Box<int>` from its `0Harmony.dll`
(`aot_instances_HarmonyLib_Box_1_T_INT_Get` in the dedup sidecar, absent from the exclude list).

---

## 2. Implementation: Harmony / LLVM fallback

### 2.1 `scripts/stage_aot.sh`

- New `llvm_module_fallback_reason <base>`: in `--llvm` mode a module whose file name stem starts
  with a digit (`0Harmony.dll`, `1Mod.dll`, ...) is compiled with the standard backend
  (`$MONO_AOT_CROSS` without `--llvm`, no `llvm-outfile`/sidecar, same `AOT_PASS1_FLAGS` incl.
  `dedup-skip` when `--aot-dedup` is on).
- **Retry safety net**: if an LLVM compile still fails and its log contains the exact GNU-as error
  `Error: unexpected characters following instruction at operand 1 -- \`bl [0-9]`, the module is
  retried once with the standard backend (covers metadata assembly names that differ from the file
  name; the original failure is kept in the module log with a retry marker). Other failures abort
  as before.
- Fallback modules are recorded in `aot-llvm-fallback.tsv` (`<name><US><reason>`), counted in
  `LLVM_FALLBACK_COUNT`, logged (`mono-aot-cross (standard backend, LLVM fallback): ...`, final
  `LLVM AOT: ...; LLVM fallback ...: N module(s) [...]`), and in `aot-manifest.json`:
  - `inputs[]`/`modules[]`: `aotBackend: "llvm"` or `"mono"` (LLVM-mode manifests only; standard
    manifests are unchanged), `llvmFallbackReason` for fallback modules, no
    `llvmObject*`/`llvmTextBytes` fields on fallback modules (`textBytes` = main `.text`).
  - `llvm.fallbackCount`, `llvm.fallbackModules: [{fileName, reason}]`, `totals.llvmFallbackModules`.
  - accounting: fallback main `.text` is counted in `llvm.mainTextBytes`; `totals.textBytes ==
    llvmMainTextBytes + llvmTextBytes` and `moduleTextBytes + dedupTextBytes` still hold;
    `llvm.sidecarCount`/`totals.llvmSidecars` count actual `*-llvm.o` files (LLVM modules + dedup
    container, so `modules - fallbackCount + (dedup ? 1 : 0)`).
  - `aot-llvm.tsv` has rows only for LLVM-compiled modules; manifest validation now checks
    `aot-llvm.tsv + aot-llvm-fallback.tsv` against the module list (no overlap, no missing/unknown).
- Sidecar symbol checks (`mono_aot_module_*_info`, `jit_code_start`) are skipped for fallback
  modules; their primary symbol is read from the standard `Linking symbol:` log line (with an `nm`
  fallback for `mono_aot_module_*_info`).
- Output header comment/usage/`--dry-run` text updated; dry-run prints the fallback rule.
- Safety guard for the new manifest block: `aot-llvm-fallback.tsv` is only created in `--llvm` mode.

### 2.2 `scripts/stage_link.sh`

- In LLVM mode, reads `llvm.fallbackModules` from `aot-manifest.json` with `python3` and maps each
  file name to its main object with the same stem sanitization as `stage_aot.sh`
  (`[^A-Za-z0-9_.-]` -> `_`, `obj/<safe>.o`).
- Validation replacing the old strict 1:1 sidecar count check:
  - every `*-llvm.o` must have its `.o` (unchanged);
  - every main `.o` must have its `-llvm.o` **or** be a listed fallback module (else error
    `main AOT object without its LLVM sidecar: ...`);
  - every listed fallback object must exist and must **not** have a `-llvm.o` (else error
    `... listed in llvm.fallbackModules but has an LLVM sidecar ...`);
  - a manifest with `llvm.enabled` but zero sidecars is still rejected.
- `link-manifest.json`: `llvm.fallbackModules: [...]` added when non-empty (pure-LLVM manifests
  stay byte-compatible in shape), plus a note; log line shows main/sidecar/fallback counts.
- `src/native/Makefile`: no functional change needed (it links `obj/*.o` as a whole and adds
  `aot-method-tables-llvm.ld` when any sidecar exists); comment updated to describe fallback
  modules without sidecars.

### 2.3 Relationship to `stage_bake.sh`

`stage_bake.sh` (commit `e4482cc`) only adds `0Harmony.dll` to `aot-inputs` when a mod DLL mentions
`0Harmony`/`HarmonyLib`; this is unchanged and remains correct: non-Harmony builds never pull the
facade into ILLink/AOT; Harmony-using builds include it as a reference library
(`mod-extras-library.txt`), ILLink keeps the reachable facade members, and `stage_aot.sh` now
compiles the `0Harmony` module with the standard backend. `mod-extras-roots.xml` already
preserves the reflection-only Harmony plan bridge types.

---

## 3. Fixture verification (Harmony + LLVM fallback)

New regression script: `tests/native/harmony_llvm_fallback_check.sh` (same pattern as
`tests/native/aot_dedup_check.sh`; runs inside `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`).

Fixture built in Docker with the .NET 9 SDK:
- `0Harmony.dll`: HarmonyLib-like facade: attributes, `Harmony.PatchAll()`/`UseBox(int)`,
  `HarmonyRuntimeBridge.Report(string,string,string,string)`, `struct Box<T> { T v; T Get(); }`.
- `Mod.dll`: references `0Harmony`; `Run()` calls `PatchAll()` and `UseBox(41)` -> 43.
- `hello.dll`: console app calling `ModEntry.Run()`, prints result/box/last bridge call.
- `InnerAlias.dll`: standalone assembly whose **metadata name is `0Inner`** (compiled as
  `0Inner.dll`, copied as `InnerAlias.dll`) -> exercises the retry safety net.
- Layout: `--assemblies-dir` has only `hello.dll`; `--extra-assemblies-dir` has `Mod.dll`,
  `0Harmony.dll`, `InnerAlias.dll`.

Result (final run `test4`, scratch `harmony-llvm-research/test4`):

```
[stage_aot] mono-aot-cross (standard backend, LLVM fallback): 0Harmony.dll -> obj/0Harmony.o [module name '0Harmony' starts with a digit: ...]
[stage_aot]   0Harmony.dll: compiled 14/14 (skipped 0), object 11912 B, .text 2176 B (standard backend, LLVM fallback; no -llvm.o sidecar), 62 ms
[stage_aot] WARN: LLVM AOT failed for InnerAlias.dll with GNU-as digit-leading method symbols; retrying with the standard Mono AOT backend
[stage_aot]   InnerAlias.dll: compiled 1/1 (skipped 0), object 4696 B, .text 64 B (standard backend, LLVM fallback; no -llvm.o sidecar), 47 ms
[stage_aot] AOT dedup pool: aot-instances.dll -> obj/aot-instances.dll.o + obj/aot-instances.dll-llvm.o; added 10703 methods, compiled 9810/9821 (skipped 11), ..., .text 2838160 B, 51008 ms; symbol mono_aot_module_aot_instances_info
[stage_aot] CALL26 budget (estimated): AOT .text 13463484 B, estimated ELF .text 24063484 B + method tables ~110493 B, estimated headroom 110043751 B (~104 MiB) of 134217728 B, status ok
[stage_aot] objects: 20 (11 main + 9 LLVM sidecars; 2 main object(s) from standard-backend fallback modules have no sidecar), ...
[stage_aot] LLVM AOT: 9 module(s) via .../mono-aot-cross (...) [includes dedup container]; LLVM fallback (standard Mono AOT backend, no -llvm.o sidecar): 2 module(s) [0Harmony.dll, InnerAlias.dll]
```

Assertions in the script (`assert.py`):
- 10 modules: `0Harmony.dll` and `InnerAlias.dll` have `aotBackend=mono`, `llvmFallbackReason`, no
  `llvmObject*`, `obj/<stem>.o` exists and `obj/<stem>-llvm.o` does **not**; the other 8 modules
  (incl. `hello.dll`, `Mod.dll`) have `aotBackend=llvm`, `llvmObject=obj/<stem>-llvm.o` and positive
  main+LLVM text.
- `llvm.fallbackCount == 2`, `totals.llvmFallbackModules == 2`, `llvm.sidecarCount == 9` (7 LLVM
  modules + dedup container + ... = modules - 2 + 1), `aot-llvm.tsv` has 8 rows and no `0Harmony`/
  `InnerAlias`, `aot-llvm-fallback.tsv` has exactly the 2 fallback modules.
- dedup container: `obj/aot-instances.dll[-llvm].o`, `addedMethods > 0`, `aot_instances_HarmonyLib_Box_1_T_INT_Get`
  is defined in the LLVM dedup sidecar, no digit-leading symbol; `0Harmony.o` defines
  `mono_aot_module_0Harmony_info` and `mono_aot_0Harmony_*` symbols; `Mod-llvm.o` defines
  `Mod_FixtureMod_ModEntry_Run`.
- totals: `textBytes 13,463,484 = llvmMainTextBytes 8,192,768 + llvmTextBytes 5,270,716 =
  moduleTextBytes + dedupTextBytes`; `budget.status == ok`, largest extras list has `0Harmony.dll`
  with `aotBackend=mono` and `Mod.dll` with `aotBackend=llvm`.
- `stage_link.sh` (mixed set, `DEFAULT_ASSEMBLY=/hello.dll`): NRO 56,065,944 B with `NRO0` at 0x10;
  `link-manifest.json` `aotObjects=11`, `llvm.sidecars=9`, `llvm.fallbackModules=["0Harmony.dll","InnerAlias.dll"]`,
  `call26: {textBytes: 17567232, methodTablesSection: ".mono_aot_method_tables", tablesEnd: 17678940, headroomBytes: 116538788, status: "ok"}`;
  link map contains `mono_aot_module_0Harmony_info`, `mono_aot_module_Mod_info`,
  `aot_instances_HarmonyLib_Box_1_T_INT_Get`, `Mod_FixtureMod_ModEntry_Run`.
- Negative link checks (all fast, fail before `make`):
  - delete `obj/hello-llvm.o` -> `main AOT object without its LLVM sidecar` (fail as expected);
  - add `obj/0Harmony-llvm.o` -> `listed in llvm.fallbackModules but has an LLVM sidecar`;
  - remove `0Harmony.dll` from `llvm.fallbackModules` in the manifest -> `main AOT object without its LLVM sidecar`.

**NeXium 0.1.0 boot** of that NRO (host, isolated `NEXIUM_DATA_ROOT`,
`nexium-patched-dynarmic.exe`; scratch `harmony-llvm-research/boot/launcher-fixture.log`):

```
stardewmapi-nx: Loading assembly /hello.dll
stardewmapi-nx: mono_jit_exec
HARMONY_LLVM_FALLBACK_OK result=43 box=42 last=fixture.mod|FixtureMod.Target::Run()|prefix|FixtureMod.Patch:Prefix
stardewmapi-nx: managed Main returned
```

This exercises: standard-backend `0Harmony.dll` AOT code (`PatchAll`, `Report`, `UseBox`), the
LLVM-compiled `Mod.dll` calling into it, LLVM-compiled `hello.dll`, the LLVM dedup container
supplying `0Harmony`'s `Box<int>` methods across modules, and registration of the retry-fallback
module (`0Inner`) in `mono_aot_modules.h`.

Real facade size note (not a full build): compiling the real 74,752 B `0Harmony.dll` facade
(3,814 compiled methods when fully rooted) with the standard backend in the toolchain image gives
`.text = 1,161,192 B` (object 3,073,656 B). With `--extra-library-trim` only reachable facade
members are kept, so a Harmony-using mod adds roughly ~0.3-1.2 MB AOT `.text` for the facade
(~2% of the 62.5 MB headroom).

Full test wall time: ~2.5-3 min (10 modules, LLVM CoreLib dominates; dedup pass ~50 s; link ~15 s).

---

## 4. CALL26 / AOT `.text` scaling for 40-100 code mods

### 4.1 Measured anchors

From the final LLVM+dedup mod build (`final-builds/EVIDENCE-json-llvm-dedup-v2.md`, manifest
`final-builds/mods/work/build/aot/aot-manifest.json`; the workdir manifest is a v3 rerun at
60,423,148 B AOT `.text`, +8.5 KB):

| Metric | Standard AOT (NPCMapLocations, 81 modules, no dedup, no LLVM) | **LLVM + dedup + extra-library-trim (82 modules)** |
|---|---:|---:|
| AOT `.text` | 121,500,256 B | **60,414,652 B** (main 16,797,840 + LLVM 43,616,812) |
| - modules | 121,500,256 | 46,539,736 |
| - dedup container (`aot-instances`, LLVM) | n/a | 13,874,916 (main 655,400 + LLVM 13,219,516) |
| of which extras (8 modules) | 13,496,312 | **2,548,840** |
| - `StardewModdingAPI.dll` | 4,778,768 | 1,178,400 |
| - `Newtonsoft.Json.dll` | 2,512,120 | 907,536 |
| - `NPCMapLocations.dll` (162 KB mod, 775 methods) | 2,147,376 | **251,096** |
| - `SMAPI.Toolkit.dll` / `TMXTile.dll` / `BakedMods.dll` / `ModContent` / `CoreInterfaces` | 1,574,656 / 205,504 / 1,138,088 / 1,139,264 / 536 | 67,036 / 62,376 / 46,708 / 34,632 / 1,056 |
| ELF `.text` | 132,030,608 B | 71,085,072 B |
| `.mono_aot_method_tables` | 1,213,908 B | 657,272 B |
| CALL26 headroom | 0.91 MiB actual / ~0.93 MiB at tables end | **65.3 MB actual max-disp / 62.46 MB conservative (tables end 71,756,288 B)** |
| NRO | 265,459,488 B | 145,124,496 B |
| AOT wall (dedup pass) | 165 s (-) | 647 s (230 s) |

The "full 105-module" standard build (`mod-link/work-full`, extras include `0Harmony` 1.24 MB,
Mono.Cecil 3.19 MB, Markdig 3.19 MB, Newtonsoft.Json.Bson 1.91 MB, System.Net.Http.Formatting
1.73 MB, Pathoschild.Http.Client 1.40 MB, Mono.Cecil.Pdb 1.41 MB) reaches 149,034,568 B `.text`
and cannot link with GNU ld. That shows why `--extra-library-trim` + `--minimal-aot-inputs` +
dedup are assumed for the 40-100 mod plan.

### 4.2 Extrapolation (same fixed stack: game + SDK + SMAPI + `--llvm --aot-dedup --extra-library-trim`)

Model (calibrated on the two builds above; matches `stage_aot.sh`'s estimate):
`est_elf_text = aot_text + 10,600,000` (native runtime + launcher `.text`; measured 10.53-10.67 MB);
`method_tables = 4.5 B * compiled_methods` (measured 4.31-4.43 B/method);
`headroom = 134,217,728 - est_elf_text - method_tables`; thresholds: ok >= 12 MiB, tight 4-12 MiB,
critical < 4 MiB. Fixed base = 60.41 MB minus NPCMapLocations = 60.16 MB / 147,745 methods;
per-mod methods ~3,088/MB of own `.text`.

| Mods | avg own `.text` per mod | AOT `.text` | est. ELF `.text` | est. tables | est. CALL26 headroom | status |
|---:|---:|---:|---:|---:|---:|---|
| 40 | 0.30 MB | 72.2 MB | 82.8 MB | 0.83 MB | 48.3 MiB | ok |
| 40 | 0.50 MB | 80.2 MB | 90.8 MB | 0.94 MB | 40.5 MiB | ok |
| 40 | 0.80 MB | 92.2 MB | 102.8 MB | 1.11 MB | 28.9 MiB | ok |
| 60 | 0.50 MB | 90.2 MB | 100.8 MB | 1.08 MB | 30.9 MiB | ok |
| 60 | 0.80 MB | 108.2 MB | 118.8 MB | 1.33 MB | 13.5 MiB | ok |
| 80 | 0.50 MB | 100.2 MB | 110.8 MB | 1.22 MB | 21.2 MiB | ok |
| 80 | 0.80 MB | 124.2 MB | 134.8 MB | 1.55 MB | -2.0 MiB | critical (won't link) |
| 100 | 0.25 MB (NPCMapLocations-sized) | 85.3 MB | 95.9 MB | ~1.0 MB | 35.6 MiB | ok |
| 100 | 0.30 MB | 90.2 MB | 100.8 MB | 1.08 MB | 30.9 MiB | ok |
| 100 | 0.50 MB | 110.2 MB | 120.8 MB | 1.36 MB | 11.5 MiB | tight |
| 100 | 0.80 MB | 140.2 MB | 150.8 MB | 1.78 MB | -17.5 MiB | critical (won't link) |

Break-even average mod `.text`: for **100 mods** 0.50 MB (12 MiB headroom) / 0.62 MB (0 headroom);
for **80 mods** 0.63 / 0.78 MB; for **40 mods** 1.24 / 1.55 MB.

What the model does not include per mod:
- **Dedup pool growth**: value-type generic instances defined by a mod (`Mod.Struct<int>`) land in
  the LLVM dedup container; shared BCL/game instances (`List<int>`, ...) are already in the pool.
  Expected 0-0.2 MB for typical mods, up to ~1 MB for generic-heavy mods (not separable from the
  manifest; bounded by the same `.text` estimate when measured in a real build).
- **Bundled third-party dependencies**: every managed DLL in a mod folder becomes an `aot-inputs`
  extra and (unless listed in `scripts/aot-trim/mod-extras-library.txt` or skipped as a game/SMAPI
  filename duplicate) a root, so a bundled library costs like a module: e.g. Mono.Cecil ~1.5-3 MB,
  Markdig ~1.5-3 MB, a mod-bundled old `0Harmony`/`Newtonsoft.Json`/`SkiaSharp` is deduped by file
  name against the SMAPI/game/facade copies. `largestExtraModules` in the new `budget` block makes
  these visible.
- **SaveSerialization growth** from mods that define save-data subclasses (section 5): +1.3 MB at 50
  mods / +2.6 MB at 100 such mods estimated, inside the same budget.
- **NRO size**: 145.1 MB at 1 mod; roughly +0.5-1 MB per code mod -> 100 mods ~195-245 MB, under
  NeXium's 256 MiB loader cap only for lean sets (hardware/NSP has no such cap; see
  `docs/research/aot-size-budget.md`).

### 4.3 Safeguards implemented

`scripts/stage_aot.sh` (after all modules + dedup pool, before manifest):
- bash estimate + log line `CALL26 budget (estimated): AOT .text ..., estimated ELF .text ... + method tables ~..., estimated headroom ... B (~N MiB) of 134217728 B, status ok|tight|critical`.
- `warn` at `tight` (<12 MiB) and `critical` (<4 MiB), naming the levers; manifest note on tight/critical.
- `aot-manifest.json` new top-level `budget`:
  `call26WindowBytes`, `aotTextBytes`, `nativeElfTextBytesAssumed` (10,600,000),
  `estimatedElfTextBytes`, `estimatedMethodTableBytes`, `estimatedHeadroomBytes`,
  `estimatedHeadroomMiB`, `status`, `extrasTextBytes`, `largestExtraModules` (top 15 extras by
  `textBytes`: `fileName`, `textBytes`, `compiled`, `aotBackend`, plus `mainTextBytes`/`llvmTextBytes`
  for LLVM modules), `note`.
- The per-module log lines (`<name>: compiled ..., objects ..., .text ... (main + llvm)`) already
  existed and remain; per-module data is in `inputs[]`/`modules[]`.

`scripts/stage_link.sh` (after `make`, from the linked ELF):
- `CROSS size -A` -> `.text`, `.mono_aot_method_tables` (falls back to `.data.rel.ro` if the method
  tables script was disabled); `tablesEnd = addr + size`; `headroomBytes = 134,217,728 - tablesEnd`;
  `status`: `ok` (>=8 MiB), `tight` (<8 MiB), `over` (<0); logs the line and warns on tight/over.
- `link-manifest.json` new `call26` block: `windowBytes`, `textBytes`, `textAddress`,
  `methodTablesSection`, `methodTablesAddress`, `methodTablesBytes`, `tablesEnd`, `headroomBytes`,
  `status`.
- Note: the condition is conservative (assumes a call target at address 0); the real max |CALL26
  displacement| is slightly smaller (v2: 68.9 MB vs 71.76 MB tables end), so `status` is an early
  warning, not a linker replacement.

Existing levers (unchanged, documented for budget planning): `--llvm --aot-dedup` (largest),
`--extra-library-trim`, `--minimal-aot-inputs`, default SkiaSharp exclusion for mod builds,
trampoline pools (`AOT_TRAMPOLINE_OPTIONS`; `nimt-trampolines=65536` is ~3.6 MB), LLD/thunks
(`docs/research/mods-link-budget.md` §4, not applied).

---

## 5. SaveSerialization generator scaling

### 5.1 Benchmark (host, desktop game managed dir, synthetic mods)

Synthetic `SynthModNNN.dll` (each 3.5 KB, unique assembly identity, 2 classes derived from
`StardewValley.Object` with 5+3 public members = +2 types / +100 members per mod), one
`manifest.json` per mod folder, `--mods-dir` scan, `--tfm net9.0`. Scratch:
`harmony-llvm-research/sj/bench`, driver `harmony-llvm-research/bench_sj.py` (old = main CLI,
new = this branch).

| mods | types | members | source MB | generate s (old -> new) | build s (new) | SaveSerialization.dll (new) |
|---:|---:|---:|---:|---:|---:|---:|
| 0 | 282 | 7,781 | 6.58 | 0.49 -> 0.54 | 3.64 | 1,552,896 B |
| 10 | 302 | 8,781 | 7.29 | 0.53 -> 0.45 | - | - |
| 25 | 332 | 10,281 | 8.37 | 0.44 -> 0.41 | - | - |
| 50 | 382 | 12,781 | 10.16 | 0.50 -> 0.45 | 4.99 (old 5.23) | 2,276,864 B (old identical) |
| 100 | 482 | 17,781 | 13.75 | 0.64 -> 0.56 | 7.59 (old identical DLL) | **2,988,032 B** |

- Generation is linear and sub-second at 100 mods; source grows ~72 KB/mod, generated assembly
  ~14 KB/mod (~1.9x base DLL at 100 mods).
- NPCMapLocations itself adds **0 types / 0 members** (it defines no save-graph subclass), so the
  real 282 types / 7,781 members / 6,576,292 B source are pure game; only mods with types derived
  from save-reachable game classes (custom items/objects/NPCs/locations...) grow the generator.
- AOT cost estimate: base SaveSerialization (282 types, 1,267 methods) is 2,797,220 B `.text`
  (main 1,200,920 + LLVM 1,596,300). Scaling methods with DLL size: ~1,860 methods / ~4.1 MB at 50
  heavy mods; ~2,440 methods / ~5.4 MB at 100 (+~2.6 MB) — subtract from the CALL26 headroom when
  planning save-data-heavy mod sets. Not measured by AOT here (no full-game AOT run).
- The generated project references one `<Reference>` per mod DLL + game DLLs (build succeeded with
  0 warnings at 50 and 100 mods).

### 5.2 Issues found and fixed

`src/StardewMAPI.Nx.SaveSerialization/Cli/Program.cs`:
1. **`--mod` duplication**: `foreach (string m in mods.ToArray()) AddMod(m, "--mod")` appended full
   paths to the same list it was iterating -> every explicit `--mod` appeared twice in `mods`
   (`mods.Count` doubled; harmless only because Scanner dedups by identity). Fixed with an
   `explicitMods` copy + `mods.Clear()`.
2. **Same file name dropped distinct assemblies**: `seenModNames` deduped `--mods-dir` DLLs by file
   name, so two mods each shipping e.g. `Helper.dll` with different assembly identities lost the
   second one's types. Fixed: dedupe by full path only; `Scanner.Load` dedupes by assembly identity
   (first loaded wins, counted/reported). Scenario (`sj/mods-dup`): old CLI 286 types / 7,981
   members vs new 288 types / 8,081 members (ModB's same-named `Helper.dll` now scanned).
3. **Native/unrelated DLLs probed as mod assemblies**: `libSkiaSharp.dll`, `SDL2.dll`, ... were
   passed to the scanner (silently ignored). CLI now probes managed PE headers first (Cecil
   `ReadingMode.Deferred`, no full read), skips and reports `Skipped DLL candidates: not a managed
   assembly=N`.
4. **Statistics**: CLI prints `Assemblies: <loaded> loaded, <duplicate identity> duplicate identity
   skipped, <invalid> invalid/non-managed skipped; duplicate types skipped: <n>` after the existing
   `Scanned N mod assembly(ies)` line.
5. **Reference-directory noise**: `SaveJsonGenerator.Generate` added every `*.dll` from
   `ReferenceDirectories` to the scanner, including ~60 native/api-set DLLs and the game assembly
   itself (duplicates). It now skips non-managed DLLs (`ProjectBuilder.IsManagedAssembly`, made
   `internal`) and the game assembly path. Game-only run: `18 loaded, 0 duplicate, 0 invalid,
   duplicate types 0` and the generated source is **byte-identical** to the previous output (hash
   `CD54F5294E3B54CF...`).

`src/StardewMAPI.Nx.SaveSerialization/SaveJsonGenerator.cs`:
6. **Duplicate public types**: a later mod/assembly redefining an existing public full name was
   silently added to `_allTypes` (and could appear as a second derived candidate while
   `FindType`/`StructModels` return the first). It is now skipped from `_allTypes`, counted
   (`DuplicateTypesSkipped`) and reported once in an aggregated warning (up to 8 names/examples).
   Compiler-generated **internal** attributes (`EmbeddedAttribute`, `NullableAttribute`, ...) that
   collide in every assembly are not counted (previously would have produced noise on every game
   reference DLL). Verified: distinct `ModADup` redefining `ModA.MyItemA` -> warning
   `Skipped 1 duplicate type(s) ...: ModA.MyItemA`, type count unchanged; two `EmbeddedAttribute`
   assemblies -> count 0.
7. **Duplicate assembly identities**: counted (`AssembliesSkippedDuplicate`) and reported in one
   aggregated warning (`... : SynthMod001`), first loaded wins.
8. **Derived-type scan**: `Scanner.DerivedTypes` used to walk every loaded type per emitted base
   type (O(models x allTypes x base-chain depth)). Replaced by a direct-derived index built once
   (`Dictionary<TypeDefinition, List<TypeDefinition>>`, abstract intermediates traversed but not
   returned) plus BFS, then sorted by original `_allTypes` order so the emitted source is
   byte-identical to the old implementation. Verified on the 282-type game run (identical source
   hash) and on the 100-mod synthetic benchmark (types/members identical, slightly faster).
9. Result record gained `AssembliesLoaded`, `AssembliesSkippedDuplicate`, `AssembliesSkippedInvalid`,
   `DuplicateTypesSkipped`.

### 5.3 Unit tests

New `tests/StardewMAPI.Nx.SaveSerialization.Tests` (added to `StardewMAPI-nx.sln` under `tests`;
xunit + Mono.Cecil; synthetic game/mod assemblies built in memory/Cecil, no game files):
`DerivedTypes_IncludeDirectAndDeepModTypes_ThroughAbstractIntermediate`,
`DuplicateAssemblyIdentity_IsCountedSkippedAndWarned`,
`DuplicatePublicType_IsCountedSkippedAndWarned_CompilerGeneratedInternalTypesIgnored`,
`SameFileName_DifferentAssemblies_BothLoaded`,
`Generator_IsDeterministic_AndReportsLoadedAssemblyCount` — **5/5 pass**
(`dotnet test tests/StardewMAPI.Nx.SaveSerialization.Tests/... -c Release`).

---

## 6. Mod staging, baked catalog, analyzers/proxies at 40-100 mods

### 6.1 Measured (host, main-repo CLIs, synthetic 100-mod sets)

| Step | Input | Wall | Output |
|---|---|---:|---|
| `StardewMAPI.Nx.Patcher.Cli plan` | 100 `SynthModNNN.dll` | **0.28 s** | 0 patches, 100 owners mapped to `synth.mod.NNN` |
| `stardewmapi-nx-baking generate` (catalog + API proxies, `--no-bootstrap`) | 100 real NPCMapLocations copies (unique IDs, 162 KB DLL each) | **2.13 s** | `BakedModCatalog.g.cs` 91,954 B, `GeneratedApiProxies.g.cs` 28,158 B, `baked-catalog.json` 57,373 B, `api-proxies.json` 175,609 B, `BakedMods.csproj` 3,150 B |
| Baking with synthetic non-`Mod` DLLs | 100 mods | 0.28 s, exit 1 | `ENTRY_TYPE_NOT_FOUND` per mod (expected; manifests valid after adding `Author`) |
| `stage_bake` discovery/TSV parsing | - | linear | see 6.2/6.3 |

### 6.2 Code review notes (no quadratic behaviour or collisions found)

- `stage_bake.sh` mod discovery (embedded Python) collects `manifest.json` + every `*.dll` under
  each mod folder, dedups by normalized path via a set, emits MOD/DLL TSV rows; linear.
- `python_pe_managed_stdin` reads at most 64 KB per DLL; `python_harmony_refs_stdin` reads each mod
  DLL once for the `0Harmony`/`HarmonyLib` byte check (100 mods ~ tens of MB, negligible).
- `aot_add_file` is O(1) associative-array lookup by lower-case file name + 2x SHA-256 + copy.
- `BakedModCatalogGenerator` validates manifests with hash sets: duplicate `UniqueID` ->
  hard error `DUPLICATE_MOD_ID`; missing/whitespace IDs -> `MOD_INVALID`; host directory
  collisions get a sanitized unique leaf + warning (`HOST_DIRECTORY_COLLISION` only when two mods
  map to the same directory without a unique fallback); EntryDll path resolution is per mod.
  Catalog/proxy source writers loop over mods/proxies once (100 mods -> 92 KB / 28 KB source).
- API proxy generation is driven by `GetApi<T>` calls found in mods + SMAPI (`--api-proxies`
  default); 100 identical mods produce the same small proxy set (28 KB source, 175 KB JSON); cost
  scales with distinct patched game APIs, not directly with mod count.
- Link command lines: `make` expands `$(AOT_OBJ_FILES)` = `obj/*.o` (166 objects at 82 modules;
  ~184 at 100 mods, ~4.5 KB of argv); the `mono-aot-cross` dedup pass receives all trimmed DLLs
  (~82-120 paths, ~5-8 KB) — far below `ARG_MAX`; `mono_aot_modules.h`/`aot-modules.txt` are
  O(modules) lines, registration in the launcher loops over `STATIC_MONO_SYM` entries (linear).

### 6.3 Known limitation: extra-input dedup by file name

`stage_bake.sh` `aot_add_file` and `stage_aot.sh`'s extra scan dedup extra DLLs by **file name**
(case-insensitive; game roots win, then SMAPI dir deps, then mod folders in discovery order). The
log records `AOT input duplicate skipped (<role>): <name> (<src>; already added)` /
`extra DLL skipped (duplicate file name, ...)`. Consequences:
- Good: mod-bundled copies of `0Harmony.dll`, `Newtonsoft.Json.dll`, `Mono.Cecil.dll`, `SkiaSharp.dll`,
  game DLLs or SMAPI's own dependencies cannot shadow the canonical/facade/game copies; they are
  skipped.
- Risk: two mods that each bundle **different assemblies with the same file name** (e.g. two
  different `Helper.dll`, metadata names `ModA.Helpers` and `ModB.Helpers`) keep only the first in
  `aot-inputs`; the second mod's helper is not AOT'd/linked (runtime `MissingMethod`/JIT attempt).
  Same-identity collisions are inherent (one AOT module per assembly name) and are fine. A full
  fix needs assembly-identity parsing in `stage_bake.sh` (Cecil/python metadata read) when adding
  mod DLLs; not implemented here — flagged as a remaining scaling risk for 40-100 mod sets. The
  SaveSerialization scanner (section 5) already handles both cases by identity and reports
  duplicates.

---

## 7. Integration notes for the final build

- Branch `work/harmony-llvm`: `c45477e` (based on `02af8b6`) + merge `a22c16a` of `main` @ `340e816`
  (GUI/CLI AOT-mode selector, load-phase2, switch-osk, docs, SMAPI prebuilt). The merge was clean:
  main's only change in a touched file is `LAUNCHER_SOURCES := main.c switch_saves.c switch_osk.c`
  in `src/native/Makefile`, far from the LLVM comment update; `scripts/`, `SaveSerialization`
  sources, tests and the new test project do not overlap main.
- Recommended final-build flags stay: `stage_aot.sh --llvm --aot-dedup --extra-library-trim` (and
  `--minimal-aot-inputs` in bake, default SkiaSharp exclusion) with default `AOT_FLAGS`
  (`...,nodebug`). Harmony-using mods now work under `--llvm`; non-Harmony builds still skip the
  facade in `stage_bake.sh` (`harmony.included=false`).
- Watch after each build: `aot-manifest.json` `budget.status` / `estimatedHeadroomMiB` and
  `largestExtraModules` (per-mod `.text`), and `link-manifest.json` `call26.status` /
  `headroomBytes` (measured). `tight` (<12 MiB estimated / <8 MiB measured) -> review the largest
  extras and dropped optional libraries; `critical`/`over` -> reduce mods/bundled libs or use the
  LLD/thunks route in `docs/research/mods-link-budget.md` §4.
- If a real Harmony-using mod is added for the next full build: confirm `bake.json` `harmony.included=true`,
  `aot-manifest.json` `llvm.fallbackModules` contains `0Harmony.dll` with `aotBackend=mono`, and
  `link-manifest.json` `llvm.fallbackModules`/`call26.status`. First full-game run with Harmony
  under LLVM+dedup is still unverified (fixture only).
- SaveSerialization: `--json-saves` auto-generation already scans `--mods-dir`; regenerated size /
  type count is printed (`Generated ... (N types, M members)` and the new `Assemblies:` line).
  Mods defining save-data subclasses grow both `SaveSerialization.dll` (AOT) and dispatch code;
  plan ~13 KB AOT `.text` per derived save type (est. from the 100-mod benchmark).
- Tests to run: `bash tests/native/harmony_llvm_fallback_check.sh` (toolchain image + Docker, ~3 min;
  optional `STARDEWMAPI_NX_FALLBACK_BOOT=1` + `STARDEWMAPI_NX_NEXIUM_EXE=...` boots the fixture in
  NeXium), `dotnet test tests/StardewMAPI.Nx.SaveSerialization.Tests/... -c Release`, and the
  existing `tests/native/aot_dedup_check.sh`.

## 8. Remaining risks / not verified

1. **No full-game AOT/NSP run** on this branch: the 60.4 MB / 62.5 MB headroom anchors are from
   `final-builds`, not re-measured after these edits (the changes add only a few log/manifest
   fields and a standard-backend compile for digit-named modules; AOT `.text` is unchanged for
   non-digit sets).
2. **Real Harmony-using mod through bake + ILLink + AOT + hardware**: not run. Fixture covers
   standard-backend facade code, bridge calls, cross-module `Box<int>` dedup and NRO boot in
   NeXium, but not the trimmed real facade with a real Harmony mod, `PatchAll()` attribute
   reflection under AOT, or the 2.3.x assembly-version binding caveat (see
   `docs/research/harmony-stub-facade.md` §6).
3. **CALL26 estimate vs actual**: stage_aot's estimate uses fixed 10.6 MB native overhead and
   4.5 B/method; stage_link's measured headroom is conservative (tables end vs window, not max
   relocation displacement). Both warn; GNU ld remains the final authority.
4. **SaveSerialization AOT growth** for save-data-heavy mod sets is estimated from DLL size scaling
   (not AOT-compiled here); 100 such mods could add ~2.6 MB `.text` plus the mods' own modules.
5. **Extra-input file-name dedup** (section 6.3) can drop a second mod's same-named helper assembly;
   needs an assembly-identity-aware `stage_bake.sh` fix if such mods are common.
6. **NRO size / NeXium 256 MiB cap** at 100 mods is not measured; estimate 195-245 MB for 100 code
   mods on top of 145 MB.

---

## 9. Scratch evidence index (host `%TEMP%\opencode\`, not committed)

Note: the scratch tree was removed by a host temp cleanup after verification; paths below are
historical references from the runs. The committed tests (`tests/native/harmony_llvm_fallback_check.sh`,
`tests/StardewMAPI.Nx.SaveSerialization.Tests`) reproduce the fixture/unit checks.

- `harmony-llvm-research/exp1.sh`, `exp1.log`, `out/logs/0Harmony/llvm.log`, `out/obj/0Harmony/tmp/temp.s`:
  direct LLVM failure reproduction (`bl 0Harmony_Fixture_F_Add_int_int` vs standard backend success).
- `harmony-llvm-research/exp2.sh`, `out2/logs/dedup-llvm.log`, `exp2_syms.log`: LLVM dedup pool
  with a digit-named assembly issuing `aot_instances_*` symbols.
- `harmony-llvm-research/test4-run.log`, `test4/` (scratch workdir with `aot-manifest.json`,
  `link-manifest.json`, NRO): final fixture pass (`HARMONY-LLVM-FALLBACK-CHECK: ALL PASS`).
- `harmony-llvm-research/boot/launcher-fixture.log`, `boot_fixture.ps1`: NeXium boot.
- `harmony-llvm-research/facade_measure.sh`: real 74,752 B `0Harmony.dll` standard AOT `.text`
  1,161,192 B (3,814/3,814 methods).
- `harmony-llvm-research/bench_sj.py`, `bench-old.log`, `bench-new.log`, `sj/dup-*`, `sj/mods-dup`:
  SaveSerialization generator benchmark and duplicate scenarios.
- `harmony-llvm-research/budget_table.py`: extrapolation table numbers.
- `sj/bench/plan100.*`, `bakereal100*`: Patcher/baking 100-mod benchmarks.
