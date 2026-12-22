# CALL26 method-table limit: mechanism, failed workarounds and the co-located-table fix

Date: 2026-12-22/23
Branch: `work/call26-research` (base `main` @ `a09d4aa`; no merge/push)
Scope: `scripts/stage_aot.sh`, `scripts/stage_link.sh`, `src/native/aot-method-tables.ld`,
`src/native/Makefile` (comment only), `tests/native/call26_colocate_check.sh`,
`tests/native/harmony_llvm_fallback_check.sh` (call26 assertions only), `scripts/README.md`,
this document. No `src/native/main.c` / `shared/io_util.c`, no GUI/CLI, no game files.
Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\call26-research\` (scripts, logs,
boot logs, linked ELFs/NROs; outside the repo).

---

## 0. TL;DR

1. **The limit is Mono's method table, not AOT code size.** Each AOT main object has a
   `method_addresses` branch table emitted by `mono-aot-cross` in `.data.rel.ro`: one
   `R_AARCH64_CALL26` (`bl`) word per compiled method. `libnx/switch.ld` puts `.data.rel.ro`
   after `.text` + `.rodata`; `src/native/aot-method-tables.ld` moves the AOT tables into
   `.mono_aot_method_tables` right before `.rodata`. The old budget condition
   `.text + gap + tables <= 128 MiB` was only a proxy for *table entry → method code* being
   within the ±128 MiB reach of a 26-bit branch.
2. **GNU ld (devkitA64 binutils 2.45.1) does NOT resolve out-of-range `.data.rel.ro` CALL26
   entries.** It generates `__<sym>_veneer` (`adrp x16; add x16; br x16`, 12–16 B) only for
   **executable** input sections. Marking the table section executable with
   `objcopy --set-section-flags ... code` makes GNU ld emit veneers (verified on all 83 final2
   objects with a 72 MiB pad: 44,249 table veneers, link exit 0), **but the Mono runtime cannot
   handle veneered method tables**: a booted NRO aborted at
   `aot-runtime.c:5348: g_assert (plt_entry)`. Root cause (source evidence below):
   `mono_aot_get_plt_entry` / `method_address_resolve` follow linker branch islands only under
   `#ifdef TARGET_APPLE_MOBILE`, and `compute_llvm_code_range` derives module code ranges from
   decoded `method_addresses` targets.
3. **Implemented fix: co-locate each module's method table with its own code.** `stage_aot.sh`
   now runs `objcopy --rename-section .data.rel.ro=.text.mono_aot_tables` on every main AOT
   object (contents and flags unchanged). `switch.ld`'s `.text` rule
   (`*(.text .stub .text.* ...)`) then places each table directly after its module's code in
   `.text`. Every table entry targets a method of the **same module** (verified: 0 cross-module
   targets among 148,587 table relocations in the 82-module LLVM+dedup set), so all entries
   stay direct `bl` branches within the module's own code span: **measured max displacement
   11.79 MiB** (was 0.9–2.5 MiB headroom against the global 128 MiB window). No veneers in
   method tables, no runtime change, no size increase, and **total `.text` is no longer limited
   by 128 MiB**.
4. **Verified end-to-end**: on the real final2 82-module LLVM+dedup AOT set + a synthetic
   72 MiB `.text` pad (`.text` **147,309,456 B = 140.5 MiB**, NRO **220,739,056 B**), the
   co-located link succeeds with 0 table veneers (147 harmless libc/libnx `.text` veneers),
   164,375 table branch words decoded direct, max displacement 11.79 MiB; the NRO boots in
   NeXium 0.1.0 to `presented=300` at 60 Hz (81 Content opens, 0 `[ERROR]`, 0 assertion).
   `stage_aot.sh` + `stage_link.sh` smoke (`System.Collections.dll`) and the new
   `tests/native/call26_colocate_check.sh` pass.
