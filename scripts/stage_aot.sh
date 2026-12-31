#!/usr/bin/env bash
# stage_aot.sh - filter/trim game assemblies and AOT-compile them with mono-nx.
#
# STATUS: hardened flow validated end-to-end on the desktop Stardew Valley 1.6.15
# assemblies inside the pinned toolchain image
# (stardewmapi-nx-toolchain:20260219-rel3-sdk-net10, .NET 10 LTS Release mono-nx SDK
# v10.0.16 + LLVM 19 AOT; legacy v9.0.23 image :20260219-rel3-sdk-v9023 and rel-3
# Debug SDK also supported, auto-detected; see
# docs/research/aot-stage-hardening.md, stardew-aot-spike.md, mono-sdk-release.md and
# dotnet10-status.md).
# Managed game inputs are discovered/filtered (PE CLI metadata check, .NET
# runtime/BCL exclusion, CPExtBmFont default exclusion; mod builds with the
# managed PNG decoder helper also default-exclude SkiaSharp.dll), trimmed with
# ILLink (--keep-metadata parametername is always passed), AOT-compiled with the
# mono-nx SDK BCL search path (net10.0 default, net9.0 for v9.0.23/rel-3),
# MVID/SHA-256 bound to the RomFS DLLs, and
# summarized in aot-manifest.json. Opt-in LLVM AOT (--llvm / AOT_LLVM=1) uses an
# LLVM-enabled mono-aot-cross + opt/llc + libc++ component: the Release mono-nx
# SDK bundles it next to its mono-aot-cross (no setup needed); for the legacy
# rel-3 Debug SDK install it with scripts/fetch_llvm_aot.sh (default
# <workdir>/toolchain/llvm-aot-compiler) or pass --llvm-aot-dir. Every module is
# compiled with `mono-aot-cross --llvm` into a normal object plus a
# <module>-llvm.o sidecar (docs/research/mono-llvm-aot.md); modules whose file
# name starts with a digit (e.g. 0Harmony.dll) are compiled with the standard
# Mono AOT backend instead (no sidecar) because LLVM static-link method symbols
# are '<assembly>_<type>_<method>' and GNU as rejects symbols starting with a
# digit (see "LLVM AOT fallback" below and docs/research/harmony-llvm-modscale.md).
# If the mono-nx SDK, dotnet, python3 or devkitA64 is missing it fails
# early with instructions and exit status 3.
#
# mono-nx flow (see exelix11/mono-nx native/aot/build_aot.sh):
#   1. Select managed game/third-party DLLs (--game-dir / GAME_DIR or
#      --assemblies-dir / GAME_ASSEMBLIES / <patch>/game/managed) and stage the
#      selected files under <aot-dir>/inputs/.
#   2. ILLink trims the root assemblies using the SDK's framework DLLs and
#      ILLink.Descriptors.xml / ILLink.LinkAttributes.xml.
#   3. mono-aot-cross compiles every trimmed DLL to an AArch64 object with
#      --aot=full,static,...,nodebug,tool-prefix=aarch64-none-elf- and
#      --path=<trimmed> --path=<SDK CoreLib> --path=<SDK net10.0/net9.0 framework>.
#      --aot-dedup (AOT_DEDUP=1) additionally passes dedup-skip to every
#      per-module compile and runs one combined pass over all trimmed DLLs plus
#      an empty aot-instances.dll with dedup-include=aot-instances.dll; that
#      pass emits one obj/aot-instances.dll.o (mono_aot_module_aot_instances_info,
#      EAGER_LOAD) containing the deduplicated value-type generic instances that
#      each module would otherwise duplicate (Mono .NET 8 AOT dedup).
#   4. Trimmed DLLs stay in RomFS because Mono still needs their metadata;
#      trimmed MVID/SHA-256 are validated against the RomFS copies. The
#      aot-instances dedup container is not a trimmed DLL and is not staged to
#      RomFS (the runtime creates a fake assembly/image from the registered
#      EAGER_LOAD AOT module).
#   5. Each object exports a mono_aot_module_*_info symbol that the native
#      launcher registers with mono_aot_register_module(), CoreLib first; with
#      dedup, mono_aot_module_aot_instances_info is registered after the
#      modules (container_assm_name is set by mono_aot_register_module from the
#      module info's EAGER_LOAD flag and loaded lazily by find_aot_method).
#
# Inputs (overridable):
#   GAME_DIR         raw Stardew Valley game folder (--game-dir); only managed
#                    game/third-party DLLs are staged (native/runtime skipped)
#   GAME_ASSEMBLIES  directory with patched/game assemblies
#                    (default: <workdir>/build/patch/game/managed)
#   AOT_ASSEMBLIES   optional comma-separated root DLL file names (explicit
#                    selection bypasses auto-filtering)
#   AOT_EXCLUDE      optional comma-separated DLL file names to skip
#   AOT_EXTRA_DIRS   optional comma-separated list of extra directories with
#                    managed DLLs to AOT as extra roots (same as repeating
#                    --extra-assemblies-dir; e.g. <bake>/aot-inputs written by
#                    scripts/stage_bake.sh). Extras are validated as managed PE
#                    files, deduped by file name against the game roots (game
#                    roots win), staged into inputs/ and recorded with source
#                    "extra" in aot-manifest.json. When extras are present the
#                    ILLink invocation adds --disable-opt ipconstprop (the
#                    mono-nx SDK's Debug ILLink 9.0.0 hits Debug.Fail("Invalid
#                    IL or a bug in the scanner") on valid SMAPI/Formatting IL
#                    after ipconstprop rewrites) and extra modules are AOT'd
#                    after the non-extra modules (CoreLib first, both sorted
#                    C-locale). Note: extras grow .text, and the src/native
#                    aot-method-tables.ld CALL26 window is +/-128 MiB.
#                    ILLink always runs with --keep-metadata parametername: the
#                    mono-nx SDK's ILLink drops parameter names by default,
#                    which renames trimmed constructor parameters to P_0.. and
#                    breaks Newtonsoft.Json constructor deserialization at SMAPI
#                    startup (SConfig "A member with the name '' already
#                    exists"; docs/research/mods-link-budget.md §8). Metadata
#                    only, no IL change. Mod builds (extras present) whose
#                    extras include StardewMAPI.Nx.ModContent.dll (staged by
#                    stage_bake.sh when SMAPI LoadRawImageData is patched to the
#                    managed PNG decoder) also exclude SkiaSharp.dll from the
#                    game roots by default: with noop-screenshot + the managed
#                    PNG pass no reachable code uses SkiaSharp and dropping it
#                    saves ~2.4 MB .text (CALL26 headroom / 256 MiB NRO loader
#                    cap). Vanilla builds keep SkiaSharp.dll.
#                    --extra-library-trim (AOT_EXTRA_LIBRARY_TRIM=1) trims the
#                    SMAPI core/dependency extras by reachability instead of
#                    rooting every extra: the DLLs listed in
#                    scripts/aot-trim/mod-extras-library.txt are staged as
#                    reference libraries (not -a roots), ILLink gets
#                    -x scripts/aot-trim/mod-extras-roots.xml (roots
#                    EmbeddedEntry.Run and keeps the reflection-only Harmony
#                    plan bridge types: HarmonyPlanRegistry,
#                    HarmonyPatchPlanEntry, HarmonyPatchKind,
#                    HarmonyPatchStatus, HarmonyRuntimePatchResult) plus the
#                    SMAPI.Toolkit metadata model types constructed by
#                    Newtonsoft.Json via constructor parameters (MetadataModel,
#                    ModDataModel, ModWarning, ModDataField) and
#                    --substitutions
#                    scripts/aot-trim/mod-extras-substitutions.xml, and only
#                    BakedMods.dll + mod DLLs stay -a roots. This drops
#                    unreachable SMAPI subsystems/optional dependencies and
#                    keeps the extras AOT inside the CALL26 budget
#                    (docs/research/mods-link-budget.md).
#   AOT_FLAGS        --aot= flags without outfile/tool-prefix/trampoline pools
#                    (default: full,static,direct-icalls,direct-pinvoke,nodebug;
#                    nodebug omits the per-method debug/sequence-point blob from
#                    .rodata and the assembler DWARF sections; .text is
#                    unchanged, exception/unwind info and method names stay,
#                    stack traces lose source file/line). dedup-skip and
#                    dedup-include are rejected here (managed by --aot-dedup).
#   AOT_DEDUP        1 (--aot-dedup) enables Mono AOT generic-instance dedup:
#                    pass 1 compiles every module with dedup-skip (duplicated
#                    value-type generic instances are omitted) and pass 2 runs
#                    one combined mono-aot-cross over all trimmed DLLs plus an
#                    empty generated aot-instances.dll with
#                    dedup-include=aot-instances.dll, producing
#                    obj/aot-instances.dll.o (registered as an AOT module).
#                    Default 0 (disabled; the non-dedup flow is unchanged).
#   AOT_TRAMPOLINES  specific-trampoline pool size (ntrampolines=<N>), emitted
#                    into System.Private.CoreLib; default 65536 (mono default
#                    4096 is exhausted by the Stardew reflection XNB content
#                    load). Set to an empty string to omit the automatic
#                    ntrampolines= option.
#   AOT_TRAMPOLINE_OPTIONS  extra comma-separated mono --aot trampoline pool
#                    sizes, e.g. nrgctx-trampolines=8192,nimt-trampolines=1024
#                    (nrgctx-trampolines, nimt-trampolines, ngsharedvt-trampolines,
#                    nftnptr-arg-trampolines, nrgctx-fetch-trampolines,
#                    nunbox-arbitrary-trampolines; ntrampolines is accepted too and
#                    overrides the default, but conflicts with an explicit
#                    AOT_TRAMPOLINES value).
#   AOT_LLVM         set to 1 to enable LLVM AOT for all AOT modules (same as
#                    --llvm; default off = standard Mono AOT backend, unchanged)
#   AOT_LLVM_DIR     LLVM AOT compiler component directory (same as
#                    --llvm-aot-dir; default <workdir>/toolchain/llvm-aot-compiler,
#                    then /opt/llvm-aot-compiler). Install it with
#                    scripts/fetch_llvm_aot.sh --workdir <workdir>
#   AOT_BCL_PATCH    BCL patch mode for the SDK System.Private.Xml.dll:
#                    1 (--bcl-patch) = required (exit 3 if the GamePatcher CLI is
#                    missing), 0 (--no-bcl-patch) = disabled, unset = auto
#                    (default: patch when the GamePatcher CLI is found, warn and
#                    skip when it is absent). The patch is applied with
#                    `StardewMAPI.Nx.GamePatcher.Cli patch-bcl` to the SDK
#                    <tfm>-libnx System.Private.Xml.dll (net10.0 in the default
#                    image, net9.0 in v9.0.23/rel-3) before ILLink (writer
#                    ShouldSerialize BindingFlags.DeclaredOnly + reader
#                    ResolveAddMethod fixes; see docs/research/xml-save-crash.md)
#                    and restored on exit; the outcome is recorded in
#                    aot-manifest.json under "bclPatch".
#   STARDEWMAPI_NX_GAMEPATCHER_DLL  optional GamePatcher CLI path for the BCL
#                    patch (same as --gamepatcher-dll).
#
# Outputs:
#   <workdir>/build/aot/inputs/*.dll
#   <workdir>/build/aot/trimmed/*.dll
#   <workdir>/build/aot/obj/*.o (+ *-llvm.o sidecars in --llvm mode; + obj/aot-instances.dll.o [+ .dll-llvm.o with --llvm] with --aot-dedup)
#   <workdir>/build/aot/aot-instances/aot-instances.dll (generated empty container, --aot-dedup)
#   <workdir>/build/aot/romfs/*.dll + icudt77l.dat (if present in SDK)
#   <workdir>/build/aot/bcl/ (patched System.Private.Xml.dll + SDK backup when applied)
#   <workdir>/build/aot/mono_aot_modules.h
#   <workdir>/build/aot/aot-modules.txt / aot-modules.tsv / aot-inputs.tsv
#   <workdir>/build/aot/aot-llvm.tsv (--llvm mode only: sidecar manifest)
#   <workdir>/build/aot/aot-llvm-fallback.tsv (--llvm mode only: modules compiled with the standard Mono AOT backend instead of LLVM, with reason)
#   <workdir>/build/aot/input-filter.tsv
#   <workdir>/build/aot/aot-manifest.json
#   <workdir>/build/aot/logs/*.log (+ *.symbols, input-filter.log, illink-warnings.tsv)

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_aot"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

usage() {
    cat <<'EOF'
Usage: scripts/stage_aot.sh --workdir PATH [options]

Options:
  --workdir PATH          Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                          ~/.cache/stardewmapi-nx)
  --patch-dir PATH        Patch stage (default: <workdir>/build/patch)
  --game-dir PATH         Raw game folder or directory of managed DLLs; only
                          managed game/third-party DLLs are staged (default:
                          $GAME_DIR when set)
  --assemblies-dir PATH   Directory with game assemblies (default: $GAME_ASSEMBLIES
                          or <patch-dir>/game/managed)
  --aot-dir PATH          AOT output stage (default: <workdir>/build/aot)
  --sdk PATH              Extracted mono-nx SDK (default: $MONO_NX_SDK, then
                          <workdir>/toolchain/mono-nx-sdk, then /opt/mono-nx-sdk).
                          Release (.NET 10 LTS default image, legacy v9.0.23
                          Release+LLVM image, or legacy rel-3 Debug) layouts are
                          auto-detected; MONO_NX_CONFIG=Release|Debug overrides
                          the detection; MONO_NX_TFM=net10.0|net9.0 forces the TFM.
  --assemblies LIST       Comma-separated root DLL names to pass to ILLink
                          (explicit selection bypasses automatic filtering)
  --exclude LIST          Comma-separated DLL names to exclude (env AOT_EXCLUDE).
                          Mod builds (extras present) whose extras include
                          StardewMAPI.Nx.ModContent.dll also exclude
                          SkiaSharp.dll from the game roots by default: the
                          noop-screenshot + use-managed-mod-content-images
                          passes leave no reachable SkiaSharp code, and dropping
                          it saves ~2.4 MB .text (CALL26 headroom / NeXium
                          256 MiB NRO loader cap). Vanilla builds keep it; pass
                          it explicitly via --assemblies/AOT_ASSEMBLIES to keep
                          it in a mod build.
  --extra-assemblies-dir PATH
                          Additional directory of managed DLLs to AOT as extra
                          roots (repeatable; e.g. <workdir>/build/bake/aot-inputs
                          written by scripts/stage_bake.sh). Managed DLLs there
                          are validated, deduped by file name against the game
                          roots (an existing game root wins), staged into
                          inputs/ and recorded with source "extra". Native DLLs
                          are skipped. Env: AOT_EXTRA_DIRS (comma-separated).
  --extra-library-trim    Trim the extras by reachability instead of rooting
                          every extra assembly (CALL26 .text budget; see
                          docs/research/mods-link-budget.md). Extra DLLs listed
                          in scripts/aot-trim/mod-extras-library.txt (SMAPI
                          core + runtime dependencies) are staged as reference
                          libraries (resolvable through -d inputs) but are NOT
                          passed to ILLink as -a roots; only mod roots
                          (BakedMods.dll, mod DLLs) stay -a roots and the
                          descriptor scripts/aot-trim/mod-extras-roots.xml
                          roots StardewModdingAPI.Hosting.EmbeddedEntry.Run and
                          keeps the Harmony plan bridge types
                          (HarmonyPlanRegistry, HarmonyPatchPlanEntry,
                          HarmonyPatchKind, HarmonyPatchStatus,
                          HarmonyRuntimePatchResult) used via reflection by the
                          0Harmony facade and Newtonsoft, and the SMAPI.Toolkit
                          mod-metadata model types (MetadataModel,
                          ModDataModel, ModWarning, ModDataField) that
                          Newtonsoft.Json constructs via constructor parameters
                          while loading smapi-internal/metadata.json.
                          ILLink also applies the body substitutions in
                          scripts/aot-trim/mod-extras-substitutions.xml
                          (stubs Newtonsoft.Json DataSet/DataTable, Xml.Linq
                          and dynamic/Microsoft.CSharp support). Unreachable
                          SMAPI subsystems and optional dependencies are then
                          dropped from the trimmed/AOT output. The surviving
                          library assemblies are still AOT-compiled and staged
                          to RomFS. Need at least one extra directory and
                          StardewModdingAPI.dll among the extras. Env:
                          AOT_EXTRA_LIBRARY_TRIM=1.
  --gamepatcher-dll PATH  StardewMAPI.Nx.GamePatcher.Cli.dll used for the
                          automatic SDK System.Private.Xml.dll BCL patch
                          (default: $STARDEWMAPI_NX_GAMEPATCHER_DLL, then
                          <repo>/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/
                          net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll)
  --bcl-patch             Require the SDK System.Private.Xml.dll BCL patch
                          (reflection XmlSerializer writer/reader fixes for
                          Stardew saves; see docs/research/xml-save-crash.md).
                          The default auto mode patches when the GamePatcher CLI
                          is found and skips with a warning when it is absent.
                          Exits 3 when the CLI or SDK DLL is missing. Env:
                          AOT_BCL_PATCH=1.
  --no-bcl-patch          Skip the BCL patch and record bclPatch.status=skipped
                          in aot-manifest.json. Env: AOT_BCL_PATCH=0.
  --aot-dedup             Enable Mono AOT generic-instance dedup: pass 1
                          compiles every trimmed DLL with dedup-skip and one
                          combined pass over all trimmed DLLs plus a generated
                          empty aot-instances.dll (dedup-include=) emits the
                          shared value-type generic instances once into
                          obj/aot-instances.dll.o, registered as
                          mono_aot_module_aot_instances_info after CoreLib.
                          Reduces AOT .text substantially for mod builds with
                          many modules (docs/research/aot-size-budget.md).
                          Works with --llvm as well: the pooled pass then emits
                          obj/aot-instances.dll.o + obj/aot-instances.dll-llvm.o
                          (LLVM sidecar). Env: AOT_DEDUP=1. Default: off.
  --no-aot-dedup          Disable AOT dedup (overrides AOT_DEDUP=1). Env:
                          AOT_DEDUP=0.
  --llvm                  Opt-in LLVM AOT: compile every module with an
                          LLVM-enabled mono-aot-cross (--llvm) + opt/llc from
                          the aot-compiler component. Emits the normal object
                          plus a <module>-llvm.o sidecar per module (both are
                          linked by stage_link.sh), records sidecar SHA-256/
                          bytes and .text sizes in aot-manifest.json under
                          "llvm" and in aot-llvm.tsv, and logs compile times.
                          Slower to compile (minutes per large module), smaller
                          and faster runtime code. The Release mono-nx SDK
                          bundles the LLVM compiler in its cross-compiler
                          directory (used automatically); the legacy rel-3 SDK
                          needs scripts/fetch_llvm_aot.sh or --llvm-aot-dir.
                          LLVM AOT fallback: modules whose file name starts with
                          a digit (e.g. 0Harmony.dll, 1Mod.dll) are compiled
                          with the standard Mono AOT backend (no -llvm.o
                          sidecar): LLVM static-link method symbols are
                          '<assembly>_<type>_<method>' and GNU as rejects
                          symbols starting with a digit. They still take part
                          in the LLVM dedup pool (dedup-ed methods are named
                          aot_instances_*) and aot-manifest.json lists them
                          under llvm.fallbackModules; stage_link.sh validates
                          the mixed main-object/sidecar set against that list.
                          An LLVM compile that fails with the same GNU-as
                          digit-symbol error (assembly name differs from the
                          file name) is retried with the standard backend.
                          Env: AOT_LLVM=1. Default off: the standard AOT path
                          is byte-for-byte unchanged. Combines with --aot-dedup.
  --llvm-aot-dir PATH     LLVM AOT compiler directory holding mono-aot-cross,
                          opt, llc, libc++.so.1, libc++abi.so.1 (default:
                          $AOT_LLVM_DIR, then the SDK-bundled compiler next to
                          mono-aot-cross when present, then <workdir>/toolchain/
                          llvm-aot-compiler, then /opt/llvm-aot-compiler).
  --dotnet PATH           dotnet executable (default: $DOTNET or "dotnet")
  --dry-run               Validate prerequisites, print selection and commands
  --clean                 Accepted for symmetry (the AOT stage is always rebuilt)
  -h, --help              Show this help

Environment:
  MONO_NX_SDK, MONO_NX_CONFIG (Release|Debug|auto; default auto-detect),
  GAME_DIR, GAME_ASSEMBLIES, AOT_ASSEMBLIES, AOT_EXCLUDE,
  AOT_EXTRA_DIRS (comma-separated extra managed DLL directories, same as
                  --extra-assemblies-dir),
  AOT_EXTRA_LIBRARY_TRIM=1 (same as --extra-library-trim),
  AOT_BCL_PATCH (1 = --bcl-patch, 0 = --no-bcl-patch, unset = auto),
  AOT_DEDUP (1 = --aot-dedup, 0/unset = off),
  STARDEWMAPI_NX_GAMEPATCHER_DLL (same as --gamepatcher-dll),
  AOT_FLAGS (base flags; default full,static,direct-icalls,direct-pinvoke,nodebug),
  AOT_TOOL_PREFIX (default: aarch64-none-elf-), MONO_AOT_CROSS, DOTNET,
  AOT_TRAMPOLINES (type 0 / MONO_AOT_TRAMP_SPECIFIC pool size -> ntrampolines=<N>;
                  default 65536; set empty to omit it and use mono's default 4096),
  AOT_TRAMPOLINE_OPTIONS (extra comma-separated pool sizes, e.g.
                  nrgctx-trampolines=8192,nimt-trampolines=1024),
  AOT_LLVM (=1 enables --llvm), AOT_LLVM_DIR (LLVM AOT compiler directory)

Module registration/AOT order: System.Private.CoreLib.dll first, then all
non-extra (game/framework) trimmed modules sorted C-locale, then extra trimmed
modules sorted C-locale; with --aot-dedup the dedup container module
mono_aot_module_aot_instances_info is appended last and its object
obj/aot-instances.dll.o is linked like any other AOT object. ILLink always
keeps parameter names in the trimmed metadata (--keep-metadata parametername;
no IL change). Without --extra-assemblies-dir/AOT_EXTRA_DIRS the selection,
trimming and AOT flow are unchanged (SkiaSharp.dll is only default-excluded for
mod builds whose extras carry StardewMAPI.Nx.ModContent.dll).

nodebug (default) omits the per-method debug/sequence-point blob from .rodata
and the assembler DWARF sections: .text is byte-identical, .rodata drops
~40-50%, stack traces show method names without source file/line numbers,
exception clauses/unwind/method names are unchanged. Pass AOT_FLAGS without
nodebug to keep debug line info.

Trampoline options may also be written directly in AOT_FLAGS (ntrampolines=...);
they are validated here (positive integer 1..1048576, known pool name) because
mono-aot-cross parses them with atoi() and would silently use 0 for bad values.
Two explicit sources with different values for the same pool are an error.

Exit status:
  0  success (or --dry-run)
  1  invalid input (including invalid trampoline options), filter selection
     empty, AOT/ILLink failure, 0-compiled trap or trimmed/RomFS validation error
  3  required toolchain/SDK/tools/assemblies are missing
EOF
}

WORKDIR=""
PATCH_DIR=""
ASSEMBLIES_DIR_ARG=""
GAME_DIR_ARG=""
ASSEMBLIES_ARG=""
EXCLUDE_ARG=""
AOT_DIR=""
SDK_ARG=""
DOTNET_BIN="${STARDEWMAPI_NX_DOTNET:-${DOTNET:-dotnet}}"
DRY_RUN=0
EXTRA_LIBRARY_TRIM=0
LLVM_AOT=0
LLVM_AOT_DIR_ARG=""
case "${AOT_LLVM:-}" in
    ""|0) ;;
    1) LLVM_AOT=1 ;;
    *) die "AOT_LLVM must be 1 or 0 (got '$AOT_LLVM')" ;;
esac
if [[ "${AOT_EXTRA_LIBRARY_TRIM:-0}" == "1" ]]; then
    EXTRA_LIBRARY_TRIM=1
fi
GAMEPATCHER_DLL_ARG=""
BCL_PATCH_MODE="auto"
case "${AOT_BCL_PATCH:-}" in
    "") ;;
    1) BCL_PATCH_MODE="required" ;;
    0) BCL_PATCH_MODE="disabled" ;;
    *) die "AOT_BCL_PATCH must be 1 or 0 (got '$AOT_BCL_PATCH')" ;;
esac
AOT_DEDUP_ENABLED=0
case "${AOT_DEDUP:-0}" in
    0|"") ;;
    1) AOT_DEDUP_ENABLED=1 ;;
    *) die "AOT_DEDUP must be 1 or 0 (got '$AOT_DEDUP')" ;;
esac
DEDUP_CONTAINER_NAME="aot-instances.dll"
LLVM_AOT_ARG_SET=0
AOT_DEDUP_ARG_SET=0
BCL_PATCH_ARG_SET=0
declare -a EXTRA_DIRS_ARGS=()

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --patch-dir)
            [[ $# -ge 2 ]] || die "--patch-dir requires a path"
            PATCH_DIR="$2"; shift 2 ;;
        --patch-dir=*)
            PATCH_DIR="${1#*=}"; shift ;;
        --game-dir)
            [[ $# -ge 2 ]] || die "--game-dir requires a path"
            GAME_DIR_ARG="$2"; shift 2 ;;
        --game-dir=*)
            GAME_DIR_ARG="${1#*=}"; shift ;;
        --assemblies-dir)
            [[ $# -ge 2 ]] || die "--assemblies-dir requires a path"
            ASSEMBLIES_DIR_ARG="$2"; shift 2 ;;
        --assemblies-dir=*)
            ASSEMBLIES_DIR_ARG="${1#*=}"; shift ;;
        --aot-dir)
            [[ $# -ge 2 ]] || die "--aot-dir requires a path"
            AOT_DIR="$2"; shift 2 ;;
        --aot-dir=*)
            AOT_DIR="${1#*=}"; shift ;;
        --sdk)
            [[ $# -ge 2 ]] || die "--sdk requires a path"
            SDK_ARG="$2"; shift 2 ;;
        --sdk=*)
            SDK_ARG="${1#*=}"; shift ;;
        --assemblies)
            [[ $# -ge 2 ]] || die "--assemblies requires a comma-separated list"
            ASSEMBLIES_ARG="$2"; shift 2 ;;
        --assemblies=*)
            ASSEMBLIES_ARG="${1#*=}"; shift ;;
        --exclude)
            [[ $# -ge 2 ]] || die "--exclude requires a comma-separated list"
            EXCLUDE_ARG="$2"; shift 2 ;;
        --exclude=*)
            EXCLUDE_ARG="${1#*=}"; shift ;;
        --extra-assemblies-dir)
            [[ $# -ge 2 ]] || die "--extra-assemblies-dir requires a path"
            EXTRA_DIRS_ARGS+=("$2"); shift 2 ;;
        --extra-assemblies-dir=*)
            EXTRA_DIRS_ARGS+=("${1#*=}"); shift ;;
        --extra-library-trim)
            EXTRA_LIBRARY_TRIM=1; shift ;;
        --gamepatcher-dll)
            [[ $# -ge 2 ]] || die "--gamepatcher-dll requires a path"
            GAMEPATCHER_DLL_ARG="$2"; shift 2 ;;
        --gamepatcher-dll=*)
            GAMEPATCHER_DLL_ARG="${1#*=}"; shift ;;
        --bcl-patch)
            if [[ "$BCL_PATCH_ARG_SET" == "1" && "$BCL_PATCH_MODE" == "disabled" ]]; then
                die "--bcl-patch and --no-bcl-patch are mutually exclusive"
            fi
            BCL_PATCH_MODE="required"; BCL_PATCH_ARG_SET=1; shift ;;
        --no-bcl-patch)
            if [[ "$BCL_PATCH_ARG_SET" == "1" && "$BCL_PATCH_MODE" == "required" ]]; then
                die "--bcl-patch and --no-bcl-patch are mutually exclusive"
            fi
            BCL_PATCH_MODE="disabled"; BCL_PATCH_ARG_SET=1; shift ;;
        --aot-dedup)
            if [[ "$AOT_DEDUP_ARG_SET" == "1" && "$AOT_DEDUP_ENABLED" == "0" ]]; then
                die "--aot-dedup and --no-aot-dedup are mutually exclusive"
            fi
            AOT_DEDUP_ENABLED=1; AOT_DEDUP_ARG_SET=1; shift ;;
        --no-aot-dedup)
            if [[ "$AOT_DEDUP_ARG_SET" == "1" && "$AOT_DEDUP_ENABLED" == "1" ]]; then
                die "--aot-dedup and --no-aot-dedup are mutually exclusive"
            fi
            AOT_DEDUP_ENABLED=0; AOT_DEDUP_ARG_SET=1; shift ;;
        --llvm)
            if [[ "$LLVM_AOT_ARG_SET" == "1" && "$LLVM_AOT" == "0" ]]; then
                die "--llvm and --no-llvm are mutually exclusive"
            fi
            LLVM_AOT=1; LLVM_AOT_ARG_SET=1; shift ;;
        --no-llvm)
            if [[ "$LLVM_AOT_ARG_SET" == "1" && "$LLVM_AOT" == "1" ]]; then
                die "--llvm and --no-llvm are mutually exclusive"
            fi
            LLVM_AOT=0; LLVM_AOT_ARG_SET=1; shift ;;
        --llvm-aot-dir)
            [[ $# -ge 2 ]] || die "--llvm-aot-dir requires a path"
            LLVM_AOT_DIR_ARG="$2"; shift 2 ;;
        --llvm-aot-dir=*)
            LLVM_AOT_DIR_ARG="${1#*=}"; shift ;;
        --dotnet)
            [[ $# -ge 2 ]] || die "--dotnet requires a path"
            DOTNET_BIN="$2"; shift 2 ;;
        --dotnet=*)
            DOTNET_BIN="${1#*=}"; shift ;;
        --dry-run)
            DRY_RUN=1; shift ;;
        --clean)
            shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            usage >&2
            die "unknown argument: $1" ;;
    esac
done

_stage_start_ns="$(date +%s%N 2>/dev/null || true)"
if ! [[ "$_stage_start_ns" =~ ^[0-9]+$ ]]; then
    _stage_start_ns="$(( $(date +%s) * 1000000000 ))"
fi

# Monotonic-enough millisecond clock for manifest timing (GNU date %N).
_now_ms() {
    local _ns
    _ns="$(date +%s%N 2>/dev/null || true)"
    if [[ "$_ns" =~ ^[0-9]+$ ]]; then
        printf '%s' "$(( _ns / 1000000 ))"
    else
        printf '%s' "$(( $(date +%s) * 1000 ))"
    fi
}

WORKDIR="$(resolve_workdir "$WORKDIR")"
ensure_outside_repo "$WORKDIR" "work directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
PATCH_DIR="${PATCH_DIR:-$(stage_dir_for "$WORKDIR" patch)}"
PATCH_DIR="$(abspath "$PATCH_DIR")"

AOT_DIR="${AOT_DIR:-$(stage_dir_for "$WORKDIR" aot)}"
AOT_DIR="$(abspath "$AOT_DIR")"
ensure_outside_repo "$AOT_DIR" "AOT stage directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
CORELIB_NAME="System.Private.CoreLib.dll"
TRIMMED_DIR="$AOT_DIR/trimmed"
INPUT_DIR="$AOT_DIR/inputs"
AOT_OBJ_DIR="$AOT_DIR/obj"
AOT_LOG_DIR="$AOT_DIR/logs"
ROMFS_DIR="$AOT_DIR/romfs"

# Resolve the input source. Precedence: --game-dir, --assemblies-dir,
# GAME_DIR, GAME_ASSEMBLIES, <patch>/game/managed.
if [[ -n "$GAME_DIR_ARG" && -n "$ASSEMBLIES_DIR_ARG" ]]; then
    die "pass either --game-dir or --assemblies-dir, not both"
fi
if [[ -n "$GAME_DIR_ARG" ]]; then
    SOURCE_DIR="$(abspath "$GAME_DIR_ARG")"
    INPUT_MODE="game-dir"
elif [[ -n "$ASSEMBLIES_DIR_ARG" ]]; then
    SOURCE_DIR="$(abspath "$ASSEMBLIES_DIR_ARG")"
    INPUT_MODE="assemblies-dir"
elif [[ -n "${GAME_DIR:-}" ]]; then
    if [[ -n "${GAME_ASSEMBLIES:-}" ]]; then
        warn "both GAME_DIR and GAME_ASSEMBLIES are set; using GAME_DIR (pass --assemblies-dir to override)"
    fi
    SOURCE_DIR="$(abspath "$GAME_DIR")"
    INPUT_MODE="game-dir"
elif [[ -n "${GAME_ASSEMBLIES:-}" ]]; then
    SOURCE_DIR="$(abspath "$GAME_ASSEMBLIES")"
    INPUT_MODE="assemblies-dir"
else
    SOURCE_DIR="$(abspath "$PATCH_DIR/game/managed")"
    INPUT_MODE="assemblies-dir"
fi
export GAME_ASSEMBLIES="$SOURCE_DIR"

# Extra managed DLL directories (--extra-assemblies-dir, repeatable; env
# AOT_EXTRA_DIRS comma-separated). Order is preserved and deterministic: the
# first directory providing a file name wins (after game roots).
declare -a EXTRA_DIRS_RESOLVED=()
declare -A EXTRA_DIR_SEEN=()
if [[ -n "${AOT_EXTRA_DIRS:-}" ]]; then
    IFS=',' read -r -a _raw_extra_dirs <<< "$AOT_EXTRA_DIRS"
    for _extra_dir in "${_raw_extra_dirs[@]}"; do
        _extra_dir="$(trim "$_extra_dir")"
        [[ -n "$_extra_dir" ]] || continue
        EXTRA_DIRS_ARGS+=("$_extra_dir")
    done
fi
for _extra_dir in "${EXTRA_DIRS_ARGS[@]}"; do
    [[ -n "$_extra_dir" ]] || continue
    _extra_abs="$(abspath "$_extra_dir")"
    if [[ ! -d "$_extra_abs" ]]; then
        error "extra assemblies directory not found: $_extra_abs"
        log "Pass --extra-assemblies-dir PATH (repeatable) or set AOT_EXTRA_DIRS (comma-separated); e.g. --extra-assemblies-dir <workdir>/build/bake/aot-inputs (output of scripts/stage_bake.sh)."
        exit 3
    fi
    if [[ -z "${EXTRA_DIR_SEEN[$_extra_abs]:-}" ]]; then
        EXTRA_DIR_SEEN["$_extra_abs"]=1
        EXTRA_DIRS_RESOLVED+=("$_extra_abs")
    fi