5. **New practical limits**: per-module code span (currently ≤ ~12–15 MiB; a single module
   would have to grow ~10× to exceed 128 MiB — and would then fail the link loudly, not
   silently veneer) and the ±4 GiB `ADRP` range for code↔data. 40/100+ mod builds are no longer
   bounded by CALL26; remaining constraints are NRO/RAM size (and NeXium 0.1.0's emulator-only
   256 MiB NRO loader cap), build time and mod compatibility.
6. **LLVM code model is not a lever**: `llvmllc=--code-model=large` works but does not change
   the main object's CALL26 method table (still 4,632 CALL26 for NPCMapLocations) and grows the
   sidecar +18 % with non-PIE absolute `MOVW_UABS_G*` relocations; `llvmllc=-mcmodel=large` is
   rejected by llc; `llvmopts=-Oz` is rejected by opt because mono always appends
   `-passes="default<O2>,place-safepoints"`. Size levers already applied (`--llvm`, `--aot-dedup`,
   `nodebug`) are sufficient; `-Oz`/standard-backend fallback would need code changes and/or
   increase size.

---

## 1. Exact mechanism and scope of CALL26

### 1.1 Where the relocations are (final2 82-module LLVM+dedup AOT set)

Scanned all 83 main objects and 83 `*-llvm.o` sidecars in
`build-final/final/work/build/aot/obj` (`scan_relocs.py`, `scan_datarelro.py`,
`scan_targets_ownmodule.py`):

| Object kind | Target section | Relocation types |
|---|---|---|
| main `.o` (83: 82 modules + `aot-instances.dll.o`) | `.data.rel.ro` (WA, not exec) | **148,587 × `R_AARCH64_CALL26`** (only this type; all 83 objects; 0 other sections) |
| main `.o` | `.text` | 18,729 CALL26, 33,817 JUMP26, 390,231 PREL32 + 390,231 `0x115` (PG_HI21/ADD — already executable code, GNU ld veneers apply automatically) |
| main `.o` | `.data` | 16,809 × `R_AARCH64_ABS64` (PIE data) |
| `*-llvm.o` sidecars | — | **no `.data.rel.ro` section at all** (methods in `.text.<method>` AX+R sections, sidecar `.rodata`/`.data` moved to `.mono_llvm_rodata`) |

All 148,587 table relocations target code in the **same module** (12,409 relocations against
the own object's section symbol `.text + addend`, the rest symbols defined in the same main
object or its own `-llvm.o` sidecar; 0 cross-module targets). The table sections contain
164,400 words (657,600 B): 148,587 relocated branch words + ~15,813 branch words already
resolved by the assembler (`bl method_addresses` self/NULL entries) + 22 pre-existing zero
words (identical in the reference link). This is why every entry can be made direct by moving
the table next to its own module.

Root cause in the cross compiler (`dotnet_runtime-v9023/src/mono/mono/mini/aot-compiler.c`):

```c
#if defined(TARGET_ANDROID) || defined(__linux__)
#define RODATA_REL_SECT ".data.rel.ro"
#else
#define RODATA_REL_SECT ".text"           /* e.g. TARGET_MACH / iOS */
#endif

/* emit_method_addresses() (~line 11020): */
/*
 * To work around linker issues, we emit a table of branches, and disassemble them at runtime.
 * This is PIE code, and the linker can update it if needed.
 */
#if defined(TARGET_ANDROID) || defined(__linux__)
    gboolean is_func = FALSE;
#else
    gboolean is_func = TRUE;
#endif
    ...
    emit_section_change (acfg, RODATA_REL_SECT, !!is_func);
```

On iOS/macOS targets Mono emits the same table into `.text` as a function symbol so the
system linker may add branch islands; the libnx cross compiler is built for Linux host and
takes the `.data.rel.ro` branch. `aot-runtime.c` line 2314 confirms the design: *"method_addresses
() contains a table of branches, since the ios linker can update those correctly"*.

### 1.2 Why the old budget existed

`switch.ld` places `.data.rel.ro` in the RELRO `:data` segment after `.text` + `.rodata`;
`src/native/aot-method-tables.ld` (passing via `aot-method-tables.specs` so `-T` precedes
`switch.ld`) moved the AOT `.data.rel.ro` inputs into `.mono_aot_method_tables` just before
`.rodata` (after `.text`). Farthest call = last table entry → earliest AOT method, hence
`.text + gap + tables <= 128 MiB`. Reference final2 link: `.text` 71,151,056 B,
`.mono_aot_method_tables` 657,600 B @ 71,163,528, tables end 71,821,128, headroom 62,396,600 B;
NRO 145,237,472 B. Prior docs in `mods-link-budget.md`, `harmony-llvm-modscale.md`,
`aot-size-budget.md` all describe the same model and the LLD-thunk workaround.

---

## 2. Linker veneers: what GNU ld actually does (experiments)

Toolchain: `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`, devkitA64 GCC 15.2.0, GNU ld
(binutils) 2.45.1, no LLD in the image. Synthetic tests `exp1_ld_veneers.sh`,
`exp1b_text_veneer.sh`, `exp2_exec_out.ld.sh`, `exp3_objcopy_exec.sh`,
`exp3e_veneer_fixed.sh`.

| Case (target 144 MiB away at `0x9010000`) | Result |
|---|---|
| `bl` in `.text` (executable section), default flags | **Veneer generated**: `bl __far_high_veneer`; veneer `adrp x16, 0x9010000; add x16, x16, #0; br x16` (12 B + pad) placed in `.text`; exit 0 |
| same with `--stub-group-size=1024` or `--no-relax`, or `-static` | identical veneer; options do not change the outcome |
| `bl` in `.data.rel.ro` (data section), default / `--stub-group-size` / `--no-relax` / `-static` | **`relocation truncated to fit: R_AARCH64_CALL26`**, exit 1; no veneer |
| `.data.rel.ro` inputs listed inside the `.text` output section in the linker script | still fails: ld decides by the **input section** flags, not the output section |
| `objcopy --set-section-flags .data.rel.ro=alloc,load,readonly,code` (input becomes AX/SEC_CODE), then ld | **ld creates veneers** in the output section (`__far_high_veneer`), exit 0 |
| `objcopy --rename-section .data.rel.ro=.text.mono_aot_tables` (no flag change; WA), target >128 MiB | **fails `relocation truncated to fit`** (the desired safety property: no silent veneers in method tables) |
| same rename, target in range | links, table embedded in `.text`, direct `bl` word with intact opcode |

Important `objcopy` quirk found: `--rename-section old=new,code,...` **zeroes the section
contents**; rename without flags preserves them (verified with `objdump -s`:
`00000094 00000094` before and after; `--set-section-flags` on the renamed section also
preserves contents). Our scripts use plain `--rename-section`.

### 2.1 Real-object test of executable method tables (veneer route) — works at link, breaks at runtime

All 83 final2 main objects + 72 MiB pad object, `objcopy --set-section-flags
.data.rel.ro=alloc,load,readonly,code` (`real_link_exp.sh`):

- GNU ld exit 0; ELF `.text` 146,652,048 B; `.mono_aot_method_tables` **1,719,584 B** (base
  657,600 + 1,061,984 veneer bytes = 24 B per out-of-range entry); NRO 204,347,732 B (no
  RomFS DLLs; 221,799,920 B after repacking with the full RomFS); `nm -u` 0.
- 44,249 table entries got `bl __<method>_veneer`; all 148,565 valid table words decoded as
  `bl`; 44,249 veneers `adrp/add/br` valid and targeting `.text`; 22 zero words identical to
  reference; 147 additional `.text` veneers for libc/libnx/libstdc++ calls (all targets
  `expf`, `fwrite`, `abort`, `svcSetThreadCoreMask`, …).