done

# Validate AOT flags before doing any work. mono-aot-cross silently emits an
# empty 0/0 object with `interp` when `full` is absent, and rejects direct-*
# flags without `static`.
#
# Trampoline pools (mono --aot= options): mono-aot-cross accepts pool sizes as
# --aot= tokens (ntrampolines=, nrgctx-trampolines=, nimt-trampolines=, ...)
# and parses values with atoi(), so a typo such as ntrampolines=abc silently
# becomes 0 and only fails at runtime ("Ran out of trampolines of type 0 ...
# (limit 0)"). Every trampoline token is validated here before any work. The
# specific-trampoline pool (MONO_AOT_TRAMP_SPECIFIC, type 0, emitted into
# System.Private.CoreLib) defaults to 65536 instead of mono's 4096: the
# Stardew 1.6.15 reflection-driven XNB content load exhausts 4096 after 8 Data
# files, and 65536 is verified to pass the content load. Only CoreLib grows by
# these pools (mono emits them only for the corlib AOT image).
# The other pools also get raised defaults (see AOT_TRAMPOLINE_OPTIONS_DEFAULT):
# on real Switch V2 hardware the first New Game / world creation exhausted the
# 512-slot IMT pool ("Ran out of trampolines of type 2 in
# 'romfs:/System.Private.CoreLib.dll' (limit 512)") about a minute into play;
# mono's own defaults are nrgctx 4096, nimt 512, ngsharedvt 512, nftnptr-arg 128,
# nrgctx-fetch 128, nunbox-arbitrary 256. Explicit AOT_FLAGS tokens or
# AOT_TRAMPOLINE_OPTIONS entries override these built-in defaults.
AOT_TRAMPOLINES_DEFAULT="65536"
AOT_TRAMPOLINE_OPTIONS_DEFAULT="nrgctx-trampolines=16384 nimt-trampolines=65536 ngsharedvt-trampolines=4096 nftnptr-arg-trampolines=2048 nrgctx-fetch-trampolines=2048 nunbox-arbitrary-trampolines=4096"
AOT_TRAMPOLINE_MAX="1048576"
AOT_TRAMPOLINE_ALLOWED_KEYS="ntrampolines nrgctx-trampolines nimt-trampolines ngsharedvt-trampolines nftnptr-arg-trampolines nrgctx-fetch-trampolines nunbox-arbitrary-trampolines"
declare -a AOT_TRAMPOLINE_CANONICAL_KEYS=(
    ntrampolines
    nrgctx-trampolines
    nimt-trampolines
    ngsharedvt-trampolines
    nftnptr-arg-trampolines
    nrgctx-fetch-trampolines
    nunbox-arbitrary-trampolines
)
declare -A TRAMP_OPTS=() TRAMP_OPT_SOURCE=() FLAG_TRAMP_OPTS=()
TRAMP_PARSE_KEY=""
TRAMP_PARSE_VALUE=""

is_trampoline_option_key() {
    case "${1:-}" in
        ntrampolines|nrgctx-trampolines|nimt-trampolines|ngsharedvt-trampolines|nftnptr-arg-trampolines|nrgctx-fetch-trampolines|nunbox-arbitrary-trampolines) return 0 ;;
    esac
    return 1
}

# Validate one trampoline "<key>=<value>" token; sets TRAMP_PARSE_KEY/VALUE.
parse_trampoline_option() {
    local _spec="$1" _origin="$2" _key _value
    if [[ "$_spec" != *=* ]]; then
        die "$_origin: malformed trampoline option '$_spec' (expected <name>=<positive integer>; allowed: ${AOT_TRAMPOLINE_ALLOWED_KEYS// /, })"
    fi
    _key="$(trim "${_spec%%=*}")"
    _value="$(trim "${_spec#*=}")"
    if ! is_trampoline_option_key "$_key"; then
        die "$_origin: unknown trampoline option '$_key' (allowed: ${AOT_TRAMPOLINE_ALLOWED_KEYS// /, }); pass non-trampoline mono-aot-cross options via AOT_FLAGS"
    fi
    if ! [[ "$_value" =~ ^[0-9]+$ ]]; then
        die "$_origin: invalid value '$_value' for $_key (expected a positive integer; mono-aot-cross uses atoi() and would silently treat it as 0)"
    fi
    _value=$((10#$_value))
    if (( _value < 1 || _value > AOT_TRAMPOLINE_MAX )); then
        die "$_origin: $_key=$_value is out of range (allowed 1..$AOT_TRAMPOLINE_MAX)"
    fi
    TRAMP_PARSE_KEY="$_key"
    TRAMP_PARSE_VALUE="$_value"
}

# Record a validated pool size. The built-in default can be overridden by any
# explicit setting; two explicit sources with different values are an error.
record_trampoline_option() {
    local _key="$1" _value="$2" _origin="$3"
    if [[ -n "${TRAMP_OPTS[$_key]:-}" && "${TRAMP_OPTS[$_key]}" != "$_value" ]]; then
        if [[ "${TRAMP_OPT_SOURCE[$_key]}" == "default" ]]; then
            TRAMP_OPTS["$_key"]="$_value"
            TRAMP_OPT_SOURCE["$_key"]="$_origin"
            return 0
        fi
        die "conflicting $_key values: ${TRAMP_OPTS[$_key]} (from ${TRAMP_OPT_SOURCE[$_key]}) vs $_value (from $_origin); set it in only one place"
    fi
    if [[ -z "${TRAMP_OPTS[$_key]:-}" || "${TRAMP_OPT_SOURCE[$_key]}" == "default" ]]; then
        TRAMP_OPTS["$_key"]="$_value"
        TRAMP_OPT_SOURCE["$_key"]="$_origin"
    fi
}

AOT_FLAGS="${AOT_FLAGS:-full,static,direct-icalls,direct-pinvoke,nodebug}"
declare -a AOT_FLAG_TOKENS=()
declare -a AOT_BASE_FLAG_TOKENS=()
FLAG_FULL=0
FLAG_STATIC=0
FLAG_INTERP=0
FLAG_DIRECT_ICALLS=0
FLAG_DIRECT_PINVOKE=0
FLAG_NODEBUG=0
IFS=',' read -r -a _raw_flag_tokens <<< "$AOT_FLAGS"
for _token in "${_raw_flag_tokens[@]}"; do
    _token="$(trim "$_token")"
    [[ -n "$_token" ]] || continue
    AOT_FLAG_TOKENS+=("$_token")
    case "$_token" in
        nopagetrampolines)
            : # pass-through mono option, not a pool-size option
            ;;
        *trampoline*)
            parse_trampoline_option "$_token" "AOT_FLAGS"
            if [[ -n "${FLAG_TRAMP_OPTS[${TRAMP_PARSE_KEY}]:-}" && "${FLAG_TRAMP_OPTS[${TRAMP_PARSE_KEY}]}" != "${TRAMP_PARSE_VALUE}" ]]; then
                die "AOT_FLAGS: conflicting ${TRAMP_PARSE_KEY} values (${FLAG_TRAMP_OPTS[${TRAMP_PARSE_KEY}]} vs ${TRAMP_PARSE_VALUE})"
            fi
            FLAG_TRAMP_OPTS["$TRAMP_PARSE_KEY"]="$TRAMP_PARSE_VALUE"
            continue
            ;;
        full) FLAG_FULL=1 ;;
        static) FLAG_STATIC=1 ;;
        interp) FLAG_INTERP=1 ;;
        nodebug) FLAG_NODEBUG=1 ;;
        direct-icalls) FLAG_DIRECT_ICALLS=1 ;;
        direct-pinvoke|direct-pinvokes) FLAG_DIRECT_PINVOKE=1 ;;
        dedup-skip|dedup-include|dedup-include=*)
            die "AOT_FLAGS='${AOT_FLAGS}' must not contain '$_token': Mono AOT dedup is managed by --aot-dedup/AOT_DEDUP=1 (dedup-skip in pass 1, dedup-include=${DEDUP_CONTAINER_NAME} in the pooled pass)"
            ;;
    esac
    AOT_BASE_FLAG_TOKENS+=("$_token")
done
if (( FLAG_INTERP == 1 && FLAG_FULL == 0 )); then
    die "AOT_FLAGS='${AOT_FLAGS}' contains 'interp' without 'full': mono-aot-cross silently compiles 0/0 methods and emits an empty stub object. Add 'full' or remove 'interp' (default: full,static,direct-icalls,direct-pinvoke,nodebug)."
fi
if (( FLAG_STATIC == 0 )) && (( FLAG_DIRECT_ICALLS == 1 || FLAG_DIRECT_PINVOKE == 1 )); then
    die "AOT_FLAGS='${AOT_FLAGS}' uses direct-icalls/direct-pinvoke without 'static', which mono-aot-cross rejects. Add 'static'."
fi
if (( FLAG_FULL == 0 )); then
    warn "AOT_FLAGS='${AOT_FLAGS}' has no 'full': only the assemblies' own IL bodies compile (no generic instantiations); a no-JIT runtime will likely fail."
fi
AOT_FLAGS_NORMALIZED=""
for _token in "${AOT_FLAG_TOKENS[@]}"; do
    if [[ -z "$AOT_FLAGS_NORMALIZED" ]]; then
        AOT_FLAGS_NORMALIZED="$_token"
    else
        AOT_FLAGS_NORMALIZED="${AOT_FLAGS_NORMALIZED},${_token}"
    fi
done

# Merge trampoline pools: explicit AOT_FLAGS tokens first, then AOT_TRAMPOLINES
# (default 65536, or empty/disabled), then AOT_TRAMPOLINE_OPTIONS.
for _key in "${!FLAG_TRAMP_OPTS[@]}"; do
    TRAMP_OPTS["$_key"]="${FLAG_TRAMP_OPTS[$_key]}"
    TRAMP_OPT_SOURCE["$_key"]="AOT_FLAGS"
done
AOT_TRAMPOLINES_ENV_SET=0
if [[ -n "${AOT_TRAMPOLINES+x}" ]]; then
    AOT_TRAMPOLINES_ENV_SET=1
    _tramp_specific="$(trim "$AOT_TRAMPOLINES")"
    if [[ -n "$_tramp_specific" ]]; then
        parse_trampoline_option "ntrampolines=${_tramp_specific}" "AOT_TRAMPOLINES"
        record_trampoline_option "$TRAMP_PARSE_KEY" "$TRAMP_PARSE_VALUE" "AOT_TRAMPOLINES"
    fi
else
    if [[ -z "${TRAMP_OPTS[ntrampolines]:-}" ]]; then
        TRAMP_OPTS["ntrampolines"]="$AOT_TRAMPOLINES_DEFAULT"
        TRAMP_OPT_SOURCE["ntrampolines"]="default"
    fi
fi
# Built-in defaults for the remaining pools (only when not already set by an
# explicit AOT_FLAGS token; AOT_TRAMPOLINE_OPTIONS below overrides them because
# record_trampoline_option lets an explicit source replace a "default" one).
for _default_opt in $AOT_TRAMPOLINE_OPTIONS_DEFAULT; do
    parse_trampoline_option "$_default_opt" "default"
    if [[ -z "${TRAMP_OPTS[${TRAMP_PARSE_KEY}]:-}" ]]; then
        TRAMP_OPTS["$TRAMP_PARSE_KEY"]="$TRAMP_PARSE_VALUE"
        TRAMP_OPT_SOURCE["$TRAMP_PARSE_KEY"]="default"
    fi
done
if [[ -n "${AOT_TRAMPOLINE_OPTIONS:-}" ]]; then
    IFS=',' read -r -a _raw_tramp_opts <<< "$AOT_TRAMPOLINE_OPTIONS"
    for _token in "${_raw_tramp_opts[@]}"; do
        _token="$(trim "$_token")"
        [[ -n "$_token" ]] || continue
        parse_trampoline_option "$_token" "AOT_TRAMPOLINE_OPTIONS"
        record_trampoline_option "$TRAMP_PARSE_KEY" "$TRAMP_PARSE_VALUE" "AOT_TRAMPOLINE_OPTIONS"
    done
fi
AOT_BASE_FLAGS_NORMALIZED=""
for _token in "${AOT_BASE_FLAG_TOKENS[@]}"; do
    if [[ -z "$AOT_BASE_FLAGS_NORMALIZED" ]]; then
        AOT_BASE_FLAGS_NORMALIZED="$_token"
    else
        AOT_BASE_FLAGS_NORMALIZED="${AOT_BASE_FLAGS_NORMALIZED},${_token}"
    fi
done
AOT_TRAMPOLINE_EFFECTIVE=""
AOT_TRAMPOLINE_ROWS=""
TRAMP_SUMMARY=""
for _key in "${AOT_TRAMPOLINE_CANONICAL_KEYS[@]}"; do
    if [[ -n "${TRAMP_OPTS[$_key]:-}" ]]; then
        _opt="${_key}=${TRAMP_OPTS[$_key]}"
        _src="${TRAMP_OPT_SOURCE[$_key]}"
        AOT_TRAMPOLINE_EFFECTIVE="${AOT_TRAMPOLINE_EFFECTIVE:+$AOT_TRAMPOLINE_EFFECTIVE,}$_opt"
        AOT_TRAMPOLINE_ROWS="${AOT_TRAMPOLINE_ROWS}${_key}"$'\t'"${TRAMP_OPTS[$_key]}"$'\t'"${_src}"$'\n'
        if [[ -z "$TRAMP_SUMMARY" ]]; then
            TRAMP_SUMMARY="${_opt} [${_src}]"
        else
            TRAMP_SUMMARY="${TRAMP_SUMMARY}; ${_opt} [${_src}]"
        fi
    fi
done
if [[ -z "$TRAMP_SUMMARY" ]]; then
    TRAMP_SUMMARY="none (mono defaults)"
fi
AOT_EFFECTIVE_FLAGS="${AOT_BASE_FLAGS_NORMALIZED}"
if [[ -n "$AOT_TRAMPOLINE_EFFECTIVE" ]]; then
    AOT_EFFECTIVE_FLAGS="${AOT_EFFECTIVE_FLAGS:+$AOT_EFFECTIVE_FLAGS,}$AOT_TRAMPOLINE_EFFECTIVE"
fi
# Mono AOT dedup (--aot-dedup): pass 1 compiles every trimmed module with
# dedup-skip (dedupable value-type generic instances are omitted); pass 2 runs
# one mono-aot-cross over all trimmed DLLs plus the empty container assembly
# with dedup-include=aot-instances.dll and emits them once.
AOT_PASS1_FLAGS="$AOT_EFFECTIVE_FLAGS"
DEDUP_PASS2_FLAGS="${AOT_EFFECTIVE_FLAGS:+$AOT_EFFECTIVE_FLAGS,}dedup-include=${DEDUP_CONTAINER_NAME}"
if (( AOT_DEDUP_ENABLED )); then
    AOT_PASS1_FLAGS="${AOT_PASS1_FLAGS:+$AOT_PASS1_FLAGS,}dedup-skip"
fi

SDK_DIR="$(mono_nx_sdk_for "$WORKDIR" "$SDK_ARG")"
SDK_DIR="$(abspath "$SDK_DIR")"

missing_toolchain() {
    error "$*"
    log "Toolchain prerequisites for stage_aot are not available (exit 3)."
    log "Set MONO_NX_SDK or --sdk to an extracted mono-nx SDK (.NET 10 LTS / v9.0.23 Release+LLVM or legacy rel-3 Debug), or use the pinned toolchain image:"
    log "  bash \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker/build_release_sdk_image.sh\" [--sdk-zip PATH]   # builds ${STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT} from ${STARDEWMAPI_NX_TOOLCHAIN_BASE_IMAGE_DEFAULT} + the .NET 10 Release SDK tarball"
    log "  (legacy v9.0.23: build_release_sdk_image.sh --release v9023; legacy rel-3 base only: docker build --platform linux/amd64 -f \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker/Containerfile.toolchain\" -t ${STARDEWMAPI_NX_TOOLCHAIN_BASE_IMAGE_DEFAULT} \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker\")"
    log "  docker run --rm --platform linux/amd64 -v \"$STARDEWMAPI_NX_REPO_ROOT:/repo:ro\" -v \"$WORKDIR:/workdir\" -e STARDEWMAPI_NX_WORKDIR=/workdir ${STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT} /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir"
    log "SDK archive (Release, SHA-256 ${STARDEWMAPI_NX_MONO_NX_SDK_SHA256_DEFAULT}): ${STARDEWMAPI_NX_MONO_NX_SDK_URL_DEFAULT} (${STARDEWMAPI_NX_MONO_NX_SDK_ZIP_DEFAULT})"
    case "$STARDEWMAPI_NX_MONO_NX_SDK_ZIP_DEFAULT" in
        *.zip) log "or extract it and pass --sdk <dir>: unzip ${STARDEWMAPI_NX_MONO_NX_SDK_ZIP_DEFAULT} -d <dir>" ;;
        *)     log "or extract it and pass --sdk <dir>: mkdir -p <dir> && tar -xzf ${STARDEWMAPI_NX_MONO_NX_SDK_ZIP_DEFAULT} --strip-components=1 -C <dir>" ;;
    esac
    exit 3
}

if [[ ! -d "$SDK_DIR" ]]; then
    missing_toolchain "mono-nx SDK directory not found: $SDK_DIR"
fi

# Locate the SDK components. Configuration folder: Release (.NET 10 LTS default /
# v9.0.23 Release+LLVM SDKs, default when present) or Debug (legacy rel-3 SDK);
# MONO_NX_CONFIG=Release|Debug overrides. Managed TFM folder: net10.0 (default)
# when the SDK has the .NET 10 runtime framework directory, else net9.0
# (v9.0.23/rel-3); MONO_NX_TFM overrides. The find
# fallbacks keep the script working if a SDK rebuild moves the output folders.
if ! SDK_CONFIG="$(mono_nx_sdk_config_for "$SDK_DIR")"; then
    missing_toolchain "invalid MONO_NX_CONFIG='${MONO_NX_CONFIG:-}' for mono-nx SDK at $SDK_DIR (expected Release or Debug)"
fi
SDK_TFM="$(mono_nx_sdk_tfm_for "$SDK_DIR" "$SDK_CONFIG")"
ILLINK_DLL="$SDK_DIR/dotnet_runtime/artifacts/bin/Mono.Linker/$SDK_CONFIG/$SDK_TFM/illink.dll"
ILLINK_DESCRIPTORS="$SDK_DIR/dotnet_runtime/src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml"
ILLINK_LINK_ATTRIBUTES="$SDK_DIR/dotnet_runtime/src/mono/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.xml"
# .NET 10 SDKs moved the CoreLib linker attributes/descriptors to the shared
# libraries folder (mono/.../ILLink.LinkAttributes.xml no longer exists); the
# published net10 SDK tarball only ships the mono descriptor, so fall back to
# the copies vendored in the repo (scripts/aot-trim/dotnet10-illink/, copied
# into the net10 image by Containerfile.release-sdk-net10).
ILLINK_X_ARGS=(-x "$ILLINK_DESCRIPTORS")
ILLINK_DESCRIPTOR_NAMES=("ILLink.Descriptors.xml")
if [[ ! -f "$ILLINK_LINK_ATTRIBUTES" ]]; then
    _illink_shared_dir="$SDK_DIR/dotnet_runtime/src/libraries/System.Private.CoreLib/src/ILLink"
    _repo_illink_shared_dir="$STARDEWMAPI_NX_REPO_ROOT/scripts/aot-trim/dotnet10-illink"
    ILLINK_LINK_ATTRIBUTES="$_illink_shared_dir/ILLink.LinkAttributes.Shared.xml"
    if [[ ! -f "$ILLINK_LINK_ATTRIBUTES" && -f "$_repo_illink_shared_dir/ILLink.LinkAttributes.Shared.xml" ]]; then
        ILLINK_LINK_ATTRIBUTES="$_repo_illink_shared_dir/ILLink.LinkAttributes.Shared.xml"
    fi
    ILLINK_DESCRIPTORS_SHARED="$_illink_shared_dir/ILLink.Descriptors.Shared.xml"
    if [[ ! -f "$ILLINK_DESCRIPTORS_SHARED" && -f "$_repo_illink_shared_dir/ILLink.Descriptors.Shared.xml" ]]; then
        ILLINK_DESCRIPTORS_SHARED="$_repo_illink_shared_dir/ILLink.Descriptors.Shared.xml"
    fi
    ILLINK_X_ARGS+=(-x "$ILLINK_DESCRIPTORS_SHARED")
    ILLINK_DESCRIPTOR_NAMES+=("ILLink.Descriptors.Shared.xml")
fi
ILLINK_X_ARGS+=(-x "$ILLINK_LINK_ATTRIBUTES")
ILLINK_DESCRIPTOR_NAMES+=("$(basename "$ILLINK_LINK_ATTRIBUTES")")
MONO_DLL_DIR="$SDK_DIR/dotnet_runtime/artifacts/bin/mono/libnx.arm64.$SDK_CONFIG"
RUNTIME_DLL_DIR="$SDK_DIR/dotnet_runtime/artifacts/bin/runtime/$SDK_TFM-libnx-$SDK_CONFIG-arm64"
ICU_DATA="$SDK_DIR/icu/libnx/share/icu/77.1/icudt77l.dat"

if [[ -n "${MONO_AOT_CROSS:-}" ]]; then
    : # explicit override (validated below)
else
    MONO_AOT_CROSS="$SDK_DIR/dotnet_runtime/artifacts/bin/mono/linux.x64.$SDK_CONFIG/cross/linux-x64/libnx-arm64/mono-aot-cross"
    if [[ ! -f "$MONO_AOT_CROSS" ]]; then
        _found="$(find "$SDK_DIR" -maxdepth 9 -type f -name 'mono-aot-cross' 2>/dev/null | LC_ALL=C sort | head -n 1 || true)"
        if [[ -n "$_found" ]]; then
            MONO_AOT_CROSS="$_found"
        fi
    fi
fi
if [[ ! -f "$ILLINK_DLL" ]]; then
    _found="$(find "$SDK_DIR" -maxdepth 8 -type f -name 'illink.dll' 2>/dev/null | LC_ALL=C sort | head -n 1 || true)"
    if [[ -n "$_found" ]]; then
        ILLINK_DLL="$_found"
    fi
fi
if [[ ! -d "$MONO_DLL_DIR" ]]; then
    _found="$(find "$SDK_DIR" -maxdepth 8 -type f -path '*/mono/libnx*/System.Private.CoreLib.dll' 2>/dev/null | LC_ALL=C sort | head -n 1 || true)"
    if [[ -n "$_found" ]]; then
        MONO_DLL_DIR="$(dirname "$_found")"
    fi
fi
if [[ ! -d "$RUNTIME_DLL_DIR" ]]; then
    _found="$(find "$SDK_DIR" -maxdepth 8 -type f -path '*/runtime/net*-libnx*/System.Collections.dll' 2>/dev/null | LC_ALL=C sort | head -n 1 || true)"
    if [[ -n "$_found" ]]; then
        RUNTIME_DLL_DIR="$(dirname "$_found")"
    fi
fi

missing_parts=()
for spec in \
    "ILLink: $ILLINK_DLL" \
    "ILLink.Descriptors.xml: $ILLINK_DESCRIPTORS" \
    "ILLink linker XML: $ILLINK_LINK_ATTRIBUTES" \
    "mono-aot-cross: $MONO_AOT_CROSS"; do
    _label="${spec%%:*}"
    _path="${spec#*: }"
    if [[ ! -f "$_path" ]]; then
        missing_parts+=("$_label ($_path)")
    fi
done
[[ -d "$MONO_DLL_DIR" ]] || missing_parts+=("mono libnx DLL directory ($MONO_DLL_DIR)")
[[ -d "$RUNTIME_DLL_DIR" ]] || missing_parts+=("runtime libnx DLL directory ($RUNTIME_DLL_DIR)")
if [[ -n "${ILLINK_DESCRIPTORS_SHARED:-}" && ! -f "$ILLINK_DESCRIPTORS_SHARED" ]]; then
    missing_parts+=("ILLink.Descriptors.Shared.xml ($ILLINK_DESCRIPTORS_SHARED)")