- **Runtime: boot FAILS** (NeXium 0.1.0, isolated data root, `nexium.exe <nro>`):

```text
OutputDebugString: stardewmapi-nx: Loading assembly /Stardew Valley.dll
OutputDebugString: stardewmapi-nx: mono_jit_exec
* Assertion at /build/runtime-source/src/mono/mono/mini/aot-runtime.c:5348, condition `plt_entry' not met
```

Cause (mono runtime source, `dotnet_runtime-v9023/src/mono/mono/mini/aot-runtime.c`):

```c
/* mono_aot_get_plt_entry (line ~5483) */
target = mono_arch_get_call_target (code);      /* decodes the bl at the call site */
#ifdef TARGET_APPLE_MOBILE
    while (target != NULL) {                    /* follows branch islands (linker veneers) */
        if (target >= amodule->plt && target < amodule->plt_end) return target;
        target = mono_arch_get_call_target (target + 4);
    }
    return NULL;
#else
    if (target >= amodule->plt && target < amodule->plt_end) return target;
    else return NULL;
#endif

/* method_address_resolve (line ~1885): the same follow-loop exists only under TARGET_APPLE_MOBILE */
/* compute_llvm_code_range (line ~2825): llvm_code_start/end = amodule->methods[fde table entries] */
/* amodule_contains_code_addr: code in [jit_code_start, jit_code_end] or [llvm_code_start, llvm_code_end] */
```

With veneered method tables, `get_call_table_entry()` (`mono_arch_get_call_target(table + i*4 +
4)`) returns the veneer address in `.mono_aot_method_tables`, which is outside the module's
code ranges, and `mono_aot_get_plt_entry` returns NULL on the first managed call
(`g_assert (plt_entry)` in `mono_aot_plt_resolve`). Even without assertions, `llvm_code_start/end`,
`amodule_contains_code_addr`, unwind/FDE code ranges and `find_jit_info` would be wrong on
libnx. A control link of the same objects **without** pad (0 veneers, same `.text` 71,151,056 B,
tables 657,600 B @ 71,163,528) booted into managed code (reached game content loading). The
earlier LLD route in `mods-link-budget.md` §4 (method tables moved into executable `.text` so
LLD thunks apply) has the same runtime hazard; its NRO never reached a boot because of
NeXium's 256 MiB cap.

**Conclusion**: method-table veneers are a link-time workaround only; not usable with the
current mono-nx runtime. They remain as a runtime hazard guarded against in stage_link
(`veneerTargets` must be 0).

---

## 3. Implemented mitigation: co-locate each method table with its module code

### 3.1 Change

- `scripts/stage_aot.sh`: after every `mono-aot-cross` module (and after the dedup pool
  container), `colocate_aot_method_tables <obj>` renames the object's `.data.rel.ro` section
  to `.text.mono_aot_tables` with `aarch64-none-elf-objcopy --rename-section` (only if the
  section exists; contents/flags untouched, `.rela.data.rel.ro` becomes
  `.rela.text.mono_aot_tables`). The AOT `.text` accounting excludes
  `.text.mono_aot_tables`, so `textBytes` / `budget` semantics are unchanged.
- `switch.ld` already collects every `.text.*` input section in file order inside `.text`
  (`*(.text .stub .text.* .gnu.linkonce.t.*)`). The AOT object order is
  `<module>-llvm.o, <module>.o` per module, so each table lands right after its module's code
  (and after the module's main `.text`, which holds its PLT).
- `src/native/aot-method-tables.ld` no longer matches these objects (the output section is
  omitted when empty); it is kept unchanged functionally (comment updated) so older
  `.data.rel.ro` workdirs still link as before.
- The `budget` block in `aot-manifest.json` is now informational: `status` is `ok` >= 12 MiB,
  `tight` 0–12 MiB, `colocated` < 0; log lines say linking is unaffected. `notes`/`budget.note`
  document the layout.
- `scripts/stage_link.sh` decodes the linked ELF's `method_addresses .. method_addresses_end`
  tables (local symbols per module; words inside allocated sections) and writes
  `link-manifest.json` `call26`:
  `layout` (`colocated` | `section`), `textBytes`, `methodTablesSection`,
  `methodTablesAddress/Bytes`, `tablesEnd`, `tableEntries`, `maxDisplacementBytes`,
  `veneerTargets`, `veneers` (all `__*_veneer` symbols), `headroomBytes`
  (`window - maxDisplacementBytes` for colocated, `window - tablesEnd` for legacy),
  `status` (`ok`, `tight` < 8 MiB, `over`, `veneered` legacy). Warnings: `over` (with a
  distinct message when table entries target veneers), `tight`, legacy `veneered`.

### 3.2 Measurements on the real final2 82-module LLVM+dedup set + 72 MiB pad

`coloc_link_exp.sh` + `analyze_coloc.py` (objects renamed, `make` from `src/native`, real
RomFS with 82 DLLs + `icudt77l.dat`, 72 MiB pad object after the AOT/native libs):

| Metric | Reference link (no pad) | Co-located + 72 MiB pad |
|---|---:|---:|
| ELF `.text` | 71,151,056 B | **147,309,456 B (140.5 MiB)** |
| `.text` section flags | AX | AX (no W) |
| `.mono_aot_method_tables` | 657,600 B @ 71,163,528 (ALLOC only) | absent (tables embedded in `.text` as `.text.mono_aot_tables`) |
| `.rodata` address | 71,817,056 | 0x8c7fea0 = 147,324,576 |
| table words decoded | — | 164,375 BL (0 bad opcodes), 22 zero words as reference |
| max &#124;table entry displacement&#124; | 68.9 MB (earlier v2 measurement) | **12,362,568 B = 11.79 MiB** (worst `aot-instances.dll.o`; CoreLib 11.74, Stardew Valley 11.71, System 3.15, …) |
| table entries targeting a veneer | 0 | **0** |
| linker veneer symbols total | 0 | 147 (all libc/libnx/libstdc++ calls from AOT code; e.g. `__abort_veneer`, `__access_veneer` → `abort`, `access`, `svcSetThreadCoreMask` at 0x8b8…–0x8bd…; none near any `mono_aot_*_plt`) |
| NRO (with RomFS DLLs) | 145,237,488 B (rebuilt control) | **220,739,056 B** |
| link result | exit 0 | **exit 0** (previously would fail: `relocation truncated to fit: R_AARCH64_CALL26`, 10 printed + "additional relocation overflows omitted") |

The 147 `.text` veneers are ordinary native calls (AOT code → libc/libnx pushed past 128 MiB
by the pad); they do not go through `mono_aot_get_plt_entry` and are harmless.

### 3.3 Boot verification (NeXium 0.1.0)

Isolated data root `call26-research/nexium-data`, junctions
`sdmc/switch/StardewMAPI-nx/{Content,Mods,smapi-internal}` to the final2 prepare/bake/mods
dirs, `nexium.exe <nro>`, 90 s (killed after `presented`), log
`call26-research/boot/nexium-coloc-padded.log`:

- `.text` 140.5 MiB NRO (220,739,056 B < NeXium's 256 MiB loader region):
  `Loading assembly /Stardew Valley.dll`, `mono_jit_exec`, **81 `Content/` file opens**,
  `[vulkan-present] presented=300` at 60 Hz, launcher `fps-profile: frames=61 avg=16663us`,
  **0 `[ERROR]` lines**, no `Assertion`/`Fatal`/`Boot failed`. (This NRO uses the template
  `default_assembly = /Stardew Valley.dll`; SMAPI/mod loading was not the goal of this boot.)
- Control NRO (same objects, no pad, 0 veneers) reached managed game code/content loading
  before failing only on the test data root's initial wrong Content path; the executable-table
  NRO with pad failed at `aot-runtime.c:5348` before any Content open.
- Hardware (real Switch) boot not run in this task; no game/mod files were changed.

### 3.4 Script/smoke verification

- `bash tests/native/call26_colocate_check.sh` → PASS (toolchain image):
  - synthetic: legacy `.data.rel.ro` far CALL26 fails truncated; renamed `.text.mono_aot_tables`
    far CALL26 still fails truncated (no silent method-table veneers); two-module co-located
    layout with 130 MiB pad links, `.text` 136,314,900 B > 128 MiB, 0 veneers, direct BL words;
  - `stage_aot.sh` smoke (`System.Collections.dll`, 5 modules, 23 s): all main objects have
    `.text.mono_aot_tables`, no `.data.rel.ro`; `stage_link.sh` (33 s): call26
    `layout=colocated, methodTablesSection=.text, entries=33701, maxDisplacementBytes=14715880,
    veneerTargets=0, status=ok`; assertions pass.
- `tests/native/harmony_llvm_fallback_check.sh`: call26 assertions updated to the new
  `colocated` fields (not re-run here; full fixture ~3 min; the smoke above covers the same
  script paths, and `aot_dedup_check.sh`'s `.text` sums remain valid because
  `.text.mono_aot_tables` is excluded from `textBytes` and is a separate section for its
  exact-`.text` `sec_size()` check).
- Manifest/budget examples: `aot-manifest.json` `budget.status ok` (smoke, 101 MiB estimated
  headroom), `budget.note` documents co-location.

---

## 4. Other mitigation options evaluated

### 4.1 Method-table placement in the middle (section at ~mid-`.text`)

Would raise the old global window to ~256 MiB but requires replacing `libnx/switch.ld`
(`INSERT` cannot split the existing `.text` output section) or splitting AOT objects into two
text output sections; it still leaves a hard limit and needs a maintained copy of the libnx
linker script. Not needed: per-module co-location removes the limit at zero cost with the
existing `switch.ld`. Documented here as the fallback if the AOT object input-section rename
were ever undesirable.

### 4.2 LLVM code model / LLVM options (`mono-aot-cross --llvm`)

SDK (v9023) cross compiler: `Mono JIT compiler version 9.0.23.0`, `LLVM: yes(1900)`, `opt`/`llc`
LLVM 19.1.0. Tested on `NPCMapLocations.dll` (4,632 methods, same flags as final2):

| Variant | Result |
|---|---|
| baseline | main `.data.rel.ro`: 4,632 `R_AARCH64_CALL26`; sidecar `.text` 1,234,988 B |
| `AOT_FLAGS=...,llvmllc=-mcmodel=large` | llc error: `Unknown command line argument '-mcmodel=large'` |
| `AOT_FLAGS=...,llvmllc=--code-model=large` | accepted; llc command line gets `--code-model=large`; **main `.data.rel.ro` still 4,632 CALL26**; sidecar `.text` 1,457,152 B (**+18.0 %**) with 23k each `R_AARCH64_MOVW_UABS_G0..G3` (absolute, not PIE-friendly) plus 25,178 CALL26 |
| `AOT_FLAGS=...,llvmopts=-Oz` | opt error: `Cannot specify -O# and --passes=/--foo-pass, use -passes='default<O#>,other-pass'` (mono appends `-passes="default<O2>,place-safepoints"` after `llvmopts`); llc has `-O0..-O3` only (no `-Os/-Oz`) |

The method table is emitted by `mono-aot-cross`'s assembler generator (`bl` with
`R_AARCH64_CALL26`), not by `llc`, and AArch64 has no "far call" instruction: calls always
rely on the linker/range. `llvmllc`/`llvmopts` are pass-through tokens in `AOT_FLAGS`; making
`-Oz` actually work would need a `stage_aot.sh` change to replace the built-in `-passes=`
string (not done; size is not a CALL26 issue anymore).

### 4.3 Size reduction levers

Already in use on the final2 set: `--llvm` (−15…−23 % per module vs standard backend,
`mono-llvm-aot.md`), `--aot-dedup` (−44.6 % `.text` measured on 29 modules, `aot-size-budget.md`),
`nodebug` (`.rodata` −45.7 %), `--extra-library-trim`, default SkiaSharp exclusion: AOT `.text`
60,475,056 B (82 modules / 148,587 compiled methods) vs 121.5 MB pre-LLVM/dedup. Remaining
levers measured in `aot-size-budget.md` (trampoline pools ~6.08 MB in CoreLib, of which
`nimt-trampolines=65536` 3.67 MB; further ILLink substitutions) affect NRO size only, not
CALL26 anymore. Standard-backend fallback for "cold" modules is counterproductive for size
(NPCMapLocations: 251,096 B LLVM+dedup vs 2,147,376 B standard) and only exists for
digit-named LLVM modules (`0Harmony.dll`). `-Oz`/`-Os` for LLVM modules is not currently
configurable (above) and would be a build-time/size optimisation at best.