fi
if (( ${#missing_parts[@]} > 0 )); then
    missing_toolchain "mono-nx SDK at $SDK_DIR is incomplete or has an unexpected layout: ${missing_parts[*]}"
fi
if [[ ! -x "$MONO_AOT_CROSS" ]]; then
    chmod +x "$MONO_AOT_CROSS" 2>/dev/null || true
fi
if [[ ! -x "$MONO_AOT_CROSS" ]]; then
    missing_toolchain "mono-aot-cross is not executable: $MONO_AOT_CROSS (chmod +x it or re-extract the SDK)"
fi

# --- Opt-in LLVM AOT compiler component (--llvm / AOT_LLVM=1) ---------------
# The Release mono-nx SDK bundles an LLVM-enabled mono-aot-cross + opt + llc +
# libc++ directly in its cross-compiler directory (next to mono-aot-cross), so
# --llvm works there without extra setup. The legacy rel-3 SDK mono-aot-cross
# has no LLVM code generator: install the separate aot-compiler component with
# scripts/fetch_llvm_aot.sh under <workdir>/toolchain/llvm-aot-compiler (or
# /opt/llvm-aot-compiler) or pass --llvm-aot-dir. The target runtime carries the
# LLVM runtime helpers in both SDKs and needs no rebuild for --llvm.
LLVM_AOT_DIR="${LLVM_AOT_DIR:-}"
LLVM_AOT_BUNDLED_IN_SDK=0
LLVM_AOT_COMPILER_VERSION=""
LLVM_AOT_LLVM_LINE=""
LLVM_AOT_OPT_VERSION=""
LLVM_AOT_LLC_VERSION=""
LLVM_AOT_COMPILER_SHA=""
LLVM_AOT_OPT_SHA=""
LLVM_AOT_LLC_SHA=""
LLVM_AOT_LIBCXX_SHA=""
LLVM_AOT_LIBCXXABI_SHA=""
LLVM_AOT_STAMP=""
if (( LLVM_AOT )); then
    if [[ -n "$LLVM_AOT_DIR_ARG" ]]; then
        LLVM_AOT_DIR="$LLVM_AOT_DIR_ARG"
    elif [[ -n "${AOT_LLVM_DIR:-}" ]]; then
        LLVM_AOT_DIR="$AOT_LLVM_DIR"
    elif [[ -n "${LLVM_AOT_DIR:-}" ]]; then
        : # env override (resolved below)
    else
        # 1) LLVM compiler bundled in the SDK next to mono-aot-cross (Release SDK).
        _sdk_aot_dir="$(dirname "$MONO_AOT_CROSS")"
        if [[ -f "$_sdk_aot_dir/opt" && -f "$_sdk_aot_dir/llc" && -f "$_sdk_aot_dir/libc++.so.1" && -f "$_sdk_aot_dir/libc++abi.so.1" ]]; then
            LLVM_AOT_DIR="$_sdk_aot_dir"
            LLVM_AOT_BUNDLED_IN_SDK=1
        else
            # 2) legacy rel-3 flow: separate aot-compiler component.
            LLVM_AOT_DIR="$(toolchain_dir_for "$WORKDIR")/llvm-aot-compiler"
            if [[ ! -d "$LLVM_AOT_DIR" && -d /opt/llvm-aot-compiler ]]; then
                LLVM_AOT_DIR="/opt/llvm-aot-compiler"
            fi
        fi
    fi
    LLVM_AOT_DIR="$(abspath "$LLVM_AOT_DIR")"
    _llvm_missing=()
    for _f in mono-aot-cross opt llc libc++.so.1 libc++abi.so.1; do
        if [[ ! -f "$LLVM_AOT_DIR/$_f" ]]; then
            _llvm_missing+=("$_f")
        fi
    done
    if (( ${#_llvm_missing[@]} > 0 )); then
        error "LLVM AOT compiler component is missing or incomplete at $LLVM_AOT_DIR (missing: ${_llvm_missing[*]})"
        log "The Release mono-nx SDK (default image ${STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT}) bundles opt/llc/libc++ next to its LLVM-enabled mono-aot-cross; use it or pass --sdk."
        log "For the legacy rel-3 Debug SDK install the component with: /repo/scripts/fetch_llvm_aot.sh --workdir $WORKDIR"
        log "  (downloads and SHA-256-verifies the pinned terrabuilder-nx toolchain bundle, extracts mono-aot-cross, opt, llc, libc++.so.1, libc++abi.so.1)"
        log "or pass --llvm-aot-dir PATH / set AOT_LLVM_DIR to an existing component directory; pass --no-llvm / AOT_LLVM=0 for standard AOT."
        exit 3
    fi
    for _f in mono-aot-cross opt llc; do
        if [[ ! -x "$LLVM_AOT_DIR/$_f" ]]; then
            chmod +x "$LLVM_AOT_DIR/$_f" 2>/dev/null || true
        fi
        if [[ ! -x "$LLVM_AOT_DIR/$_f" ]]; then
            missing_toolchain "LLVM AOT tool is not executable: $LLVM_AOT_DIR/$_f (chmod +x it or re-run scripts/fetch_llvm_aot.sh --force)"
        fi
    done
    _llvm_ld_path="$LLVM_AOT_DIR${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
    LLVM_AOT_VERSION_OUTPUT="$(LD_LIBRARY_PATH="$_llvm_ld_path" "$LLVM_AOT_DIR/mono-aot-cross" --version 2>&1 || true)"
    LLVM_AOT_COMPILER_VERSION="$(printf '%s\n' "$LLVM_AOT_VERSION_OUTPUT" | head -n 1 || true)"
    LLVM_AOT_LLVM_LINE="$(printf '%s\n' "$LLVM_AOT_VERSION_OUTPUT" | grep -E 'LLVM:[[:space:]]' | head -n 1 | sed 's/^[[:space:]]*//' || true)"
    if ! printf '%s\n' "$LLVM_AOT_VERSION_OUTPUT" | grep -Eq 'LLVM:[[:space:]]+yes'; then
        error "$LLVM_AOT_DIR/mono-aot-cross is not an LLVM-enabled compiler (${LLVM_AOT_LLVM_LINE:-no LLVM line in --version}); it would fail with '--aot=llvm requires a runtime compiled with llvm support'"
        log "Reinstall with scripts/fetch_llvm_aot.sh --force --workdir $WORKDIR or point --llvm-aot-dir at the aot-compiler component."
        exit 3
    fi
    LLVM_AOT_OPT_VERSION="$(LD_LIBRARY_PATH="$_llvm_ld_path" "$LLVM_AOT_DIR/opt" --version 2>&1 | grep -m1 'LLVM version' | sed 's/^[[:space:]]*//' || true)"
    LLVM_AOT_LLC_VERSION="$(LD_LIBRARY_PATH="$_llvm_ld_path" "$LLVM_AOT_DIR/llc" --version 2>&1 | grep -m1 'LLVM version' | sed 's/^[[:space:]]*//' || true)"
    if [[ -z "$LLVM_AOT_OPT_VERSION" || -z "$LLVM_AOT_LLC_VERSION" ]]; then
        missing_toolchain "LLVM tools opt/llc in $LLVM_AOT_DIR do not run (opt: '${LLVM_AOT_OPT_VERSION:-?}', llc: '${LLVM_AOT_LLC_VERSION:-?}')"
    fi
    LLVM_AOT_COMPILER_SHA="$(sha256 "$LLVM_AOT_DIR/mono-aot-cross")"
    LLVM_AOT_OPT_SHA="$(sha256 "$LLVM_AOT_DIR/opt")"
    LLVM_AOT_LLC_SHA="$(sha256 "$LLVM_AOT_DIR/llc")"
    LLVM_AOT_LIBCXX_SHA="$(sha256 "$LLVM_AOT_DIR/libc++.so.1")"
    LLVM_AOT_LIBCXXABI_SHA="$(sha256 "$LLVM_AOT_DIR/libc++abi.so.1")"
    if [[ -f "$LLVM_AOT_DIR/llvm-aot-compiler.json" ]]; then
        LLVM_AOT_STAMP="$LLVM_AOT_DIR/llvm-aot-compiler.json"
    fi
fi

if [[ "$DOTNET_BIN" == */* || "$DOTNET_BIN" == *\\* ]]; then
    [[ -x "$DOTNET_BIN" ]] || missing_toolchain "dotnet executable not found/executable: $DOTNET_BIN"
else
    if ! command -v "$DOTNET_BIN" >/dev/null 2>&1; then
        missing_toolchain "required command '$DOTNET_BIN' was not found in PATH; install the .NET SDK (the toolchain image ships .NET 11.0.101 + 9.0.102; required by ILLink)"
    fi
fi

# Locate the Roslyn C# compiler shipped with the .NET SDK that provides
# dotnet/ILLink. --aot-dedup uses it to build the empty aot-instances.dll
# container assembly (2.5 KB, 0 methods, no references).
find_csc_dll() {
    local _dotnet_path="" _root="" _cand="" _best="" _dir
    if [[ "$DOTNET_BIN" == */* || "$DOTNET_BIN" == *\\* ]]; then
        _dotnet_path="$DOTNET_BIN"
    else
        _dotnet_path="$(command -v "$DOTNET_BIN" 2>/dev/null || true)"
    fi
    [[ -n "$_dotnet_path" ]] || return 1
    if command -v readlink >/dev/null 2>&1; then
        _root="$(readlink -f "$_dotnet_path" 2>/dev/null || true)"
    fi
    [[ -n "$_root" ]] || _root="$_dotnet_path"
    _root="$(dirname "$_root")"
    for _dir in "$_root" "$(dirname "$_dotnet_path")" /usr/local/dotnet /usr/share/dotnet; do
        for _cand in "$_dir"/sdk/*/Roslyn/bincore/csc.dll; do
            [[ -f "$_cand" ]] || continue
            _best="$_cand"
        done
        [[ -n "$_best" ]] && break
    done
    [[ -n "$_best" ]] && printf '%s\n' "$_best"
}

CSC_DLL=""
if (( AOT_DEDUP_ENABLED )); then
    CSC_DLL="$(find_csc_dll || true)"
    if [[ -z "$CSC_DLL" || ! -f "$CSC_DLL" ]]; then
        missing_toolchain "--aot-dedup needs the Roslyn C# compiler (sdk/*/Roslyn/bincore/csc.dll) next to '$DOTNET_BIN' to generate the empty ${DEDUP_CONTAINER_NAME} container assembly; install the .NET SDK or pass --dotnet PATH"
    fi
fi

if ! command -v python3 >/dev/null 2>&1; then
    missing_toolchain "required command 'python3' was not found in PATH; stage_aot uses it to validate PE/CLI metadata, extract MVIDs and write the manifest (the pinned toolchain image includes python3)"
fi

# --- BCL patch prerequisites (SDK System.Private.Xml.dll reflection fixes) ---
# The .NET 9/10 reflection XML serializer in the mono-nx SDK BCL has a writer NRE
# (ShouldSerialize{Name} looked up with BindingFlags.DeclaredOnly) and a reader
# AmbiguousMatchException (collection Type.GetMethod("Add") on Stardew's
# NetDictionary-derived members). `GamePatcher.Cli patch-bcl` patches the SDK
# System.Private.Xml.dll before ILLink trims it; see docs/research/xml-save-crash.md.
BCL_PATCH_TARGET="$RUNTIME_DLL_DIR/System.Private.Xml.dll"
BCL_PROCESS_PATCH_TARGET="$RUNTIME_DLL_DIR/System.Diagnostics.Process.dll"
BCL_METADATA_PATCH_TARGET="$RUNTIME_DLL_DIR/System.Reflection.Metadata.dll"
BCL_PATCH_CLI=""
BCL_PATCH_CLI_SOURCE=""
BCL_PATCH_CLI_FOUND=0
BCL_PATCH_CLI_SHA=""
BCL_PATCH_STATUS=""
BCL_PATCH_REASON=""
BCL_PATCH_ORIGINAL_SHA=""
BCL_PATCH_PATCHED_SHA=""
BCL_PROCESS_PATCH_STATUS=""
BCL_PROCESS_PATCH_REASON=""
BCL_PROCESS_PATCH_ORIGINAL_SHA=""
BCL_PROCESS_PATCH_PATCHED_SHA=""
BCL_METADATA_PATCH_STATUS=""
BCL_METADATA_PATCH_REASON=""
BCL_METADATA_PATCH_ORIGINAL_SHA=""
BCL_METADATA_PATCH_PATCHED_SHA=""

if [[ "$BCL_PATCH_MODE" == "disabled" ]]; then
    BCL_PATCH_STATUS="skipped"
    BCL_PATCH_REASON="disabled by --no-bcl-patch (AOT_BCL_PATCH=0)"
    if [[ -f "$BCL_PATCH_TARGET" ]]; then
        BCL_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_PATCH_TARGET")"
    fi
    log "BCL patch: skipped ($BCL_PATCH_REASON)"
else
    if [[ -n "$GAMEPATCHER_DLL_ARG" ]]; then
        BCL_PATCH_CLI="$(abspath "$GAMEPATCHER_DLL_ARG")"
        BCL_PATCH_CLI_SOURCE="--gamepatcher-dll"
    elif [[ -n "${STARDEWMAPI_NX_GAMEPATCHER_DLL:-}" ]]; then
        BCL_PATCH_CLI="$(abspath "$STARDEWMAPI_NX_GAMEPATCHER_DLL")"
        BCL_PATCH_CLI_SOURCE="STARDEWMAPI_NX_GAMEPATCHER_DLL"
    else
        BCL_PATCH_CLI="$(abspath "$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll")"
        BCL_PATCH_CLI_SOURCE="repo default"
    fi
    if [[ -f "$BCL_PATCH_CLI" ]]; then
        BCL_PATCH_CLI_FOUND=1
        BCL_PATCH_CLI_SHA="$(sha256 "$BCL_PATCH_CLI")"
    fi

    _bcl_cli_missing_reason="GamePatcher CLI not found: $BCL_PATCH_CLI (source: $BCL_PATCH_CLI_SOURCE)"
    _bcl_cli_hint="Build it with: dotnet build src/StardewMAPI.Nx.GamePatcher/Cli/StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release (or pass --gamepatcher-dll <path> / STARDEWMAPI_NX_GAMEPATCHER_DLL)."

    if (( BCL_PATCH_CLI_FOUND == 0 )); then
        if [[ "$BCL_PATCH_MODE" == "required" || "$BCL_PATCH_CLI_SOURCE" != "repo default" ]]; then
            error "BCL patch requires the GamePatcher CLI: $_bcl_cli_missing_reason"
            log "$_bcl_cli_hint"
            log "Pass --no-bcl-patch / AOT_BCL_PATCH=0 to skip the SDK System.Private.Xml.dll patch."
            exit 3
        fi
        warn "BCL patch skipped: $_bcl_cli_missing_reason (auto mode)"
        log "$_bcl_cli_hint"
        BCL_PATCH_STATUS="skipped"
        BCL_PATCH_REASON="$_bcl_cli_missing_reason (auto mode)"
        if [[ -f "$BCL_PATCH_TARGET" ]]; then
            BCL_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_PATCH_TARGET")"
        fi
    elif [[ ! -f "$BCL_PATCH_TARGET" ]]; then
        if [[ "$BCL_PATCH_MODE" == "required" ]]; then
            error "BCL patch target not found in the SDK: $BCL_PATCH_TARGET"
            exit 3
        fi
        warn "BCL patch skipped: SDK System.Private.Xml.dll not found: $BCL_PATCH_TARGET (auto mode)"
        BCL_PATCH_STATUS="skipped"
        BCL_PATCH_REASON="SDK System.Private.Xml.dll not found: $BCL_PATCH_TARGET (auto mode)"
    else
        BCL_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_PATCH_TARGET")"
        log "BCL patch CLI: $BCL_PATCH_CLI ($BCL_PATCH_CLI_SOURCE, sha256 $BCL_PATCH_CLI_SHA)"
    fi
fi

# --- BCL patch: SDK System.Diagnostics.Process.dll (unsupported-OS placeholder) ---
# The SDK System.Diagnostics.Process.dll is the .NET "NotSupported" placeholder: every member throws
# PlatformNotSupportedException. patch-bcl replaces its stubs with an in-process shim (cached
# GetCurrentProcess(), WorkingSet64/PrivateMemorySize64 = GC.GetTotalMemory(false), zero Handle/Affinity,
# Normal PriorityClass, no-op Start/Kill/priority/affinity/ProcessStartInfo members) so mods such as
# StardewStabilizer and TextureCachePurge work. Same lifecycle as the XML patch: idempotent, installed over the
# SDK file for ILLink and restored on exit.
if [[ "$BCL_PATCH_MODE" == "disabled" ]]; then
    BCL_PROCESS_PATCH_STATUS="skipped"
    BCL_PROCESS_PATCH_REASON="$BCL_PATCH_REASON"
    if [[ -f "$BCL_PROCESS_PATCH_TARGET" ]]; then
        BCL_PROCESS_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_PROCESS_PATCH_TARGET")"
    fi
elif [[ "$BCL_PATCH_STATUS" == "skipped" ]]; then
    BCL_PROCESS_PATCH_STATUS="skipped"
    BCL_PROCESS_PATCH_REASON="$BCL_PATCH_REASON"
    if [[ -f "$BCL_PROCESS_PATCH_TARGET" ]]; then
        BCL_PROCESS_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_PROCESS_PATCH_TARGET")"
    fi
    log "BCL process patch: skipped ($BCL_PROCESS_PATCH_REASON)"
elif (( BCL_PATCH_CLI_FOUND == 0 )); then
    BCL_PROCESS_PATCH_STATUS="skipped"
    BCL_PROCESS_PATCH_REASON="GamePatcher CLI not found (auto mode)"
    if [[ -f "$BCL_PROCESS_PATCH_TARGET" ]]; then
        BCL_PROCESS_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_PROCESS_PATCH_TARGET")"
    fi
elif [[ ! -f "$BCL_PROCESS_PATCH_TARGET" ]]; then
    if [[ "$BCL_PATCH_MODE" == "required" ]]; then
        error "BCL patch target not found in the SDK: $BCL_PROCESS_PATCH_TARGET"
        exit 3
    fi
    warn "BCL patch skipped: SDK System.Diagnostics.Process.dll not found: $BCL_PROCESS_PATCH_TARGET (auto mode)"
    BCL_PROCESS_PATCH_STATUS="skipped"
    BCL_PROCESS_PATCH_REASON="SDK System.Diagnostics.Process.dll not found: $BCL_PROCESS_PATCH_TARGET (auto mode)"
else
    BCL_PROCESS_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_PROCESS_PATCH_TARGET")"
    log "BCL process patch target: $BCL_PROCESS_PATCH_TARGET (sha256 $BCL_PROCESS_PATCH_ORIGINAL_SHA)"
fi

# --- BCL patch: SDK System.Reflection.Metadata.dll (disable MemoryMappedFile blocks) ---
# PEReader.ReadEmbeddedPortablePdbDebugDirectoryData maps blocks >16 KiB through MemoryMappedFile,
# which fails with IOException on Horizon (SpaceCore.GatherLocals). Forcing the stream-read path
# keeps embedded PDB reading working. Same lifecycle as the XML/Process patches.
if [[ "$BCL_PATCH_MODE" == "disabled" ]]; then
    BCL_METADATA_PATCH_STATUS="skipped"
    BCL_METADATA_PATCH_REASON="$BCL_PATCH_REASON"
    if [[ -f "$BCL_METADATA_PATCH_TARGET" ]]; then
        BCL_METADATA_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_METADATA_PATCH_TARGET")"
    fi
elif [[ "$BCL_PATCH_STATUS" == "skipped" ]]; then
    BCL_METADATA_PATCH_STATUS="skipped"
    BCL_METADATA_PATCH_REASON="$BCL_PATCH_REASON"
    if [[ -f "$BCL_METADATA_PATCH_TARGET" ]]; then
        BCL_METADATA_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_METADATA_PATCH_TARGET")"
    fi
    log "BCL metadata patch: skipped ($BCL_METADATA_PATCH_REASON)"
elif (( BCL_PATCH_CLI_FOUND == 0 )); then
    BCL_METADATA_PATCH_STATUS="skipped"
    BCL_METADATA_PATCH_REASON="GamePatcher CLI not found (auto mode)"
    if [[ -f "$BCL_METADATA_PATCH_TARGET" ]]; then
        BCL_METADATA_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_METADATA_PATCH_TARGET")"
    fi
elif [[ ! -f "$BCL_METADATA_PATCH_TARGET" ]]; then
    if [[ "$BCL_PATCH_MODE" == "required" ]]; then
        error "BCL patch target not found in the SDK: $BCL_METADATA_PATCH_TARGET"
        exit 3
    fi
    warn "BCL patch skipped: SDK System.Reflection.Metadata.dll not found: $BCL_METADATA_PATCH_TARGET (auto mode)"
    BCL_METADATA_PATCH_STATUS="skipped"
    BCL_METADATA_PATCH_REASON="SDK System.Reflection.Metadata.dll not found: $BCL_METADATA_PATCH_TARGET (auto mode)"
else
    BCL_METADATA_PATCH_ORIGINAL_SHA="$(sha256 "$BCL_METADATA_PATCH_TARGET")"
    log "BCL metadata patch target: $BCL_METADATA_PATCH_TARGET (sha256 $BCL_METADATA_PATCH_ORIGINAL_SHA)"
fi

# Parse top-level *.dll files in a directory. Emits unit-separated fields
# (0x1f, so empty fields survive `read`):
#   name<US>managed(0/1)<US>mvid<US>methodDefs<US>methodsWithBody<US>error
# A DLL is managed only when its PE optional header data directory 14 (CLI
# header) is non-zero; native DLLs such as GalaxyCSharpGlue.dll are rejected.
# MVID is the first 16 bytes of the #GUID metadata stream (little-endian GUID)
# and methodsWithBody counts MethodDef rows with a non-zero RVA (IL bodies).
python_pe_scan() {
    local _dir="${1:?python_pe_scan: directory required}"
    python3 - "$_dir" <<'PY'
import os
import struct
import sys
import uuid


def parse(path):
    info = {"managed": False, "mvid": "", "methodDefs": 0, "methodsWithBody": 0, "assemblyName": "", "error": ""}
    try:
        with open(path, "rb") as handle:
            data = handle.read()
    except OSError as exc:
        info["error"] = "read:" + type(exc).__name__
        return info
    size = len(data)

    def u16(off):
        return struct.unpack_from("<H", data, off)[0]

    def u32(off):
        return struct.unpack_from("<I", data, off)[0]

    try:
        if size < 0x40 or data[0:2] != b"MZ":
            info["error"] = "not-mz"
            return info
        pe = u32(0x3C)
        if pe + 24 > size or data[pe:pe + 4] != b"PE\0\0":
            info["error"] = "not-pe"
            return info
        coff = pe + 4
        num_sections = u16(coff + 2)
        opt_size = u16(coff + 16)
        opt = coff + 20
        if opt_size < 2 or opt + opt_size > size:
            info["error"] = "bad-optional-header"
            return info
        magic = u16(opt)
        if magic == 0x10B:
            dd_off = opt + 96
        elif magic == 0x20B:
            dd_off = opt + 112
        else:
            info["error"] = "bad-optional-magic"
            return info
        if opt_size < (dd_off - opt) + 15 * 8:
            info["error"] = "no-data-dirs"
            return info
        cli_rva = u32(dd_off + 14 * 8)
        cli_size = u32(dd_off + 14 * 8 + 4)
        if cli_rva == 0 or cli_size == 0:
            info["error"] = "no-cli-header"
            return info
        sec_off = opt + opt_size
        sections = []
        for index in range(num_sections):
            off = sec_off + index * 40
            if off + 40 > size:
                break
            vsize = u32(off + 8)
            vaddr = u32(off + 12)
            rawsize = u32(off + 16)
            rawptr = u32(off + 20)
            sections.append((vaddr, vsize, rawptr, rawsize))

        def rva_to_off(rva):
            for vaddr, vsize, rawptr, rawsize in sections:
                if vaddr <= rva < vaddr + max(vsize, rawsize):
                    delta = rva - vaddr
                    if delta < rawsize:
                        return rawptr + delta
            return None

        cli = rva_to_off(cli_rva)
        if cli is None or cli + 72 > size:
            info["error"] = "cli-header-unmapped"
            return info
        if u32(cli) < 72:
            info["error"] = "bad-cli-header-size"
            return info
        md_rva = u32(cli + 8)
        md_size = u32(cli + 12)
        info["managed"] = True
        if md_rva == 0 or md_size == 0:
            info["error"] = "no-metadata"
            return info
        md = rva_to_off(md_rva)
        if md is None or md + 20 > size or data[md:md + 4] != b"BSJB":
            info["error"] = "no-metadata-root"
            return info
        ver_len = u32(md + 12)
        if ver_len % 4:
            ver_len += 4 - ver_len % 4
        pos = md + 16 + ver_len
        if pos + 4 > size:
            info["error"] = "truncated-metadata-root"
            return info
        nstreams = u16(pos + 2)
        pos += 4
        streams = {}
        for _ in range(nstreams):
            if pos + 8 > size:
                break
            soff = u32(pos)
            ssize = u32(pos + 4)
            pos += 8
            end = data.find(b"\0", pos)
            if end < 0 or end > pos + 32:
                break
            name = data[pos:end].decode("ascii", "replace")
            pos = md + ((end + 1 - md + 3) & ~3)
            streams[name] = (md + soff, ssize)
        guid = streams.get("#GUID") or streams.get("#Guid")
        if guid is not None and guid[1] >= 16 and guid[0] + 16 <= size:
            info["mvid"] = str(uuid.UUID(bytes_le=data[guid[0]:guid[0] + 16]))
        else:
            info["error"] = "no-guid-stream"
        tables = streams.get("#~") or streams.get("#-")
        if tables is None:
            info["error"] = (info["error"] + ";no-tables") if info["error"] else "no-tables"
            return info
        toff = tables[0]
        if toff + 24 > size:
            info["error"] = "truncated-tables"
            return info
        heap_sizes = data[toff + 6]
        valid = struct.unpack_from("<Q", data, toff + 8)[0]
        pos = toff + 24
        rows = [0] * 64
        for tid in range(64):
            if valid & (1 << tid):
                if pos + 4 > size:
                    raise ValueError("truncated rows")
                rows[tid] = u32(pos)
                pos += 4
        str_w = 4 if heap_sizes & 0x01 else 2
        guid_w = 4 if heap_sizes & 0x02 else 2
        blob_w = 4 if heap_sizes & 0x04 else 2

        def tidx(tid):
            return 4 if rows[tid] >= 0x10000 else 2

        def cidx(tag_bits, tids):
            return 2 if max(rows[t] for t in tids) < (1 << (16 - tag_bits)) else 4

        row_sizes = {
            0: 2 + str_w + guid_w * 3,
            1: cidx(2, [0, 0x1A, 0x23, 1]) + str_w * 2,
            2: 4 + str_w * 2 + cidx(2, [2, 1, 0x1B]) + tidx(4) + tidx(6),
            3: tidx(4),
            4: 2 + str_w + blob_w,
            5: tidx(6),
            6: 4 + 2 + 2 + str_w + blob_w + tidx(8),
        }
        def tdref():
            return cidx(2, [2, 1, 0x1B])

        all_row_sizes = dict(row_sizes)
        all_row_sizes.update({
            7: tidx(8),
            8: 2 + 2 + str_w,
            9: tidx(2) + tdref(),
            0x0A: cidx(3, [2, 1, 0x1A, 6, 0x1B]) + str_w + blob_w,
            0x0B: 2 + cidx(2, [4, 8, 0x17]) + blob_w,
            0x0C: cidx(5, [6, 4, 1, 2, 8, 9, 0x0A, 0, 0x0E, 0x17, 0x14, 0x11, 0x1A, 0x1B, 0x20, 0x23, 0x26, 0x27, 0x28, 0x2A, 0x2C, 0x2B]) + cidx(3, [6, 0x0A]) + blob_w,
            0x0D: cidx(1, [4, 8]) + blob_w,
            0x0E: 2 + cidx(2, [2, 6, 0x20]) + blob_w,
            0x0F: 2 + 4 + tidx(2),
            0x10: 4 + tidx(4),
            0x11: blob_w,
            0x12: tidx(2) + tidx(0x14),
            0x13: tidx(0x14),
            0x14: 2 + str_w + tdref(),
            0x15: tidx(2) + tidx(0x17),
            0x16: tidx(0x17),
            0x17: 2 + str_w + blob_w,
            0x18: 2 + tidx(6) + cidx(1, [0x14, 0x17]),
            0x19: tidx(2) + cidx(1, [6, 0x0A]) * 2,
            0x1A: str_w,
            0x1B: blob_w,
            0x1C: 2 + cidx(1, [4, 6]) + str_w + tidx(0x1A),
            0x1D: 4 + tidx(4),
            0x1E: 8,
            0x1F: 4,
        })
        cur = pos
        for tid in range(6):
            if rows[tid]:
                cur += rows[tid] * row_sizes[tid]
        method_rows = rows[6]
        row_size = row_sizes[6]
        info["methodDefs"] = method_rows
        if cur + method_rows * row_size > size:
            info["error"] = "truncated-methoddefs"
            return info
        bodies = 0
        for index in range(method_rows):
            if u32(cur + index * row_size) != 0:
                bodies += 1
        info["methodsWithBody"] = bodies
        if rows[0x20] >= 1:
            cur += method_rows * row_size
            for tid in range(7, 0x20):
                if rows[tid]:
                    cur += rows[tid] * all_row_sizes[tid]
            if cur + 16 + blob_w + str_w <= size:
                name_idx = u32(cur + 16 + blob_w) if str_w == 4 else u16(cur + 16 + blob_w)
                strings = streams.get("#Strings")
                if strings is not None and name_idx < strings[1]:
                    start = strings[0] + name_idx
                    end = data.find(b"\0", start, min(size, strings[0] + strings[1]))
                    if end >= 0:
                        info["assemblyName"] = data[start:end].decode("utf-8", "replace")
        return info
    except Exception as exc:  # noqa: BLE001
        info["error"] = "parse:" + type(exc).__name__
        return info


directory = sys.argv[1]
for name in sorted(entry for entry in os.listdir(directory) if entry.lower().endswith(".dll")):
    path = os.path.join(directory, name)
    if not os.path.isfile(path):
        continue
    result = parse(path)
    error = result["error"].replace("\t", " ").replace("\n", " ").replace("\x1f", " ")
    print("%s\x1f%d\x1f%s\x1f%d\x1f%d\x1f%s\x1f%s" % (
        name,
        1 if result["managed"] else 0,
        result["mvid"],
        result["methodDefs"],
        result["methodsWithBody"],
        result["assemblyName"].replace("\x1f", " "),
        error,
    ))
PY
}

if [[ ! -d "$SOURCE_DIR" ]]; then
    error "input directory not found: $SOURCE_DIR (mode: $INPUT_MODE)"
    if [[ "$INPUT_MODE" == "game-dir" ]]; then
        log "Pass --game-dir or set GAME_DIR to a Stardew Valley game folder (or --assemblies-dir / GAME_ASSEMBLIES to a patched managed dir)."
    else
        log "Run scripts/stage_patch.sh first, or pass --assemblies-dir / set GAME_ASSEMBLIES (or --game-dir / GAME_DIR for a raw game folder)."
        log "Note: stage_patch.sh is a scaffold until src/StardewMAPI.Nx.Patcher is implemented."
    fi
    exit 3
fi

source_devkit_env
AOT_TOOL_PREFIX="${AOT_TOOL_PREFIX:-aarch64-none-elf-}"
AOT_TOOL_PREFIX="${AOT_TOOL_PREFIX%,}"
export AOT_TOOL_PREFIX
if ! command -v "${AOT_TOOL_PREFIX}gcc" >/dev/null 2>&1 || ! command -v "${AOT_TOOL_PREFIX}as" >/dev/null 2>&1; then
    missing_toolchain "devkitA64 tools '${AOT_TOOL_PREFIX}gcc' / '${AOT_TOOL_PREFIX}as' not found (DEVKITPRO=${DEVKITPRO:-unset}, PATH=$PATH). mono-aot-cross invokes the tool prefix to assemble/link its output. Run inside the pinned devkitPro toolchain image."
fi

# --- Discover and filter input DLLs -----------------------------------------
declare -a ALL_DLLS=()
declare -A SRC_MANAGED=() SRC_MVID=() SRC_MDEFS=() SRC_MBODY=() SRC_PEERR=()
_scan_out="$(python_pe_scan "$SOURCE_DIR")"
while IFS=$'\x1f' read -r _name _managed _mvid _mdefs _mbody _asm _perr; do
    [[ -n "$_name" ]] || continue
    ALL_DLLS+=("$_name")
    SRC_MANAGED["$_name"]="$_managed"
    SRC_MVID["$_name"]="$_mvid"
    SRC_MDEFS["$_name"]="$_mdefs"
    SRC_MBODY["$_name"]="$_mbody"
    SRC_PEERR["$_name"]="$_perr"
done <<< "$_scan_out"
if (( ${#ALL_DLLS[@]} == 0 )); then
    error "input directory contains no .dll files: $SOURCE_DIR"
    if [[ "$INPUT_MODE" == "game-dir" ]]; then
        log "Point --game-dir / GAME_DIR at the Stardew Valley game folder containing Stardew Valley.dll."
    else
        log "Run scripts/stage_patch.sh first or point --assemblies-dir / GAME_ASSEMBLIES at patched game assemblies."
    fi
    exit 3
fi

# File names present in the mono-nx SDK CoreLib directory or the SDK framework
# directory (net10.0-libnx for the default .NET 10 SDK, net9.0-libnx for v9.0.23/rel-3) are .NET BCL/runtime assemblies and are never staged from
# the game folder (the desktop game ships .NET 6 copies of the same names).
declare -A SDK_BCL_NAMES=()
_add_sdk_bcl_names() {
    local _dir="$1" _file _base
    shopt -s nullglob
    for _file in "$_dir"/*.dll; do
        _base="$(basename "$_file")"
        SDK_BCL_NAMES["${_base,,}"]=1
    done
    shopt -u nullglob
}
_add_sdk_bcl_names "$MONO_DLL_DIR"
_add_sdk_bcl_names "$RUNTIME_DLL_DIR"

# Known .NET runtime / Windows native names that must never be staged even when
# a partial SDK directory does not contain them. Third-party game libraries that
# live under System.* / Microsoft.* (System.Data.HashFunction.*,
# Microsoft.Extensions.*) are explicitly kept: they are not .NET runtime
# assemblies and the game references them.
is_runtime_name() {
    local _lower="${1,,}"
    if [[ -n "${SDK_BCL_NAMES[$_lower]:-}" ]]; then
        return 0
    fi
    case "$_lower" in
        api-ms-win-*|ext-ms-win-*|ucrtbase.dll|vcruntime*.dll|msvcp*.dll|concrt*.dll) return 0 ;;
        hostfxr.dll|hostpolicy.dll|coreclr.dll|clrjit.dll|clretwrc.dll|mscordaccore*.dll|mscordbi.dll|mscorrc.dll|msquic.dll|dbgshim.dll) return 0 ;;
        mscorlib.dll|netstandard.dll|windowsbase.dll|presentationcore.dll|presentationframework.dll|windowsformsintegration.dll|system.private.corelib.dll) return 0 ;;
        microsoft.csharp.dll|microsoft.visualbasic*.dll|microsoft.win32.*.dll|microsoft.diasymreader.native.*.dll) return 0 ;;
        system.data.hashfunction.*|microsoft.extensions.*) return 1 ;;
        system.*|microsoft.*) return 0 ;;
    esac
    return 1
}

declare -a EXPLICIT_NAMES=()
if [[ -n "$ASSEMBLIES_ARG" || -n "${AOT_ASSEMBLIES:-}" ]]; then
    _list="${ASSEMBLIES_ARG:-${AOT_ASSEMBLIES:-}}"
    IFS=',' read -r -a _raw_names <<< "$_list"
    for _name in "${_raw_names[@]}"; do
        _name="$(trim "$_name")"
        [[ -n "$_name" ]] || continue
        if [[ "$_name" == */* || "$_name" == *\\* ]]; then
            die "assembly names must be plain file names (no path separators): $_name"
        fi
        EXPLICIT_NAMES+=("$_name")
    done
fi

declare -A EXCLUDE_SET=()
_exclude_list="${EXCLUDE_ARG:-${AOT_EXCLUDE:-}}"
if [[ -n "$_exclude_list" ]]; then
    IFS=',' read -r -a _raw_excludes <<< "$_exclude_list"
    for _name in "${_raw_excludes[@]}"; do
        _name="$(trim "$_name")"
        if [[ -n "$_name" ]]; then
            EXCLUDE_SET["$_name"]=1
        fi
    done
fi

# Mod builds: when the bake extras include the managed PNG decoder helper
# (StardewMAPI.Nx.ModContent.dll, staged by stage_bake.sh together with the
# patched SMAPI LoadRawImageData body), no reachable code uses SkiaSharp
# anymore: the game's takeMapScreenshot is noop'ed by the default
# noop-screenshot pass and SMAPI's ModContentManager.LoadRawImageData calls
# StardewMAPI.Nx.ModContent (use-managed-mod-content-images). SkiaSharp.dll is
# then default-excluded from the game roots (saves ~2.4 MB .text; CALL26
# headroom / NeXium 256 MiB NRO loader cap; docs/research/mods-link-budget.md
# §8). Vanilla builds (no extras) and bakes without the helper (SMAPI left
# unpatched, still calling SkiaSharp) keep SkiaSharp.dll; an explicit
# --assemblies/AOT_ASSEMBLIES list bypasses the auto filter and keeps it too.
MOD_SKIA_DEFAULT_EXCLUDE=0
if (( ${#EXTRA_DIRS_RESOLVED[@]} > 0 )); then
    for _extra_dir in "${EXTRA_DIRS_RESOLVED[@]}"; do
        if [[ -f "$_extra_dir/StardewMAPI.Nx.ModContent.dll" ]]; then
            MOD_SKIA_DEFAULT_EXCLUDE=1
            break
        fi
    done
fi

declare -a SELECTED=()
declare -a SKIP_NONMANAGED=() SKIP_RUNTIME=() SKIP_DEFAULT=() SKIP_USER=()
FILTER_EXPLICIT=0
if (( ${#EXPLICIT_NAMES[@]} > 0 )); then
    FILTER_EXPLICIT=1
    for _name in "${EXPLICIT_NAMES[@]}"; do
        if [[ ! -f "$SOURCE_DIR/$_name" ]]; then
            die "requested AOT root assembly not found: $SOURCE_DIR/$_name"
        fi
        if [[ "${SRC_MANAGED[$_name]:-0}" != "1" ]]; then
            die "requested AOT root is not a managed PE with CLI metadata: $_name (${SRC_PEERR[$_name]:-unknown}); native DLLs such as GalaxyCSharpGlue.dll cannot be rooted in ILLink/AOT"
        fi
        if [[ -n "${EXCLUDE_SET[$_name]:-}" ]]; then
            SKIP_USER+=("$_name")
            continue
        fi
        _dup=0
        for _existing in "${SELECTED[@]}"; do
            if [[ "$_existing" == "$_name" ]]; then
                _dup=1
                break
            fi
        done
        if (( _dup == 0 )); then
            SELECTED+=("$_name")
        fi
    done
else
    for _name in "${ALL_DLLS[@]}"; do
        if [[ "${SRC_MANAGED[$_name]:-0}" != "1" ]]; then
            SKIP_NONMANAGED+=("$_name")
            continue
        fi
        if is_runtime_name "$_name"; then
            SKIP_RUNTIME+=("$_name")
            continue
        fi
        if [[ -n "${EXCLUDE_SET[$_name]:-}" ]]; then
            SKIP_USER+=("$_name")
            continue
        fi
        if [[ "$_name" == "SkiaSharp.dll" && "$MOD_SKIA_DEFAULT_EXCLUDE" == "1" ]]; then
            SKIP_DEFAULT+=("$_name")
            continue
        fi
        if [[ "$_name" == "CPExtBmFont.dll" ]]; then
            SKIP_DEFAULT+=("$_name")
            continue
        fi
        SELECTED+=("$_name")
    done
fi

# Extra managed roots (--extra-assemblies-dir / AOT_EXTRA_DIRS). Game roots win
# on a duplicate file name; extras are validated as managed PE files and skipped
# as non-managed otherwise. Extras are appended after the game roots.
declare -A SELECTED_LOWER=()
for _name in "${SELECTED[@]}"; do
    SELECTED_LOWER["${_name,,}"]="$_name"
done
declare -a EXTRA_SELECTED=() SKIP_EXTRA_NONMANAGED=() SKIP_EXTRA_DUPLICATE=() SKIP_EXTRA_RUNTIME=()
declare -A EXTRA_SOURCE_DIR=()
for _extra_dir in "${EXTRA_DIRS_RESOLVED[@]}"; do
    _extra_scan_out="$(python_pe_scan "$_extra_dir")"
    while IFS=$'\x1f' read -r _name _managed _mvid _mdefs _mbody _asm _perr; do
        [[ -n "$_name" ]] || continue
        if [[ "$_managed" != "1" ]]; then
            SKIP_EXTRA_NONMANAGED+=("$_name")
            continue
        fi
        _lower="${_name,,}"
        if is_runtime_name "$_name"; then
            SKIP_EXTRA_RUNTIME+=("$_name")
            warn "extra DLL skipped (runtime/BCL assembly, keeping the SDK copy): $_extra_dir/$_name"
            continue
        fi
        if [[ -n "${SELECTED_LOWER[$_lower]:-}" ]]; then
            SKIP_EXTRA_DUPLICATE+=("$_name")
            warn "extra DLL skipped (duplicate file name, keeping ${SELECTED_LOWER[$_lower]}): $_extra_dir/$_name"
            continue
        fi
        if [[ -n "${EXCLUDE_SET[$_name]:-}" ]]; then
            SKIP_USER+=("$_name")
            continue
        fi
        SRC_MANAGED["$_name"]="$_managed"
        SRC_MVID["$_name"]="$_mvid"
        SRC_MDEFS["$_name"]="$_mdefs"
        SRC_MBODY["$_name"]="$_mbody"
        SRC_PEERR["$_name"]="$_perr"
        SELECTED+=("$_name")
        SELECTED_LOWER["$_lower"]="$_name"
        EXTRA_SELECTED+=("$_name")
        EXTRA_SOURCE_DIR["$_name"]="$_extra_dir"
    done <<< "$_extra_scan_out"
done

# --extra-library-trim: extra DLLs listed in scripts/aot-trim/mod-extras-library.txt
# are staged into inputs/ as reference libraries (resolvable through -d inputs)
# but are NOT passed to ILLink as -a root assemblies. Only the remaining extra
# DLLs (mod roots: BakedMods.dll and mod DLLs) stay roots; a root descriptor
# roots StardewModdingAPI.Hosting.EmbeddedEntry.Run and Newtonsoft.Json body
# substitutions stub optional converters so ILLink drops unreachable SMAPI
# subsystems and their BCL dependencies from the trimmed/AOT output.
declare -a EXTRA_LIBRARY_SELECTED=() EXTRA_ROOT_SELECTED=()
declare -A EXTRA_IS_LIBRARY=()
AOT_TRIM_DIR="$STARDEWMAPI_NX_SCRIPTS_DIR/aot-trim"
EXTRA_LIBRARY_ROOT_DESCRIPTOR="$AOT_TRIM_DIR/mod-extras-roots.xml"
EXTRA_LIBRARY_SUBSTITUTIONS="$AOT_TRIM_DIR/mod-extras-substitutions.xml"
EXTRA_LIBRARY_LIST="$AOT_TRIM_DIR/mod-extras-library.txt"
if (( EXTRA_LIBRARY_TRIM )); then
    if (( ${#EXTRA_DIRS_RESOLVED[@]} == 0 )); then
        warn "--extra-library-trim has no effect without --extra-assemblies-dir/AOT_EXTRA_DIRS; ignoring"
        EXTRA_LIBRARY_TRIM=0
    else
        for _trim_file in "$EXTRA_LIBRARY_ROOT_DESCRIPTOR" "$EXTRA_LIBRARY_SUBSTITUTIONS" "$EXTRA_LIBRARY_LIST"; do
            if [[ ! -f "$_trim_file" ]]; then
                die "--extra-library-trim: descriptor/config file not found: $_trim_file"
            fi
        done
        declare -A EXTRA_LIBRARY_NAMES=()
        while IFS= read -r _line || [[ -n "$_line" ]]; do
            _line="${_line%%#*}"
            _line="$(trim "$_line")"
            [[ -n "$_line" ]] || continue
            EXTRA_LIBRARY_NAMES["${_line,,}"]=1
        done < "$EXTRA_LIBRARY_LIST"
        for _name in "${EXTRA_SELECTED[@]}"; do
            if [[ -n "${EXTRA_LIBRARY_NAMES[${_name,,}]:-}" ]]; then
                EXTRA_IS_LIBRARY["$_name"]=1
                EXTRA_LIBRARY_SELECTED+=("$_name")
            else
                EXTRA_ROOT_SELECTED+=("$_name")
            fi
        done
        _has_smapi_root=0
        for _name in "${EXTRA_LIBRARY_SELECTED[@]}"; do
            if [[ "${_name,,}" == "stardewmoddingapi.dll" ]]; then
                _has_smapi_root=1
            fi
        done
        if (( _has_smapi_root == 0 )); then
            die "--extra-library-trim requires StardewModdingAPI.dll among the extra roots (the root descriptor targets StardewModdingAPI.Hosting.EmbeddedEntry.Run)"
        fi
    fi
fi
if (( EXTRA_LIBRARY_TRIM == 0 )); then
    EXTRA_ROOT_SELECTED=("${EXTRA_SELECTED[@]}")
fi

for _name in "${SKIP_DEFAULT[@]}"; do
    case "$_name" in
        SkiaSharp.dll)
            warn "excluding desktop SkiaSharp.dll by default: this mod build stages the managed PNG decoder helper (StardewMAPI.Nx.ModContent.dll) and the managed SkiaSharp compatibility stub (aot-inputs/SkiaSharp.dll), so SMAPI's LoadRawImageData is patched, StardewUI resolves against the stub and the game's takeMapScreenshot is a no-op; dropping the desktop SkiaSharp wrapper saves ~2.4 MB .text (CALL26 headroom / 256 MiB NRO loader cap). Pass it explicitly via --assemblies/AOT_ASSEMBLIES to include it" ;;
        *)
            warn "excluding $_name by default: it references MonoGame.Framework.Content.Pipeline (Content Pipeline build-time assembly, not shipped with the game); pass it explicitly via --assemblies/AOT_ASSEMBLIES to override" ;;
    esac
done
if (( ${#SELECTED[@]} == 0 )); then
    die "no assemblies selected for AOT from $SOURCE_DIR (scanned=${#ALL_DLLS[@]}, non-managed=${#SKIP_NONMANAGED[@]}, runtime=${#SKIP_RUNTIME[@]}, default-excluded=${#SKIP_DEFAULT[@]}, user-excluded=${#SKIP_USER[@]}); pass --assemblies/AOT_ASSEMBLIES to override the automatic filter"
fi
for _name in "${SELECTED[@]}"; do
    if [[ -z "${SRC_MVID[$_name]:-}" ]]; then
        warn "could not extract raw MVID for $_name (${SRC_PEERR[$_name]:-no-guid-stream}); manifest records null and relies on SHA-256"
    fi
done

log "Work directory: $WORKDIR"
log "mono-nx SDK: $SDK_DIR"
log "Input source: $SOURCE_DIR (mode: $INPUT_MODE, explicit roots: $( (( FILTER_EXPLICIT )) && printf 'yes' || printf 'no' ))"
log "Input filter: ${#ALL_DLLS[@]} DLL(s) scanned, ${#SELECTED[@]} selected, skipped non-managed=${#SKIP_NONMANAGED[@]} runtime=${#SKIP_RUNTIME[@]} default-excluded=${#SKIP_DEFAULT[@]} user-excluded=${#SKIP_USER[@]}"
if (( ${#EXTRA_DIRS_RESOLVED[@]} > 0 )); then
    log "Extra assembly dirs (${#EXTRA_DIRS_RESOLVED[@]}): ${EXTRA_DIRS_RESOLVED[*]}"
    log "Extra roots: ${#EXTRA_SELECTED[@]} selected, skipped non-managed=${#SKIP_EXTRA_NONMANAGED[@]} runtime=${#SKIP_EXTRA_RUNTIME[@]} duplicate=${#SKIP_EXTRA_DUPLICATE[@]}"
    if (( EXTRA_LIBRARY_TRIM )); then
        log "Extra library trim: -a roots(${#EXTRA_ROOT_SELECTED[@]})=${EXTRA_ROOT_SELECTED[*]:-none}; reference libraries(${#EXTRA_LIBRARY_SELECTED[@]})=${EXTRA_LIBRARY_SELECTED[*]:-none}"
        log "Extra library trim: descriptor=$EXTRA_LIBRARY_ROOT_DESCRIPTOR substitutions=$EXTRA_LIBRARY_SUBSTITUTIONS"
    fi
fi
log "Selected roots (${#SELECTED[@]}): ${SELECTED[*]}"
log "AOT stage: $AOT_DIR"
log "AOT flags: $AOT_FLAGS"
log "AOT trampoline pools (--aot): $TRAMP_SUMMARY"
log "AOT flags effective: $AOT_EFFECTIVE_FLAGS"
if (( AOT_DEDUP_ENABLED )); then
    log "AOT dedup: enabled (pass 1 flags: $AOT_PASS1_FLAGS; pooled pass flags: $DEDUP_PASS2_FLAGS; container: $DEDUP_CONTAINER_NAME; csc: $CSC_DLL; backend: $( (( LLVM_AOT )) && printf 'LLVM (--llvm, sidecars *-llvm.o)' || printf 'Mono AOT' ))"
else
    log "AOT dedup: disabled"
fi
if (( LLVM_AOT )); then
    log "LLVM AOT: enabled (compiler=$LLVM_AOT_DIR/mono-aot-cross$( (( LLVM_AOT_BUNDLED_IN_SDK )) && printf ' [bundled in SDK]' || true ); ${LLVM_AOT_COMPILER_VERSION:-?}; ${LLVM_AOT_LLVM_LINE:-LLVM: yes}; ${LLVM_AOT_LLC_VERSION:-?}; opt sha256 ${LLVM_AOT_OPT_SHA:0:12}, llc sha256 ${LLVM_AOT_LLC_SHA:0:12}, mono-aot-cross sha256 ${LLVM_AOT_COMPILER_SHA:0:12})"
    log "LLVM AOT invocation: mono-aot-cross --llvm ... --aot=<flags>,outfile=<obj>.pending,llvm-path=$LLVM_AOT_DIR/,llvm-outfile=<obj>-llvm.o.pending,temp-path=<aot>/tmp/llvm-<module>,tool-prefix=$AOT_TOOL_PREFIX"
else
    log "LLVM AOT: disabled (standard Mono AOT backend; pass --llvm or AOT_LLVM=1 for LLVM AOT)"
fi
log "mono-nx SDK: $SDK_DIR ($SDK_CONFIG configuration)"
log "BCL search paths: CoreLib=$MONO_DLL_DIR framework=$RUNTIME_DLL_DIR"

# ILLink options:
#   --keep-metadata parametername (always): the mono-nx SDK's ILLink removes
#     parameter names from trimmed metadata by default, which renames
#     constructor parameters to P_0.. in the trimmed DLLs. Newtonsoft.Json's
#     DefaultContractResolver.CreateConstructorParameters matches JSON members
#     to constructor parameters by name, so trimmed SMAPI otherwise fails at
#     startup (SConfig "A member with the name '' already exists", ModDataModel
#     "Unable to find a constructor to use"). Metadata-only, no IL change
#     (trimmed DLLs grow a few KB); docs/research/mods-link-budget.md §8.
#   --disable-opt ipconstprop (extras only): extra roots bring real-world
#     assemblies (no-JIT SMAPI, SMAPI.Toolkit, System.Net.Http.Formatting, ...)
#     whose valid IL makes the mono-nx SDK's Debug ILLink (9.0.0) hit
#     Debug.Fail("Invalid IL or a bug in the scanner") in
#     MethodBodyScanner.Scan's ret stack check after ipconstprop rewrites
#     constant-return call sites. Disabling the ipconstprop optimization for
#     extra runs avoids the Debug-only assert without changing link semantics
#     (trimming keeps a little more code). Runs without extras keep the default
#     ipconstprop behaviour.
declare -a ILLINK_EXTRA_ARGS=(--keep-metadata parametername)
if (( ${#EXTRA_DIRS_RESOLVED[@]} > 0 )); then
    ILLINK_EXTRA_ARGS+=(--disable-opt ipconstprop)
fi
log "ILLink extra args: ${ILLINK_EXTRA_ARGS[*]}"
declare -a ILLINK_TRIM_ARGS=()
if (( EXTRA_LIBRARY_TRIM )); then
    ILLINK_TRIM_ARGS+=(-x "$EXTRA_LIBRARY_ROOT_DESCRIPTOR" --substitutions "$EXTRA_LIBRARY_SUBSTITUTIONS")
fi

if (( DRY_RUN )); then
    illink_cmd=(
        "$DOTNET_BIN" "$ILLINK_DLL"
        "${ILLINK_X_ARGS[@]}"
        --feature System.Resources.UseSystemResourceKeys true
        -d "$INPUT_DIR" -d "$MONO_DLL_DIR" -d "$RUNTIME_DLL_DIR"
        --trim-mode link
        "${ILLINK_TRIM_ARGS[@]}"
        "${ILLINK_EXTRA_ARGS[@]}"
        -out "$TRIMMED_DIR"
    )
    for _name in "${SELECTED[@]}"; do
        if [[ -n "${EXTRA_IS_LIBRARY[$_name]:-}" ]]; then
            continue
        fi
        illink_cmd+=(-a "$INPUT_DIR/$_name")
    done
    log "dry-run: selected managed inputs would be copied to $INPUT_DIR"
    log "dry-run: ILLink command:"
    printf '  '
    printf '%q ' "${illink_cmd[@]}"
    printf '\n'
    log "dry-run: then mono-aot-cross --path=${TRIMMED_DIR} --path=${MONO_DLL_DIR} --path=${RUNTIME_DLL_DIR} --aot=${AOT_PASS1_FLAGS},outfile=<obj>.pending,tool-prefix=${AOT_TOOL_PREFIX} <trimmed-dll> for every trimmed DLL ($CORELIB_NAME first)"
    if (( LLVM_AOT )); then
        log "dry-run: LLVM AOT enabled: LD_LIBRARY_PATH=$LLVM_AOT_DIR ${LLVM_AOT_DIR}/mono-aot-cross --llvm --path=${TRIMMED_DIR} --path=${MONO_DLL_DIR} --path=${RUNTIME_DLL_DIR} --aot=${AOT_PASS1_FLAGS},outfile=<obj>.pending,llvm-path=${LLVM_AOT_DIR}/,llvm-outfile=<obj>-llvm.o.pending,temp-path=${AOT_DIR}/tmp/llvm-<module>,tool-prefix=${AOT_TOOL_PREFIX} <trimmed-dll> for every trimmed DLL ($CORELIB_NAME first); sidecars obj/<module>-llvm.o are linked by stage_link.sh"
        log "dry-run: LLVM AOT fallback: modules whose file name starts with a digit (e.g. 0Harmony.dll) are compiled with the standard Mono AOT backend (no -llvm.o sidecar) and listed under llvm.fallbackModules in aot-manifest.json; all other modules keep LLVM and the dedup pool pass stays LLVM"
    fi
    if (( AOT_DEDUP_ENABLED )); then
        if (( LLVM_AOT )); then
            log "dry-run: --aot-dedup: then generate the empty container ${DEDUP_CONTAINER_NAME} with $DOTNET_BIN $CSC_DLL -nologo -nostdlib+ -noconfig -target:library, copy trimmed DLLs + ${DEDUP_CONTAINER_NAME} to $AOT_DIR/dedup-inputs and run one LD_LIBRARY_PATH=$LLVM_AOT_DIR ${LLVM_AOT_DIR}/mono-aot-cross --llvm --path=$AOT_DIR/dedup-inputs --path=$MONO_DLL_DIR --path=$RUNTIME_DLL_DIR --aot=${DEDUP_PASS2_FLAGS},outfile=$AOT_DIR/dedup-inputs/aot-instances.dll.o,llvm-path=$LLVM_AOT_DIR/,llvm-outfile=$AOT_DIR/dedup-inputs/aot-instances.dll-llvm.o,temp-path=$AOT_DIR/tmp/llvm/aot-instances.dll,tool-prefix=${AOT_TOOL_PREFIX} <every trimmed dll> ${DEDUP_CONTAINER_NAME}, emitting obj/aot-instances.dll.o + obj/aot-instances.dll-llvm.o registered as mono_aot_module_aot_instances_info"
        else
            log "dry-run: --aot-dedup: then generate the empty container ${DEDUP_CONTAINER_NAME} with $DOTNET_BIN $CSC_DLL -nologo -nostdlib+ -noconfig -target:library, copy trimmed DLLs + ${DEDUP_CONTAINER_NAME} to $AOT_DIR/dedup-inputs and run one mono-aot-cross --path=$AOT_DIR/dedup-inputs --path=$MONO_DLL_DIR --path=$RUNTIME_DLL_DIR --aot=${DEDUP_PASS2_FLAGS},tool-prefix=${AOT_TOOL_PREFIX} <every trimmed dll> ${DEDUP_CONTAINER_NAME} (no outfile=), emitting obj/aot-instances.dll.o registered as mono_aot_module_aot_instances_info"
        fi
    fi
    if [[ "$BCL_PATCH_STATUS" == "skipped" ]]; then
        log "dry-run: BCL patch skipped: $BCL_PATCH_REASON"
    elif [[ -z "$BCL_PATCH_STATUS" ]]; then
        log "dry-run: BCL patch command: $DOTNET_BIN $BCL_PATCH_CLI patch-bcl --input $BCL_PATCH_TARGET --output $AOT_DIR/bcl/System.Private.Xml.dll; patched DLL is installed into the per-run SDK overlay $AOT_DIR/sdk-overlay (shared SDK is never modified) (sha256 $BCL_PATCH_ORIGINAL_SHA)"
    fi
    if [[ "$BCL_PROCESS_PATCH_STATUS" == "skipped" ]]; then
        log "dry-run: BCL process patch skipped: $BCL_PROCESS_PATCH_REASON"
    elif [[ -z "$BCL_PROCESS_PATCH_STATUS" ]]; then
        log "dry-run: BCL process patch command: $DOTNET_BIN $BCL_PATCH_CLI patch-bcl --input $BCL_PROCESS_PATCH_TARGET --output $AOT_DIR/bcl/System.Diagnostics.Process.dll; patched DLL is installed into the per-run SDK overlay $AOT_DIR/sdk-overlay (shared SDK is never modified) (sha256 $BCL_PROCESS_PATCH_ORIGINAL_SHA)"
    fi
    if [[ "$BCL_METADATA_PATCH_STATUS" == "skipped" ]]; then
        log "dry-run: BCL metadata patch skipped: $BCL_METADATA_PATCH_REASON"
    elif [[ -z "$BCL_METADATA_PATCH_STATUS" ]]; then
        log "dry-run: BCL metadata patch command: $DOTNET_BIN $BCL_PATCH_CLI patch-bcl --input $BCL_METADATA_PATCH_TARGET --output $AOT_DIR/bcl/System.Reflection.Metadata.dll; patched DLL is installed into the per-run SDK overlay $AOT_DIR/sdk-overlay (shared SDK is never modified) (sha256 $BCL_METADATA_PATCH_ORIGINAL_SHA)"
    fi
    log "dry-run: skipped details would be written to $AOT_LOG_DIR/input-filter.log and aot-manifest.json (skipped non-managed=${#SKIP_NONMANAGED[@]}, runtime=${#SKIP_RUNTIME[@]}, default-excluded=${#SKIP_DEFAULT[@]}, user-excluded=${#SKIP_USER[@]}${EXTRA_DIRS_RESOLVED:+; extra selected=${#EXTRA_SELECTED[@]}, extra non-managed=${#SKIP_EXTRA_NONMANAGED[@]}, extra runtime=${#SKIP_EXTRA_RUNTIME[@]}, extra duplicate=${#SKIP_EXTRA_DUPLICATE[@]}})"
    exit 0
fi

# The AOT stage is always rebuilt to avoid mixing objects from different inputs.
rm -rf "$AOT_DIR"
mkdir -p "$INPUT_DIR" "$TRIMMED_DIR" "$AOT_OBJ_DIR" "$ROMFS_DIR" "$AOT_LOG_DIR"

# Never patch the shared mono-nx SDK in place: give this run a private SDK framework
# overlay copy and point ILLink / mono-aot-cross at it, so SIGKILL/cancel or concurrent
# builds can never leave the persistent SDK patched or race on its DLLs.
SDK_RUNTIME_DLL_DIR_ORIG="$RUNTIME_DLL_DIR"
SDK_OVERLAY_DIR="$AOT_DIR/sdk-overlay"
mkdir -p "$SDK_OVERLAY_DIR"
cp -pR "$SDK_RUNTIME_DLL_DIR_ORIG/." "$SDK_OVERLAY_DIR/"
RUNTIME_DLL_DIR="$SDK_OVERLAY_DIR"
BCL_PATCH_TARGET="$RUNTIME_DLL_DIR/System.Private.Xml.dll"
BCL_PROCESS_PATCH_TARGET="$RUNTIME_DLL_DIR/System.Diagnostics.Process.dll"
BCL_METADATA_PATCH_TARGET="$RUNTIME_DLL_DIR/System.Reflection.Metadata.dll"

# Stage a sanitized copy of the selected managed DLLs so ILLink's -d directory
# never contains the game's .NET 6 runtime DLLs or native DLLs.
declare -A RAW_SHA=() RAW_BYTES=()
for _name in "${SELECTED[@]}"; do
    _input_src="$SOURCE_DIR/$_name"
    if [[ -n "${EXTRA_SOURCE_DIR[$_name]:-}" ]]; then
        _input_src="${EXTRA_SOURCE_DIR[$_name]}/$_name"
    fi
    cp -p "$_input_src" "$INPUT_DIR/$_name"
    _sha_src="$(sha256 "$_input_src")"
    _sha_dst="$(sha256 "$INPUT_DIR/$_name")"
    if [[ "$_sha_src" != "$_sha_dst" ]]; then
        error "staged input differs from source after copy: $_name ($_sha_src != $_sha_dst)"
        exit 1
    fi
    RAW_SHA["$_name"]="$_sha_src"
    RAW_BYTES["$_name"]="$(file_size "$INPUT_DIR/$_name")"
done

FILTER_TSV="$AOT_DIR/input-filter.tsv"
: > "$FILTER_TSV"
for _name in "${SELECTED[@]}"; do
    if [[ -n "${EXTRA_SOURCE_DIR[$_name]:-}" ]]; then
        printf '%s\textra\n' "$_name" >> "$FILTER_TSV"
    else
        printf '%s\tselected\n' "$_name" >> "$FILTER_TSV"
    fi
done
for _name in "${SKIP_NONMANAGED[@]}"; do printf '%s\tnonManaged\n' "$_name" >> "$FILTER_TSV"; done
for _name in "${SKIP_RUNTIME[@]}"; do printf '%s\truntime\n' "$_name" >> "$FILTER_TSV"; done
for _name in "${SKIP_DEFAULT[@]}"; do printf '%s\tdefaultExcluded\n' "$_name" >> "$FILTER_TSV"; done
for _name in "${SKIP_USER[@]}"; do printf '%s\tuserExcluded\n' "$_name" >> "$FILTER_TSV"; done
for _name in "${SKIP_EXTRA_NONMANAGED[@]}"; do printf '%s\textraNonManaged\n' "$_name" >> "$FILTER_TSV"; done
for _name in "${SKIP_EXTRA_RUNTIME[@]}"; do printf '%s\textraRuntime\n' "$_name" >> "$FILTER_TSV"; done
for _name in "${SKIP_EXTRA_DUPLICATE[@]}"; do printf '%s\textraDuplicate\n' "$_name" >> "$FILTER_TSV"; done

FILTER_LOG="$AOT_LOG_DIR/input-filter.log"
{
    printf 'source: %s\n' "$SOURCE_DIR"
    printf 'mode: %s\n' "$INPUT_MODE"
    printf 'explicit roots: %s\n' "$( (( FILTER_EXPLICIT )) && printf 'yes' || printf 'no' )"
    printf 'scanned DLLs: %d\n' "${#ALL_DLLS[@]}"
    printf 'selected (%d):\n' "${#SELECTED[@]}"
    for _name in "${SELECTED[@]}"; do printf '  + %s\n' "$_name"; done
    printf 'skipped non-managed (%d):\n' "${#SKIP_NONMANAGED[@]}"
    for _name in "${SKIP_NONMANAGED[@]}"; do printf '  - %s\n' "$_name"; done
    printf 'skipped runtime/BCL (%d):\n' "${#SKIP_RUNTIME[@]}"
    for _name in "${SKIP_RUNTIME[@]}"; do printf '  - %s\n' "$_name"; done
    printf 'skipped default-excluded (%d):\n' "${#SKIP_DEFAULT[@]}"
    for _name in "${SKIP_DEFAULT[@]}"; do printf '  - %s\n' "$_name"; done
    printf 'skipped user-excluded (%d):\n' "${#SKIP_USER[@]}"
    for _name in "${SKIP_USER[@]}"; do printf '  - %s\n' "$_name"; done
    if (( ${#EXTRA_DIRS_RESOLVED[@]} > 0 )); then
        printf 'extra assembly dirs (%d):\n' "${#EXTRA_DIRS_RESOLVED[@]}"
        for _extra_dir in "${EXTRA_DIRS_RESOLVED[@]}"; do printf '  = %s\n' "$_extra_dir"; done
        printf 'selected extra roots (%d):\n' "${#EXTRA_SELECTED[@]}"
        for _name in "${EXTRA_SELECTED[@]}"; do printf '  + %s (%s)\n' "$_name" "${EXTRA_SOURCE_DIR[$_name]}"; done
        printf 'skipped extra non-managed (%d):\n' "${#SKIP_EXTRA_NONMANAGED[@]}"
        for _name in "${SKIP_EXTRA_NONMANAGED[@]}"; do printf '  - %s\n' "$_name"; done
        printf 'skipped extra runtime/BCL (%d):\n' "${#SKIP_EXTRA_RUNTIME[@]}"
        for _name in "${SKIP_EXTRA_RUNTIME[@]}"; do printf '  - %s\n' "$_name"; done
        printf 'skipped extra duplicate (%d):\n' "${#SKIP_EXTRA_DUPLICATE[@]}"
        for _name in "${SKIP_EXTRA_DUPLICATE[@]}"; do printf '  - %s\n' "$_name"; done
    fi
} > "$FILTER_LOG"

# --- BCL patch: SDK System.Private.Xml.dll -----------------------------------
# Applies the .NET 9/10 reflection XmlSerializer fixes (writer ShouldSerialize
# BindingFlags.DeclaredOnly, reader collection Add resolution) to the SDK DLL
# ILLink resolves System.Private.Xml from, then restores the original SDK file
# on exit. `patch-bcl` is idempotent: an already patched SDK reports
# AlreadyPatched and is left untouched.
BCL_PATCH_DIR="$AOT_DIR/bcl"
BCL_PATCH_OUT="$BCL_PATCH_DIR/System.Private.Xml.dll"
BCL_PATCH_BACKUP="$BCL_PATCH_DIR/System.Private.Xml.sdk-orig.dll"
BCL_PATCH_LOG="$AOT_LOG_DIR/bcl-patch.log"
BCL_PROCESS_PATCH_OUT="$BCL_PATCH_DIR/System.Diagnostics.Process.dll"
BCL_PROCESS_PATCH_BACKUP="$BCL_PATCH_DIR/System.Diagnostics.Process.sdk-orig.dll"
BCL_PROCESS_PATCH_LOG="$AOT_LOG_DIR/bcl-process-patch.log"
BCL_METADATA_PATCH_OUT="$BCL_PATCH_DIR/System.Reflection.Metadata.dll"
BCL_METADATA_PATCH_BACKUP="$BCL_PATCH_DIR/System.Reflection.Metadata.sdk-orig.dll"
BCL_METADATA_PATCH_LOG="$AOT_LOG_DIR/bcl-metadata-patch.log"
BCL_SDK_INSTALLED=0
BCL_PROCESS_SDK_INSTALLED=0
BCL_METADATA_SDK_INSTALLED=0
_restore_sdk_bcl() {
    if [[ "${BCL_SDK_INSTALLED:-0}" == "1" && -f "$BCL_PATCH_BACKUP" ]]; then
        if cp -p "$BCL_PATCH_BACKUP" "$BCL_PATCH_TARGET" 2>/dev/null; then
            BCL_SDK_INSTALLED=0
            log "BCL patch: restored original SDK $BCL_PATCH_TARGET"
        else
            warn "BCL patch: could not restore the original SDK $BCL_PATCH_TARGET from $BCL_PATCH_BACKUP"
        fi
    fi
    if [[ "${BCL_PROCESS_SDK_INSTALLED:-0}" == "1" && -f "$BCL_PROCESS_PATCH_BACKUP" ]]; then
        if cp -p "$BCL_PROCESS_PATCH_BACKUP" "$BCL_PROCESS_PATCH_TARGET" 2>/dev/null; then
            BCL_PROCESS_SDK_INSTALLED=0
            log "BCL process patch: restored original SDK $BCL_PROCESS_PATCH_TARGET"
        else
            warn "BCL process patch: could not restore the original SDK $BCL_PROCESS_PATCH_TARGET from $BCL_PROCESS_PATCH_BACKUP"
        fi
    fi
    if [[ "${BCL_METADATA_SDK_INSTALLED:-0}" == "1" && -f "$BCL_METADATA_PATCH_BACKUP" ]]; then
        if cp -p "$BCL_METADATA_PATCH_BACKUP" "$BCL_METADATA_PATCH_TARGET" 2>/dev/null; then
            BCL_METADATA_SDK_INSTALLED=0
            log "BCL metadata patch: restored original SDK $BCL_METADATA_PATCH_TARGET"
        else
            warn "BCL metadata patch: could not restore the original SDK $BCL_METADATA_PATCH_TARGET from $BCL_METADATA_PATCH_BACKUP"
        fi
    fi
}
if [[ -z "$BCL_PATCH_STATUS" ]]; then
    mkdir -p "$BCL_PATCH_DIR"
    cp -p "$BCL_PATCH_TARGET" "$BCL_PATCH_BACKUP"
    _bcl_backup_sha="$(sha256 "$BCL_PATCH_BACKUP")"
    if [[ "$_bcl_backup_sha" != "$BCL_PATCH_ORIGINAL_SHA" ]]; then
        error "BCL patch: SDK backup SHA-256 ($_bcl_backup_sha) differs from recorded original ($BCL_PATCH_ORIGINAL_SHA): $BCL_PATCH_TARGET"
        exit 1
    fi
    log "BCL patch: running $DOTNET_BIN $BCL_PATCH_CLI patch-bcl --input $BCL_PATCH_TARGET --output $BCL_PATCH_OUT"
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" "$BCL_PATCH_CLI" patch-bcl \
        --input "$BCL_PATCH_TARGET" --output "$BCL_PATCH_OUT" > "$BCL_PATCH_LOG" 2>&1
    bcl_patch_exit=$?
    set -e
    if (( bcl_patch_exit != 0 )); then
        error "BCL patch failed with exit code $bcl_patch_exit (log: $BCL_PATCH_LOG)"
        tail -n 20 "$BCL_PATCH_LOG" >&2 || true
        exit 1
    fi
    if [[ ! -f "$BCL_PATCH_OUT" ]]; then
        error "BCL patch succeeded but did not write $BCL_PATCH_OUT (log: $BCL_PATCH_LOG)"
        exit 1
    fi
    _bcl_status_line="$(grep -m1 -E '^Status: (Applied|AlreadyPatched|Failed), verified=(True|False)$' "$BCL_PATCH_LOG" || true)"
    _bcl_patched_sha="$(sha256 "$BCL_PATCH_OUT")"
    case "$_bcl_status_line" in
        "Status: Applied, verified=True")
            if [[ "$_bcl_patched_sha" == "$BCL_PATCH_ORIGINAL_SHA" ]]; then
                error "BCL patch reported Applied but the patched SHA-256 equals the SDK original: $_bcl_patched_sha"
                exit 1
            fi
            trap - EXIT
            BCL_SDK_INSTALLED=0
            cp -p "$BCL_PATCH_OUT" "$BCL_PATCH_TARGET"
            _bcl_installed_sha="$(sha256 "$BCL_PATCH_TARGET")"
            if [[ "$_bcl_installed_sha" != "$_bcl_patched_sha" ]]; then
                error "BCL patch install verification failed: SDK has $_bcl_installed_sha, expected $_bcl_patched_sha"
                exit 1
            fi
            BCL_PATCH_STATUS="applied"
            BCL_PATCH_PATCHED_SHA="$_bcl_patched_sha"
            BCL_PATCH_REASON="patched per-run SDK overlay System.Private.Xml.dll before ILLink (writer ShouldSerialize BindingFlags.DeclaredOnly + reader ResolveAddMethod); shared SDK untouched"
            log "BCL patch applied: $BCL_PATCH_TARGET ($BCL_PATCH_ORIGINAL_SHA -> $_bcl_patched_sha; backup $BCL_PATCH_BACKUP)"
            ;;
        "Status: AlreadyPatched, verified=True")
            if [[ "$_bcl_patched_sha" != "$BCL_PATCH_ORIGINAL_SHA" ]]; then
                error "BCL patch reported AlreadyPatched but the output SHA-256 ($_bcl_patched_sha) differs from the SDK original ($BCL_PATCH_ORIGINAL_SHA)"
                exit 1
            fi
            BCL_PATCH_STATUS="already-patched"
            BCL_PATCH_PATCHED_SHA="$_bcl_patched_sha"
            BCL_PATCH_REASON="SDK System.Private.Xml.dll already contains the BCL patch; no change needed"
            log "BCL patch already present in $BCL_PATCH_TARGET (sha256 $_bcl_patched_sha)"
            ;;
        *)
            error "BCL patch produced an unrecognized report line '${_bcl_status_line:-<missing>}' (log: $BCL_PATCH_LOG)"
            exit 1
            ;;
    esac
fi

# --- BCL patch: SDK System.Diagnostics.Process.dll (unsupported-OS placeholder) ---
if [[ -z "$BCL_PROCESS_PATCH_STATUS" ]]; then
    mkdir -p "$BCL_PATCH_DIR"
    cp -p "$BCL_PROCESS_PATCH_TARGET" "$BCL_PROCESS_PATCH_BACKUP"
    _bcl_process_backup_sha="$(sha256 "$BCL_PROCESS_PATCH_BACKUP")"
    if [[ "$_bcl_process_backup_sha" != "$BCL_PROCESS_PATCH_ORIGINAL_SHA" ]]; then
        error "BCL process patch: SDK backup SHA-256 ($_bcl_process_backup_sha) differs from recorded original ($BCL_PROCESS_PATCH_ORIGINAL_SHA): $BCL_PROCESS_PATCH_TARGET"
        exit 1
    fi
    log "BCL process patch: running $DOTNET_BIN $BCL_PATCH_CLI patch-bcl --input $BCL_PROCESS_PATCH_TARGET --output $BCL_PROCESS_PATCH_OUT"
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" "$BCL_PATCH_CLI" patch-bcl \
        --input "$BCL_PROCESS_PATCH_TARGET" --output "$BCL_PROCESS_PATCH_OUT" > "$BCL_PROCESS_PATCH_LOG" 2>&1
    bcl_process_patch_exit=$?
    set -e
    if (( bcl_process_patch_exit != 0 )); then
        error "BCL process patch failed with exit code $bcl_process_patch_exit (log: $BCL_PROCESS_PATCH_LOG)"
        tail -n 20 "$BCL_PROCESS_PATCH_LOG" >&2 || true
        exit 1
    fi
    if [[ ! -f "$BCL_PROCESS_PATCH_OUT" ]]; then
        error "BCL process patch succeeded but did not write $BCL_PROCESS_PATCH_OUT (log: $BCL_PROCESS_PATCH_LOG)"
        exit 1
    fi
    _bcl_process_status_line="$(grep -m1 -E '^Status: (Applied|AlreadyPatched|Failed), verified=(True|False)$' "$BCL_PROCESS_PATCH_LOG" || true)"
    _bcl_process_patched_sha="$(sha256 "$BCL_PROCESS_PATCH_OUT")"
    case "$_bcl_process_status_line" in
        "Status: Applied, verified=True")
            if [[ "$_bcl_process_patched_sha" == "$BCL_PROCESS_PATCH_ORIGINAL_SHA" ]]; then
                error "BCL process patch reported Applied but the patched SHA-256 equals the SDK original: $_bcl_process_patched_sha"
                exit 1
            fi
            trap - EXIT
            BCL_PROCESS_SDK_INSTALLED=0
            cp -p "$BCL_PROCESS_PATCH_OUT" "$BCL_PROCESS_PATCH_TARGET"
            _bcl_process_installed_sha="$(sha256 "$BCL_PROCESS_PATCH_TARGET")"
            if [[ "$_bcl_process_installed_sha" != "$_bcl_process_patched_sha" ]]; then
                error "BCL process patch install verification failed: SDK has $_bcl_process_installed_sha, expected $_bcl_process_patched_sha"
                exit 1
            fi
            BCL_PROCESS_PATCH_STATUS="applied"
            BCL_PROCESS_PATCH_PATCHED_SHA="$_bcl_process_patched_sha"
            BCL_PROCESS_PATCH_REASON="patched per-run SDK overlay System.Diagnostics.Process.dll before ILLink (cached GetCurrentProcess, memory getters via GC, no-op Start/Kill/priority/affinity/ProcessStartInfo); shared SDK untouched"
            log "BCL process patch applied: $BCL_PROCESS_PATCH_TARGET ($BCL_PROCESS_PATCH_ORIGINAL_SHA -> $_bcl_process_patched_sha; backup $BCL_PROCESS_PATCH_BACKUP)"
            ;;
        "Status: AlreadyPatched, verified=True")
            if [[ "$_bcl_process_patched_sha" != "$BCL_PROCESS_PATCH_ORIGINAL_SHA" ]]; then
                error "BCL process patch reported AlreadyPatched but the output SHA-256 ($_bcl_process_patched_sha) differs from the SDK original ($BCL_PROCESS_PATCH_ORIGINAL_SHA)"
                exit 1
            fi
            BCL_PROCESS_PATCH_STATUS="already-patched"
            BCL_PROCESS_PATCH_PATCHED_SHA="$_bcl_process_patched_sha"
            BCL_PROCESS_PATCH_REASON="SDK System.Diagnostics.Process.dll already contains the BCL patch; no change needed"
            log "BCL process patch already present in $BCL_PROCESS_PATCH_TARGET (sha256 $_bcl_process_patched_sha)"
            ;;
        *)
            error "BCL process patch produced an unrecognized report line '${_bcl_process_status_line:-<missing>}' (log: $BCL_PROCESS_PATCH_LOG)"
            exit 1
            ;;
    esac
fi

# --- BCL patch: SDK System.Reflection.Metadata.dll (disable MemoryMappedFile blocks) ---
if [[ -z "$BCL_METADATA_PATCH_STATUS" ]]; then
    mkdir -p "$BCL_PATCH_DIR"
    cp -p "$BCL_METADATA_PATCH_TARGET" "$BCL_METADATA_PATCH_BACKUP"
    _bcl_metadata_backup_sha="$(sha256 "$BCL_METADATA_PATCH_BACKUP")"
    if [[ "$_bcl_metadata_backup_sha" != "$BCL_METADATA_PATCH_ORIGINAL_SHA" ]]; then
        error "BCL metadata patch: SDK backup SHA-256 ($_bcl_metadata_backup_sha) differs from recorded original ($BCL_METADATA_PATCH_ORIGINAL_SHA): $BCL_METADATA_PATCH_TARGET"
        exit 1
    fi
    log "BCL metadata patch: running $DOTNET_BIN $BCL_PATCH_CLI patch-bcl --input $BCL_METADATA_PATCH_TARGET --output $BCL_METADATA_PATCH_OUT"
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" "$BCL_PATCH_CLI" patch-bcl \
        --input "$BCL_METADATA_PATCH_TARGET" --output "$BCL_METADATA_PATCH_OUT" > "$BCL_METADATA_PATCH_LOG" 2>&1
    bcl_metadata_patch_exit=$?
    set -e
    if (( bcl_metadata_patch_exit != 0 )); then
        error "BCL metadata patch failed with exit code $bcl_metadata_patch_exit (log: $BCL_METADATA_PATCH_LOG)"
        tail -n 20 "$BCL_METADATA_PATCH_LOG" >&2 || true
        exit 1
    fi
    if [[ ! -f "$BCL_METADATA_PATCH_OUT" ]]; then
        error "BCL metadata patch succeeded but did not write $BCL_METADATA_PATCH_OUT (log: $BCL_METADATA_PATCH_LOG)"
        exit 1
    fi
    _bcl_metadata_status_line="$(grep -m1 -E '^Status: (Applied|AlreadyPatched|Failed), verified=(True|False)$' "$BCL_METADATA_PATCH_LOG" || true)"
    _bcl_metadata_patched_sha="$(sha256 "$BCL_METADATA_PATCH_OUT")"
    case "$_bcl_metadata_status_line" in
        "Status: Applied, verified=True")
            if [[ "$_bcl_metadata_patched_sha" == "$BCL_METADATA_PATCH_ORIGINAL_SHA" ]]; then
                error "BCL metadata patch reported Applied but the patched SHA-256 equals the SDK original: $_bcl_metadata_patched_sha"
                exit 1
            fi
            trap - EXIT
            BCL_METADATA_SDK_INSTALLED=0
            cp -p "$BCL_METADATA_PATCH_OUT" "$BCL_METADATA_PATCH_TARGET"
            _bcl_metadata_installed_sha="$(sha256 "$BCL_METADATA_PATCH_TARGET")"
            if [[ "$_bcl_metadata_installed_sha" != "$_bcl_metadata_patched_sha" ]]; then
                error "BCL metadata patch install verification failed: SDK has $_bcl_metadata_installed_sha, expected $_bcl_metadata_patched_sha"
                exit 1
            fi
            BCL_METADATA_PATCH_STATUS="applied"
            BCL_METADATA_PATCH_PATCHED_SHA="$_bcl_metadata_patched_sha"
            BCL_METADATA_PATCH_REASON="patched per-run SDK overlay System.Reflection.Metadata.dll before ILLink (disable MemoryMappedFile blocks; stream read path); shared SDK untouched"
            log "BCL metadata patch applied: $BCL_METADATA_PATCH_TARGET ($BCL_METADATA_PATCH_ORIGINAL_SHA -> $_bcl_metadata_patched_sha; backup $BCL_METADATA_PATCH_BACKUP)"
            ;;
        "Status: AlreadyPatched, verified=True")
            if [[ "$_bcl_metadata_patched_sha" != "$BCL_METADATA_PATCH_ORIGINAL_SHA" ]]; then
                error "BCL metadata patch reported AlreadyPatched but the output SHA-256 ($_bcl_metadata_patched_sha) differs from the SDK original ($BCL_METADATA_PATCH_ORIGINAL_SHA)"
                exit 1
            fi
            BCL_METADATA_PATCH_STATUS="already-patched"
            BCL_METADATA_PATCH_PATCHED_SHA="$_bcl_metadata_patched_sha"
            BCL_METADATA_PATCH_REASON="SDK System.Reflection.Metadata.dll already contains the BCL patch; no change needed"
            log "BCL metadata patch already present in $BCL_METADATA_PATCH_TARGET (sha256 $_bcl_metadata_patched_sha)"
            ;;
        *)
            error "BCL metadata patch produced an unrecognized report line '${_bcl_metadata_status_line:-<missing>}' (log: $BCL_METADATA_PATCH_LOG)"
            exit 1
            ;;
    esac
fi

# --- ILLink trim ------------------------------------------------------------
illink_cmd=(
    "$DOTNET_BIN" "$ILLINK_DLL"
    "${ILLINK_X_ARGS[@]}"
    --feature System.Resources.UseSystemResourceKeys true
    -d "$INPUT_DIR" -d "$MONO_DLL_DIR" -d "$RUNTIME_DLL_DIR"
    --trim-mode link
    "${ILLINK_TRIM_ARGS[@]}"
    "${ILLINK_EXTRA_ARGS[@]}"
    -out "$TRIMMED_DIR"
)
for _name in "${SELECTED[@]}"; do
    if [[ -n "${EXTRA_IS_LIBRARY[$_name]:-}" ]]; then
        continue
    fi
    illink_cmd+=(-a "$INPUT_DIR/$_name")
done

log "Trimming ${#SELECTED[@]} managed root(s) with ILLink..."
illink_log="$AOT_LOG_DIR/illink.log"
_t_before="$(_now_ms)"
set +e
DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${illink_cmd[@]}" >"$illink_log" 2>&1
illink_status=$?
set -e
_t_after="$(_now_ms)"
ILLINK_MS=$(( _t_after - _t_before ))
if (( illink_status != 0 )); then
    error "ILLink failed with exit code $illink_status (log: $illink_log)"
    tail -n 40 "$illink_log" >&2 || true
    exit "$illink_status"
fi

ILLINK_WARN_TSV="$AOT_LOG_DIR/illink-warnings.tsv"
: > "$ILLINK_WARN_TSV"
illink_warnings=0
while IFS=$'\t' read -r _code _count; do
    [[ -n "$_code" ]] || continue
    printf '%s\t%s\n' "$_code" "$_count" >> "$ILLINK_WARN_TSV"
    illink_warnings=$(( illink_warnings + _count ))
done < <(
    (grep -oE 'warning IL[0-9]+' "$illink_log" || true) \
        | sed 's/^warning //' \
        | LC_ALL=C sort \
        | uniq -c \
        | awk '{ print $2 "\t" $1 }' \
        | LC_ALL=C sort -t$'\t' -k2,2nr -k1,1
)
illink_errors="$( (grep -oE 'error IL[0-9]+' "$illink_log" || true) | wc -l | tr -d ' ' )"
illink_warn_summary=""
if (( illink_warnings > 0 )); then
    illink_warn_summary="$(awk -F'\t' '{ printf "%s%s=%s", (NR > 1 ? ", " : ""), $1, $2 }' "$ILLINK_WARN_TSV")"
fi

shopt -s nullglob
aot_dlls=("$TRIMMED_DIR"/*.dll)
shopt -u nullglob
if (( ${#aot_dlls[@]} == 0 )); then
    error "ILLink produced no DLLs in $TRIMMED_DIR (log: $illink_log)"
    exit 1
fi
log "ILLink produced ${#aot_dlls[@]} DLL(s) in ${ILLINK_MS} ms (warnings: ${illink_warnings}${illink_warn_summary:+, $illink_warn_summary}; errors: ${illink_errors})"

# --- Inspect trimmed DLLs and order CoreLib first ---------------------------
declare -A TRIM_MANAGED=() TRIM_MVID=() TRIM_MDEFS=() TRIM_MBODY=() TRIM_PEERR=() TRIM_ASM=() TRIM_SHA=() TRIM_BYTES=()
_scan_out="$(python_pe_scan "$TRIMMED_DIR")"
while IFS=$'\x1f' read -r _name _managed _mvid _mdefs _mbody _asm _perr; do
    [[ -n "$_name" ]] || continue
    TRIM_MANAGED["$_name"]="$_managed"
    TRIM_MVID["$_name"]="$_mvid"
    TRIM_MDEFS["$_name"]="$_mdefs"
    TRIM_MBODY["$_name"]="$_mbody"
    TRIM_PEERR["$_name"]="$_perr"
    TRIM_ASM["$_name"]="$_asm"
    TRIM_SHA["$_name"]="$(sha256 "$TRIMMED_DIR/$_name")"
    TRIM_BYTES["$_name"]="$(file_size "$TRIMMED_DIR/$_name")"
done <<< "$_scan_out"

declare -a ORDERED_MODULES=()
declare -a NON_EXTRA_MODULES=() EXTRA_MODULES=()
if [[ -f "$TRIMMED_DIR/$CORELIB_NAME" ]]; then
    ORDERED_MODULES+=("$CORELIB_NAME")
else
    warn "trimmed output has no $CORELIB_NAME; cannot put CoreLib first in the registration order"
fi
# Deterministic order: CoreLib first, then non-extra (game/framework) trimmed
# modules sorted C-locale, then extra (--extra-assemblies-dir) trimmed modules
# sorted C-locale. Without extras this is identical to the previous CoreLib +
# C-locale sort order.
while IFS= read -r _name; do
    [[ -n "$_name" ]] || continue
    if [[ "$_name" == "$CORELIB_NAME" ]]; then
        continue
    fi
    if [[ -n "${EXTRA_SOURCE_DIR[$_name]:-}" ]]; then
        EXTRA_MODULES+=("$_name")
    else
        NON_EXTRA_MODULES+=("$_name")
    fi
done < <(for _dll in "${aot_dlls[@]}"; do basename "$_dll"; done | LC_ALL=C sort)
if (( ${#NON_EXTRA_MODULES[@]} > 0 )); then
    ORDERED_MODULES+=("${NON_EXTRA_MODULES[@]}")
fi
if (( ${#EXTRA_MODULES[@]} > 0 )); then
    ORDERED_MODULES+=("${EXTRA_MODULES[@]}")
fi

# Modules whose file name differs from their assembly identity (e.g. a mod shipping
# StardewHighPriority.dll whose metadata says StardewPriority): mono-aot-cross resolves
# referenced assemblies as <AssemblyName>.dll from the --path directories, so provide an
# alias under the real assembly name (outside TRIMMED_DIR, never compiled as its own module).
AOT_ALIAS_DIR="$AOT_DIR/aliases"
rm -rf "$AOT_ALIAS_DIR"
for _name in "${ORDERED_MODULES[@]}"; do
    _asm="${TRIM_ASM[$_name]:-}"
    _stem="${_name:0:${#_name}-4}"
    if [[ -n "$_asm" && "${_asm,,}" != "${_stem,,}" ]]; then
        mkdir -p "$AOT_ALIAS_DIR"
        ln -sf "$TRIMMED_DIR/$_name" "$AOT_ALIAS_DIR/$_asm.dll"
        log "AOT assembly-name alias: $_asm.dll -> trimmed/$_name (file name differs from assembly identity)"
    fi
done

# --- Raw (pre-trim) metadata for framework/CoreLib DLLs ---------------------
declare -A SDK_MVID=() SDK_MDEFS=() SDK_MBODY=()
_load_sdk_pe_info() {
    local _dir="$1" _out _n _m _mvid _md _mb _asm _err
    _out="$(python_pe_scan "$_dir")"
    while IFS=$'\x1f' read -r _n _m _mvid _md _mb _asm _err; do
        [[ -n "$_n" ]] || continue
        SDK_MVID["$_n"]="$_mvid"
        SDK_MDEFS["$_n"]="$_md"
        SDK_MBODY["$_n"]="$_mb"
    done <<< "$_out"
}
_load_sdk_pe_info "$MONO_DLL_DIR"
_load_sdk_pe_info "$RUNTIME_DLL_DIR"

# --- AOT compile every trimmed DLL (CoreLib first) --------------------------
SEP=$'\x1f'
INDEX_TSV="$AOT_DIR/aot-modules.tsv"
RICH_TSV="$AOT_DIR/aot-inputs.tsv"
: > "$INDEX_TSV"
: > "$RICH_TSV"
if [[ -d "$AOT_ALIAS_DIR" ]]; then
    PATH_FLAGS=(--path="$TRIMMED_DIR" --path="$AOT_ALIAS_DIR" --path="$MONO_DLL_DIR" --path="$RUNTIME_DLL_DIR")
else
    PATH_FLAGS=(--path="$TRIMMED_DIR" --path="$MONO_DLL_DIR" --path="$RUNTIME_DLL_DIR")
fi
SIZE_BIN="${AOT_TOOL_PREFIX}size"
have_size=0
if command -v "$SIZE_BIN" >/dev/null 2>&1; then
    have_size=1
fi
declare -A SDK_RAW_SHA=() SDK_RAW_BYTES=()
TOTAL_AOT_MS=0
TOTAL_COMPILED=0
TOTAL_METHODS=0
TOTAL_SKIPPED=0
TOTAL_OBJ_BYTES=0
TOTAL_TEXT_BYTES=0
# LLVM AOT mode totals (only populated when --llvm / AOT_LLVM=1).
LLVM_TSV=""
LLVM_TMP_ROOT="$AOT_DIR/tmp/llvm"
LLVM_SIDECAR_COUNT=0
TOTAL_LLVM_OBJ_BYTES=0
TOTAL_MAIN_TEXT_BYTES=0
TOTAL_LLVM_TEXT_BYTES=0
NM_BIN="${AOT_TOOL_PREFIX}nm"
READELF_BIN="${AOT_TOOL_PREFIX}readelf"
OBJCOPY_BIN="${AOT_TOOL_PREFIX}objcopy"
# Mono's AOT method table (the method_addresses branch words emitted in
# .data.rel.ro) must reach each method with a direct R_AARCH64_CALL26: GNU ld
# emits AArch64 long-branch veneers only for executable input sections, and the
# Mono runtime decodes each method_addresses word directly to the method code
# (it follows linker branch islands only on TARGET_APPLE_MOBILE, so a veneer
# indirection yields a code address outside the module range and crashes PLT
# resolution/unwind). Keep each module's table next to that module's own code:
# rename .data.rel.ro to .text.mono_aot_tables (contents and flags unchanged)
# so libnx switch.ld's .text rule (*(.text .stub .text.* ...)) places it right
# after the module's code in link order. Every entry then stays within the
# module's own code span (measured max 11.8 MiB for the 82-module LLVM+dedup
# set) regardless of total .text size. The old aot-method-tables.ld no longer
# matches these objects (it remains for older object sets).
# See docs/research/call26-mitigation.md.
colocate_aot_method_tables() {
    local _obj="$1"
    [[ -f "$_obj" ]] || return 0
    if ! command -v "$OBJCOPY_BIN" >/dev/null 2>&1 || ! command -v "$READELF_BIN" >/dev/null 2>&1; then
        warn "$OBJCOPY_BIN/$READELF_BIN not found: AOT method tables stay in .data.rel.ro (old layout; >128 MiB .text will fail to link)"
        return 0
    fi
    if "$READELF_BIN" -W -S "$_obj" 2>/dev/null | awk '{ for (i = 1; i <= NF; i++) if ($i == ".data.rel.ro") found = 1 } END { exit found ? 0 : 1 }'; then
        "$OBJCOPY_BIN" --rename-section .data.rel.ro=.text.mono_aot_tables "$_obj" || {
            error "objcopy --rename-section .data.rel.ro=.text.mono_aot_tables failed for $_obj (CALL26 method-table colocation)"
            exit 1
        }
    fi
}
# LLVM AOT fallback modules (only populated when --llvm / AOT_LLVM=1):
# modules compiled with the standard Mono AOT backend (no -llvm.o sidecar)
# because LLVM static-link method symbols are '<assembly>_<type>_<method>'
# (mono_aot_get_method_name: assembly_name_sym + '_' + debug symbol) and GNU as
# rejects symbols that start with a digit. Typical case: 0Harmony.dll. The
# dedup pool pass still runs LLVM over all trimmed DLLs: dedup-ed methods are
# emitted into the container as aot_instances_<type>_<method> (valid symbols),
# verified for a digit-named assembly that defines value-type generics.
LLVM_FALLBACK_TSV=""
LLVM_FALLBACK_COUNT=0
declare -A LLVM_FALLBACK_REASON=()

# Print why MODULE should use the standard Mono AOT backend in --llvm mode and
# return 0; return 1 when it can stay on LLVM.
llvm_module_fallback_reason() {
    local _name="$1" _stem="${1%.dll}"
    case "$_stem" in
        [0-9]*)
            printf '%s' "module name '$_stem' starts with a digit: LLVM AOT emits '<assembly>_<type>_<method>' method symbols (e.g. 'bl ${_stem}_Type_Method') which GNU as rejects"
            return 0 ;;
    esac
    return 1
}
if (( LLVM_AOT )); then
    LLVM_TSV="$AOT_DIR/aot-llvm.tsv"
    : > "$LLVM_TSV"
    LLVM_FALLBACK_TSV="$AOT_DIR/aot-llvm-fallback.tsv"
    : > "$LLVM_FALLBACK_TSV"
    mkdir -p "$LLVM_TMP_ROOT"
    if ! command -v "$NM_BIN" >/dev/null 2>&1; then
        missing_toolchain "'$NM_BIN' not found in PATH (devkitA64; required to verify the LLVM sidecar module symbol and the main object jit_code_start symbol)"
    fi
fi

declare -A SAFE_OWNER=()
for _base in "${ORDERED_MODULES[@]}"; do
    _dll="$TRIMMED_DIR/$_base"
    _stem="${_base%.dll}"
    # Canonical sanitization shared with stage_link.sh (Python per-codepoint, same regex).
    _safe="$(python3 -c 'import re,sys; sys.stdout.write(re.sub(r"[^A-Za-z0-9_.-]", "_", sys.argv[1]))' "$_stem")"
    if [[ -n "${SAFE_OWNER[$_safe]:-}" && "${SAFE_OWNER[$_safe]}" != "$_base" ]]; then
        error "AOT object name collision: '$_base' and '${SAFE_OWNER[$_safe]}' both map to obj/${_safe}.o; rename one of the assemblies"
        exit 1
    fi
    SAFE_OWNER["$_safe"]="$_base"
    _obj="$AOT_OBJ_DIR/${_safe}.o"
    _pending="${_obj}.pending"
    _llvm_obj="$AOT_OBJ_DIR/${_safe}-llvm.o"
    _llvm_pending="${_llvm_obj}.pending"
    _llvm_tmp="$LLVM_TMP_ROOT/${_safe}"
    _log="$AOT_LOG_DIR/${_safe}.log"
    _symbols="$AOT_LOG_DIR/${_safe}.symbols"
    _rel_trimmed="trimmed/${_base}"
    _rel_obj="obj/$(basename "$_obj")"
    _rel_llvm_obj="obj/$(basename "$_llvm_obj")"
    _rel_log="logs/$(basename "$_log")"
    _rel_symbols="logs/$(basename "$_symbols")"

    if [[ "${TRIM_MANAGED[$_base]:-0}" != "1" ]]; then
        warn "trimmed DLL is not a managed PE with CLI metadata: $_base (${TRIM_PEERR[$_base]:-})"
    fi

    # LLVM AOT fallback (--llvm only): a module whose file name starts with a
    # digit (e.g. 0Harmony.dll, 1Mod.dll) is compiled with the standard Mono
    # AOT backend; see llvm_module_fallback_reason above.
    _module_llvm=0
    _fallback_reason=""
    if (( LLVM_AOT )); then
        if _fallback_reason="$(llvm_module_fallback_reason "$_base")"; then
            _module_llvm=0
        else
            _fallback_reason=""
            _module_llvm=1
        fi
    fi
    if (( LLVM_AOT )); then
        if (( _module_llvm )); then
            log "mono-aot-cross --llvm: $_base -> $_rel_obj + $_rel_llvm_obj"
        else
            log "mono-aot-cross (standard backend, LLVM fallback): $_base -> $_rel_obj [$_fallback_reason]"
        fi
    else
        log "mono-aot-cross: $_base -> $_rel_obj"
    fi
    rm -f "$_pending" "$_obj" "$_log" "$_symbols"
    if (( LLVM_AOT && _module_llvm )); then
        rm -f "$_llvm_pending" "$_llvm_obj"
        rm -rf "$_llvm_tmp"
        mkdir -p "$_llvm_tmp"
        _aot_ld_path="$LLVM_AOT_DIR${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
        aot_cmd=(
            env "LD_LIBRARY_PATH=$_aot_ld_path"
            "$LLVM_AOT_DIR/mono-aot-cross"
            --llvm
            "${PATH_FLAGS[@]}"
            "--aot=${AOT_PASS1_FLAGS},outfile=${_pending},llvm-path=${LLVM_AOT_DIR}/,llvm-outfile=${_llvm_pending},temp-path=${_llvm_tmp},tool-prefix=${AOT_TOOL_PREFIX}"
            "$_dll"
        )
    else
        aot_cmd=(
            "$MONO_AOT_CROSS"
            "${PATH_FLAGS[@]}"
            "--aot=${AOT_PASS1_FLAGS},outfile=${_pending},tool-prefix=${AOT_TOOL_PREFIX}"
            "$_dll"
        )
    fi
    _ta0="$(_now_ms)"
    set +e
    "${aot_cmd[@]}" >"$_log" 2>&1
    aot_status=$?
    set -e
    if (( aot_status != 0 && LLVM_AOT && _module_llvm )); then
        # Safety net for an assembly whose metadata name starts with a digit
        # although its file name does not (mono names LLVM method symbols
        # '<assembly>_<method>'): retry this module with the standard backend.
        # Only the known GNU-as digit-symbol error is retried.
        if grep -Eq 'Error: unexpected characters following instruction at operand 1 -- `bl [0-9]' "$_log"; then
            _fallback_reason="LLVM AOT emitted GNU-as-invalid digit-leading method symbols (assembled from '$(basename "$_dll")'; its metadata assembly name starts with a digit although its file name does not)"
            warn "LLVM AOT failed for $_base with GNU-as digit-leading method symbols; retrying with the standard Mono AOT backend"
        elif grep -Eq 'LLVM ERROR:' "$_log"; then
            _llvm_error_line="$(grep -m1 -o 'LLVM ERROR:.*' "$_log" | cut -c1-160)"
            _fallback_reason="LLVM backend failed to compile the module ($_llvm_error_line); compiled with the standard Mono AOT backend instead (module stays functional; no LLVM sidecar)"
            warn "LLVM AOT failed for $_base ($_llvm_error_line); retrying with the standard Mono AOT backend"
        fi
        if [[ -n "$_fallback_reason" ]]; then
            log "  LLVM fallback: $_fallback_reason"
            _module_llvm=0
            {
                printf '\n--- [stage_aot] LLVM AOT attempt failed (exit %s); retrying with the standard Mono AOT backend ---\n' "$aot_status"
            } >> "$_log"
            rm -f "$_pending" "$_llvm_pending" "$_llvm_obj"
            rm -rf "$_llvm_tmp"
            aot_cmd=(
                "$MONO_AOT_CROSS"
                "${PATH_FLAGS[@]}"
                "--aot=${AOT_PASS1_FLAGS},outfile=${_pending},tool-prefix=${AOT_TOOL_PREFIX}"
                "$_dll"
            )
            _ta0="$(_now_ms)"
            set +e
            "${aot_cmd[@]}" >>"$_log" 2>&1
            aot_status=$?
            set -e
        fi
    fi
    _ta1="$(_now_ms)"
    _aot_ms=$(( _ta1 - _ta0 ))
    TOTAL_AOT_MS=$(( TOTAL_AOT_MS + _aot_ms ))
    if (( aot_status != 0 )); then
        error "mono-aot-cross failed for $_base (exit $aot_status, log: $_log)"
        tail -n 40 "$_log" >&2 || true
        exit "$aot_status"
    fi
    if [[ ! -s "$_pending" ]]; then
        error "mono-aot-cross reported success but emitted no object: $_pending (log: $_log)"
        exit 1
    fi
    if (( LLVM_AOT && ! _module_llvm )); then
        # Record the standard-backend fallback for the manifest and stage_link.
        LLVM_FALLBACK_COUNT=$(( LLVM_FALLBACK_COUNT + 1 ))
        LLVM_FALLBACK_REASON["$_base"]="$_fallback_reason"
        printf '%s\x1f%s\n' "$_base" "$_fallback_reason" >> "$LLVM_FALLBACK_TSV"
        rm -f "$_llvm_obj" "$_llvm_pending"
        rm -rf "$_llvm_tmp"
    fi
    _llvm_obj_bytes=""
    _llvm_obj_sha=""
    _text_main=""
    _text_llvm=""
    if (( LLVM_AOT && _module_llvm )); then
        if [[ ! -s "$_llvm_pending" ]]; then
            error "mono-aot-cross --llvm reported success but emitted no LLVM sidecar object: $_llvm_pending (log: $_log)"
            log "Expected llvm-outfile=${_llvm_pending} (llvm-path=${LLVM_AOT_DIR}/, temp-path=${_llvm_tmp}); check the log for 'Executing opt:'/'Executing llc:' and a working opt/llc in $LLVM_AOT_DIR."
            exit 1
        fi
        _llvm_obj_bytes="$(file_size "$_llvm_pending")"
        _llvm_obj_sha="$(sha256 "$_llvm_pending")"
        mv "$_llvm_pending" "$_llvm_obj"
    fi
    mv "$_pending" "$_obj"
    colocate_aot_method_tables "$_obj"

    # Parse the mono-aot-cross summary "Compiled: X/Y".
    _compiled=""
    _total=""
    _counts="$( (grep -oE 'Compiled:[[:space:]]*[0-9]+/[0-9]+' "$_log" || true) | tail -n 1 )"
    if [[ -n "$_counts" ]]; then
        _nums="${_counts#*:}"
        _nums="${_nums//[[:space:]]/}"
        _compiled="${_nums%%/*}"
        _total="${_nums##*/}"
    fi
    _trim_body="${TRIM_MBODY[$_base]:-0}"
    [[ -n "$_trim_body" ]] || _trim_body=0
    if ! [[ "$_compiled" =~ ^[0-9]+$ && "$_total" =~ ^[0-9]+$ ]]; then
        if (( _trim_body > 0 )); then
            error "mono-aot-cross log for $_base has no parsable 'Compiled: X/Y' line although the trimmed DLL has ${_trim_body} method bodies (log: $_log)"
            tail -n 20 "$_log" >&2 || true
            exit 1
        fi
        _compiled=0
        _total=0
    fi
    if (( _compiled == 0 && _trim_body > 0 )); then
        error "mono-aot-cross compiled ${_compiled}/${_total} methods for $_base although the trimmed DLL has ${_trim_body} method bodies (0/0 empty-object trap; check AOT flags '${AOT_PASS1_FLAGS}': 'full' is required and 'interp' without 'full' compiles 0/0) (log: $_log)"
        tail -n 20 "$_log" >&2 || true
        exit 1
    fi
    _skipped=0
    if (( _total > _compiled )); then
        _skipped=$(( _total - _compiled ))
    fi
    TOTAL_COMPILED=$(( TOTAL_COMPILED + _compiled ))
    TOTAL_METHODS=$(( TOTAL_METHODS + _total ))
    TOTAL_SKIPPED=$(( TOTAL_SKIPPED + _skipped ))

    _obj_bytes="$(file_size "$_obj")"
    _obj_sha="$(sha256 "$_obj")"
    TOTAL_OBJ_BYTES=$(( TOTAL_OBJ_BYTES + _obj_bytes ))
    _text_bytes=""
    if (( have_size )); then
        if (( LLVM_AOT && _module_llvm )); then
            # LLVM mode: the sidecar holds the LLVM-compiled methods in one
            # .text.<method> section each; the main object keeps the Mono-backend
            # fallback code in .text. size -A prints decimal sizes.
            _text_main="$("$SIZE_BIN" -A "$_obj" 2>/dev/null | awk '$1 == ".text" || ($1 ~ /^\.text\./ && $1 != ".text.mono_aot_tables") { s += $2 } END { printf "%d", s + 0 }' || true)"
            _text_llvm="$("$SIZE_BIN" -A "$_llvm_obj" 2>/dev/null | awk '$1 == ".text" || $1 ~ /^\.text\./ { s += $2 } END { printf "%d", s + 0 }' || true)"
            if [[ "$_text_main" =~ ^[0-9]+$ && "$_text_llvm" =~ ^[0-9]+$ ]]; then
                _text_bytes=$(( _text_main + _text_llvm ))
                TOTAL_TEXT_BYTES=$(( TOTAL_TEXT_BYTES + _text_bytes ))
            else
                _text_main=""
                _text_llvm=""
            fi
        else
            _text_size="$("$SIZE_BIN" -A "$_obj" 2>/dev/null | awk '$1 == ".text" { print $2; exit }' || true)"
            if [[ "$_text_size" =~ ^[0-9]+$ ]]; then
                _text_bytes="$_text_size"
                TOTAL_TEXT_BYTES=$(( TOTAL_TEXT_BYTES + _text_bytes ))
                if (( LLVM_AOT )); then
                    # Standard-backend fallback module in LLVM mode: its main
                    # object .text counts toward llvm.mainTextBytes (no sidecar).
                    _text_main="$_text_size"
                    TOTAL_MAIN_TEXT_BYTES=$(( TOTAL_MAIN_TEXT_BYTES + _text_main ))
                fi
            fi
        fi
    fi

    sed -n "s/.*Linking symbol: '\([^']*\)'.*/\1/p" "$_log" | LC_ALL=C sort -u > "$_symbols"
    _primary_symbol="$(head -n 1 "$_symbols" || true)"
    if (( LLVM_AOT && _module_llvm )); then
        # In LLVM mode the module info symbol / image_table / aot_file_info live
        # in the -llvm.o sidecar; the main object keeps jit_code_start/end and
        # method_addresses. Verify both before anything links them.
        _sidecar_syms="$("$NM_BIN" -g --defined-only "$_llvm_obj" 2>/dev/null | awk '$2 ~ /^[BDR]$/ && $3 ~ /^mono_aot_module_[A-Za-z0-9_]+_info$/ { print $3 }' | LC_ALL=C sort -u || true)"
        _sidecar_count=0
        if [[ -n "$_sidecar_syms" ]]; then
            _sidecar_count="$(printf '%s\n' "$_sidecar_syms" | wc -l | tr -d ' ')"
        fi
        if (( _sidecar_count != 1 )); then
            error "LLVM sidecar $_llvm_obj defines ${_sidecar_count} mono_aot_module_*_info symbol(s) (expected exactly 1): ${_sidecar_syms:-<none>}"
            exit 1
        fi
        if [[ -n "$_primary_symbol" && "$_sidecar_syms" != "$_primary_symbol" ]]; then
            error "LLVM sidecar symbol '$_sidecar_syms' does not match the 'Linking symbol:' log entry '$_primary_symbol' for $_base"
            exit 1
        fi
        if [[ -z "$_primary_symbol" ]]; then
            _primary_symbol="$_sidecar_syms"
        fi
        if [[ "$_base" == "$CORELIB_NAME" ]]; then
            _jit_prefix="corlib"
        else
            _jit_prefix="${_primary_symbol#mono_aot_module_}"
            _jit_prefix="${_jit_prefix%_info}"
        fi
        _main_defined="$("$NM_BIN" -g --defined-only "$_obj" 2>/dev/null | awk '{print $3}' || true)"
        if ! grep -qx "mono_aot_${_jit_prefix}jit_code_start" <<< "$_main_defined"; then
            error "LLVM main object $_obj does not define mono_aot_${_jit_prefix}jit_code_start (module symbol '$_primary_symbol'); main object and sidecar look mismatched"
            exit 1
        fi
        TOTAL_LLVM_OBJ_BYTES=$(( TOTAL_LLVM_OBJ_BYTES + _llvm_obj_bytes ))
        LLVM_SIDECAR_COUNT=$(( LLVM_SIDECAR_COUNT + 1 ))
        if [[ -n "$_text_main" && -n "$_text_llvm" ]]; then
            TOTAL_MAIN_TEXT_BYTES=$(( TOTAL_MAIN_TEXT_BYTES + _text_main ))
            TOTAL_LLVM_TEXT_BYTES=$(( TOTAL_LLVM_TEXT_BYTES + _text_llvm ))
        fi
    elif (( LLVM_AOT )); then
        # Standard-backend fallback module in LLVM mode: there is no sidecar,
        # so the module info symbol lives in the main object like standard AOT.
        if [[ -z "$_primary_symbol" ]]; then
            _fallback_defined="$("$NM_BIN" -g --defined-only "$_obj" 2>/dev/null | awk '$2 ~ /^[BDR]$/ && $3 ~ /^mono_aot_module_[A-Za-z0-9_]+_info$/ { print $3 }' | LC_ALL=C sort -u || true)"
            if [[ -n "$_fallback_defined" ]]; then
                _primary_symbol="$(head -n 1 <<< "$_fallback_defined")"
                printf '%s\n' "$_primary_symbol" > "$_symbols"
            fi
        fi
    fi
    _trimmed_sha="${TRIM_SHA[$_base]:-}"
    _trimmed_bytes="${TRIM_BYTES[$_base]:-0}"
    _trimmed_mvid="${TRIM_MVID[$_base]:-}"

    printf '%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\n' \
        "$_base" "$_rel_trimmed" "$_rel_obj" "$_trimmed_sha" "$_primary_symbol" "$_rel_log" "$_rel_symbols" >> "$INDEX_TSV"

    # Raw (pre-trim) provenance: staged game input, SDK CoreLib or SDK framework.
    _raw_source=""
    _raw_path=""
    _raw_bytes=""
    _raw_sha=""
    _raw_mvid=""
    _raw_mdefs=""
    _raw_mbody=""
    if [[ -f "$INPUT_DIR/$_base" ]]; then
        if [[ -n "${EXTRA_SOURCE_DIR[$_base]:-}" ]]; then
            _raw_source="extra"
        else
            _raw_source="game-input"
        fi
        _raw_path="inputs/${_base}"
        _raw_bytes="${RAW_BYTES[$_base]:-}"
        _raw_sha="${RAW_SHA[$_base]:-}"
        _raw_mvid="${SRC_MVID[$_base]:-}"
        _raw_mdefs="${SRC_MDEFS[$_base]:-}"
        _raw_mbody="${SRC_MBODY[$_base]:-}"
    elif [[ -f "$MONO_DLL_DIR/$_base" ]]; then
        _raw_source="sdk-corelib"
        _raw_path="$MONO_DLL_DIR/$_base"
        if [[ -z "${SDK_RAW_SHA[$_raw_path]:-}" ]]; then
            SDK_RAW_SHA["$_raw_path"]="$(sha256 "$_raw_path")"
            SDK_RAW_BYTES["$_raw_path"]="$(file_size "$_raw_path")"
        fi
        _raw_bytes="${SDK_RAW_BYTES[$_raw_path]}"
        _raw_sha="${SDK_RAW_SHA[$_raw_path]}"
        _raw_mvid="${SDK_MVID[$_base]:-}"
        _raw_mdefs="${SDK_MDEFS[$_base]:-}"
        _raw_mbody="${SDK_MBODY[$_base]:-}"
    elif [[ -f "$RUNTIME_DLL_DIR/$_base" ]]; then
        _raw_source="sdk-framework"
        _raw_path="$RUNTIME_DLL_DIR/$_base"
        if [[ -z "${SDK_RAW_SHA[$_raw_path]:-}" ]]; then
            SDK_RAW_SHA["$_raw_path"]="$(sha256 "$_raw_path")"
            SDK_RAW_BYTES["$_raw_path"]="$(file_size "$_raw_path")"
        fi
        _raw_bytes="${SDK_RAW_BYTES[$_raw_path]}"
        _raw_sha="${SDK_RAW_SHA[$_raw_path]}"
        _raw_mvid="${SDK_MVID[$_base]:-}"
        _raw_mdefs="${SDK_MDEFS[$_base]:-}"
        _raw_mbody="${SDK_MBODY[$_base]:-}"
    fi

    printf '%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\n' \
        "$_base" "$_raw_source" "$_raw_path" "$_raw_bytes" "$_raw_sha" "$_raw_mvid" "$_raw_mdefs" "$_raw_mbody" \
        "$_rel_trimmed" "$_trimmed_bytes" "$_trimmed_sha" "$_trimmed_mvid" "${TRIM_MDEFS[$_base]:-}" "$_trim_body" \
        "$_compiled" "$_total" "$_skipped" "$_rel_obj" "$_obj_sha" "$_obj_bytes" "$_text_bytes" "$_primary_symbol" \
        "$_rel_symbols" "$_rel_log" "$_aot_ms" "ok" >> "$RICH_TSV"

    if (( LLVM_AOT )); then
        if (( _module_llvm )); then
            printf '%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\n' \
                "$_base" "$_rel_llvm_obj" "$_llvm_obj_sha" "$_llvm_obj_bytes" "$_text_main" "$_text_llvm" "$_aot_ms" "$_primary_symbol" "${_compiled}/${_total}" >> "$LLVM_TSV"
            rm -rf "$_llvm_tmp"
            log "  $_base: compiled ${_compiled}/${_total} (skipped ${_skipped}), objects main ${_obj_bytes} B + llvm ${_llvm_obj_bytes} B, .text ${_text_bytes:-?} B (main ${_text_main:-?} + llvm ${_text_llvm:-?}), ${_aot_ms} ms"
        else
            log "  $_base: compiled ${_compiled}/${_total} (skipped ${_skipped}), object ${_obj_bytes} B, .text ${_text_bytes:-?} B (standard backend, LLVM fallback; no -llvm.o sidecar), ${_aot_ms} ms"
        fi
    else
        log "  $_base: compiled ${_compiled}/${_total} (skipped ${_skipped}), object ${_obj_bytes} B, .text ${_text_bytes:-?} B, ${_aot_ms} ms"
    fi
done

# --- Optional Mono AOT dedup pool pass (--aot-dedup) -------------------------
# Pass 1 above compiled every trimmed DLL with dedup-skip: deduplicable value-
# type generic instances were omitted from the per-module objects (callers go
# through GOT/PLT slots resolved by the runtime from the container module).
# Pass 2 scans all trimmed DLLs in DEDUP_COLLECT phase and emits every
# deduplicated method once into an empty generated aot-instances.dll
# (DEDUP_EMIT phase, MONO_AOT_FILE_FLAG_EAGER_LOAD). mono-aot-cross with
# multiple assemblies and no outfile= writes <input>.o next to the dedup
# assembly input; that object is obj/aot-instances.dll.o
# (mono_aot_module_aot_instances_info), linked with the other AOT objects and
# registered by the launcher through mono_aot_modules.h. aot-instances.dll is
# not staged to RomFS: the runtime creates a fake assembly/image from the
# registered EAGER_LOAD module info (aot-runtime.c load_container_amodule).
DEDUP_STATUS="disabled"
DEDUP_DIR=""
DEDUP_GENERATED_DLL=""
DEDUP_GENERATED_BYTES=0
DEDUP_GENERATED_SHA=""
DEDUP_GENERATED_MVID=""
DEDUP_OBJ_REL=""
DEDUP_OBJ_BYTES=0
DEDUP_OBJ_SHA=""
DEDUP_TEXT_BYTES=0
DEDUP_AOT_MS=0
DEDUP_ADDED_METHODS=0
DEDUP_COMPILED=0
DEDUP_TOTAL=0
DEDUP_SKIPPED=0
DEDUP_LOG_REL=""
DEDUP_SYMBOLS_REL=""
DEDUP_PRIMARY_SYMBOL=""
DEDUP_SYMBOLS_FILE=""
DEDUP_LLVM_OBJ_REL=""
DEDUP_LLVM_OBJ_BYTES=0
DEDUP_LLVM_OBJ_SHA=""
DEDUP_MAIN_TEXT_BYTES=0
DEDUP_LLVM_TEXT_BYTES=0
DEDUP_GEN_DIR="$AOT_DIR/aot-instances"
if (( AOT_DEDUP_ENABLED )); then
    DEDUP_STATUS="pending"
    DEDUP_DIR="$AOT_DIR/dedup-inputs"
    mkdir -p "$DEDUP_GEN_DIR" "$DEDUP_DIR"
    printf '%s\n' "// empty container assembly for Mono AOT dedup (generated by scripts/stage_aot.sh --aot-dedup)" > "$DEDUP_GEN_DIR/empty.cs"
    _dedup_dll_abs="$DEDUP_GEN_DIR/$DEDUP_CONTAINER_NAME"
    _dedup_csc_log="$AOT_LOG_DIR/aot-instances-csc.log"
    log "AOT dedup: generating empty container $DEDUP_GEN_DIR/$DEDUP_CONTAINER_NAME (csc: $CSC_DLL)"
    rm -f "$_dedup_dll_abs"
    if ! DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" "$CSC_DLL" \
            -nologo -nostdlib+ -noconfig -target:library \
            -out:"$_dedup_dll_abs" "$DEDUP_GEN_DIR/empty.cs" > "$_dedup_csc_log" 2>&1; then
        error "failed to generate the empty dedup container assembly with csc (log: $_dedup_csc_log)"
        tail -n 20 "$_dedup_csc_log" >&2 || true
        exit 1
    fi
    if [[ ! -s "$_dedup_dll_abs" ]]; then
        error "csc reported success but produced no dedup container assembly: $_dedup_dll_abs"
        exit 1
    fi
    DEDUP_GENERATED_DLL="aot-instances/$DEDUP_CONTAINER_NAME"
    DEDUP_GENERATED_BYTES="$(file_size "$_dedup_dll_abs")"
    DEDUP_GENERATED_SHA="$(sha256 "$_dedup_dll_abs")"
    _scan_out="$(python_pe_scan "$DEDUP_GEN_DIR")"
    IFS=$'\x1f' read -r _c_name _c_managed _c_mvid _c_mdefs _c_mbody _c_asm _c_perr <<< "$_scan_out"
    if [[ "$_c_name" != "$DEDUP_CONTAINER_NAME" || "$_c_managed" != "1" || -n "$_c_perr" || "${_c_mbody:-1}" != "0" ]]; then
        error "generated dedup container is not an empty managed assembly: $_dedup_dll_abs (name='${_c_name:-}', managed='${_c_managed:-}', methodsWithBody='${_c_mbody:-}', error='${_c_perr:-}')"
        exit 1
    fi
    DEDUP_GENERATED_MVID="${_c_mvid:-}"
    cp -p "$TRIMMED_DIR"/*.dll "$DEDUP_DIR/"
    cp -p "$_dedup_dll_abs" "$DEDUP_DIR/$DEDUP_CONTAINER_NAME"

    _dedup_log="$AOT_LOG_DIR/aot-instances.log"
    _dedup_symbols="$AOT_LOG_DIR/aot-instances.symbols"
    _dedup_obj_pending="$DEDUP_DIR/${DEDUP_CONTAINER_NAME}.o"
    _dedup_llvm_obj="$AOT_OBJ_DIR/${DEDUP_CONTAINER_NAME}-llvm.o"
    _dedup_llvm_pending="$DEDUP_DIR/${DEDUP_CONTAINER_NAME}-llvm.o"
    _dedup_tmp="$LLVM_TMP_ROOT/${DEDUP_CONTAINER_NAME}"
    rm -f "$_dedup_obj_pending" "$_dedup_llvm_pending" "$_dedup_llvm_obj" "$_dedup_log" "$_dedup_symbols"
    if (( LLVM_AOT )); then
        # LLVM + dedup: the pooled pass uses the LLVM-enabled mono-aot-cross with
        # explicit outfile=/llvm-outfile=/temp-path= because mono-aot-cross
        # reorders the dedup-include assembly last and writes both objects for
        # that assembly to the given paths (aot-instances.dll.o +
        # aot-instances.dll-llvm.o, the EAGER_LOAD container module + sidecar).
        # The pooled pass still uses LLVM when some modules fell back to the
        # standard backend (e.g. 0Harmony.dll): dedup-ed methods are emitted
        # into the container with aot_instances_<type>_<method> symbol names
        # (never the digit-leading module prefix), so no GNU-as error occurs.
        rm -rf "$_dedup_tmp"
        mkdir -p "$_dedup_tmp"
        _dedup_ld_path="$LLVM_AOT_DIR${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
        _dedup_cmd=(
            env "LD_LIBRARY_PATH=$_dedup_ld_path"
            "$LLVM_AOT_DIR/mono-aot-cross"
            --llvm
            --path="$DEDUP_DIR" --path="$MONO_DLL_DIR" --path="$RUNTIME_DLL_DIR"
            "--aot=${DEDUP_PASS2_FLAGS},outfile=${_dedup_obj_pending},llvm-path=${LLVM_AOT_DIR}/,llvm-outfile=${_dedup_llvm_pending},temp-path=${_dedup_tmp},tool-prefix=${AOT_TOOL_PREFIX}"
        )
    else
        _dedup_cmd=("$MONO_AOT_CROSS" --path="$DEDUP_DIR" --path="$MONO_DLL_DIR" --path="$RUNTIME_DLL_DIR"
            "--aot=${DEDUP_PASS2_FLAGS},tool-prefix=${AOT_TOOL_PREFIX}")
    fi
    for _dedup_input in "${ORDERED_MODULES[@]}"; do
        _dedup_cmd+=("$DEDUP_DIR/$_dedup_input")
    done
    _dedup_cmd+=("$DEDUP_DIR/$DEDUP_CONTAINER_NAME")
    log "AOT dedup: pooled pass over ${#ORDERED_MODULES[@]} trimmed DLL(s) + $DEDUP_CONTAINER_NAME (flags: $DEDUP_PASS2_FLAGS$( (( LLVM_AOT )) && printf ', LLVM --llvm + llvm-outfile' || true ))"
    _td0="$(_now_ms)"
    set +e
    ( cd "$DEDUP_DIR" && "${_dedup_cmd[@]}" ) > "$_dedup_log" 2>&1
    _dedup_rc=$?
    set -e
    _td1="$(_now_ms)"
    DEDUP_AOT_MS=$(( _td1 - _td0 ))
    TOTAL_AOT_MS=$(( TOTAL_AOT_MS + DEDUP_AOT_MS ))
    if (( _dedup_rc != 0 )); then
        error "mono-aot-cross dedup pass failed (exit $_dedup_rc, log: $_dedup_log)"
        tail -n 40 "$_dedup_log" >&2 || true
        exit "$_dedup_rc"
    fi
    if [[ ! -s "$_dedup_obj_pending" ]]; then
        error "mono-aot-cross dedup pass produced no ${DEDUP_CONTAINER_NAME}.o (log: $_dedup_log)"
        tail -n 20 "$_dedup_log" >&2 || true
        exit 1
    fi
    if (( LLVM_AOT )); then
        if [[ ! -s "$_dedup_llvm_pending" ]]; then
            error "mono-aot-cross --llvm dedup pass produced no LLVM sidecar ${DEDUP_CONTAINER_NAME}-llvm.o (log: $_dedup_log)"
            log "Expected llvm-outfile=${_dedup_llvm_pending}; check the log for 'Executing opt:'/'Executing llc:' and a working opt/llc in $LLVM_AOT_DIR."
            tail -n 20 "$_dedup_log" >&2 || true
            exit 1
        fi
        DEDUP_LLVM_OBJ_REL="obj/${DEDUP_CONTAINER_NAME}-llvm.o"
        DEDUP_LLVM_OBJ_BYTES="$(file_size "$_dedup_llvm_pending")"
        DEDUP_LLVM_OBJ_SHA="$(sha256 "$_dedup_llvm_pending")"
        mv "$_dedup_llvm_pending" "$_dedup_llvm_obj"
        rm -rf "$_dedup_tmp"
    fi
    _dedup_obj="$AOT_OBJ_DIR/${DEDUP_CONTAINER_NAME}.o"
    mv "$_dedup_obj_pending" "$_dedup_obj"
    colocate_aot_method_tables "$_dedup_obj"
    DEDUP_OBJ_REL="obj/${DEDUP_CONTAINER_NAME}.o"
    DEDUP_OBJ_BYTES="$(file_size "$_dedup_obj")"
    DEDUP_OBJ_SHA="$(sha256 "$_dedup_obj")"
    DEDUP_ADDED_METHODS="$( (grep -oE 'Adding[[:space:]]+[0-9]+[[:space:]]+dedup-ed methods' "$_dedup_log" || true) | tail -n 1 | grep -oE '[0-9]+' | head -n 1 || true )"
    [[ -n "$DEDUP_ADDED_METHODS" ]] || DEDUP_ADDED_METHODS=0
    _dedup_counts="$( (grep -oE 'Compiled:[[:space:]]*[0-9]+/[[:space:]]*[0-9]+' "$_dedup_log" || true) | tail -n 1 )"
    if [[ -n "$_dedup_counts" ]]; then
        _dedup_nums="${_dedup_counts#*:}"
        _dedup_nums="${_dedup_nums//[[:space:]]/}"
        DEDUP_COMPILED="${_dedup_nums%%/*}"
        DEDUP_TOTAL="${_dedup_nums##*/}"
    else
        DEDUP_COMPILED=0
        DEDUP_TOTAL=0
    fi
    if ! [[ "$DEDUP_COMPILED" =~ ^[0-9]+$ && "$DEDUP_TOTAL" =~ ^[0-9]+$ ]]; then
        error "cannot parse the Compiled: X/Y line of the dedup pass log: $_dedup_log"
        exit 1
    fi
    if (( DEDUP_ADDED_METHODS > 0 && DEDUP_COMPILED == 0 )); then
        error "dedup pass reported ${DEDUP_ADDED_METHODS} dedup-ed methods but compiled 0 (log: $_dedup_log)"
        tail -n 20 "$_dedup_log" >&2 || true
        exit 1
    fi
    DEDUP_SKIPPED=0
    if (( DEDUP_TOTAL > DEDUP_COMPILED )); then
        DEDUP_SKIPPED=$(( DEDUP_TOTAL - DEDUP_COMPILED ))
    fi
    if (( have_size )); then
        if (( LLVM_AOT )); then
            _dedup_text_main="$("$SIZE_BIN" -A "$_dedup_obj" 2>/dev/null | awk '$1 == ".text" || ($1 ~ /^\.text\./ && $1 != ".text.mono_aot_tables") { s += $2 } END { printf "%d", s + 0 }' || true)"
            _dedup_text_llvm="$("$SIZE_BIN" -A "$_dedup_llvm_obj" 2>/dev/null | awk '$1 == ".text" || $1 ~ /^\.text\./ { s += $2 } END { printf "%d", s + 0 }' || true)"
            if [[ "$_dedup_text_main" =~ ^[0-9]+$ && "$_dedup_text_llvm" =~ ^[0-9]+$ ]]; then
                DEDUP_MAIN_TEXT_BYTES="$_dedup_text_main"
                DEDUP_LLVM_TEXT_BYTES="$_dedup_text_llvm"
                DEDUP_TEXT_BYTES=$(( _dedup_text_main + _dedup_text_llvm ))
            fi
        else
            _dedup_text_size="$("$SIZE_BIN" -A "$_dedup_obj" 2>/dev/null | awk '$1 == ".text" { print $2; exit }' || true)"
            if [[ "$_dedup_text_size" =~ ^[0-9]+$ ]]; then
                DEDUP_TEXT_BYTES="$_dedup_text_size"
            fi
        fi
    fi
    sed -n "s/.*Linking symbol: '\([^']*\)'.*/\1/p" "$_dedup_log" | LC_ALL=C sort -u > "$_dedup_symbols"
    DEDUP_PRIMARY_SYMBOL="$(head -n 1 "$_dedup_symbols" || true)"
    if (( LLVM_AOT )); then
        # LLVM mode: the module info symbol / image_table live in the
        # aot-instances.dll-llvm.o sidecar; the main object keeps
        # jit_code_start/end and method_addresses (same contract as modules).
        _dedup_sidecar_syms="$("$NM_BIN" -g --defined-only "$_dedup_llvm_obj" 2>/dev/null | awk '$2 ~ /^[BDR]$/ && $3 ~ /^mono_aot_module_[A-Za-z0-9_]+_info$/ { print $3 }' | LC_ALL=C sort -u || true)"
        if [[ "$_dedup_sidecar_syms" != "mono_aot_module_aot_instances_info" ]]; then
            error "LLVM dedup sidecar $_dedup_llvm_obj defines '${_dedup_sidecar_syms:-<none>}' as module info symbol (expected mono_aot_module_aot_instances_info)"
            exit 1
        fi
        if [[ -n "$DEDUP_PRIMARY_SYMBOL" && "$DEDUP_PRIMARY_SYMBOL" != "$_dedup_sidecar_syms" ]]; then
            error "LLVM dedup sidecar symbol '$_dedup_sidecar_syms' does not match the 'Linking symbol:' log entry '$DEDUP_PRIMARY_SYMBOL'"
            exit 1
        fi
        DEDUP_PRIMARY_SYMBOL="$_dedup_sidecar_syms"
        _dedup_jit_prefix="${DEDUP_PRIMARY_SYMBOL#mono_aot_module_}"
        _dedup_jit_prefix="${_dedup_jit_prefix%_info}"
        _dedup_main_defined="$("$NM_BIN" -g --defined-only "$_dedup_obj" 2>/dev/null | awk '{print $3}' || true)"
        if ! grep -qx "mono_aot_${_dedup_jit_prefix}jit_code_start" <<< "$_dedup_main_defined"; then
            error "LLVM dedup main object $_dedup_obj does not define mono_aot_${_dedup_jit_prefix}jit_code_start (module symbol '$DEDUP_PRIMARY_SYMBOL'); main object and sidecar look mismatched"
            exit 1
        fi
    fi
    if [[ -z "$DEDUP_PRIMARY_SYMBOL" ]]; then
        error "dedup pass log has no 'Linking symbol:' entry: $_dedup_log"
        exit 1
    fi
    if [[ "$DEDUP_PRIMARY_SYMBOL" != "mono_aot_module_aot_instances_info" ]]; then
        warn "unexpected dedup container module symbol '$DEDUP_PRIMARY_SYMBOL' (expected mono_aot_module_aot_instances_info)"
    fi
    DEDUP_LOG_REL="logs/aot-instances.log"
    DEDUP_SYMBOLS_REL="logs/aot-instances.symbols"
    DEDUP_SYMBOLS_FILE="$_dedup_symbols"
    TOTAL_OBJ_BYTES=$(( TOTAL_OBJ_BYTES + DEDUP_OBJ_BYTES ))
    TOTAL_TEXT_BYTES=$(( TOTAL_TEXT_BYTES + DEDUP_TEXT_BYTES ))
    TOTAL_COMPILED=$(( TOTAL_COMPILED + DEDUP_COMPILED ))
    TOTAL_METHODS=$(( TOTAL_METHODS + DEDUP_TOTAL ))
    TOTAL_SKIPPED=$(( TOTAL_SKIPPED + DEDUP_SKIPPED ))
    if (( LLVM_AOT )); then
        TOTAL_LLVM_OBJ_BYTES=$(( TOTAL_LLVM_OBJ_BYTES + DEDUP_LLVM_OBJ_BYTES ))
        LLVM_SIDECAR_COUNT=$(( LLVM_SIDECAR_COUNT + 1 ))
        TOTAL_MAIN_TEXT_BYTES=$(( TOTAL_MAIN_TEXT_BYTES + DEDUP_MAIN_TEXT_BYTES ))
        TOTAL_LLVM_TEXT_BYTES=$(( TOTAL_LLVM_TEXT_BYTES + DEDUP_LLVM_TEXT_BYTES ))
    fi
    DEDUP_STATUS="ok"
    rm -rf "$DEDUP_DIR"
    if (( LLVM_AOT )); then
        log "AOT dedup pool: $DEDUP_CONTAINER_NAME -> $DEDUP_OBJ_REL + $DEDUP_LLVM_OBJ_REL; added ${DEDUP_ADDED_METHODS} methods, compiled ${DEDUP_COMPILED}/${DEDUP_TOTAL} (skipped ${DEDUP_SKIPPED}), objects main ${DEDUP_OBJ_BYTES} B + llvm ${DEDUP_LLVM_OBJ_BYTES} B, .text ${DEDUP_TEXT_BYTES} B (main ${DEDUP_MAIN_TEXT_BYTES} B + llvm ${DEDUP_LLVM_TEXT_BYTES} B), ${DEDUP_AOT_MS} ms; symbol $DEDUP_PRIMARY_SYMBOL"
    else
        log "AOT dedup pool: $DEDUP_CONTAINER_NAME -> $DEDUP_OBJ_REL; added ${DEDUP_ADDED_METHODS} methods, compiled ${DEDUP_COMPILED}/${DEDUP_TOTAL} (skipped ${DEDUP_SKIPPED}), object ${DEDUP_OBJ_BYTES} B, .text ${DEDUP_TEXT_BYTES} B, ${DEDUP_AOT_MS} ms; symbol $DEDUP_PRIMARY_SYMBOL"
    fi
fi

# --- AOT compile-failure guard ----------------------------------------------
# mono-aot-cross exits 0 even when individual methods fail to verify/compile;
# the failure is only recorded in the log as "Unable to compile method ..."
# (e.g. "Invalid IL code ... mul", "Invalid IL code ... brtrue", or a missing
# member). A method with no AOT code throws ExecutionEngineException at runtime
# in a no-JIT build, so game-method failures and any "Invalid IL code" are
# fatal by default; failures inside third-party mod methods are reported as a
# warning (set AOT_ALLOW_COMPILE_FAILURES=1 to downgrade fatal ones too).
AOT_GAME_COMPILE_FAILURES=0
AOT_OTHER_COMPILE_FAILURES=0
AOT_COMPILE_FAILURE_REPORT="$AOT_LOG_DIR/compile-failures.log"
: > "$AOT_COMPILE_FAILURE_REPORT"
shopt -s nullglob
for _failure_log in "$AOT_LOG_DIR"/*.log; do
    _failure_base="$(basename "$_failure_log")"
    [[ "$_failure_base" == "illink.log" || "$_failure_base" == "$(basename "$AOT_COMPILE_FAILURE_REPORT")" ]] && continue
    while IFS= read -r _failure_line; do
        [[ -n "$_failure_line" ]] || continue
        printf '%s: %s\n' "$_failure_base" "$_failure_line" >> "$AOT_COMPILE_FAILURE_REPORT"
        # Extract the declaring type of the failing method from
        # "Unable to compile method '<return> <Type>:<Method> (<params>)' ..." so parameter
        # type names containing "StardewValley." do not misclassify a mod method.
        _failure_method="${_failure_line#*Unable to compile method }"
        _failure_method="${_failure_method#\'}"
        # "void Type:Method (Param,...)" -> "Type:Method" -> "Type". The space before "(" is
        # required: a bare "(" starts a bash extglob pattern and made the old pattern match
        # everything, misclassifying StardewMAPI.* failures as third-party mod failures.
        _failure_method="${_failure_method%% (*}"
        _failure_method="${_failure_method##* }"
        _failure_type="${_failure_method%%:*}"
        if [[ "$_failure_line" == *"Invalid IL code"* \
            || "$_failure_base" == "Stardew_Valley.log" \
            || "$_failure_base" == "SaveSerialization.log" \
            || "$_failure_type" == StardewValley.* \
            || "$_failure_type" == StardewMAPI.* ]]; then
            AOT_GAME_COMPILE_FAILURES=$((AOT_GAME_COMPILE_FAILURES + 1))
        else
            AOT_OTHER_COMPILE_FAILURES=$((AOT_OTHER_COMPILE_FAILURES + 1))
        fi
    done < <(grep -E "Unable to compile method|Invalid IL code" "$_failure_log" 2>/dev/null || true)
done
shopt -u nullglob
if (( AOT_GAME_COMPILE_FAILURES > 0 )); then
    if [[ "${AOT_ALLOW_COMPILE_FAILURES:-0}" == "1" ]]; then
        warn "AOT compile-failure guard: ${AOT_GAME_COMPILE_FAILURES} game/Invalid-IL method compile failure(s) found in AOT logs (report: $AOT_COMPILE_FAILURE_REPORT); continuing because AOT_ALLOW_COMPILE_FAILURES=1"
    else
        error "AOT compile-failure guard: ${AOT_GAME_COMPILE_FAILURES} game/Invalid-IL/SaveSerialization method compile failure(s) found in AOT logs (report: $AOT_COMPILE_FAILURE_REPORT); these methods would throw ExecutionEngineException at runtime. If SaveSerialization.log is listed, the generated serializer references a mod assembly missing from the AOT input set (rebuild with --fresh). Set AOT_ALLOW_COMPILE_FAILURES=1 to continue anyway."
        head -n 20 "$AOT_COMPILE_FAILURE_REPORT" >&2 || true
        exit 1
    fi
elif (( AOT_OTHER_COMPILE_FAILURES > 0 )); then
    warn "AOT compile-failure guard: ${AOT_OTHER_COMPILE_FAILURES} mod-method compile failure(s) found in AOT logs (report: $AOT_COMPILE_FAILURE_REPORT)"
fi
if (( AOT_OTHER_COMPILE_FAILURES > 0 )) && (( AOT_GAME_COMPILE_FAILURES > 0 )); then
    warn "AOT compile-failure guard: additionally ${AOT_OTHER_COMPILE_FAILURES} mod-method compile failure(s) found (report: $AOT_COMPILE_FAILURE_REPORT)"
fi

# --- Symbols and registration header (CoreLib first) ------------------------
SYMBOLS_TXT="$AOT_DIR/aot-modules.txt"
declare -A SEEN_SYMBOLS=()
: > "$SYMBOLS_TXT"
while IFS="${SEP}" read -r _base _rel_trimmed _rel_obj _trimmed_sha _primary_symbol _rel_log _rel_symbols; do
    [[ -n "$_base" ]] || continue
    _symbols_file="$AOT_DIR/$_rel_symbols"
    [[ -f "$_symbols_file" ]] || continue
    while IFS= read -r _sym; do
        [[ -n "$_sym" ]] || continue
        if [[ -z "${SEEN_SYMBOLS[$_sym]:-}" ]]; then
            SEEN_SYMBOLS["$_sym"]=1
            printf '%s\n' "$_sym" >> "$SYMBOLS_TXT"
        fi
    done < "$_symbols_file"
done < "$INDEX_TSV"

# The dedup container module (--aot-dedup) is registered after the trimmed
# modules; CoreLib stays first. Its EAGER_LOAD module info makes
# mono_aot_register_module() record the container assembly name; the runtime
# loads it lazily when a deduplicated method is first resolved.
if (( AOT_DEDUP_ENABLED )); then
    if [[ -n "$DEDUP_SYMBOLS_FILE" && -f "$DEDUP_SYMBOLS_FILE" ]]; then
        while IFS= read -r _sym; do
            [[ -n "$_sym" ]] || continue
            if [[ -z "${SEEN_SYMBOLS[$_sym]:-}" ]]; then
                SEEN_SYMBOLS["$_sym"]=1
                printf '%s\n' "$_sym" >> "$SYMBOLS_TXT"
            fi
        done < "$DEDUP_SYMBOLS_FILE"
    fi
fi

CORELIB_FIRST=0
if [[ -f "$AOT_LOG_DIR/System.Private.CoreLib.symbols" ]]; then
    _core_symbol="$(head -n 1 "$AOT_LOG_DIR/System.Private.CoreLib.symbols" || true)"
    _first_symbol="$(head -n 1 "$SYMBOLS_TXT" || true)"
    if [[ -n "$_core_symbol" && "$_first_symbol" == "$_core_symbol" ]]; then
        CORELIB_FIRST=1
        log "Registration order: CoreLib first ($_core_symbol), ${#SEEN_SYMBOLS[@]} module symbol(s) total"
    else
        warn "CoreLib symbol '${_core_symbol:-<none>}' is not first in $SYMBOLS_TXT (first: '${_first_symbol:-<none>}')"
    fi
fi

{
    printf '/* Generated by scripts/stage_aot.sh - do not edit. */\n'
    printf '#ifndef STARDEWMAPI_NX_AOT_MODULES_H\n'
    printf '#define STARDEWMAPI_NX_AOT_MODULES_H\n\n'
    printf '/* TODO: confirm the launcher registration macro (mono-nx uses STATIC_MONO_SYM). */\n'
    while IFS= read -r _sym; do
        if [[ -n "$_sym" ]]; then
            printf 'STATIC_MONO_SYM(%s);\n' "$_sym"
        fi
    done < "$SYMBOLS_TXT"
    printf '\n#endif /* STARDEWMAPI_NX_AOT_MODULES_H */\n'
} > "$AOT_DIR/mono_aot_modules.h"
if [[ ! -s "$SYMBOLS_TXT" ]]; then
    warn "No 'Linking symbol:' entries were found in mono-aot-cross logs; inspect $AOT_LOG_DIR before linking."
fi

# --- RomFS: trimmed DLLs (metadata) + ICU, validated against the AOT inputs --
cp -a "$TRIMMED_DIR"/. "$ROMFS_DIR/"

# Also expose assembly-identity aliases so runtime metadata lookup by assembly name works.
for _name in "${ORDERED_MODULES[@]}"; do
    _asm="${TRIM_ASM[$_name]:-}"
    _stem="${_name:0:${#_name}-4}"
    if [[ -n "$_asm" && "${_asm,,}" != "${_stem,,}" ]]; then
        cp -p "$TRIMMED_DIR/$_name" "$ROMFS_DIR/$_asm.dll"
        log "RomFS assembly-name alias: $_asm.dll (copy of trimmed/$_name)"
    fi
done
ICU_STAGED=0
if [[ -f "$ICU_DATA" ]]; then
    cp "$ICU_DATA" "$ROMFS_DIR/icudt77l.dat"
    ICU_STAGED=1
    log "Staged ICU data: $ROMFS_DIR/icudt77l.dat ($(file_size "$ICU_DATA") bytes)"
else
    warn "ICU data not found at $ICU_DATA; RomFS will not include icudt77l.dat (set MONO_NX_SDK to a complete SDK)"
fi

declare -A ROMFS_MVID=()
_scan_out="$(python_pe_scan "$ROMFS_DIR")"
while IFS=$'\x1f' read -r _name _managed _mvid _mdefs _mbody _asm _perr; do
    [[ -n "$_name" ]] || continue
    ROMFS_MVID["$_name"]="$_mvid"
done <<< "$_scan_out"

declare -A MVID_MATCH=() ROMFS_MVID_OK=()
_mvid_checked=0
_mvid_matched=0
_mvid_missing=0
_sha_matched=0
declare -a _mvid_missing_names=()
for _base in "${ORDERED_MODULES[@]}"; do
    _romfs_file="$ROMFS_DIR/$_base"
    if [[ ! -f "$_romfs_file" ]]; then
        error "RomFS copy missing for trimmed DLL: $_romfs_file"
        exit 1
    fi
    _romfs_sha="$(sha256 "$_romfs_file")"
    if [[ "$_romfs_sha" != "${TRIM_SHA[$_base]:-}" ]]; then
        error "SHA-256 mismatch between trimmed and RomFS copy: $_base"
        exit 1
    fi
    _sha_matched=$(( _sha_matched + 1 ))
    _trim_mvid="${TRIM_MVID[$_base]:-}"
    _romfs_mvid="${ROMFS_MVID[$_base]:-}"
    if [[ -n "$_trim_mvid" && -n "$_romfs_mvid" ]]; then
        if [[ "$_trim_mvid" != "$_romfs_mvid" ]]; then
            error "MVID mismatch between trimmed and RomFS copy: $_base (trimmed=$_trim_mvid romfs=$_romfs_mvid)"
            exit 1
        fi
        MVID_MATCH["$_base"]="true"
        ROMFS_MVID_OK["$_base"]="$_romfs_mvid"
        _mvid_checked=$(( _mvid_checked + 1 ))
        _mvid_matched=$(( _mvid_matched + 1 ))
    else
        MVID_MATCH["$_base"]=""
        ROMFS_MVID_OK["$_base"]=""
        _mvid_missing=$(( _mvid_missing + 1 ))
        _mvid_missing_names+=("$_base")
    fi
done
if (( _mvid_missing > 0 )); then
    warn "MVID extraction failed for ${_mvid_missing} module(s); SHA-256 match against RomFS was still verified: ${_mvid_missing_names[*]}"
fi
log "RomFS validation: ${_sha_matched}/${#ORDERED_MODULES[@]} SHA-256 matched, ${_mvid_matched}/${_mvid_checked} MVID matched, ${_mvid_missing} MVID missing"

# Append RomFS validation columns to the rich inputs TSV.
_tmp_rich="$RICH_TSV.tmp"
: > "$_tmp_rich"
while IFS="${SEP}" read -r _c1 _c2 _c3 _c4 _c5 _c6 _c7 _c8 _c9 _c10 _c11 _c12 _c13 _c14 _c15 _c16 _c17 _c18 _c19 _c20 _c21 _c22 _c23 _c24 _c25 _c26; do
    [[ -n "$_c1" ]] || continue
    printf '%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\n' \
        "$_c1" "$_c2" "$_c3" "$_c4" "$_c5" "$_c6" "$_c7" "$_c8" \
        "$_c9" "$_c10" "$_c11" "$_c12" "$_c13" "$_c14" "$_c15" "$_c16" "$_c17" "$_c18" "$_c19" "$_c20" "$_c21" "$_c22" "$_c23" "$_c24" "$_c25" "$_c26" \
        "${ROMFS_MVID_OK[$_c1]:-}" "${MVID_MATCH[$_c1]:-}" "true" >> "$_tmp_rich"
done < "$RICH_TSV"
mv "$_tmp_rich" "$RICH_TSV"

# --- Preserve PE debug directory / EmbeddedPortablePdb -----------------------
# Cecil (WriteSymbols=false) and ILLink drop the embedded portable PDB debug directory.
# Mods that read the game assembly's embedded PDB at runtime (SpaceCore.GatherLocals)
# throw InvalidOperationException without it. Copy the debug directory from the
# unmodified source assembly into the ROMFS output after AOT compilation (mono-aot-cross rejects an embedded PDB whose MethodDebugInformation table has fewer rows than the patched assembly).
debug_restore_script="$STARDEWMAPI_NX_SCRIPTS_DIR/pe_debug_restore.py"
if [[ -f "$debug_restore_script" ]]; then
    declare -A MOD_ORIG_DLL=()
    while IFS= read -r -d '' _orig_dll; do
        _orig_base="$(basename "$_orig_dll")"
        if [[ -z "${MOD_ORIG_DLL[$_orig_base]:-}" ]]; then
            MOD_ORIG_DLL["$_orig_base"]="$_orig_dll"
        fi
    done < <(find "$WORKDIR/build/prepare/mods" -type f -name '*.dll' -print0 2>/dev/null | LC_ALL=C sort -z)
    _debug_restored=0
    _debug_skipped=0
    _debug_failed=0
    for _dll in "$ROMFS_DIR"/*.dll; do
        _name="$(basename "$_dll")"
        _orig=""
        # Prefer the unmodified prepare originals: patched/aot-input mod DLLs were rewritten by the
        # patcher/baker/jit-shim (Cecil InMemory rewrite drops the embedded PDB) whereas prepare keeps
        # the original debug directory.
        for _cand in "$WORKDIR/build/prepare/game/managed/$_name" "${MOD_ORIG_DLL[$_name]:-}" "$SOURCE_DIR/$_name"; do
            if [[ -n "$_cand" && -f "$_cand" ]]; then
                _orig="$_cand"
                break
            fi
        done
        if [[ -z "$_orig" && -n "${EXTRA_SOURCE_DIR[$_name]:-}" && -f "${EXTRA_SOURCE_DIR[$_name]}/$_name" ]]; then
            _orig="${EXTRA_SOURCE_DIR[$_name]}/$_name"
        fi
        if [[ -z "$_orig" || ! -f "$_orig" ]]; then
            continue
        fi
        if _restore_out="$(python3 "$debug_restore_script" "$_dll" "$_orig" 2>&1)"; then
            if [[ "$_restore_out" == *restored* ]]; then
                _debug_restored=$(( _debug_restored + 1 ))
                log "PE debug directory restored: $_restore_out"
            else
                _debug_skipped=$(( _debug_skipped + 1 ))
            fi
        else
            _debug_failed=$(( _debug_failed + 1 ))
            warn "PE debug directory restore failed for $_name: $_restore_out"
        fi
    done
    log "PE debug directory preservation: $_debug_restored restored, $_debug_skipped without embedded PDB, $_debug_failed failed"
fi


# --- Tool versions and manifest ---------------------------------------------
AOT_TOOL_VERSION="$("$MONO_AOT_CROSS" --version 2>&1 | head -n 1 || true)"
DOTNET_VERSION="$(DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" --version 2>/dev/null | head -n 1 || true)"
GCC_VERSION="$("${AOT_TOOL_PREFIX}gcc" --version 2>/dev/null | head -n 1 || true)"
PYTHON_VERSION="$(python3 --version 2>&1 | head -n 1 || true)"
ILLINK_DLL_SHA="$(sha256 "$ILLINK_DLL")"
_illink_out_bytes="$(dir_byte_count "$TRIMMED_DIR")"
if (( _stage_start_ns > 0 )); then
    _stage_end_ns="$(date +%s%N 2>/dev/null || true)"
    if [[ "$_stage_end_ns" =~ ^[0-9]+$ ]]; then
        STAGE_MS=$(( (_stage_end_ns - _stage_start_ns) / 1000000 ))
    else
        STAGE_MS=$(( ILLINK_MS + TOTAL_AOT_MS ))
    fi
else
    STAGE_MS=$(( ILLINK_MS + TOTAL_AOT_MS ))
fi

export M_SCHEMA="stardewmapi-nx.aot/1"
export M_STATUS="complete"
export M_GENERATED_AT="$(utc_now)"
export M_SDK="$SDK_DIR"
export M_SDK_TFM="$SDK_TFM"
export M_SOURCE_DIR="$SOURCE_DIR"
export M_INPUT_MODE="$INPUT_MODE"
export M_AOT_FLAGS="$AOT_EFFECTIVE_FLAGS"
export M_AOT_FLAGS_RAW="$AOT_FLAGS"
export M_FLAGS_LIST="$AOT_FLAGS_NORMALIZED"
export M_TRAMP_OPTIONS="$AOT_TRAMPOLINE_EFFECTIVE"
export M_TRAMP_ROWS="$AOT_TRAMPOLINE_ROWS"
export M_TRAMP_DEFAULT="$AOT_TRAMPOLINES_DEFAULT"
export M_TRAMP_MAX="$AOT_TRAMPOLINE_MAX"
export M_TRAMP_ENV_AOT_TRAMPOLINES_SET="$AOT_TRAMPOLINES_ENV_SET"
export M_TRAMP_ENV_AOT_TRAMPOLINES="${AOT_TRAMPOLINES-}"
export M_TRAMP_ENV_AOT_TRAMPOLINE_OPTIONS="${AOT_TRAMPOLINE_OPTIONS:-}"
export M_FLAG_FULL="$FLAG_FULL"
export M_FLAG_STATIC="$FLAG_STATIC"
export M_FLAG_DIRECT_ICALLS="$FLAG_DIRECT_ICALLS"
export M_FLAG_DIRECT_PINVOKE="$FLAG_DIRECT_PINVOKE"
export M_FLAG_INTERP="$FLAG_INTERP"
export M_FLAG_NODEBUG="$FLAG_NODEBUG"
export M_AOT_PASS1_FLAGS="$AOT_PASS1_FLAGS"
export M_DEDUP_ENABLED="$AOT_DEDUP_ENABLED"
export M_DEDUP_STATUS="$DEDUP_STATUS"
export M_DEDUP_CONTAINER="$DEDUP_CONTAINER_NAME"
export M_DEDUP_PASS2_FLAGS="$DEDUP_PASS2_FLAGS"
export M_DEDUP_GENERATED_DLL="$DEDUP_GENERATED_DLL"
export M_DEDUP_GENERATED_BYTES="$DEDUP_GENERATED_BYTES"
export M_DEDUP_GENERATED_SHA="$DEDUP_GENERATED_SHA"
export M_DEDUP_GENERATED_MVID="$DEDUP_GENERATED_MVID"
export M_DEDUP_OBJ_REL="$DEDUP_OBJ_REL"
export M_DEDUP_OBJ_BYTES="$DEDUP_OBJ_BYTES"
export M_DEDUP_OBJ_SHA="$DEDUP_OBJ_SHA"
export M_DEDUP_TEXT_BYTES="$DEDUP_TEXT_BYTES"
export M_DEDUP_AOT_MS="$DEDUP_AOT_MS"
export M_DEDUP_ADDED_METHODS="$DEDUP_ADDED_METHODS"
export M_DEDUP_COMPILED="$DEDUP_COMPILED"
export M_DEDUP_TOTAL="$DEDUP_TOTAL"
export M_DEDUP_SKIPPED="$DEDUP_SKIPPED"
export M_DEDUP_LOG_REL="$DEDUP_LOG_REL"
export M_DEDUP_SYMBOLS_REL="$DEDUP_SYMBOLS_REL"
export M_DEDUP_PRIMARY_SYMBOL="$DEDUP_PRIMARY_SYMBOL"
export M_DEDUP_LLVM_OBJ_REL="$DEDUP_LLVM_OBJ_REL"
export M_DEDUP_LLVM_OBJ_BYTES="$DEDUP_LLVM_OBJ_BYTES"
export M_DEDUP_LLVM_OBJ_SHA="$DEDUP_LLVM_OBJ_SHA"
export M_DEDUP_MAIN_TEXT_BYTES="$DEDUP_MAIN_TEXT_BYTES"
export M_DEDUP_LLVM_TEXT_BYTES="$DEDUP_LLVM_TEXT_BYTES"
export M_TOOL_PREFIX="$AOT_TOOL_PREFIX"
export M_TOOL_MONO_AOT="$AOT_TOOL_VERSION"
export M_TOOL_MONO_AOT_PATH="$MONO_AOT_CROSS"
export M_TOOL_DOTNET="$DOTNET_VERSION"
export M_TOOL_ILLINK_SHA="$ILLINK_DLL_SHA"
export M_TOOL_GCC="$GCC_VERSION"
export M_TOOL_PYTHON="$PYTHON_VERSION"
export M_BCL_PATCH_STATUS="$BCL_PATCH_STATUS"
export M_BCL_PATCH_CLI="$BCL_PATCH_CLI"
export M_BCL_PATCH_CLI_SHA="$BCL_PATCH_CLI_SHA"
export M_BCL_PATCH_ORIGINAL_SHA="$BCL_PATCH_ORIGINAL_SHA"
export M_BCL_PATCH_PATCHED_SHA="$BCL_PATCH_PATCHED_SHA"
export M_BCL_PATCH_REASON="$BCL_PATCH_REASON"
export M_BCL_PATCH_TARGET="$BCL_PATCH_TARGET"
export M_BCL_PROCESS_PATCH_STATUS="$BCL_PROCESS_PATCH_STATUS"
export M_BCL_PROCESS_PATCH_ORIGINAL_SHA="$BCL_PROCESS_PATCH_ORIGINAL_SHA"
export M_BCL_PROCESS_PATCH_PATCHED_SHA="$BCL_PROCESS_PATCH_PATCHED_SHA"
export M_BCL_PROCESS_PATCH_REASON="$BCL_PROCESS_PATCH_REASON"
export M_BCL_METADATA_PATCH_STATUS="$BCL_METADATA_PATCH_STATUS"
export M_BCL_METADATA_PATCH_ORIGINAL_SHA="$BCL_METADATA_PATCH_ORIGINAL_SHA"
export M_BCL_METADATA_PATCH_PATCHED_SHA="$BCL_METADATA_PATCH_PATCHED_SHA"
export M_BCL_METADATA_PATCH_REASON="$BCL_METADATA_PATCH_REASON"
export M_DEVKITPRO="${DEVKITPRO:-}"
export M_PATH_ILLINK_DLL="$ILLINK_DLL"
export M_PATH_ILLINK_DESCRIPTORS="$ILLINK_DESCRIPTORS"
export M_PATH_ILLINK_LINK_ATTRIBUTES="$ILLINK_LINK_ATTRIBUTES"
export M_PATH_MONO_DLL_DIR="$MONO_DLL_DIR"
export M_PATH_RUNTIME_DLL_DIR="${SDK_RUNTIME_DLL_DIR_ORIG:-$RUNTIME_DLL_DIR}"
export M_ILLINK_EXIT="$illink_status"
export M_ILLINK_MS="$ILLINK_MS"
export M_ILLINK_OUT_COUNT="${#aot_dlls[@]}"
export M_ILLINK_OUT_BYTES="$_illink_out_bytes"
export M_ILLINK_WARNINGS="$illink_warnings"
export M_ILLINK_ERRORS="$illink_errors"
export M_TSV_ILLINK_WARNINGS="$ILLINK_WARN_TSV"
export M_TSV_INPUTS="$RICH_TSV"
export M_TSV_FILTER="$FILTER_TSV"
export M_FILTER_EXPLICIT="$FILTER_EXPLICIT"
export M_SCANNED_DLLS="${#ALL_DLLS[@]}"
export M_ILLINK_EXTRA_ARGS="${ILLINK_EXTRA_ARGS[*]:-}"
export M_EXTRA_DIRS=""
for _extra_dir in "${EXTRA_DIRS_RESOLVED[@]}"; do
    if [[ -z "$M_EXTRA_DIRS" ]]; then
        M_EXTRA_DIRS="$_extra_dir"
    else
        M_EXTRA_DIRS="$M_EXTRA_DIRS"$'\n'"$_extra_dir"
    fi
done
export M_EXTRA_DIRS
export M_EXTRA_SOURCES=""
for _name in "${EXTRA_SELECTED[@]}"; do
    if [[ -z "$M_EXTRA_SOURCES" ]]; then
        M_EXTRA_SOURCES="$_name"$'\t'"${EXTRA_SOURCE_DIR[$_name]}"
    else
        M_EXTRA_SOURCES="$M_EXTRA_SOURCES"$'\n'"$_name"$'\t'"${EXTRA_SOURCE_DIR[$_name]}"
    fi
done
export M_EXTRA_SOURCES
export M_EXTRA_LIBRARY_TRIM="$EXTRA_LIBRARY_TRIM"
export M_EXTRA_ROOTS=""
for _name in "${EXTRA_ROOT_SELECTED[@]}"; do
    if [[ -z "$M_EXTRA_ROOTS" ]]; then
        M_EXTRA_ROOTS="$_name"
    else
        M_EXTRA_ROOTS="$M_EXTRA_ROOTS"$'\n'"$_name"
    fi
done
export M_EXTRA_ROOTS
export M_EXTRA_LIBRARY=""
for _name in "${EXTRA_LIBRARY_SELECTED[@]}"; do
    if [[ -z "$M_EXTRA_LIBRARY" ]]; then
        M_EXTRA_LIBRARY="$_name"
    else
        M_EXTRA_LIBRARY="$M_EXTRA_LIBRARY"$'\n'"$_name"
    fi
done
export M_EXTRA_LIBRARY
export M_ILLINK_DESCRIPTORS_EXTRA=""
export M_ILLINK_SUBSTITUTIONS=""
if (( EXTRA_LIBRARY_TRIM )); then
    M_ILLINK_DESCRIPTORS_EXTRA="mod-extras-roots.xml"
    M_ILLINK_SUBSTITUTIONS="mod-extras-substitutions.xml"
fi
export M_ILLINK_DESCRIPTORS_EXTRA
export M_ILLINK_DESCRIPTORS_LIST="$(IFS=,; printf '%s' "${ILLINK_DESCRIPTOR_NAMES[*]}")"
export M_ILLINK_SUBSTITUTIONS
export M_SYMBOLS_TXT="$SYMBOLS_TXT"
export M_MVID_CHECKED="$_mvid_checked"
export M_MVID_MATCHED="$_mvid_matched"
export M_MVID_MISSING="$_mvid_missing"
export M_SHA_MATCHED="$_sha_matched"
export M_CORELIB_FIRST="$CORELIB_FIRST"
export M_AOT_MS="$TOTAL_AOT_MS"
export M_STAGE_MS="$STAGE_MS"
export M_ICU_DATA=""
if (( ICU_STAGED )); then
    export M_ICU_DATA="romfs/icudt77l.dat"
fi
# LLVM AOT provenance (exported in both modes; the manifest only adds the
# "llvm" section when M_LLVM_ENABLED=1, so standard manifests are unchanged).
export M_LLVM_ENABLED="$LLVM_AOT"
if (( LLVM_AOT )); then
    export M_LLVM_DIR="$LLVM_AOT_DIR"
    export M_LLVM_COMPILER_VERSION="$LLVM_AOT_COMPILER_VERSION"
    export M_LLVM_LINE="$LLVM_AOT_LLVM_LINE"
    export M_LLVM_OPT_VERSION="$LLVM_AOT_OPT_VERSION"
    export M_LLVM_LLC_VERSION="$LLVM_AOT_LLC_VERSION"
    export M_LLVM_COMPILER_SHA="$LLVM_AOT_COMPILER_SHA"
    export M_LLVM_OPT_SHA="$LLVM_AOT_OPT_SHA"
    export M_LLVM_LLC_SHA="$LLVM_AOT_LLC_SHA"
    export M_LLVM_LIBCXX_SHA="$LLVM_AOT_LIBCXX_SHA"
    export M_LLVM_LIBCXXABI_SHA="$LLVM_AOT_LIBCXXABI_SHA"
    export M_LLVM_STAMP="$LLVM_AOT_STAMP"
    export M_TSV_LLVM="$LLVM_TSV"
    export M_TSV_LLVM_FALLBACK="$LLVM_FALLBACK_TSV"
    export M_LLVM_FALLBACK_COUNT="$LLVM_FALLBACK_COUNT"
    export M_LLVM_SIDECAR_COUNT="$LLVM_SIDECAR_COUNT"
    export M_LLVM_OBJ_BYTES="$TOTAL_LLVM_OBJ_BYTES"
    export M_LLVM_MAIN_TEXT_BYTES="$TOTAL_MAIN_TEXT_BYTES"
    export M_LLVM_TEXT_BYTES="$TOTAL_LLVM_TEXT_BYTES"
fi

log "Writing $AOT_DIR/aot-manifest.json"
python3 - "$AOT_DIR/aot-manifest.json.tmp" <<'PY'
import json
import os
import sys


def env(key, default=""):
    value = os.environ.get(key)
    return default if value is None else value


def opt(value):
    return None if value in (None, "", "-") else value


def as_int(value, nullable=False):
    if value in (None, "", "-"):
        return None if nullable else 0
    return int(value)


def read_lines(path):
    if not path or not os.path.isfile(path):
        return []
    with open(path, encoding="utf-8") as handle:
        return [line.rstrip("\n") for line in handle if line.rstrip("\n")]


def read_tsv(path, sep):
    rows = []
    if not path or not os.path.isfile(path):
        return rows
    with open(path, encoding="utf-8") as handle:
        for line in handle:
            line = line.rstrip("\n")
            if line:
                rows.append(line.split(sep))
    return rows


sep = "\x1f"
llvm_by_name = {}
fallback_by_name = {}
fallback_order = []
if env("M_LLVM_ENABLED") == "1":
    for parts in read_tsv(env("M_TSV_LLVM"), sep):
        if len(parts) < 9:
            raise SystemExit("aot-llvm.tsv: expected 9 columns, got %d" % len(parts))
        (llvm_name, sidecar, sidecar_sha, sidecar_bytes, text_main, text_llvm,
         llvm_aot_ms, llvm_symbol, llvm_compiled) = parts[:9]
        _main_text = as_int(text_main, nullable=True)
        _llvm_text = as_int(text_llvm, nullable=True)
        llvm_by_name[llvm_name] = {
            "sidecar": sidecar,
            "sidecarSha256": sidecar_sha,
            "sidecarBytes": as_int(sidecar_bytes),
            "mainTextBytes": _main_text,
            "llvmTextBytes": _llvm_text,
            "totalTextBytes": (_main_text or 0) + (_llvm_text or 0) if _main_text is not None and _llvm_text is not None else None,
            "aotMillis": as_int(llvm_aot_ms),
            "symbol": opt(llvm_symbol),
            "compiled": llvm_compiled,
        }
    for parts in read_tsv(env("M_TSV_LLVM_FALLBACK"), sep):
        if len(parts) < 2:
            raise SystemExit("aot-llvm-fallback.tsv: expected 2 columns, got %d" % len(parts))
        fallback_order.append(parts[0])
        fallback_by_name[parts[0]] = parts[1]
inputs = []
modules = []
for parts in read_tsv(env("M_TSV_INPUTS"), sep):
    if len(parts) < 29:
        raise SystemExit("aot-inputs.tsv: expected 29 columns, got %d" % len(parts))
    (name, raw_source, raw_path, raw_bytes, raw_sha, raw_mvid, raw_mdefs,
     raw_mbody, trimmed_path, trimmed_bytes, trimmed_sha, trimmed_mvid,
     trimmed_mdefs, trimmed_mbody, compiled, total, skipped, obj_path, obj_sha,
     obj_bytes, text_bytes, primary_symbol, symbols_file, log_path, aot_ms,
     status, romfs_mvid, mvid_match, sha_match) = parts[:29]
    llvm_entry = llvm_by_name.get(name)
    fallback_reason = fallback_by_name.get(name) if env("M_LLVM_ENABLED") == "1" else None
    backend_fields = {}
    if env("M_LLVM_ENABLED") == "1":
        if llvm_entry:
            backend_fields = {"aotBackend": "llvm"}
        elif fallback_reason is not None:
            backend_fields = {"aotBackend": "mono", "llvmFallbackReason": fallback_reason}
    inputs.append({
        "name": name,
        "source": opt(raw_source),
        "rawSource": opt(raw_source),
        "rawPath": opt(raw_path),
        "rawBytes": as_int(raw_bytes, nullable=True),
        "rawSha256": opt(raw_sha),
        "rawMvid": opt(raw_mvid),
        "rawMethodDefs": as_int(raw_mdefs, nullable=True),
        "rawMethodsWithBody": as_int(raw_mbody, nullable=True),
        "trimmedPath": trimmed_path,
        "trimmedBytes": as_int(trimmed_bytes),
        "trimmedSha256": trimmed_sha,
        "trimmedMvid": opt(trimmed_mvid),
        "trimmedMethodDefs": as_int(trimmed_mdefs),
        "trimmedMethodsWithBody": as_int(trimmed_mbody),
        "compiled": as_int(compiled),
        "total": as_int(total),
        "skipped": as_int(skipped),
        "object": obj_path,
        "objectSha256": obj_sha,
        "objectBytes": as_int(obj_bytes),
        "textBytes": as_int(text_bytes, nullable=True),
        "primarySymbol": opt(primary_symbol),
        "symbolsFile": symbols_file,
        "log": log_path,
        "aotMillis": as_int(aot_ms),
        "status": status,
        "romfsMvid": opt(romfs_mvid),
        "mvidMatchesRomfs": None if mvid_match == "" else (mvid_match == "true"),
        "sha256MatchesRomfs": sha_match == "true",
        **backend_fields,
        **({"llvmObject": llvm_entry["sidecar"], "llvmObjectSha256": llvm_entry["sidecarSha256"],
            "llvmObjectBytes": llvm_entry["sidecarBytes"], "mainTextBytes": llvm_entry["mainTextBytes"],
            "llvmTextBytes": llvm_entry["llvmTextBytes"],
            "llvmTotalTextBytes": llvm_entry["totalTextBytes"]} if llvm_entry else {}),
    })
    modules.append({
        "fileName": name,
        "trimmedPath": trimmed_path,
        "trimmedSha256": trimmed_sha,
        "trimmedMvid": opt(trimmed_mvid),
        "object": obj_path,
        "objectSha256": obj_sha,
        "objectBytes": as_int(obj_bytes),
        "textBytes": as_int(text_bytes, nullable=True),
        "primarySymbol": primary_symbol,
        "symbolsFile": symbols_file,
        "log": log_path,
        "compiled": as_int(compiled),
        "total": as_int(total),
        "skipped": as_int(skipped),
        "status": status,
        **backend_fields,
        **({"llvmObject": llvm_entry["sidecar"], "llvmObjectSha256": llvm_entry["sidecarSha256"],
            "llvmObjectBytes": llvm_entry["sidecarBytes"], "mainTextBytes": llvm_entry["mainTextBytes"],
            "llvmTextBytes": llvm_entry["llvmTextBytes"],
            "llvmTotalTextBytes": llvm_entry["totalTextBytes"]} if llvm_entry else {}),
    })

extra_roots_list = [item for item in env("M_EXTRA_ROOTS").splitlines() if item]
extra_library_list = [item for item in env("M_EXTRA_LIBRARY").splitlines() if item]
extra_library_set = set(extra_library_list)
trim_roots = [
    {"name": item["name"], "source": item["rawSource"], "sha256": item["rawSha256"],
     "bytes": item["rawBytes"], "mvid": item["rawMvid"],
     "root": not (item["rawSource"] == "extra" and env("M_EXTRA_LIBRARY_TRIM") == "1" and item["name"] in extra_library_set)}
    for item in inputs if item["rawSource"] in ("game-input", "extra")
]

filter_rows = []
for parts in read_tsv(env("M_TSV_FILTER"), "\t"):
    if len(parts) >= 2:
        filter_rows.append((parts[0], parts[1]))
selected_game = [name for name, cat in filter_rows if cat == "selected"]
extra_selected = [name for name, cat in filter_rows if cat == "extra"]
selected = selected_game + extra_selected
skipped = {
    "nonManaged": [],
    "runtime": [],
    "defaultExcluded": [],
    "userExcluded": [],
    "extraNonManaged": [],
    "extraRuntime": [],
    "extraDuplicate": [],
}
for name, cat in filter_rows:
    if cat in skipped:
        skipped[cat].append(name)
extra_dirs = [item for item in env("M_EXTRA_DIRS").splitlines() if item]
extra_sources = {}
for row in env("M_EXTRA_SOURCES").splitlines():
    if not row:
        continue
    parts = row.split("\t", 1)
    if len(parts) == 2:
        extra_sources[parts[0]] = parts[1]
input_filter = {
    "mode": env("M_INPUT_MODE"),
    "explicitRoots": env("M_FILTER_EXPLICIT") == "1",
    "sourceDir": env("M_SOURCE_DIR"),
    "stagedDir": "inputs",
    "log": "logs/input-filter.log",
    "scannedDlls": as_int(env("M_SCANNED_DLLS")),
    "consideredDlls": len(filter_rows),
    "selectedCount": len(selected),
    "skippedCount": sum(len(value) for value in skipped.values()),
    "counts": {key: len(value) for key, value in skipped.items()},
    "selected": selected,
    "extra": extra_selected,
    "extraAssemblies": {
        "dirs": extra_dirs,
        "count": len(extra_selected),
        "names": extra_selected,
        "roots": [name for name in extra_selected if name not in extra_library_set],
        "library": [name for name in extra_selected if name in extra_library_set],
        "sources": [
            {"name": name, "dir": extra_sources.get(name, "")}
            for name in extra_selected
        ],
    },
    "skipped": skipped,
}

warnings_by_code = {}
for parts in read_tsv(env("M_TSV_ILLINK_WARNINGS"), "\t"):
    if len(parts) >= 2:
        warnings_by_code[parts[0]] = int(parts[1])

illink = {
    "exitCode": as_int(env("M_ILLINK_EXIT")),
    "log": "logs/illink.log",
    "trimMode": "link",
    "descriptors": [n for n in env("M_ILLINK_DESCRIPTORS_LIST").split(",") if n] + ([env("M_ILLINK_DESCRIPTORS_EXTRA")] if env("M_ILLINK_DESCRIPTORS_EXTRA") else []),
    "substitutions": [env("M_ILLINK_SUBSTITUTIONS")] if env("M_ILLINK_SUBSTITUTIONS") else [],
    "extraLibraryTrim": env("M_EXTRA_LIBRARY_TRIM") == "1",
    "feature": "System.Resources.UseSystemResourceKeys=true",
    "extraArgs": env("M_ILLINK_EXTRA_ARGS").split() if env("M_ILLINK_EXTRA_ARGS") else [],
    "outputDllCount": as_int(env("M_ILLINK_OUT_COUNT")),
    "outputBytes": as_int(env("M_ILLINK_OUT_BYTES")),
    "warnings": as_int(env("M_ILLINK_WARNINGS")),
    "warningsByCode": warnings_by_code,
    "errors": as_int(env("M_ILLINK_ERRORS")),
    "millis": as_int(env("M_ILLINK_MS")),
}

tools = {
    "monoAotCross": opt(env("M_TOOL_MONO_AOT")),
    "monoAotCrossPath": env("M_TOOL_MONO_AOT_PATH"),
    "dotnet": opt(env("M_TOOL_DOTNET")),
    "illinkDllSha256": env("M_TOOL_ILLINK_SHA"),
    "gcc": opt(env("M_TOOL_GCC")),
    "python": opt(env("M_TOOL_PYTHON")),
    "devkitPro": env("M_DEVKITPRO"),
}

paths = {
    "tfm": env("M_SDK_TFM"),
    "illinkDll": env("M_PATH_ILLINK_DLL"),
    "illinkDescriptors": env("M_PATH_ILLINK_DESCRIPTORS"),
    "illinkLinkAttributes": env("M_PATH_ILLINK_LINK_ATTRIBUTES"),
    "monoCoreLibDir": env("M_PATH_MONO_DLL_DIR"),
    "runtimeFrameworkDir": env("M_PATH_RUNTIME_DLL_DIR"),
    "monoAotCross": env("M_TOOL_MONO_AOT_PATH"),
    "trimmedDir": "trimmed",
    "objDir": "obj",
    "romfsDir": "romfs",
    "logsDir": "logs",
}

flag_list = [item for item in env("M_FLAGS_LIST").split(",") if item]
effective_flag_list = [item for item in env("M_AOT_FLAGS").split(",") if item]
flags = {
    "raw": env("M_AOT_FLAGS_RAW"),
    "list": flag_list,
    "effective": env("M_AOT_FLAGS"),
    "effectiveList": effective_flag_list,
    "full": env("M_FLAG_FULL") == "1",
    "static": env("M_FLAG_STATIC") == "1",
    "directIcalls": env("M_FLAG_DIRECT_ICALLS") == "1",
    "directPinvoke": env("M_FLAG_DIRECT_PINVOKE") == "1",
    "interp": env("M_FLAG_INTERP") == "1",
    "nodebug": env("M_FLAG_NODEBUG") == "1",
}

dedup_enabled = env("M_DEDUP_ENABLED") == "1"
if dedup_enabled:
    dedup_llvm_obj_rel = env("M_DEDUP_LLVM_OBJ_REL")
    dedup = {
        "enabled": True,
        "status": env("M_DEDUP_STATUS"),
        "backend": "llvm" if env("M_LLVM_ENABLED") == "1" else "mono",
        "containerAssembly": env("M_DEDUP_CONTAINER"),
        "pass1Flags": env("M_AOT_PASS1_FLAGS"),
        "pass2Flags": env("M_DEDUP_PASS2_FLAGS"),
        "generatedContainer": {
            "path": env("M_DEDUP_GENERATED_DLL"),
            "bytes": as_int(env("M_DEDUP_GENERATED_BYTES")),
            "sha256": opt(env("M_DEDUP_GENERATED_SHA")),
            "mvid": opt(env("M_DEDUP_GENERATED_MVID")),
            "methodDefs": 0,
            "romfsRequired": False,
        },
        "module": {
            "fileName": env("M_DEDUP_CONTAINER"),
            "source": "dedup-pool",
            "object": env("M_DEDUP_OBJ_REL"),
            "objectSha256": opt(env("M_DEDUP_OBJ_SHA")),
            "objectBytes": as_int(env("M_DEDUP_OBJ_BYTES")),
            "textBytes": as_int(env("M_DEDUP_TEXT_BYTES")),
            "compiled": as_int(env("M_DEDUP_COMPILED")),
            "total": as_int(env("M_DEDUP_TOTAL")),
            "skipped": as_int(env("M_DEDUP_SKIPPED")),
            "addedMethods": as_int(env("M_DEDUP_ADDED_METHODS")),
            "primarySymbol": opt(env("M_DEDUP_PRIMARY_SYMBOL")),
            "symbolsFile": env("M_DEDUP_SYMBOLS_REL"),
            "log": env("M_DEDUP_LOG_REL"),
            "aotMillis": as_int(env("M_DEDUP_AOT_MS")),
            "status": env("M_DEDUP_STATUS"),
            "romfsRequired": False,
            "eagerLoad": True,
            **({"llvmObject": dedup_llvm_obj_rel,
                "llvmObjectSha256": opt(env("M_DEDUP_LLVM_OBJ_SHA")),
                "llvmObjectBytes": as_int(env("M_DEDUP_LLVM_OBJ_BYTES")),
                "mainTextBytes": as_int(env("M_DEDUP_MAIN_TEXT_BYTES")),
                "llvmTextBytes": as_int(env("M_DEDUP_LLVM_TEXT_BYTES"))} if dedup_llvm_obj_rel else {}),
        },
    }
else:
    dedup = {"enabled": False, "status": "disabled"}

mono_trampoline_defaults = {
    "ntrampolines": 4096,
    "nrgctx-trampolines": 4096,
    "nimt-trampolines": 512,
    "ngsharedvt-trampolines": 512,
    "nftnptr-arg-trampolines": 128,
    "nrgctx-fetch-trampolines": 128,
    "nunbox-arbitrary-trampolines": 256,
}
tramp_pools = {}
tramp_sources = {}
for row in env("M_TRAMP_ROWS").splitlines():
    if not row:
        continue
    row_key, row_value, row_source = row.split("\t")
    tramp_pools[row_key] = int(row_value)
    tramp_sources[row_key] = row_source
trampolines = {
    "options": [item for item in env("M_TRAMP_OPTIONS").split(",") if item],
    "poolSizes": tramp_pools,
    "poolSources": tramp_sources,
    "monoDefaults": mono_trampoline_defaults,
    "cliDefaultSpecificTrampolines": as_int(env("M_TRAMP_DEFAULT")),
    "maxPoolSize": as_int(env("M_TRAMP_MAX")),
    "env": {
        "AOT_TRAMPOLINES": {
            "set": env("M_TRAMP_ENV_AOT_TRAMPOLINES_SET") == "1",
            "value": env("M_TRAMP_ENV_AOT_TRAMPOLINES") if env("M_TRAMP_ENV_AOT_TRAMPOLINES_SET") == "1" else None,
        },
        "AOT_TRAMPOLINE_OPTIONS": {
            "set": env("M_TRAMP_ENV_AOT_TRAMPOLINE_OPTIONS") != "",
            "value": opt(env("M_TRAMP_ENV_AOT_TRAMPOLINE_OPTIONS")),
        },
    },
}

aot_ok = sum(1 for item in inputs if item["status"] == "ok")
extra_inputs = [item for item in inputs if item["rawSource"] == "extra"]
game_inputs = [item for item in inputs if item["rawSource"] == "game-input"]
dedup_obj_bytes = as_int(env("M_DEDUP_OBJ_BYTES")) if dedup_enabled else 0
dedup_text_bytes = as_int(env("M_DEDUP_TEXT_BYTES")) if dedup_enabled else 0
dedup_llvm_obj_bytes = as_int(env("M_DEDUP_LLVM_OBJ_BYTES")) if dedup_enabled else 0
dedup_main_text_bytes = as_int(env("M_DEDUP_MAIN_TEXT_BYTES")) if dedup_enabled else 0
dedup_llvm_text_bytes = as_int(env("M_DEDUP_LLVM_TEXT_BYTES")) if dedup_enabled else 0
dedup_compiled = as_int(env("M_DEDUP_COMPILED")) if dedup_enabled else 0
dedup_total = as_int(env("M_DEDUP_TOTAL")) if dedup_enabled else 0
dedup_skipped = as_int(env("M_DEDUP_SKIPPED")) if dedup_enabled else 0
module_compiled = sum(item["compiled"] for item in inputs)
module_total = sum(item["total"] for item in inputs)
module_skipped = sum(item["skipped"] for item in inputs)
module_object_bytes = sum(item["objectBytes"] for item in inputs)
module_text_bytes = sum(item["textBytes"] or 0 for item in inputs)
dedup_module_ok = 1 if (dedup_enabled and env("M_DEDUP_STATUS") == "ok") else 0
totals = {
    "inputRoots": len(trim_roots),
    "gameInputRoots": len(game_inputs),
    "extraInputRoots": len(extra_inputs),
    "trimmedDlls": len(inputs),
    "modulesOk": aot_ok,
    "modulesFailed": len(inputs) - aot_ok,
    "aotObjectCount": aot_ok + dedup_module_ok,
    "compiledMethods": module_compiled + dedup_compiled,
    "totalMethods": module_total + dedup_total,
    "skippedMethods": module_skipped + dedup_skipped,
    "moduleCompiledMethods": module_compiled,
    "moduleTotalMethods": module_total,
    "moduleSkippedMethods": module_skipped,
    "dedupCompiledMethods": dedup_compiled,
    "dedupTotalMethods": dedup_total,
    "dedupSkippedMethods": dedup_skipped,
    "dedupAddedMethods": as_int(env("M_DEDUP_ADDED_METHODS")) if dedup_enabled else 0,
    "gameInputBytes": sum(item["rawBytes"] or 0 for item in inputs
                          if item["rawSource"] == "game-input"),
    "extraInputBytes": sum(item["rawBytes"] or 0 for item in extra_inputs),
    "rawBytesAllInputs": sum(item["rawBytes"] or 0 for item in inputs),
    "trimmedBytes": sum(item["trimmedBytes"] for item in inputs),
    "romfsDllBytes": sum(item["trimmedBytes"] for item in inputs),
    "objectBytes": module_object_bytes + dedup_obj_bytes,
    "moduleObjectBytes": module_object_bytes,
    "dedupObjectBytes": dedup_obj_bytes,
    "dedupLlvmObjectBytes": dedup_llvm_obj_bytes,
    "textBytes": module_text_bytes + dedup_text_bytes,
    "moduleTextBytes": module_text_bytes,
    "dedupTextBytes": dedup_text_bytes,
    "dedupMainTextBytes": dedup_main_text_bytes,
    "dedupLlvmTextBytes": dedup_llvm_text_bytes,
    "extraCompiledMethods": sum(item["compiled"] for item in extra_inputs),
    "extraTotalMethods": sum(item["total"] for item in extra_inputs),
    "extraSkippedMethods": sum(item["skipped"] for item in extra_inputs),
    "extraObjectBytes": sum(item["objectBytes"] for item in extra_inputs),
    "extraTextBytes": sum(item["textBytes"] or 0 for item in extra_inputs),
    "illinkMillis": as_int(env("M_ILLINK_MS")),
    "aotMillis": as_int(env("M_AOT_MS")),
    "dedupAotMillis": as_int(env("M_DEDUP_AOT_MS")) if dedup_enabled else 0,
    "stageMillis": as_int(env("M_STAGE_MS")),
}

# CALL26 link-budget estimate (same constants as the bash estimate/log above;
# stage_link.sh reports the measured ELF layout in link-manifest.json call26).
CALL26_WINDOW_BYTES = 128 * 1024 * 1024
NATIVE_ELF_TEXT_BYTES_ASSUMED = 10600000
_est_elf_text = totals["textBytes"] + NATIVE_ELF_TEXT_BYTES_ASSUMED
_est_method_tables = (totals["compiledMethods"] * 9) // 2
_est_headroom = CALL26_WINDOW_BYTES - _est_elf_text - _est_method_tables
# The AOT method tables are co-located with each module's code in .text
# (renamed .text.mono_aot_tables), so the global 128 MiB window is no longer a
# link limit; the estimate stays as an informational size/headroom figure and
# stage_link.sh reports the measured per-module max displacement in call26.
if _est_headroom < 0:
    _budget_status = "colocated"
elif _est_headroom < 12 * 1024 * 1024:
    _budget_status = "tight"
else:
    _budget_status = "ok"
_largest_extras = sorted(
    (
        {
            "fileName": item["name"],
            "textBytes": item["textBytes"] or 0,
            "compiled": item["compiled"],
            "aotBackend": item.get("aotBackend") or "mono",
            **({"mainTextBytes": item["mainTextBytes"], "llvmTextBytes": item["llvmTextBytes"]}
               if item.get("mainTextBytes") is not None and item.get("llvmTextBytes") is not None else {}),
        }
        for item in inputs
        if item["source"] == "extra"
    ),
    key=lambda row: (-row["textBytes"], row["fileName"]),
)
budget = {
    "call26WindowBytes": CALL26_WINDOW_BYTES,
    "aotTextBytes": totals["textBytes"],
    "nativeElfTextBytesAssumed": NATIVE_ELF_TEXT_BYTES_ASSUMED,
    "estimatedElfTextBytes": _est_elf_text,
    "estimatedMethodTableBytes": _est_method_tables,
    "estimatedHeadroomBytes": _est_headroom,
    "estimatedHeadroomMiB": round(_est_headroom / 1048576.0, 2),
    "status": _budget_status,
    "extrasTextBytes": totals["extraTextBytes"],
    "largestExtraModules": _largest_extras[:15],
    "note": "Estimate only: estimatedElfTextBytes = AOT .text + native runtime/launcher .text (~10.6 MB measured on the mod/vanilla builds); estimatedMethodTableBytes = 4.5 B per compiled method (4 B branch word + wrapper/extra entries; measured 4.31-4.43 B). These values are informational: each module's method table is co-located with its code in .text (.data.rel.ro renamed .text.mono_aot_tables), so the 128 MiB CALL26 window no longer limits total .text; stage_link.sh reports the measured per-module max displacement and veneer count in link-manifest.json call26 (docs/research/call26-mitigation.md).",
}

mvid_validation = {
    "checked": as_int(env("M_MVID_CHECKED")),
    "matched": as_int(env("M_MVID_MATCHED")),
    "missingMvid": as_int(env("M_MVID_MISSING")),
    "sha256Matched": as_int(env("M_SHA_MATCHED")),
    "romfsDlls": len(inputs),
    "coreLibFirst": env("M_CORELIB_FIRST") == "1",
}

llvm_meta = None
if env("M_LLVM_ENABLED") == "1":
    overlap = sorted(set(llvm_by_name) & set(fallback_by_name))
    if overlap:
        raise SystemExit("aot-llvm.tsv and aot-llvm-fallback.tsv both list module(s): %s" % ", ".join(overlap))
    input_names = [item["name"] for item in inputs]
    recorded = set(llvm_by_name) | set(fallback_by_name)
    missing_records = [name for name in input_names if name not in recorded]
    unknown_records = sorted(recorded - set(input_names))
    if missing_records or unknown_records:
        raise SystemExit("aot-llvm.tsv (%d sidecar record(s)) + aot-llvm-fallback.tsv (%d fallback record(s)) do not match the %d module(s): missing=%s unknown=%s" % (
            len(llvm_by_name), len(fallback_by_name), len(inputs), missing_records or "none", unknown_records or "none"))
    stamp = {}
    stamp_path = env("M_LLVM_STAMP")
    if stamp_path and os.path.isfile(stamp_path):
        try:
            with open(stamp_path, encoding="utf-8") as handle:
                stamp = json.load(handle)
        except (OSError, ValueError):
            stamp = {}
    llvm_dir = env("M_LLVM_DIR")
    llvm_main_text = as_int(env("M_LLVM_MAIN_TEXT_BYTES"))
    llvm_text = as_int(env("M_LLVM_TEXT_BYTES"))
    totals["llvmSidecars"] = as_int(env("M_LLVM_SIDECAR_COUNT"))
    totals["llvmObjectBytes"] = as_int(env("M_LLVM_OBJ_BYTES"))
    totals["llvmMainTextBytes"] = llvm_main_text
    totals["llvmTextBytes"] = llvm_text
    totals["llvmFallbackModules"] = len(fallback_order)
    llvm_meta = {
        "enabled": True,
        "backend": "llvm",
        "compiler": {
            "path": os.path.join(llvm_dir, "mono-aot-cross"),
            "version": opt(env("M_LLVM_COMPILER_VERSION")),
            "llvm": opt(env("M_LLVM_LINE")),
            "sha256": env("M_LLVM_COMPILER_SHA"),
            "cliOptions": ["--llvm"],
            "aotTokens": ["llvm-path=" + llvm_dir + "/", "llvm-outfile=<module>-llvm.o.pending", "temp-path=<aot>/tmp/llvm-<module>"],
        },
        "tools": {
            "dir": llvm_dir,
            "opt": {"version": opt(env("M_LLVM_OPT_VERSION")), "sha256": env("M_LLVM_OPT_SHA")},
            "llc": {"version": opt(env("M_LLVM_LLC_VERSION")), "sha256": env("M_LLVM_LLC_SHA")},
            "libc++": {"name": "libc++.so.1", "sha256": env("M_LLVM_LIBCXX_SHA")},
            "libc++abi": {"name": "libc++abi.so.1", "sha256": env("M_LLVM_LIBCXXABI_SHA")},
        },
        "source": {
            "description": "terrabuilder-nx prebuilt toolchain bundle toolchain/aot-compiler component (installed by scripts/fetch_llvm_aot.sh); clean-room from-source recipe in docs/research/mono-llvm-aot.md",
            "bundleUrl": "https://github.com/JohnUzoka/terrabuilder-nx/releases/download/toolchain-2026-11-01/terrabuilder-toolchain-2026-11-01.tar.xz",
            "bundleSha256": "952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87",
            "componentDigest": "5331a8bce8aa60b4c5a3b76bd8b45d28d9353045d666fa005f53a3ee252c5d5a",
            "stamp": stamp or None,
        },
        "sidecarSuffix": "-llvm.o",
        "sidecarCount": as_int(env("M_LLVM_SIDECAR_COUNT")),
        "sidecarBytes": as_int(env("M_LLVM_OBJ_BYTES")),
        "mainTextBytes": llvm_main_text,
        "llvmTextBytes": llvm_text,
        "textBytes": llvm_main_text + llvm_text,
        "fallbackCount": len(fallback_order),
        "fallbackModules": [
            {"fileName": fallback_name, "reason": fallback_by_name[fallback_name]}
            for fallback_name in fallback_order
        ],
        **({"dedup": {
            "enabled": True,
            "sidecar": dedup["module"].get("llvmObject"),
            "sidecarBytes": dedup_llvm_obj_bytes,
            "mainTextBytes": dedup_main_text_bytes,
            "llvmTextBytes": dedup_llvm_text_bytes,
            "textBytes": dedup_text_bytes,
        }} if dedup_enabled else {}),
        "mainObjectFields": "object/objectSha256/objectBytes are the normal main object (Mono-backend fallback code + tables); llvmObject*/llvmTextBytes describe the -llvm.o sidecar; inputs[].textBytes and totals.textBytes are main .text + sidecar .text.* totals (with --aot-dedup the aot-instances.dll dedup container and its -llvm.o sidecar are included; totals.llvmSidecars counts the extra sidecar and totals.dedup* report the pool). Modules listed in llvm.fallbackModules (file name starts with a digit, e.g. 0Harmony.dll) were compiled with the standard Mono AOT backend: aotBackend='mono', no llvmObject*/llvmTextBytes fields, llvmFallbackReason set; their main .text is included in llvm.mainTextBytes, no sidecar is emitted, and totals.llvmSidecars is lower than the module count accordingly",
        "runtimeRebuildRequired": False,
        "runtimeNote": "rel-3 libmonosgen-2.0.a already defines the LLVM runtime helpers (mono_aot_init_llvm_method, mono_llvm_*); stage_link.sh links both objects and src/native/Makefile adds the .mono_llvm_rodata ld-script block for *-llvm.o when sidecars are present",
    }

notes = [
    "Stardew/MonoGame/XmlSerializer ILLink descriptors still need to be added before trimming is safe at runtime (ILLink warnings list reflection paths such as NetRefTypes, DeepCloner, XmlSerializer, MonoGame ContentTypeReaderManager, Lidgren NetBuffer and Galaxy SWIG callbacks).",
    "MVID binding is validated between the AOT-compiled trimmed DLLs and the RomFS copies; parsing the object image_table against the DLL MVID is not implemented yet.",
    "AOT method tables (mono-aot-cross method_addresses branch words) are emitted in .data.rel.ro and renamed .text.mono_aot_tables with objcopy so libnx switch.ld places each module's table right after that module's code in .text; every R_AARCH64_CALL26 entry stays a direct branch to the module's own method code (max displacement ~12 MiB) regardless of total .text size, and the Mono runtime's assumption that method_addresses decodes directly to code holds (docs/research/call26-mitigation.md).",
    "direct-pinvoke turns every referenced P/Invoke into an undefined link-time symbol (2,988 unique symbols for the raw 15-DLL set: GalaxyCSharpGlue 1,117, libSkiaSharp 901, steam_api64 921, Win32/SDL/clipboard, LWJGL LZ4, Misc); stub or patch those libraries (or use the dl-shim) before linking.",
    "23 methods in Stardew Valley.dll (46,281/46,304 trimmed) are left uncompiled by mono-aot-cross without diagnostics; verify or accept them before runtime testing.",
    "Runtime blockers (Reflection.Emit/LocalMultiplayer, MonoGame FuncLoader, XmlSerializer dynamic mode, Newtonsoft Expression.Compile, DeepCloner, ...) are unchanged by this AOT stage.",
    "TODO: confirm the launcher registration macro and RomFS layout against src/native before hardware testing.",
]
if tramp_pools:
    tramp_note = "mono-aot-cross trampoline pools: " + ", ".join(
        "%s=%d (%s)" % (key, tramp_pools[key], tramp_sources[key])
        for key in tramp_pools
    ) + ". Pools are emitted into the corlib AOT image (System.Private.CoreLib) only; ntrampolines costs ~28 B .text and ~124 B object per trampoline (65536 vs mono's 4096: +1.72 MB .text, +7.62 MB objects)."
    notes.insert(0, tramp_note)
if _budget_status != "ok":
    notes.insert(0, "CALL26 budget estimate %s: AOT .text %d B + native runtime/launcher .text ~%d B + method tables ~%d B -> estimated headroom %d B (~%.1f MiB) of the 128 MiB window. Informational only: method tables are co-located with their modules in .text (.text.mono_aot_tables), so the global 128 MiB window does not limit linking; stage_link.sh reports the measured max displacement/veneer count in link-manifest.json call26. See docs/research/call26-mitigation.md." % (
        _budget_status, totals["textBytes"], NATIVE_ELF_TEXT_BYTES_ASSUMED, _est_method_tables, _est_headroom, _est_headroom / 1048576.0))
if llvm_meta is not None:
    notes.insert(0, "LLVM AOT enabled (--llvm / AOT_LLVM=1): %d module(s) compiled with %s (%s; %s); each LLVM-compiled module emits the normal object plus a <module>-llvm.o sidecar (%d sidecars, %d B). AOT .text total %d B = main %d B + LLVM %d B. Per-module textBytes is main .text + sidecar .text.* total; objectBytes is the main object only (llvmObjectBytes/llvmTextBytes describe the sidecar). Link with stage_link.sh (links both objects and adds the .mono_llvm_rodata ld-script block for *-llvm.o; no target runtime rebuild needed). The standard non-LLVM path is unchanged when --llvm is not passed." % (
        len(inputs), llvm_meta["compiler"]["path"], llvm_meta["compiler"]["version"] or "?", llvm_meta["compiler"]["llvm"] or "LLVM: yes",
        llvm_meta["sidecarCount"], llvm_meta["sidecarBytes"], llvm_meta["textBytes"], llvm_meta["mainTextBytes"], llvm_meta["llvmTextBytes"]))
    if fallback_order:
        notes.insert(0, "LLVM AOT fallback: %d module(s) compiled with the standard Mono AOT backend instead of LLVM (no -llvm.o sidecar; aotBackend='mono' in inputs/modules): %s. LLVM static-link method symbols are '<assembly>_<type>_<method>' and GNU as rejects symbols that start with a digit (e.g. 0Harmony.dll -> 'bl 0Harmony_Type_Method'), so modules whose file name starts with a digit fall back automatically; an LLVM compile failing with the same GNU-as digit-symbol error is retried with the standard backend. These modules still take part in the LLVM dedup pool pass (dedup-ed methods are emitted into aot-instances with aot_instances_* symbol names). stage_link.sh validates the mixed main-object/sidecar set against llvm.fallbackModules." % (
            len(fallback_order), ", ".join("%s (%s)" % (name, fallback_by_name[name]) for name in fallback_order)))
if extra_dirs:
    notes.insert(0, "Extra AOT roots from --extra-assemblies-dir/AOT_EXTRA_DIRS (%d): %s. Staged from %s; recorded with source \"extra\" (game roots win on duplicate file names). Module order: CoreLib first, non-extra modules sorted C-locale, extra modules sorted C-locale." % (
        len(extra_selected), ", ".join(extra_selected) if extra_selected else "(none selected)",
        ", ".join(extra_dirs)))
    notes.append("CALL26 layout: each module's method table is renamed .text.mono_aot_tables and placed next to that module's code in .text (max entry displacement ~12 MiB), so total .text is no longer limited by the 128 MiB CALL26 window; remaining practical limits are NRO/RAM size and the +/-4 GiB ADRP range. Check link-manifest.json call26 (maxDisplacementBytes, veneerTargets, status) after linking.")
if env("M_ILLINK_EXTRA_ARGS"):
    notes.append("ILLink ran with extra args '%s': --keep-metadata parametername preserves constructor parameter names in the trimmed metadata (Newtonsoft.Json matches constructor parameters to JSON members by name; without it trimmed SMAPI SConfig/ModDataModel deserialization fails at startup; metadata-only, no IL change); --disable-opt ipconstprop (extras runs) works around the mono-nx SDK Debug ILLink 9.0.0 Debug.Fail(\"Invalid IL or a bug in the scanner\") in MethodBodyScanner.Scan's ret stack check on valid IL (SMAPI / SMAPI.Toolkit / System.Net.Http.Formatting) after ipconstprop rewrites; link semantics are unchanged (less constant propagation)." % env("M_ILLINK_EXTRA_ARGS"))
if env("M_FLAG_NODEBUG") == "1":
    notes.append("AOT nodebug is enabled (default AOT_FLAGS): mono-aot-cross omits the per-method debug/sequence-point blob from .rodata and the assembler .debug_* sections from objects; .text is unchanged, exception clauses/unwind info/method names stay, stack traces show method names without source file/line numbers. Measured -40..-52% AOT .rodata; see docs/research/aot-size-budget.md.")
if dedup_enabled:
    notes.append("Mono AOT dedup (--aot-dedup) is enabled%s: pass 1 compiles every trimmed DLL with dedup-skip; pass 2 runs one mono-aot-cross over all trimmed DLLs plus the generated empty %s (dedup-include=%s) and emits the shared value-type generic instances once into %s (%s, MONO_AOT_FILE_FLAG_EAGER_LOAD). %s is not staged to RomFS: the runtime creates a fake assembly/image for the registered EAGER_LOAD container module and resolves deduplicated methods from it. Per-module compiled counts are pass-1 (dedup-skip) counts; totals include the dedup module (see 'dedup' and dedup* totals).%s" % (
        " with the LLVM AOT backend (--llvm + --aot-dedup; the pooled pass emits obj/aot-instances.dll.o plus its LLVM sidecar obj/aot-instances.dll-llvm.o)" if env("M_LLVM_ENABLED") == "1" else "",
        dedup["containerAssembly"], dedup["containerAssembly"], dedup["module"]["object"],
        dedup["module"]["primarySymbol"] or "mono_aot_module_aot_instances_info", dedup["containerAssembly"],
        " Dedup pool %s text %d B = main %d B + LLVM sidecar %d B; totals.textBytes includes it." % (
            dedup["module"].get("llvmObject") or "", as_int(env("M_DEDUP_TEXT_BYTES")),
            dedup_main_text_bytes, dedup_llvm_text_bytes) if env("M_LLVM_ENABLED") == "1" else ""))
if env("M_EXTRA_LIBRARY_TRIM") == "1":
    notes.append("Extra library trim (--extra-library-trim): extra root assemblies (-a): %s; reference libraries (staged in inputs/, resolved via -d inputs, not -a roots): %s. ILLink root descriptor mod-extras-roots.xml roots StardewModdingAPI.Hosting.EmbeddedEntry.Run, roots ModContentManager.LoadRawImageData, keeps (preserve=all) the reflection-only Harmony plan bridge types StardewModdingAPI.Hosting.HarmonyPlanRegistry, HarmonyPatchPlanEntry, HarmonyPatchKind, HarmonyPatchStatus and HarmonyRuntimePatchResult that 0Harmony/Newtonsoft reach via reflection, and keeps (preserve=all) the SMAPI.Toolkit mod-metadata model types StardewModdingAPI.Toolkit.Framework.ModData.MetadataModel, ModDataModel, ModWarning and ModDataField that Newtonsoft.Json constructs by constructor parameter while loading smapi-internal/metadata.json; body substitutions mod-extras-substitutions.xml stub Newtonsoft.Json's DataSet/DataTable, Xml.Linq and dynamic (Microsoft.CSharp) converters so System.Data.Common, System.Private.Xml.Linq, Microsoft.CSharp, System.Net.Quic and most of System.ComponentModel.TypeConverter/System.Net.Http are not reachable and are dropped from the trimmed/AOT output. Surviving library assemblies are still trimmed by reachability, AOT-compiled and staged to RomFS; optional deps that nothing references (e.g. 0Harmony when no mod uses Harmony, Mono.Cecil, Markdig, Pathoschild.Http.Client, System.Net.Http.Formatting, Newtonsoft.Json.Bson) are omitted." % (
        ", ".join(extra_roots_list) if extra_roots_list else "(none)",
        ", ".join(extra_library_list) if extra_library_list else "(none)"))

bcl_patch = {
    "status": env("M_BCL_PATCH_STATUS") or "skipped",
    "cli": opt(env("M_BCL_PATCH_CLI")),
    "cliSha256": opt(env("M_BCL_PATCH_CLI_SHA")),
    "originalSha256": opt(env("M_BCL_PATCH_ORIGINAL_SHA")),
    "patchedSha256": opt(env("M_BCL_PATCH_PATCHED_SHA")),
    "reason": env("M_BCL_PATCH_REASON") or None,
}
if bcl_patch["status"] == "skipped":
    notes.append("BCL patch skipped: %s." % (bcl_patch["reason"] or "unknown"))
elif bcl_patch["status"] in ("applied", "already-patched"):
    notes.append("BCL patch %s on the SDK System.Private.Xml.dll (%s -> %s); see docs/research/xml-save-crash.md." % (
        bcl_patch["status"], bcl_patch["originalSha256"] or "?", bcl_patch["patchedSha256"] or "?"))

bcl_process_patch = {
    "status": env("M_BCL_PROCESS_PATCH_STATUS") or "skipped",
    "target": "System.Diagnostics.Process.dll",
    "originalSha256": opt(env("M_BCL_PROCESS_PATCH_ORIGINAL_SHA")),
    "patchedSha256": opt(env("M_BCL_PROCESS_PATCH_PATCHED_SHA")),
    "reason": env("M_BCL_PROCESS_PATCH_REASON") or None,
}
if bcl_process_patch["status"] == "skipped":
    notes.append("BCL process patch skipped: %s." % (bcl_process_patch["reason"] or "unknown"))
elif bcl_process_patch["status"] in ("applied", "already-patched"):
    notes.append("BCL process patch %s on the SDK System.Diagnostics.Process.dll (%s -> %s): Process.GetCurrentProcess returns a cached instance, WorkingSet64/PrivateMemorySize64 return GC.GetTotalMemory(false), Handle/ProcessorAffinity return zero, PriorityClass returns Normal, Start/Kill/priority/affinity/ProcessStartInfo are harmless no-ops instead of PlatformNotSupportedException." % (
        bcl_process_patch["status"], bcl_process_patch["originalSha256"] or "?", bcl_process_patch["patchedSha256"] or "?"))
bcl_patch["process"] = bcl_process_patch

bcl_metadata_patch = {
    "status": env("M_BCL_METADATA_PATCH_STATUS") or "skipped",
    "target": "System.Reflection.Metadata.dll",
    "originalSha256": opt(env("M_BCL_METADATA_PATCH_ORIGINAL_SHA")),
    "patchedSha256": opt(env("M_BCL_METADATA_PATCH_PATCHED_SHA")),
    "reason": env("M_BCL_METADATA_PATCH_REASON") or None,
}
if bcl_metadata_patch["status"] == "skipped":
    notes.append("BCL metadata patch skipped: %s." % (bcl_metadata_patch["reason"] or "unknown"))
elif bcl_metadata_patch["status"] in ("applied", "already-patched"):
    notes.append("BCL metadata patch %s on the SDK System.Reflection.Metadata.dll (%s -> %s): StreamMemoryBlockProvider.GetMemoryBlockImpl no longer uses MemoryMappedFile, so PEReader embedded portable PDB reading works on Horizon." % (
        bcl_metadata_patch["status"], bcl_metadata_patch["originalSha256"] or "?", bcl_metadata_patch["patchedSha256"] or "?"))
bcl_patch["metadata"] = bcl_metadata_patch

manifest = {
    "schema": env("M_SCHEMA"),
    "status": env("M_STATUS"),
    "generatedAt": env("M_GENERATED_AT"),
    "sdk": env("M_SDK"),
    "tfm": env("M_SDK_TFM"),
    "gameAssemblies": env("M_SOURCE_DIR"),
    "inputMode": env("M_INPUT_MODE"),
    "inputsDir": "inputs",
    "aotFlags": env("M_AOT_FLAGS"),
    "aotFlagsRaw": env("M_AOT_FLAGS_RAW"),
    "flags": flags,
    "dedup": dedup,
    "trampolines": trampolines,
    "toolPrefix": env("M_TOOL_PREFIX"),
    "tools": tools,
    "paths": paths,
    "inputFilter": input_filter,
    "illink": illink,
    "bclPatch": bcl_patch,
    "trimRoots": trim_roots,
    "inputs": inputs,
    "modules": modules,
    "totals": totals,
    "budget": budget,
    "mvidValidation": mvid_validation,
    "symbols": read_lines(env("M_SYMBOLS_TXT")),
    "header": "mono_aot_modules.h",
    "romfs": "romfs",
    "icuData": opt(env("M_ICU_DATA")),
    "notes": notes,
}
if llvm_meta is not None:
    manifest["llvm"] = llvm_meta

out_path = sys.argv[1]
with open(out_path, "w", encoding="utf-8", newline="\n") as handle:
    json.dump(manifest, handle, indent=2)
    handle.write("\n")
PY
mv "$AOT_DIR/aot-manifest.json.tmp" "$AOT_DIR/aot-manifest.json"

# --- CALL26 budget (estimated from AOT .text; stage_link.sh reports measured) --
# The AOT method tables hold one R_AARCH64_CALL26 branch word per method and
# must stay within +/-128 MiB of .text (docs/research/mods-link-budget.md).
# Estimate the linked ELF .text as AOT .text + the native runtime/launcher
# .text (~10.6 MB measured) and the method-table bytes as 4.5 B per compiled
# method (4 B word + wrapper/extra entries). stage_link.sh measures the real
# ELF .text / .mono_aot_method_tables layout after linking.
CALL26_WINDOW_BYTES=134217728
BUDGET_NATIVE_ELF_TEXT_BYTES=10600000
BUDGET_TABLE_NUMERATOR=9
BUDGET_TABLE_DENOMINATOR=2
_est_elf_text_bytes=$(( TOTAL_TEXT_BYTES + BUDGET_NATIVE_ELF_TEXT_BYTES ))
_est_method_table_bytes=$(( (TOTAL_COMPILED * BUDGET_TABLE_NUMERATOR) / BUDGET_TABLE_DENOMINATOR ))
_est_call26_headroom_bytes=$(( CALL26_WINDOW_BYTES - _est_elf_text_bytes - _est_method_table_bytes ))
if (( _est_call26_headroom_bytes < 0 )); then
    _budget_status="colocated"
    log "CALL26 budget: AOT .text ${TOTAL_TEXT_BYTES} B; estimated ELF .text ${_est_elf_text_bytes} B + method tables ~${_est_method_table_bytes} B exceeds the old 128 MiB CALL26 window by ~$(( -_est_call26_headroom_bytes )) B. Informational: method tables are co-located with their modules in .text (.text.mono_aot_tables), every entry stays a direct branch within its module's ~12 MiB code span, so the link is not limited by 128 MiB (stage_link.sh reports the measured max displacement in link-manifest.json call26; docs/research/call26-mitigation.md)."
elif (( _est_call26_headroom_bytes < 12 * 1024 * 1024 )); then
    _budget_status="tight"
    log "CALL26 budget tight (informational): AOT .text ${TOTAL_TEXT_BYTES} B; estimated headroom ~${_est_call26_headroom_bytes} B (~$(( _est_call26_headroom_bytes / 1048576 )) MiB) of the old 128 MiB window. Method tables are co-located in .text (max entry displacement ~12 MiB), so linking is unaffected (docs/research/call26-mitigation.md)."
else
    _budget_status="ok"
fi
log "CALL26 budget (estimated): AOT .text ${TOTAL_TEXT_BYTES} B, estimated ELF .text ${_est_elf_text_bytes} B + method tables ~${_est_method_table_bytes} B, estimated headroom ${_est_call26_headroom_bytes} B (~$(( _est_call26_headroom_bytes / 1048576 )) MiB) of ${CALL26_WINDOW_BYTES} B, status ${_budget_status}"

log "AOT stage complete: $AOT_DIR"
if (( LLVM_AOT )); then
    _llvm_fallback_log=""
    if (( LLVM_FALLBACK_COUNT > 0 )); then
        _llvm_fallback_names=""
        for _fb_name in "${ORDERED_MODULES[@]}"; do
            if [[ -n "${LLVM_FALLBACK_REASON[$_fb_name]:-}" ]]; then
                _llvm_fallback_names="${_llvm_fallback_names:+$_llvm_fallback_names, }$_fb_name"
            fi
        done
        _llvm_fallback_log="; LLVM fallback (standard Mono AOT backend, no -llvm.o sidecar): ${LLVM_FALLBACK_COUNT} module(s) [${_llvm_fallback_names}]"
    fi
    log "objects: $(find "$AOT_OBJ_DIR" -maxdepth 1 -type f -name '*.o' | wc -l | tr -d ' ') ($(( LLVM_SIDECAR_COUNT + LLVM_FALLBACK_COUNT )) main + ${LLVM_SIDECAR_COUNT} LLVM sidecars; ${LLVM_FALLBACK_COUNT} main object(s) from standard-backend fallback modules have no sidecar), header: $AOT_DIR/mono_aot_modules.h"
    if (( AOT_DEDUP_ENABLED )); then
        log "dedup: $DEDUP_CONTAINER_NAME -> $DEDUP_OBJ_REL + $DEDUP_LLVM_OBJ_REL (added $DEDUP_ADDED_METHODS methods, compiled $DEDUP_COMPILED/$DEDUP_TOTAL, skipped $DEDUP_SKIPPED, objects main $DEDUP_OBJ_BYTES B + llvm $DEDUP_LLVM_OBJ_BYTES B, .text $DEDUP_TEXT_BYTES B, symbol $DEDUP_PRIMARY_SYMBOL)"
    fi
    log "compiled: ${TOTAL_COMPILED}/${TOTAL_METHODS} methods (skipped ${TOTAL_SKIPPED}$( (( AOT_DEDUP_ENABLED )) && printf ', incl. dedup pool' || true )), objects: main ${TOTAL_OBJ_BYTES} B + llvm sidecars ${TOTAL_LLVM_OBJ_BYTES} B, .text: main ${TOTAL_MAIN_TEXT_BYTES} B + llvm ${TOTAL_LLVM_TEXT_BYTES} B = ${TOTAL_TEXT_BYTES} B, AOT time: ${TOTAL_AOT_MS} ms, ILLink: ${ILLINK_MS} ms"
    log "LLVM AOT: $LLVM_SIDECAR_COUNT module(s) via $LLVM_AOT_DIR/mono-aot-cross (${LLVM_AOT_LLVM_LINE:-LLVM: yes}, ${LLVM_AOT_LLC_VERSION:-?})$( (( AOT_DEDUP_ENABLED )) && printf ' [includes dedup container]' || true )${_llvm_fallback_log}"
else
    log "objects: $(find "$AOT_OBJ_DIR" -maxdepth 1 -type f -name '*.o' | wc -l | tr -d ' '), header: $AOT_DIR/mono_aot_modules.h"
    if (( AOT_DEDUP_ENABLED )); then
        log "dedup: $DEDUP_CONTAINER_NAME -> $DEDUP_OBJ_REL (added $DEDUP_ADDED_METHODS methods, compiled $DEDUP_COMPILED/$DEDUP_TOTAL, skipped $DEDUP_SKIPPED, object $DEDUP_OBJ_BYTES B, .text $DEDUP_TEXT_BYTES B, symbol $DEDUP_PRIMARY_SYMBOL)"
    fi
    log "compiled: ${TOTAL_COMPILED}/${TOTAL_METHODS} methods (skipped ${TOTAL_SKIPPED}$( (( AOT_DEDUP_ENABLED )) && printf ', incl. dedup pool' || true )), objects: ${TOTAL_OBJ_BYTES} B, .text: ${TOTAL_TEXT_BYTES} B, AOT time: ${TOTAL_AOT_MS} ms, ILLink: ${ILLINK_MS} ms"
fi
log "manifest: $AOT_DIR/aot-manifest.json"