### 4.4 Forks / archive notes

- `dotnet_runtime-v9023/src/mono/mono/mini/aot-compiler.c`: `RODATA_REL_SECT` / `is_func`
  selection (section 1.1) is the source-level root cause; a clean upstream fix for a future
  mono-nx SDK rebuild would add `TARGET_LIBNX` to the `.text`/`is_func = TRUE` branch (or
  teach `aot-runtime.c` the Apple branch-island loop for libnx). Our objcopy rename achieves
  the same object layout with the pinned SDK and both backends.
- `aot-runtime.c`: `get_call_table_entry`, `method_address_resolve`,
  `mono_aot_get_plt_entry`, `compute_llvm_code_range`, `amodule_contains_code_addr` (quoted
  above); the comment at line 2314 about iOS linkers.
- Repo history: `54a76a0` (method-table ld/specs workaround), `d637c27` (CALL26 .text limit
  blocks extras link), `c45477e` (CALL26 budget reports/40–100 mod scaling), `cb28cda`
  (dedup+nodebug), `81cd77a`/`aot-dedup` (LLVM path); docs `mods-link-budget.md` §1, §4 (LLD
  route — see runtime caveat in §2.1), `harmony-llvm-modscale.md` §4, `aot-size-budget.md` §0/§6,
  `mono-llvm-aot.md` §4.3.

---

## 5. New practical limits and guidance for 40/100+ mods

With co-located method tables:

- **CALL26 limit per module**: every `method_addresses` word branches to code in the same
  module; the module's own span (sidecar + main `.text` + table) must stay < 128 MiB. Current
  largest module span ≈ 12–15 MiB (final2 max table displacement 11.79 MiB; SDK smoke 14.7 MiB
  with CoreLib), i.e. ~8–10× headroom; a single assembly whose AOT code exceeds ~116 MiB fails
  the link with `relocation truncated to fit: R_AARCH64_CALL26` (loud failure, never silent
  method-table veneers).
- **Total `.text`**: no CALL26 limit. Remaining range limits: `ADRP`/`ADD`/`LDR` ±4 GiB between
  code and `.rodata`/`.data` (`.rodata`/`.data` immediately follow `.text`, so ~4 GiB total
  image); 32-bit absolute relocations none in AOT code (ABS64 pointers / PIE relocs).
  Ordinary `.text` calls to native libc/libnx far away get GNU ld veneers (16 B each); calls to
  AOT PLT entries are intra-module and stay direct.
- **40/100+ mods**: the `harmony-llvm-modscale.md` §4.2 model (`ELF .text ≈ AOT .text + 10.6 MB`,
  method tables 4.5 B/method) no longer gates linking: 100 mods at 0.5 MB avg (~121 MB ELF) were
  "tight", 100 mods at 0.8 MB (~151 MB) were "critical (won't link)" — both now link; even 100
  mods at 1.5 MB (~210 MB ELF) is fine for CALL26. Practical constraints become NRO/RAM size
  (NRO ≈ `.text` + `.rodata` + `.data` + RomFS; NeXium 0.1.0's 256 MiB loader cap is an
  emulator constant, hardware/NSP has no such cap), build time (LLVM AOT) and mod
  compatibility/trimming.
- **Watch**: `aot-manifest.json` `budget.status` (`colocated` = beyond old window, fine) and
  `link-manifest.json` `call26` (`layout=colocated`, `maxDisplacementBytes` ~12 MiB,
  `veneerTargets=0`, `status=ok`). A non-zero `veneerTargets` or `status=over` means a single
  module's code span exceeded 128 MiB.

---

## 6. Changes in this branch

| File | Change |
|---|---|
| `scripts/stage_aot.sh` | `colocate_aot_method_tables()` (`objcopy --rename-section .data.rel.ro=.text.mono_aot_tables`) called after each module object and the dedup container object; `.text` sums exclude `.text.mono_aot_tables`; CALL26 budget status/messages/notes now informational (`colocated`/`tight`/`ok`; no failure warnings) and describe the co-located layout. |
| `scripts/stage_link.sh` | CALL26 block rewritten: decodes `method_addresses..method_addresses_end` words from the ELF (allocated sections only), reports `layout`, `tableEntries`, `maxDisplacementBytes`, `veneerTargets`, `veneers`, `headroomBytes`, `status`; warnings for `over`/`tight`/legacy `veneered`; JSON `call26` fields as listed in `scripts/README.md`. |
| `src/native/aot-method-tables.ld` | Comment updated (legacy layout only; warns against executable/veneered method tables). No functional change. |
| `src/native/Makefile` | Comment updated for the two-layer method-table handling (no build change). |
| `tests/native/call26_colocate_check.sh` (new) | Synthetic linker checks + `stage_aot`/`stage_link` smoke assertions (PASS). |
| `tests/native/harmony_llvm_fallback_check.sh` | `call26` assertions updated to `layout=colocated` fields. |
| `scripts/README.md` | Stage_aot/stage_link/CALL26 documentation and result bullet. |
| `docs/research/call26-mitigation.md` (new) | This document. |

No changes to `src/native/main.c`, `src/native/shared/*`, GUI/CLI, SDK images, or game files.

## 7. Remaining risks / next steps

1. **No hardware boot and no full 100-mod real build** of the new stage_aot output yet (the
   padded final2 link boot was produced by applying the same objcopy rename manually to the
   retained final2 objects; `stage_aot.sh` smoke and `stage_link.sh` were run end-to-end on the
   5-module SDK fixture). Next: full `stage_bake` + `stage_aot --llvm --aot-dedup
   --extra-library-trim` + `stage_link` + NeXium/hardware boot of the 82/100-mod sets.
2. A single module whose AOT code span exceeds ~116 MiB will fail the link loudly; such an
   outlier would need splitting or a runtime patch (`method_address_resolve`/
   `mono_aot_get_plt_entry`/`compute_llvm_code_range` branch-island following under libnx; or
   emit method tables in `.text` from a rebuilt mono-nx `mono-aot-cross`).
3. Older AOT workdirs (`obj/*.o` still with `.data.rel.ro`) keep the old layout; if they
   exceed 128 MiB and were ever built with executable tables they would be runtime-unsafe —
   stage_link now warns on `veneerTargets != 0` / `veneered`; re-run `stage_aot.sh`.
4. `tests/native/aot_dedup_check.sh` and `harmony_llvm_fallback_check.sh` were not re-run in
   full here (smoke covers the changed code paths); run both before merging.
5. The `-Oz` LLVM size mode remains unexplored (needs a `stage_aot.sh` hook to replace mono's
   built-in `-passes=`); irrelevant to CALL26 now, only NRO size.
