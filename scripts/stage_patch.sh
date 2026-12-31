#!/usr/bin/env bash
# stage_patch.sh - patch the prepared game/managed set for the Switch pipeline.
#
# STATUS: implemented (v2). The patch stage runs three offline .NET CLIs over
# the prepared game:
#
#   1. StardewMAPI.Nx.GamePatcher.Cli (offline game IL patcher, 13 default passes):
#        apply --game-dir <prepare>/game/managed \
#              --output-dir <patch>/gamepatcher-output \
#              --json <patch>/game-patch-report.json
#      Patches Stardew Valley.dll (11 passes, incl. npc-update-lod v2: non-current-
#      location NPCs/monsters incl. walkers update every Nth game tick with scaled
#      elapsed time and temporarily scaled Character.speed; kill switches
#      STARDEWMAPI_NPC_LOD=0, STARDEWMAPI_NPC_LOD_MOVING=0; readable from
#      /switch/StardewMAPI-nx/managed.env) and, when present, the companion
#      assemblies Newtonsoft.Json.dll (absent companion = skipped pass, not an
#      error) and xTile.dll (xtile-draw-cache: per-tile TileSheet->Texture2D
#      lookup cache in XnaDisplayDevice.DrawTile).
#      The patched assemblies are overlaid onto a copy of the prepared managed
#      set at <patch>/game/managed.
#
#   2. Optional MonoGame.Framework.dll swap: when --monogame-dll PATH or
#      STARDEWMAPI_NX_MONOGAME_DLL is set, that Switch (mgruntime 3.8.6.1
#      Native) MonoGame.Framework.dll replaces the desktop one in
#      <patch>/game/managed. When unset the game's MonoGame is kept and a
#      warning is logged (recorded as "monogame": {"mode": "skipped"}).
#
#   2b. Optional ContentReaders.dll (baked XNB content reader activation):
#      when --content-readers PATH or STARDEWMAPI_NX_CONTENT_READERS is set,
#      that ContentReaders.dll (built by stardewmapi-nx-content-readers) is
#      on GamePatcher's apply command line, which enables the
#      register-baked-content-readers pass (Game1::.ctor calls
#      ContentReaderRegistration.Register()), and the DLL is copied into
#      <patch>/game/managed/ContentReaders.dll so the AOT stage compiles it.
#
#   2c. Optional NSP content root (--content-root [ROOT]): enables the
#      GamePatcher nsp-content-root pass (--content-root ROOT; default
#      romfs:/Content). GameRunner..ctor uses ROOT when the launcher sets
#      STARDEWMAPI_NX_CONTENT_ROOT (NSP with Content in the Program NCA
#      RomFS) and keeps "Content" otherwise (NRO/SD layout), and
#      LocalizedContentManager.GetContentRoot() returns "/switch/StardewMAPI-nx/Content".
#      Off by default; recorded as contentRoot in patch.json.
#
#   2d. Optional zlib-compressed main save (--zlib-saves): enables the
#      GamePatcher compress-saves-zlib pass (--zlib-saves). SaveGame.
#      getSaveEnumerator() writes the main save file zlib-compressed with
#      the game's own Ionic.Zlib.ZlibStream.CompressBuffer (first byte 0x78,
#      ~30x smaller, official Switch save format); SaveGameInfo stays plain
#      XML and SaveGame.TryReadSaveFile auto-detects zlib on load. Off by
#      default until a hardware save+reload round-trip passes; recorded as
#      zlibSaves in patch.json.
#
#   2d-bis. Optional generated typed-JSON main save (--json-saves): enables
#      the GamePatcher json-saves pass (--json-saves; mutually exclusive with
#      --zlib-saves). SaveGame.getSaveEnumerator() writes the main save file
#      with SaveJsonCodec.Write (SJ01 magic + zlib-compressed typed JSON) and
#      SaveGame.TryReadSaveFile reads it with SaveJsonCodec.Deserialize (which
#      still falls back to the vanilla XML reader for plain-XML and zlib-XML
#      saves); SaveGameInfo stays plain XML. Needs SaveSerialization.dll,
#      which is copied into <patch>/game/managed/SaveSerialization.dll so the
#      AOT stage compiles it. Pass --save-serialization PATH (or set
#      STARDEWMAPI_NX_SAVE_SERIALIZATION) to use a prebuilt DLL, or omit it to
#      auto-generate one with the host-built stardewmapi-nx-save-json CLI
#      (found via STARDEWMAPI_NX_SAVE_JSON_CLI or src/StardewMAPI.Nx.SaveSerialization/Cli/bin)
#      from <prepare>/game/managed/Stardew Valley.dll + every mod DLL under
#      <prepare>/mods into <build>/save-serialization/SaveSerialization.dll.
#      Off by default until a hardware save+reload round-trip passes;
#      recorded as jsonSaves in patch.json.
#
#   2e. Optional diagnostic save/load phase timing (--save-timing): enables the
#      GamePatcher save-timing pass, which injects
#      StardewMAPI.Nx.Diagnostics.SaveTiming.Mark(string) calls that print
#      'save-timing: <label> t=<ms>ms' to stdout (launcher.log) at the
#      save/load phase boundaries. Diagnostic builds only; recorded as
#      saveTiming in patch.json.
#
#   2f. Optional diagnostic per-frame CPU profiling (--fps-profile): enables the
#      GamePatcher fps-profile pass, which injects
#      StardewMAPI.Nx.Diagnostics.FpsProfile.Begin/End(int) slot timers (17
#      game-loop methods incl. GameRunner.Update/Draw + 5 wrapped hot call
#      sites: xTile Layer.Draw, Object.draw, TerrainFeature.draw,
#      Object.updateWhenCurrentLocation, TerrainFeature.tickUpdate) and a Frame()
#      call that print two lines per second to stdout (launcher.log):
#      'fps-profile: frames=.. avg=..us gap=..us update=..us draw=..us ...
#      tile=..us obj.draw=..us tf.draw=..us obj.upd=..us tf.upd=..us
#      runner.upd=..us runner.draw=..us gc=g0/g1/g2 allocDelta=..kB updCalls=..'
#      (avg and gap are per-frame means; slot values are window totals) and
#      'fps-profile-max: frame=..us gap=..us update=..us ... runner.draw=..us
#      gcDelta=g0/g1/g2' (worst frame / worst single gap / worst single call per
#      slot + GC collections of the window). gap = time from the end of
#      Game1.Draw to the next Game1.Update entry; updCalls > frames exposes
#      fixed-timestep catch-up (2 Updates for 1 Draw). Diagnostic builds only;
#      recorded as fpsProfile in patch.json.
#
#   2g. Optional system on-screen keyboard (--switch-osk): enables the
#      GamePatcher switch-osk pass, which adds
#      StardewMAPI.Nx.Diagnostics.OskBridge (P/Invoke
#      mgruntime::stmapi_show_keyboard -> libnx swkbdShow in the launcher's
#      src/native/switch_osk.c) and hooks Game1.showTextEntry(TextBox) so text
#      input fields open the Nintendo Switch system keyboard instead of the
#      game's in-game TextEntryMenu; OK writes the text back and submits it,
#      Cancel keeps the old text, and an unavailable native keyboard falls back
#      to the in-game keyboard unchanged. Switch builds only (the launcher must
#      link switch_osk.c); recorded as switchOsk in patch.json.
#
#   3. StardewMAPI.Nx.Patcher.Cli (mod Harmony patcher, only when mod DLLs are
#      staged under <prepare>/mods):
#        apply --mod <mod.dll...> --target-dir <patch>/game/managed \
#              --output-dir <patch>/patcher-output \
#              --report <patch>/patch-application-report.json \
#              [--transpilers --transpiler-host <TranspilerHost.dll> --probe-dir <smapi-dir>]
#      With no mod DLLs the mod patcher is not invoked (mode
#      passthrough-no-mods) and the game-patched managed set is used as-is.
#      [HarmonyTranspiler] patches run offline in StardewMAPI.Nx.TranspilerHost
#      (real Lib.Harmony 2.3.3 on .NET 8) by default when that worker DLL and
#      the .NET 8 runtime are available; --no-transpilers disables it.
#      Any <prepare>/overlay/managed files are merged last.
#
#   4. stardewmapi-nx-native-stubs (P/Invoke scanner + C stub generator):
#        generate --game-dir <patch>/game/managed \
#                 --output-dir <patch>/native-stubs [--policy <file>]
#      Writes pinvoke_stubs.c, pinvoke_stubs.h and pinvoke-report.json so the
#      link stage can compile <patch>/native-stubs/pinvoke_stubs.c. When the
#      MonoGame.Framework.dll swap is active, the script writes
#      <patch>/native-stubs-policy.json (default realLibraries + "mgruntime")
#      and passes it as --policy so the 172 mgruntime P/Invokes are left for
#      the real linked libmgruntime.a instead of being stubbed with zero
#      stubs; --nativestubs-policy / STARDEWMAPI_NX_NATIVESTUBS_POLICY
#      overrides the policy file.
#
# Outputs under <patch>:
#   game/managed/*.dll                 complete patched managed set
#   game/managed/ContentReaders.dll    baked XNB content reader activation
#                                      (only when --content-readers is set)
#   gamepatcher-output/                raw GamePatcher outputs (patched targets)
#   game-patch-report.json             GamePatcher JSON report (when written)
#   gamepatcher.log                    GamePatcher stdout/stderr (when run)
#   patcher-output/                    raw mod patcher outputs (when mods exist)
#   patch-application-report.json      mod patcher JSON report (when it ran)
#   patcher.log                        mod patcher stdout/stderr (when it ran)
#   native-stubs/pinvoke_stubs.c|.h    generated P/Invoke stubs
#   native-stubs/pinvoke-report.json   stub generation report
#   native-stubs-policy.json           generated stub policy (MonoGame swap only)
#   native-stubs.log                   native stubs stdout/stderr
#   patch.json                         stage summary consumed by later stages/docs
#
# Exit status:
#   0  patch stage completed (or --dry-run)
#   1  runtime/user error or a CLI failed
#   3  a required CLI DLL (Patcher, GamePatcher, NativeStubs) is not available

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_patch"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

usage() {
    cat <<'EOF'
Usage: scripts/stage_patch.sh --workdir PATH [options]

Options:
  --workdir PATH        Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                        ~/.cache/stardewmapi-nx)
  --prepare-dir PATH    Prepare stage (default: <workdir>/build/prepare)
  --output-dir PATH     Patch stage output (default: <workdir>/build/patch)
  --patcher-dll PATH    Built StardewMAPI.Nx.Patcher.Cli.dll (mod Harmony
                        patcher; default: $STARDEWMAPI_NX_PATCHER_DLL, then
                        src/StardewMAPI.Nx.Patcher/Cli/bin/Release/*/...)
  --gamepatcher-dll PATH
                        Built StardewMAPI.Nx.GamePatcher.Cli.dll (offline game
                        IL patcher; default: $STARDEWMAPI_NX_GAMEPATCHER_DLL,
                        then src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/*/...)
  --nativestubs-dll PATH
                        Built stardewmapi-nx-native-stubs.dll (NativeStubs CLI;
                        default: $STARDEWMAPI_NX_NATIVESTUBS_DLL, then
                        src/StardewMAPI.Nx.NativeStubs/Cli/bin/Release/*/...)
  --monogame-dll PATH   Optional mgruntime-built MonoGame.Framework.dll (3.8.6.1
                        Native) to swap into the patched managed set (default:
                        $STARDEWMAPI_NX_MONOGAME_DLL; when unset the game's
                        MonoGame.Framework.dll is kept with a warning)
  --content-readers PATH
                        Optional ContentReaders.dll built by
                        stardewmapi-nx-content-readers; passed to GamePatcher
                        (--content-readers, enables the
                        register-baked-content-readers pass) and copied into
                        <patch>/game/managed (default:
                        $STARDEWMAPI_NX_CONTENT_READERS)
  --content-root [ROOT]
                        Enable the GamePatcher nsp-content-root pass for NSP
                        builds (default ROOT: romfs:/Content when the value is
                        omitted). Patches GameRunner..ctor to use ROOT when the
                        launcher sets STARDEWMAPI_NX_CONTENT_ROOT and "Content"
                        otherwise (NRO/SD layout), and GetContentRoot() to
                        return /switch/StardewMAPI-nx/Content. Off when the flag is omitted;
                        recorded as contentRoot in patch.json.
  --zlib-saves          Enable the GamePatcher compress-saves-zlib pass:
                        StardewValley.SaveGame.getSaveEnumerator() writes the
                        main save file zlib-compressed with the game's own
                        Ionic.Zlib.ZlibStream.CompressBuffer (first byte 0x78,
                        ~30x smaller, official Switch save format) while
                        SaveGameInfo stays plain XML and SaveGame.
                        TryReadSaveFile auto-detects zlib on load. Off when the
                        flag is omitted until a hardware save+reload round-trip
                        passes; recorded as zlibSaves in patch.json.
  --json-saves          Enable the GamePatcher json-saves pass: the main save
                        file is written/read with the generated typed JSON
                        serializer (SJ01 magic + zlib container;
                        SaveJsonCodec.Write/Deserialize in SaveSerialization.dll,
                        legacy plain-XML and zlib-XML saves still load;
                        SaveGameInfo stays plain XML). Mutually exclusive with
                        --zlib-saves. When --save-serialization is omitted the
                        generator CLI stardewmapi-nx-save-json is run on
                        <prepare>/game/managed/Stardew Valley.dll + the mods
                        under <prepare>/mods into <build>/save-serialization/
                        SaveSerialization.dll. Off by default until a hardware
                        save+reload round-trip passes; recorded as jsonSaves
                        in patch.json.
  --save-serialization PATH
                        Use this prebuilt SaveSerialization.dll (generated typed
                        -JSON save serializer from stardewmapi-nx-save-json);
                        copied into <patch>/game/managed/SaveSerialization.dll
                        for the AOT stage (default:
                        $STARDEWMAPI_NX_SAVE_SERIALIZATION; when unset with
                        --json-saves the DLL is generated automatically)
  --save-timing         Enable the diagnostic GamePatcher save-timing pass:
                        adds StardewMAPI.Nx.Diagnostics.SaveTiming.Mark(string)
                        calls that print 'save-timing: <label> t=<ms>ms' to
                        stdout (launcher.log) at the save/load phase
                        boundaries (main XML serialize, file write,
                        SaveGameInfo, file read, XML deserialize, load phases).
                        Diagnostic builds only; off by default; recorded as
                        saveTiming in patch.json.
  --fps-profile         Enable the diagnostic GamePatcher fps-profile pass:
                        adds StardewMAPI.Nx.Diagnostics.FpsProfile.Begin/End(int)
                        slot timers (17 game-loop methods incl. GameRunner.Update/Draw
                        + 5 wrapped hot call sites: xTile Layer.Draw,
                        Object.draw, TerrainFeature.draw,
                        Object.updateWhenCurrentLocation,
                        TerrainFeature.tickUpdate) and a Frame() call that print
                        two lines per second to stdout (launcher.log):
                        'fps-profile: frames=.. avg=..us gap=..us update=..us
                        draw=..us world=..us ... tile=..us obj.draw=..us
                        tf.draw=..us obj.upd=..us tf.upd=..us runner.upd=..us
                        runner.draw=..us gc=g0/g1/g2 allocDelta=..kB updCalls=..'
                        (avg and gap are per-frame means; slot values are window
                        totals) and 'fps-profile-max: frame=..us gap=..us ...
                        runner.draw=..us gcDelta=g0/g1/g2' (worst frame / worst
                        single gap / worst single call per slot + GC collections
                        of the window). gap = time from the end of Game1.Draw to
                        the next Game1.Update entry (rest of GameRunner.Draw,
                        present, event poll, fixed-timestep wait); updCalls =
                        Game1.Update calls in the window. Diagnostic builds only;
                        off by default; recorded as fpsProfile in patch.json.
  --switch-osk          Enable the GamePatcher switch-osk pass: adds
                        StardewMAPI.Nx.Diagnostics.OskBridge (P/Invoke
                        mgruntime::stmapi_show_keyboard -> libnx swkbdShow) and
                        hooks Game1.showTextEntry(TextBox) so text input fields
                        open the Nintendo Switch system keyboard instead of the
                        in-game TextEntryMenu (OK writes and submits the text,
                        Cancel keeps the old text, unavailable native keyboard
                        falls back to the in-game keyboard). Switch builds only;
                        off by default; recorded as switchOsk in patch.json.
  --nativestubs-policy PATH
                        Optional stardewmapi-nx-native-stubs policy JSON
                        (default: $STARDEWMAPI_NX_NATIVESTUBS_POLICY, else
                        when --monogame-dll is swapped a generated policy with
                        "mgruntime" in realLibraries)
  --transpilers         Execute [HarmonyTranspiler] methods at build time in the
                        offline StardewMAPI.Nx.TranspilerHost worker (real
                        Lib.Harmony 2.3.3 on the .NET 8 runtime) and import the
                        resulting IL. Default: enabled automatically when the
                        host DLL and the .NET 8 runtime are available (see
                        STARDEWMAPI_NX_TRANSPILERS); fails when the host is
                        missing.
  --no-transpilers      Leave transpiler patches unsupported (pre-M2 behavior);
                        recorded as transpilers.mode=disabled in patch.json.
  --transpiler-host PATH
                        Built StardewMAPI.Nx.TranspilerHost.dll (default:
                        $STARDEWMAPI_NX_TRANSPILER_HOST, then
                        src/StardewMAPI.Nx.TranspilerHost/bin/Release/net8.0/...)
  --smapi-dir PATH      SMAPI build directory probed by the transpiler host for
                        mod dependencies such as StardewModdingAPI.dll (default:
                        $STARDEWMAPI_NX_SMAPI_DIR, then external/Switch-Smapi/.../
                        SMAPI/bin/Release)
  --dotnet PATH         dotnet executable (default: $DOTNET or "dotnet")
  --dry-run             Resolve inputs and print planned commands without running
  --clean               Remove the patch stage directory before running
  -h, --help            Show this help

Environment:
  STARDEWMAPI_NX_PATCHER_DLL      Path to StardewMAPI.Nx.Patcher.Cli.dll
  STARDEWMAPI_NX_GAMEPATCHER_DLL  Path to StardewMAPI.Nx.GamePatcher.Cli.dll
  STARDEWMAPI_NX_NATIVESTUBS_DLL  Path to stardewmapi-nx-native-stubs.dll
  STARDEWMAPI_NX_MONOGAME_DLL     Optional MonoGame.Framework.dll to swap in
  STARDEWMAPI_NX_CONTENT_READERS  Optional ContentReaders.dll to wire in
  STARDEWMAPI_NX_SAVE_SERIALIZATION
                                  Optional prebuilt SaveSerialization.dll to
                                  wire in (with --json-saves)
  STARDEWMAPI_NX_SAVE_JSON_CLI    Optional path to stardewmapi-nx-save-json
                                  (dll/exe/sh) used to auto-generate
                                  SaveSerialization.dll
  STARDEWMAPI_NX_NATIVESTUBS_POLICY
                                  Optional native-stubs policy JSON file
  STARDEWMAPI_NX_TRANSPILERS      auto (default) | 1/on/true | 0/off/false:
                                  execute [HarmonyTranspiler] patches offline;
                                  auto enables when the host DLL and the .NET 8
                                  runtime are available
  STARDEWMAPI_NX_TRANSPILER_HOST  Path to StardewMAPI.Nx.TranspilerHost.dll
  STARDEWMAPI_NX_SMAPI_DIR        SMAPI build directory probed by the transpiler
                                  host for mod dependencies (StardewModdingAPI.dll)
  DOTNET                          dotnet executable to use (.NET 11 runtime for
                                  the CLIs; .NET 11 SDK to build them)

Build the CLIs once with:
  dotnet build src/StardewMAPI.Nx.GamePatcher/Cli/StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release
  dotnet build src/StardewMAPI.Nx.NativeStubs/Cli/StardewMAPI.Nx.NativeStubs.Cli.csproj -c Release
  dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release

Exit status:
  0  patch stage completed (or --dry-run); includes passthrough-no-mods
  1  runtime/user error or a patcher/generator CLI failed
  3  a required Patcher, GamePatcher or NativeStubs CLI DLL is not available
EOF
}

WORKDIR=""
PREPARE_DIR=""
OUTPUT_DIR=""
PATCHER_DLL=""
GAMEPATCHER_DLL=""
NATIVESTUBS_DLL=""
MONOGAME_DLL=""
CONTENT_READERS=""
CONTENT_ROOT=""
CONTENT_ROOT_SET=0
ZLIB_SAVES=0
JSON_SAVES=0
SAVE_SERIALIZATION=""
SAVE_JSON_GENERATE=0
SAVE_SERIALIZATION_OUT_DIR=""
SAVE_TIMING=0
FPS_PROFILE=0
SWITCH_OSK=0
NATIVESTUBS_POLICY=""
TRANSPILERS_FLAG=""
TRANSPILER_HOST_ARG=""
SMAPI_DIR_ARG=""
DOTNET_BIN="${STARDEWMAPI_NX_DOTNET:-${DOTNET:-dotnet}}"
DRY_RUN=0
CLEAN=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --prepare-dir)
            [[ $# -ge 2 ]] || die "--prepare-dir requires a path"
            PREPARE_DIR="$2"; shift 2 ;;
        --prepare-dir=*)
            PREPARE_DIR="${1#*=}"; shift ;;
        --output-dir)
            [[ $# -ge 2 ]] || die "--output-dir requires a path"
            OUTPUT_DIR="$2"; shift 2 ;;
        --output-dir=*)
            OUTPUT_DIR="${1#*=}"; shift ;;
        --patcher-dll)
            [[ $# -ge 2 ]] || die "--patcher-dll requires a path"
            PATCHER_DLL="$2"; shift 2 ;;
        --patcher-dll=*)
            PATCHER_DLL="${1#*=}"; shift ;;
        --gamepatcher-dll)
            [[ $# -ge 2 ]] || die "--gamepatcher-dll requires a path"
            GAMEPATCHER_DLL="$2"; shift 2 ;;
        --gamepatcher-dll=*)
            GAMEPATCHER_DLL="${1#*=}"; shift ;;
        --nativestubs-dll)
            [[ $# -ge 2 ]] || die "--nativestubs-dll requires a path"
            NATIVESTUBS_DLL="$2"; shift 2 ;;
        --nativestubs-dll=*)
            NATIVESTUBS_DLL="${1#*=}"; shift ;;
        --monogame-dll)
            [[ $# -ge 2 ]] || die "--monogame-dll requires a path"
            MONOGAME_DLL="$2"; shift 2 ;;
        --monogame-dll=*)
            MONOGAME_DLL="${1#*=}"; shift ;;
        --content-readers)
            [[ $# -ge 2 ]] || die "--content-readers requires a path"
            CONTENT_READERS="$2"; shift 2 ;;
        --content-readers=*)
            CONTENT_READERS="${1#*=}"; shift ;;
        --content-root)
            CONTENT_ROOT_SET=1
            if [[ $# -ge 2 && "$2" != -* ]]; then
                CONTENT_ROOT="$2"; shift 2
            else
                CONTENT_ROOT="romfs:/Content"; shift
            fi ;;
        --content-root=*)
            CONTENT_ROOT="${1#*=}"; CONTENT_ROOT_SET=1; shift ;;
        --zlib-saves)
            ZLIB_SAVES=1; shift ;;
        --json-saves)
            JSON_SAVES=1; shift ;;
        --save-serialization)
            [[ $# -ge 2 ]] || die "--save-serialization requires a path"
            SAVE_SERIALIZATION="$2"; shift 2 ;;
        --save-serialization=*)
            SAVE_SERIALIZATION="${1#*=}"; shift ;;
        --save-timing)
            SAVE_TIMING=1; shift ;;
        --fps-profile)
            FPS_PROFILE=1; shift ;;
        --switch-osk)
            SWITCH_OSK=1; shift ;;
        --nativestubs-policy)
            [[ $# -ge 2 ]] || die "--nativestubs-policy requires a path"
            NATIVESTUBS_POLICY="$2"; shift 2 ;;
        --nativestubs-policy=*)
            NATIVESTUBS_POLICY="${1#*=}"; shift ;;
        --transpilers)
            if [[ "${TRANSPILERS_FLAG:-}" == "off" ]]; then
                die "--transpilers and --no-transpilers are mutually exclusive"
            fi
            TRANSPILERS_FLAG="on"; shift ;;
        --no-transpilers)
            if [[ "${TRANSPILERS_FLAG:-}" == "on" ]]; then
                die "--transpilers and --no-transpilers are mutually exclusive"
            fi
            TRANSPILERS_FLAG="off"; shift ;;
        --transpiler-host)
            [[ $# -ge 2 ]] || die "--transpiler-host requires a path"
            TRANSPILER_HOST_ARG="$2"; shift 2 ;;
        --transpiler-host=*)
            TRANSPILER_HOST_ARG="${1#*=}"; shift ;;
        --smapi-dir)
            [[ $# -ge 2 ]] || die "--smapi-dir requires a path"
            SMAPI_DIR_ARG="$2"; shift 2 ;;
        --smapi-dir=*)
            SMAPI_DIR_ARG="${1#*=}"; shift ;;
        --dotnet)
            [[ $# -ge 2 ]] || die "--dotnet requires a path"
            DOTNET_BIN="$2"; shift 2 ;;
        --dotnet=*)
            DOTNET_BIN="${1#*=}"; shift ;;
        --dry-run)
            DRY_RUN=1; shift ;;
        --clean)
            CLEAN=1; shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            usage >&2
            die "unknown argument: $1" ;;
    esac
done

WORKDIR="$(resolve_workdir "$WORKDIR")"
ensure_outside_repo "$WORKDIR" "work directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
PREPARE_DIR="${PREPARE_DIR:-$(stage_dir_for "$WORKDIR" prepare)}"
PREPARE_DIR="$(abspath "$PREPARE_DIR")"
OUTPUT_DIR="${OUTPUT_DIR:-$(stage_dir_for "$WORKDIR" patch)}"
OUTPUT_DIR="$(abspath "$OUTPUT_DIR")"
ensure_outside_repo "$OUTPUT_DIR" "patch stage directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO

require_dir "$PREPARE_DIR" "prepare stage not found; run scripts/stage_prepare.sh first"
require_dir "$PREPARE_DIR/game/managed" "prepared managed assemblies directory not found"
require_file "$PREPARE_DIR/prepare.json" "prepare manifest missing; run scripts/stage_prepare.sh first"

# Optional MonoGame.Framework.dll swap (explicit option wins over the env var).
MONOGAME_DLL="${MONOGAME_DLL:-${STARDEWMAPI_NX_MONOGAME_DLL:-}}"
if [[ -n "$MONOGAME_DLL" ]]; then
    MONOGAME_DLL="$(abspath "$MONOGAME_DLL")"
    require_file "$MONOGAME_DLL" "MonoGame.Framework.dll swap requested but file not found"
fi

# Optional baked XNB content reader activation (explicit option wins over env).
CONTENT_READERS="${CONTENT_READERS:-${STARDEWMAPI_NX_CONTENT_READERS:-}}"
if [[ -n "$CONTENT_READERS" ]]; then
    CONTENT_READERS="$(abspath "$CONTENT_READERS")"
    require_file "$CONTENT_READERS" "ContentReaders.dll requested but file not found"
fi

# Optional generated typed-JSON save serializer assembly (explicit option wins over env).
SAVE_SERIALIZATION="${SAVE_SERIALIZATION:-${STARDEWMAPI_NX_SAVE_SERIALIZATION:-}}"
if [[ -n "$SAVE_SERIALIZATION" ]]; then
    SAVE_SERIALIZATION="$(abspath "$SAVE_SERIALIZATION")"
    require_file "$SAVE_SERIALIZATION" "SaveSerialization.dll requested but file not found"
fi
if (( JSON_SAVES )); then
    if (( ZLIB_SAVES )); then
        die "--json-saves and --zlib-saves are mutually exclusive (the SJ01 JSON container is already zlib-compressed)"
    fi
    if [[ -z "$SAVE_SERIALIZATION" ]]; then
        SAVE_JSON_GENERATE=1
        SAVE_SERIALIZATION_OUT_DIR="$(stage_dir_for "$WORKDIR" save-serialization)"
        SAVE_SERIALIZATION="$SAVE_SERIALIZATION_OUT_DIR/SaveSerialization.dll"
    fi
fi

# Optional NSP content root (--content-root [ROOT]; opt-in, default romfs:/Content).
CONTENT_ROOT_MODE="skipped"
if (( CONTENT_ROOT_SET )); then
    if [[ -z "$CONTENT_ROOT" ]]; then
        die "--content-root requires a non-empty root (for example romfs:/Content)"
    fi
    case "$CONTENT_ROOT" in
        *[[:space:]]*|*[[:cntrl:]]*)
            die "--content-root must not contain whitespace or control characters: $CONTENT_ROOT" ;;
    esac
    if (( ${#CONTENT_ROOT} > 255 )); then
        die "--content-root is too long (${#CONTENT_ROOT} characters; maximum 255)"
    fi
    case "$CONTENT_ROOT" in
        romfs:*) CONTENT_ROOT_MODE="romfs" ;;
        *) CONTENT_ROOT_MODE="custom" ;;
    esac
fi

# Optional native-stubs policy override (explicit option wins over the env var).
NATIVESTUBS_POLICY="${NATIVESTUBS_POLICY:-${STARDEWMAPI_NX_NATIVESTUBS_POLICY:-}}"
if [[ -n "$NATIVESTUBS_POLICY" ]]; then
    NATIVESTUBS_POLICY="$(abspath "$NATIVESTUBS_POLICY")"
    require_file "$NATIVESTUBS_POLICY" "native-stubs policy file not found"
fi

find_patcher_dll() {
    local explicit="$1"
    if [[ -n "$explicit" ]]; then
        abspath "$explicit"
        return 0
    fi
    if [[ -n "${STARDEWMAPI_NX_PATCHER_DLL:-}" ]]; then
        abspath "$STARDEWMAPI_NX_PATCHER_DLL"
        return 0
    fi

    local patcher_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Patcher"
    local cli_dir="$patcher_dir/Cli"
    local candidates=(
        "$cli_dir/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll"
        "$cli_dir/bin/Release/net11.0/publish/StardewMAPI.Nx.Patcher.Cli.dll"
        "$(toolchain_dir_for "$WORKDIR")/patcher/StardewMAPI.Nx.Patcher.Cli.dll"
    )
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done

    shopt -s nullglob
    local globbed=(
        "$cli_dir"/bin/Release/*/StardewMAPI.Nx.Patcher.Cli.dll
        "$cli_dir"/bin/Release/*/publish/StardewMAPI.Nx.Patcher.Cli.dll
        "$cli_dir"/bin/Debug/*/StardewMAPI.Nx.Patcher.Cli.dll
        "$cli_dir"/bin/Debug/*/publish/StardewMAPI.Nx.Patcher.Cli.dll
    )
    shopt -u nullglob
    if (( ${#globbed[@]} > 0 )); then
        # Oldest path first; Release globs precede Debug globs.
        abspath "${globbed[0]}"
        return 0
    fi
    return 1
}

find_gamepatcher_dll() {
    local explicit="$1"
    if [[ -n "$explicit" ]]; then
        abspath "$explicit"
        return 0
    fi
    if [[ -n "${STARDEWMAPI_NX_GAMEPATCHER_DLL:-}" ]]; then
        abspath "$STARDEWMAPI_NX_GAMEPATCHER_DLL"
        return 0
    fi

    local cli_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.GamePatcher/Cli"
    local candidates=(
        "$cli_dir/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll"
        "$cli_dir/bin/Release/net11.0/publish/StardewMAPI.Nx.GamePatcher.Cli.dll"
        "$(toolchain_dir_for "$WORKDIR")/gamepatcher/StardewMAPI.Nx.GamePatcher.Cli.dll"
    )
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done

    shopt -s nullglob
    local globbed=(
        "$cli_dir"/bin/Release/*/StardewMAPI.Nx.GamePatcher.Cli.dll
        "$cli_dir"/bin/Release/*/publish/StardewMAPI.Nx.GamePatcher.Cli.dll
        "$cli_dir"/bin/Debug/*/StardewMAPI.Nx.GamePatcher.Cli.dll
        "$cli_dir"/bin/Debug/*/publish/StardewMAPI.Nx.GamePatcher.Cli.dll
    )
    shopt -u nullglob
    if (( ${#globbed[@]} > 0 )); then
        abspath "${globbed[0]}"
        return 0
    fi
    return 1
}

find_nativestubs_dll() {
    local explicit="$1"
    if [[ -n "$explicit" ]]; then
        abspath "$explicit"
        return 0
    fi
    if [[ -n "${STARDEWMAPI_NX_NATIVESTUBS_DLL:-}" ]]; then
        abspath "$STARDEWMAPI_NX_NATIVESTUBS_DLL"
        return 0
    fi

    # The CLI assembly is named stardewmapi-nx-native-stubs.dll
    # (AssemblyName in Cli/StardewMAPI.Nx.NativeStubs.Cli.csproj); the project-
    # named StardewMAPI.Nx.NativeStubs.Cli.dll is accepted as an alternate.
    local cli_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.NativeStubs/Cli"
    local candidates=(
        "$cli_dir/bin/Release/net11.0/stardewmapi-nx-native-stubs.dll"
        "$cli_dir/bin/Release/net11.0/StardewMAPI.Nx.NativeStubs.Cli.dll"
        "$cli_dir/bin/Release/net11.0/publish/stardewmapi-nx-native-stubs.dll"
        "$(toolchain_dir_for "$WORKDIR")/native-stubs/stardewmapi-nx-native-stubs.dll"
    )
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done

    shopt -s nullglob
    local globbed=(
        "$cli_dir"/bin/Release/*/stardewmapi-nx-native-stubs.dll
        "$cli_dir"/bin/Release/*/StardewMAPI.Nx.NativeStubs.Cli.dll
        "$cli_dir"/bin/Release/*/publish/stardewmapi-nx-native-stubs.dll
        "$cli_dir"/bin/Release/*/publish/StardewMAPI.Nx.NativeStubs.Cli.dll
        "$cli_dir"/bin/Debug/*/stardewmapi-nx-native-stubs.dll
        "$cli_dir"/bin/Debug/*/StardewMAPI.Nx.NativeStubs.Cli.dll
        "$cli_dir"/bin/Debug/*/publish/stardewmapi-nx-native-stubs.dll
        "$cli_dir"/bin/Debug/*/publish/StardewMAPI.Nx.NativeStubs.Cli.dll
    )
    shopt -u nullglob
    if (( ${#globbed[@]} > 0 )); then
        abspath "${globbed[0]}"
        return 0
    fi
    return 1
}

find_save_json_cli() {
    if [[ -n "${STARDEWMAPI_NX_SAVE_JSON_CLI:-}" ]]; then
        abspath "$STARDEWMAPI_NX_SAVE_JSON_CLI"
        return 0
    fi

    local cli_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.SaveSerialization/Cli"
    local candidates=(
        "$cli_dir/bin/Release/net11.0/stardewmapi-nx-save-json.dll"
        "$cli_dir/bin/Release/net11.0/publish/stardewmapi-nx-save-json.dll"
        "$(toolchain_dir_for "$WORKDIR")/save-json/stardewmapi-nx-save-json.dll"
    )
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done

    shopt -s nullglob
    local globbed=(
        "$cli_dir"/bin/Release/*/stardewmapi-nx-save-json.dll
        "$cli_dir"/bin/Release/*/publish/stardewmapi-nx-save-json.dll
        "$cli_dir"/bin/Debug/*/stardewmapi-nx-save-json.dll
        "$cli_dir"/bin/Debug/*/publish/stardewmapi-nx-save-json.dll
    )
    shopt -u nullglob
    if (( ${#globbed[@]} > 0 )); then
        # Oldest path first; Release globs precede Debug globs.
        abspath "${globbed[0]}"
        return 0
    fi

    if command -v stardewmapi-nx-save-json >/dev/null 2>&1; then
        command -v stardewmapi-nx-save-json
        return 0
    fi
    return 1
}

log "Work directory: $WORKDIR"
log "Prepare stage: $PREPARE_DIR"
log "Patch stage: $OUTPUT_DIR"

if ! RESOLVED_PATCHER="$(find_patcher_dll "$PATCHER_DLL")"; then
    error "Managed patcher CLI DLL not found (mod Harmony patcher); the patch stage needs it."
    log "Expected DLL: $STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Patcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll"
    log "Build it with: dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release"
    log "Or override with --patcher-dll PATH / STARDEWMAPI_NX_PATCHER_DLL (must be the CLI DLL, not StardewMAPI.Nx.Patcher.dll)."
    exit 3
fi
if [[ ! -f "$RESOLVED_PATCHER" ]]; then
    die "patcher CLI DLL not found: $RESOLVED_PATCHER"
fi
if [[ "$(basename "$RESOLVED_PATCHER")" == "StardewMAPI.Nx.Patcher.dll" ]]; then
    die "that is the patcher library, not the CLI entry point: $RESOLVED_PATCHER (use StardewMAPI.Nx.Patcher.Cli.dll)"
fi
log "Patcher CLI DLL (mods): $RESOLVED_PATCHER"

if ! RESOLVED_GAMEPATCHER="$(find_gamepatcher_dll "$GAMEPATCHER_DLL")"; then
    error "GamePatcher CLI DLL not found; the offline game IL patcher is required by the patch stage."
    log "Expected DLL: $STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll"
    log "Build it with: dotnet build src/StardewMAPI.Nx.GamePatcher/Cli/StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release"
    log "Or override with --gamepatcher-dll PATH / STARDEWMAPI_NX_GAMEPATCHER_DLL (must be the CLI DLL, not StardewMAPI.Nx.GamePatcher.dll)."
    exit 3
fi
if [[ ! -f "$RESOLVED_GAMEPATCHER" ]]; then
    die "gamepatcher CLI DLL not found: $RESOLVED_GAMEPATCHER"
fi
if [[ "$(basename "$RESOLVED_GAMEPATCHER")" == "StardewMAPI.Nx.GamePatcher.dll" ]]; then
    die "that is the game patcher library, not the CLI entry point: $RESOLVED_GAMEPATCHER (use StardewMAPI.Nx.GamePatcher.Cli.dll)"
fi
log "GamePatcher CLI DLL: $RESOLVED_GAMEPATCHER"

if ! RESOLVED_NATIVESTUBS="$(find_nativestubs_dll "$NATIVESTUBS_DLL")"; then
    error "NativeStubs CLI DLL not found; P/Invoke stub generation is required by the patch stage."
    log "Expected DLL: $STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.NativeStubs/Cli/bin/Release/net11.0/stardewmapi-nx-native-stubs.dll"
    log "Build it with: dotnet build src/StardewMAPI.Nx.NativeStubs/Cli/StardewMAPI.Nx.NativeStubs.Cli.csproj -c Release"
    log "Or override with --nativestubs-dll PATH / STARDEWMAPI_NX_NATIVESTUBS_DLL (must be the CLI DLL, not StardewMAPI.Nx.NativeStubs.dll)."
    exit 3
fi
if [[ ! -f "$RESOLVED_NATIVESTUBS" ]]; then
    die "native stubs CLI DLL not found: $RESOLVED_NATIVESTUBS"
fi
if [[ "$(basename "$RESOLVED_NATIVESTUBS")" == "StardewMAPI.Nx.NativeStubs.dll" ]]; then
    die "that is the native stubs library, not the CLI entry point: $RESOLVED_NATIVESTUBS (use stardewmapi-nx-native-stubs.dll)"
fi
log "NativeStubs CLI DLL: $RESOLVED_NATIVESTUBS"

if [[ "$DOTNET_BIN" == */* || "$DOTNET_BIN" == *\\* ]]; then
    [[ -x "$DOTNET_BIN" ]] || die "dotnet executable is not executable: $DOTNET_BIN"
else
    require "$DOTNET_BIN" "Install the .NET 11 SDK or pass --dotnet PATH / set DOTNET."
fi

# --- Offline transpiler host ([HarmonyTranspiler] execution) ----------------
# Enabled when the worker DLL (net8.0 + real Lib.Harmony 2.3.3) and the .NET 8
# runtime are available; --no-transpilers / STARDEWMAPI_NX_TRANSPILERS=0 opts out.
find_transpiler_host_dll() {
    local explicit="$1"
    local candidates=()
    if [[ -n "$explicit" ]]; then
        candidates=("$explicit")
    elif [[ -n "${STARDEWMAPI_NX_TRANSPILER_HOST:-}" ]]; then
        candidates=("$STARDEWMAPI_NX_TRANSPILER_HOST")
    else
        local project_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.TranspilerHost"
        candidates=(
            "$project_dir/bin/Release/net8.0/StardewMAPI.Nx.TranspilerHost.dll"
            "$project_dir/bin/Release/net8.0/publish/StardewMAPI.Nx.TranspilerHost.dll"
            "$(toolchain_dir_for "$WORKDIR")/transpiler-host/StardewMAPI.Nx.TranspilerHost.dll"
            "$project_dir/bin/Debug/net8.0/StardewMAPI.Nx.TranspilerHost.dll"
        )
    fi
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done
    return 1
}

TRANSPILERS_SETTING="${TRANSPILERS_FLAG:-${STARDEWMAPI_NX_TRANSPILERS:-auto}}"
case "$TRANSPILERS_SETTING" in
    auto|"") TRANSPILERS_SETTING="auto" ;;
    1|on|true|yes) TRANSPILERS_SETTING="on" ;;
    0|off|false|no) TRANSPILERS_SETTING="off" ;;
    *) die "STARDEWMAPI_NX_TRANSPILERS must be auto, 1/on/true or 0/off/false: $TRANSPILERS_SETTING" ;;
esac
TRANSPILERS_ENABLED=0
TRANSPILERS_MODE="disabled"
TRANSPILER_HOST=""
TRANSPILER_PROBE_DIR=""
TRANSPILER_DISABLED_REASON=""
if [[ "$TRANSPILERS_SETTING" != "off" ]]; then
    if ! TRANSPILER_HOST="$(find_transpiler_host_dll "$TRANSPILER_HOST_ARG")"; then
        TRANSPILER_HOST=""
        TRANSPILER_DISABLED_REASON="StardewMAPI.Nx.TranspilerHost.dll not found (build src/StardewMAPI.Nx.TranspilerHost -c Release)"
    elif ! "$DOTNET_BIN" --list-runtimes 2>/dev/null | grep -qE '^Microsoft\.NETCore\.App 8\.'; then
        TRANSPILER_DISABLED_REASON=".NET 8 runtime not installed (Lib.Harmony 2.3.3 requires Microsoft.NETCore.App 8.x)"
    else
        TRANSPILERS_ENABLED=1
        TRANSPILERS_MODE="enabled"
    fi
    if (( ! TRANSPILERS_ENABLED )); then
        if [[ "$TRANSPILERS_SETTING" == "on" ]]; then
            die "offline transpilers requested but unavailable: $TRANSPILER_DISABLED_REASON (pass --transpiler-host PATH / STARDEWMAPI_NX_TRANSPILER_HOST, or --no-transpilers)"
        fi
        warn "Offline transpilers disabled: $TRANSPILER_DISABLED_REASON; transpiler patches stay unsupported."
    fi
fi
if (( TRANSPILERS_ENABLED )); then
    _smapi_probe="${SMAPI_DIR_ARG:-${STARDEWMAPI_NX_SMAPI_DIR:-$STARDEWMAPI_NX_REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release}}"
    if [[ -d "$_smapi_probe" ]]; then
        TRANSPILER_PROBE_DIR="$(abspath "$_smapi_probe")"
    else
        warn "SMAPI directory not found for the transpiler probe: $_smapi_probe (transpilers referencing StardewModdingAPI types may fail)"
    fi
    log "Offline transpilers: enabled (host: $TRANSPILER_HOST${TRANSPILER_PROBE_DIR:+, probe: $TRANSPILER_PROBE_DIR})"
else
    log "Offline transpilers: disabled${TRANSPILER_DISABLED_REASON:+ ($TRANSPILER_DISABLED_REASON)}"
fi

# Collect mod assemblies. The Patcher scans every mod DLL under the staged mods
# tree; non-managed content packs simply contribute none. Mods sometimes bundle
# copies of framework DLLs (SMAPI, 0Harmony, Newtonsoft.Json, SkiaSharp, ...)
# next to their entry DLL: those are supplied by the pipeline and must not be
# scanned as mod code (the real 0Harmony carries Harmony.Patch/Unpatch calls).
mod_dlls=()
if [[ -d "$PREPARE_DIR/mods" ]]; then
    MOD_SCAN_TMP="$(mktemp "${TMPDIR:-/tmp}/stardewmapi-modscan.XXXXXX")" || die "mod scan: cannot create temporary file"
    if ! python3 "$STARDEWMAPI_NX_COMMON_DIR/mod_scan.py" "$PREPARE_DIR/mods" > "$MOD_SCAN_TMP"; then
        rm -f "$MOD_SCAN_TMP"
        die "mod_scan.py failed for $PREPARE_DIR/mods; refusing to build without mod patches (fix the mods tree, e.g. symlink loops or unreadable directories)"
    fi
    while IFS= read -r -d '' _mod_dll; do
        _mod_dll_name="$(basename "$_mod_dll" | tr '[:upper:]' '[:lower:]')"
        if [[ "$_mod_dll_name" =~ ^(0harmony|stardewmoddingapi|smapi\.toolkit|smapi\.toolkit\.coreinterfaces|newtonsoft\.json|newtonsoft\.json\.bson|mono\.cecil|mono\.cecil\.pdb|mono\.cecil\.mdb|mono\.cecil\.rocks|monomod\.(runtimedetour|utils|ilhelpers|backports|common)|skiasharp|bakedmods|netstandard|mscorlib|tmxtile|pathoschild\.http\.client|markdig|system\.net\.http\.formatting|htmlagilitypack|pintail|vdfconverter)\.dll$ ]]; then
            log "Skipping bundled framework DLL: $_mod_dll"
            continue
        fi
        case "$_mod_dll_name" in
            api-ms-win-*|ext-ms-win-*|msvcp*|vcruntime*|concrt*|hostfxr.dll|hostpolicy.dll|coreclr.dll|clrjit.dll|clretwrc.dll|mscordaccore*|mscordbi*|mscorrc.dll|msquic.dll|dbgshim.dll|windowsbase.dll|presentationcore.dll|presentationframework.dll|windowsformsintegration.dll|microsoft.csharp.dll|microsoft.visualbasic*|microsoft.win32.*|microsoft.diasymreader.native.*)
                log "Skipping bundled runtime/BCL DLL: $_mod_dll"
                continue ;;
            system.data.hashfunction.*|microsoft.extensions.*) ;;
            system.*|microsoft.*)
                log "Skipping bundled runtime/BCL DLL: $_mod_dll"
                continue ;;
        esac
        mod_dlls+=("$_mod_dll")
    done < "$MOD_SCAN_TMP"
    rm -f "$MOD_SCAN_TMP"
fi

PATCHED_MANAGED="$OUTPUT_DIR/game/managed"
GAMEPATCHER_RAW="$OUTPUT_DIR/gamepatcher-output"
GAMEPATCHER_REPORT="$OUTPUT_DIR/game-patch-report.json"
GAMEPATCHER_LOG="$OUTPUT_DIR/gamepatcher.log"
PATCHER_RAW="$OUTPUT_DIR/patcher-output"
SMAPI_TARGET_DIR="$OUTPUT_DIR/smapi-target"
SMAPI_PATCHED_DIR="$OUTPUT_DIR/smapi-patched"
SMAPI_BUILD_DIR_RESOLVED=""
_smapi_build_candidate="${SMAPI_DIR_ARG:-${STARDEWMAPI_NX_SMAPI_DIR:-$STARDEWMAPI_NX_REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release}}"
if [[ -d "$_smapi_build_candidate" ]]; then
    SMAPI_BUILD_DIR_RESOLVED="$(abspath "$_smapi_build_candidate")"
fi
REPORT_PATH="$OUTPUT_DIR/patch-application-report.json"
PATCH_LOG="$OUTPUT_DIR/patcher.log"
NATIVE_STUBS_DIR="$OUTPUT_DIR/native-stubs"
NATIVE_STUBS_LOG="$OUTPUT_DIR/native-stubs.log"
NATIVE_STUBS_SCAN_DIR="$OUTPUT_DIR/native-stubs-scan"
SUMMARY_PATH="$OUTPUT_DIR/patch.json"

gamepatcher_cmd=(
    "$DOTNET_BIN" "$RESOLVED_GAMEPATCHER" apply
    --game-dir "$PREPARE_DIR/game/managed"
    --output-dir "$GAMEPATCHER_RAW"
    --json "$GAMEPATCHER_REPORT"
)
if [[ -n "$CONTENT_READERS" ]]; then
    gamepatcher_cmd+=(--content-readers "$CONTENT_READERS")
fi
if (( CONTENT_ROOT_SET )); then
    gamepatcher_cmd+=(--content-root "$CONTENT_ROOT")
fi
if (( ZLIB_SAVES )); then
    gamepatcher_cmd+=(--zlib-saves)
fi
if (( JSON_SAVES )); then
    gamepatcher_cmd+=(--json-saves)
fi
if (( SAVE_TIMING )); then
    gamepatcher_cmd+=(--save-timing)
fi
if (( FPS_PROFILE )); then
    gamepatcher_cmd+=(--fps-profile)
fi
if (( SWITCH_OSK )); then
    gamepatcher_cmd+=(--switch-osk)
fi
zlib_saves_mode="skipped"
if (( ZLIB_SAVES )); then
    zlib_saves_mode="enabled"
fi
json_saves_mode="skipped"
if (( JSON_SAVES )); then
    json_saves_mode="enabled"
fi
save_timing_mode="skipped"
if (( SAVE_TIMING )); then
    save_timing_mode="enabled"
fi
fps_profile_mode="skipped"
if (( FPS_PROFILE )); then
    fps_profile_mode="enabled"
fi
switch_osk_mode="skipped"
if (( SWITCH_OSK )); then
    switch_osk_mode="enabled"
fi

if (( ${#mod_dlls[@]} > 0 )); then
    patcher_cmd=(
        "$DOTNET_BIN" "$RESOLVED_PATCHER" apply
        --mod "${mod_dlls[@]}"
        --target-dir "$PATCHED_MANAGED"
        --output-dir "$PATCHER_RAW"
        --report "$REPORT_PATH"
        --mods-dir "$PREPARE_DIR/mods"
        --plan-out "$OUTPUT_DIR/patch-plan.json"
        --full-plan-out "$OUTPUT_DIR/patch-plan-full.json"
    )
    if (( TRANSPILERS_ENABLED )); then
        patcher_cmd+=(--transpilers --transpiler-host "$TRANSPILER_HOST")
        if [[ -n "$TRANSPILER_PROBE_DIR" ]]; then
            patcher_cmd+=(--probe-dir "$TRANSPILER_PROBE_DIR")
        fi
    fi
    patch_mode="patcher-cli"
    log "Mod assemblies to patch: ${#mod_dlls[@]}"
else
    patcher_cmd=()
    patch_mode="passthrough-no-mods"
    log "No mod DLLs found under $PREPARE_DIR/mods; mod patcher will not be invoked"
fi

nativestubs_cmd=(
    "$DOTNET_BIN" "$RESOLVED_NATIVESTUBS" generate
    --game-dir "$NATIVE_STUBS_SCAN_DIR"
    --output-dir "$NATIVE_STUBS_DIR"
)
# The mgruntime MonoGame.Framework.dll P/Invokes library "mgruntime" (172
# entry points exported by libmgruntime.a). Treat it as real-linked so the
# generated stubs do not shadow the archive at link time.
GENERATED_NATIVE_STUBS_POLICY="$OUTPUT_DIR/native-stubs-policy.json"
native_stubs_policy_source="default"
if [[ -n "$NATIVESTUBS_POLICY" ]]; then
    nativestubs_cmd+=(--policy "$NATIVESTUBS_POLICY")
    native_stubs_policy_source="explicit"
elif [[ -n "$MONOGAME_DLL" ]]; then
    nativestubs_cmd+=(--policy "$GENERATED_NATIVE_STUBS_POLICY")
    native_stubs_policy_source="generated-mgruntime"
fi

save_json_cli=""
save_json_generate_cmd=()
save_json_generate_error=""
if (( SAVE_JSON_GENERATE )); then
    if save_json_cli="$(find_save_json_cli)"; then
        case "$save_json_cli" in
            *.dll) save_json_cli_cmd=("$DOTNET_BIN" "$save_json_cli") ;;
            *.sh) save_json_cli_cmd=(bash "$save_json_cli") ;;
            *) save_json_cli_cmd=("$save_json_cli") ;;
        esac
        save_json_generate_cmd=("${save_json_cli_cmd[@]}" generate
            --game "$PREPARE_DIR/game/managed/Stardew Valley.dll"
            --ref-dir "$PREPARE_DIR/game/managed"
            --out "$SAVE_SERIALIZATION_OUT_DIR"
            --tfm net9.0)
        if [[ -d "$PREPARE_DIR/mods" ]]; then
            save_json_generate_cmd+=(--mods-dir "$PREPARE_DIR/mods")
        fi
        if [[ ! -f "$PREPARE_DIR/game/managed/Stardew Valley.dll" ]]; then
            save_json_generate_error="prepared game assembly not found: $PREPARE_DIR/game/managed/Stardew Valley.dll"
        fi
    else
        save_json_generate_error="stardewmapi-nx-save-json CLI not found (build it with: dotnet build src/StardewMAPI.Nx.SaveSerialization/Cli -c Release, or pass --save-serialization PATH / STARDEWMAPI_NX_SAVE_JSON_CLI)"
    fi
    if [[ -n "$save_json_generate_error" ]] && (( ! DRY_RUN )); then
        die "--json-saves cannot generate SaveSerialization.dll: $save_json_generate_error"
    fi
fi

if (( DRY_RUN )); then
    log "dry-run: would execute game patcher:"
    printf '  %q' "${gamepatcher_cmd[@]}"; printf '\n'
    if [[ -n "$MONOGAME_DLL" ]]; then
        log "dry-run: would swap MonoGame.Framework.dll <- $MONOGAME_DLL"
    else
        warn "No --monogame-dll / STARDEWMAPI_NX_MONOGAME_DLL provided; would keep the game's MonoGame.Framework.dll (the Switch link expects the mgruntime 3.8.6.1 Native build)."
    fi
    if [[ -n "$CONTENT_READERS" ]]; then
        log "dry-run: would register ContentReaders.dll <- $CONTENT_READERS and copy it into game/managed"
    fi
    if (( CONTENT_ROOT_SET )); then
        log "dry-run: would enable GamePatcher nsp-content-root pass (--content-root $CONTENT_ROOT)"
    fi
    if (( ZLIB_SAVES )); then
        log "dry-run: would enable GamePatcher compress-saves-zlib pass (--zlib-saves)"
    fi
    if (( JSON_SAVES )); then
        log "dry-run: would enable GamePatcher json-saves pass (--json-saves)"
        if (( SAVE_JSON_GENERATE )); then
            if [[ -n "$save_json_generate_error" ]]; then
                warn "dry-run: --json-saves would fail: $save_json_generate_error"
            else
                log "dry-run: would generate SaveSerialization.dll:"
                printf '  %q' "${save_json_generate_cmd[@]}"; printf '\n'
            fi
        fi
        log "dry-run: would copy SaveSerialization.dll <- $SAVE_SERIALIZATION into game/managed"
    fi
    if (( SAVE_TIMING )); then
        log "dry-run: would enable GamePatcher diagnostic save-timing pass (--save-timing)"
    fi
    if (( FPS_PROFILE )); then
        log "dry-run: would enable GamePatcher diagnostic fps-profile pass (--fps-profile)"
    fi
    if (( SWITCH_OSK )); then
        log "dry-run: would enable GamePatcher switch-osk pass (--switch-osk): system keyboard via libnx swkbd (needs src/native/switch_osk.c linked in the launcher)"
    fi
    if [[ "$patch_mode" == "patcher-cli" ]]; then
        log "dry-run: would execute mod patcher on the game-patched managed set:"
        printf '  %q' "${patcher_cmd[@]}"; printf '\n'
        if [[ -n "$SMAPI_BUILD_DIR_RESOLVED" && -f "$SMAPI_BUILD_DIR_RESOLVED/StardewModdingAPI.dll" ]]; then
            log "dry-run: would add the SMAPI build assembly as a mod-patcher target ($SMAPI_BUILD_DIR_RESOLVED/StardewModdingAPI.dll + sibling DLLs not in game/managed) -> patched outputs recorded under smapi-patched/"
        fi
    else
        log "dry-run: would skip the mod patcher (passthrough-no-mods)"
    fi
    log "dry-run: would execute native stubs generator (policy: $native_stubs_policy_source):"
    printf '  %q' "${nativestubs_cmd[@]}"; printf '\n'
    exit 0
fi

if (( CLEAN )); then
    rm -rf "$OUTPUT_DIR"
fi
# Remove prior stage outputs so stale DLLs cannot leak into later stages.
rm -rf "$PATCHED_MANAGED" "$GAMEPATCHER_RAW" "$GAMEPATCHER_REPORT" "$GAMEPATCHER_LOG" \
    "$PATCHER_RAW" "$REPORT_PATH" "$PATCH_LOG" \
    "$SMAPI_TARGET_DIR" "$SMAPI_PATCHED_DIR" \
    "$OUTPUT_DIR/patch-plan.json" "$OUTPUT_DIR/patch-plan-full.json" \
    "$NATIVE_STUBS_DIR" "$NATIVE_STUBS_LOG" "$NATIVE_STUBS_SCAN_DIR" \
    "$GENERATED_NATIVE_STUBS_POLICY" \
    "$OUTPUT_DIR/game-patch-passes.json" \
    "$OUTPUT_DIR/patch.log" "$SUMMARY_PATH"
mkdir -p "$OUTPUT_DIR"

# --- 0. Optional SaveSerialization.dll generation (--json-saves) ------------
save_serialization_generated=0
if (( SAVE_JSON_GENERATE )); then
    [[ -z "$save_json_generate_error" ]] || die "--json-saves cannot generate SaveSerialization.dll: $save_json_generate_error"
    mkdir -p "$SAVE_SERIALIZATION_OUT_DIR"
    SAVE_JSON_GEN_LOG="$SAVE_SERIALIZATION_OUT_DIR/generate.log"
    log "Generating SaveSerialization.dll with $save_json_cli (log: $SAVE_JSON_GEN_LOG)..."
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${save_json_generate_cmd[@]}" 2>&1 | tee "$SAVE_JSON_GEN_LOG"
    save_json_status="${PIPESTATUS[0]}"
    set -e
    if (( save_json_status != 0 )); then
        error "SaveSerialization generation failed with exit code $save_json_status (log: $SAVE_JSON_GEN_LOG)"
        exit "$save_json_status"
    fi
    if [[ ! -f "$SAVE_SERIALIZATION" ]]; then
        error "SaveSerialization generator succeeded but did not produce $SAVE_SERIALIZATION (log: $SAVE_JSON_GEN_LOG)"
        exit 1
    fi
    save_serialization_generated=1
fi

# --- 1. Offline game IL patching -------------------------------------------
log "Running offline game patcher CLI..."
set +e
DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${gamepatcher_cmd[@]}" 2>&1 | tee "$GAMEPATCHER_LOG"
gamepatcher_status="${PIPESTATUS[0]}"
set -e
if (( gamepatcher_status != 0 )); then
    error "game patcher failed with exit code $gamepatcher_status (log: $GAMEPATCHER_LOG)"
    if [[ -f "$GAMEPATCHER_REPORT" ]]; then
        log "game patch report: $GAMEPATCHER_REPORT"
    fi
    exit "$gamepatcher_status"
fi
if [[ ! -f "$GAMEPATCHER_REPORT" ]]; then
    warn "game patcher succeeded but did not write the expected report: $GAMEPATCHER_REPORT"
fi

# Mandatory pass gate: required GamePatcher passes must be Applied (or already patched);
# Unsupported/Skipped required passes must not produce a "successful" build.
GAMEPATCH_PASS_SUMMARY="$OUTPUT_DIR/game-patch-passes.json"
if [[ -f "$GAMEPATCHER_REPORT" ]]; then
    if ! command -v python3 >/dev/null 2>&1; then
        die "python3 is required to verify the GamePatcher pass report ($GAMEPATCHER_REPORT)"
    fi
    GP_CONTENT_ROOT="$CONTENT_ROOT_SET" \
    GP_CONTENT_READERS="$([[ -n "$CONTENT_READERS" ]] && echo 1 || echo 0)" \
    GP_JSON_SAVES="$JSON_SAVES" \
    GP_ZLIB_SAVES="$ZLIB_SAVES" \
    GP_SWITCH_OSK="$SWITCH_OSK" \
    GP_FPS_PROFILE="$FPS_PROFILE" \
    GP_SAVE_TIMING="$SAVE_TIMING" \
    python3 - "$GAMEPATCHER_REPORT" "$GAMEPATCH_PASS_SUMMARY" <<'PY' || die "required GamePatcher pass(es) did not apply; refusing to ship an unpatched game assembly (see $GAMEPATCHER_REPORT)"
import json, os, sys

report_path, out_path = sys.argv[1], sys.argv[2]
with open(report_path, encoding="utf-8") as handle:
    report = json.load(handle)
e = os.environ


def flag(name):
    return e.get(name, "0") == "1"


core = {
    "stub-sdk",
    "disable-process-kill",
    "disable-lz4-compression",
    "add-item-should-serialize-overrides",
}
requested = {
    "nsp-content-root": flag("GP_CONTENT_ROOT"),
    "register-baked-content-readers": flag("GP_CONTENT_READERS"),
    "json-saves": flag("GP_JSON_SAVES"),
    "compress-saves-zlib": flag("GP_ZLIB_SAVES"),
    "switch-osk": flag("GP_SWITCH_OSK"),
    "fps-profile": flag("GP_FPS_PROFILE"),
    "save-timing": flag("GP_SAVE_TIMING"),
}
mandatory = core | {name for name, wanted in requested.items() if wanted}
status_names = {0: "available", 1: "applied", 2: "skipped", 3: "unsupported"}
failures = []
statuses = {}

for assembly in report.get("assemblies") or report.get("Assemblies") or []:
    target = assembly.get("targetAssembly") or assembly.get("TargetAssembly") or "?"
    present = assembly.get("present", assembly.get("Present", True))
    inner = assembly.get("report") or assembly.get("Report") or {}
    for item in inner.get("passes") or inner.get("Passes") or []:
        pid = item.get("id") or item.get("Id") or "?"
        raw = item.get("status", item.get("Status"))
        if isinstance(raw, int):
            raw = status_names.get(raw, str(raw))
        status = str(raw).lower()
        reason = str(item.get("reason") or item.get("Reason") or "")
        statuses[pid] = status
        if not present:
            continue
        if status == "unsupported":
            failures.append(f"{target}:{pid} is Unsupported ({reason})")
        elif target == "Stardew Valley" and pid in mandatory:
            if status == "applied":
                continue
            if status == "skipped" and "already" in reason.lower():
                continue
            failures.append(f"{target}:{pid} is {status} ({reason})")

with open(out_path, "w", encoding="utf-8", newline="\n") as handle:
    json.dump({"passes": statuses, "failed": failures}, handle, indent=2, sort_keys=True)
    handle.write("\n")

if failures:
    for failure in failures:
        print(f"error: mandatory GamePatcher pass did not apply: {failure}", file=sys.stderr)
    sys.exit(1)
PY
elif (( CONTENT_ROOT_SET )); then
    die "game patcher report missing ($GAMEPATCHER_REPORT); cannot verify the required nsp-content-root pass"
fi

# Seed the complete managed set with the prepared assemblies, then overlay the
# game-patched target assemblies (Stardew Valley.dll + companion assemblies).
mkdir -p "$PATCHED_MANAGED"
cp -a "$PREPARE_DIR/game/managed/." "$PATCHED_MANAGED/"

game_raw_dlls=()
gamepatched_assembly_count=0
if [[ -d "$GAMEPATCHER_RAW" ]]; then
    shopt -s nullglob
    game_raw_dlls=("$GAMEPATCHER_RAW"/*.dll)
    shopt -u nullglob
    gamepatched_assembly_count=${#game_raw_dlls[@]}
fi
if [[ ! -f "$GAMEPATCHER_RAW/Stardew Valley.dll" ]]; then
    error "game patcher did not write Stardew Valley.dll to $GAMEPATCHER_RAW"
    log "See $GAMEPATCHER_LOG and $GAMEPATCHER_REPORT."
    exit 1
fi
cp -a "$GAMEPATCHER_RAW/Stardew Valley.dll" "$PATCHED_MANAGED/"
for _patched_dll in "${game_raw_dlls[@]}"; do
    if [[ "$(basename "$_patched_dll")" != "Stardew Valley.dll" ]]; then
        cp -a "$_patched_dll" "$PATCHED_MANAGED/"
    fi
done
log "Overlaid $gamepatched_assembly_count game-patched assembly(ies) from $GAMEPATCHER_RAW"

# --- 2. Optional MonoGame.Framework.dll swap -------------------------------
monogame_mode="skipped"
monogame_source=""
monogame_original_sha=""
monogame_original_bytes=""
monogame_installed_sha=""
monogame_installed_bytes=""
if [[ -n "$MONOGAME_DLL" ]]; then
    if [[ -f "$PATCHED_MANAGED/MonoGame.Framework.dll" ]]; then
        monogame_original_sha="$(sha256 "$PATCHED_MANAGED/MonoGame.Framework.dll")"
        monogame_original_bytes="$(file_size "$PATCHED_MANAGED/MonoGame.Framework.dll")"
    fi
    cp -f "$MONOGAME_DLL" "$PATCHED_MANAGED/MonoGame.Framework.dll"
    monogame_installed_sha="$(sha256 "$PATCHED_MANAGED/MonoGame.Framework.dll")"
    monogame_installed_bytes="$(file_size "$PATCHED_MANAGED/MonoGame.Framework.dll")"
    monogame_source="$MONOGAME_DLL"
    monogame_mode="replaced"
    log "Swapped MonoGame.Framework.dll <- $MONOGAME_DLL ($monogame_installed_bytes bytes, sha256 $monogame_installed_sha)"
else
    warn "No --monogame-dll / STARDEWMAPI_NX_MONOGAME_DLL provided; keeping the game's MonoGame.Framework.dll (the Switch link expects the mgruntime 3.8.6.1 Native build)."
fi

# --- 3. Mod Harmony patching (only when mod DLLs are staged) ---------------
patched_target_count=0
if [[ "$patch_mode" == "patcher-cli" ]]; then
    # Also expose the no-JIT SMAPI build assemblies as Patcher targets so mods that
    # Harmony-patch SMAPI internals (for example StardewUI patching
    # ModContentManager.HandleUnknownFileType) are applied offline instead of being
    # skipped with "target assembly 'StardewModdingAPI' was not found". Only SMAPI
    # DLLs not already in the game managed set are staged, so target lookup stays
    # unambiguous; patched SMAPI outputs are kept in smapi-patched/ (never overlaid
    # into game/managed, where the AOT stage would treat them as game roots) and
    # stage_bake picks them up for aot-inputs/StardewModdingAPI.dll.
    if [[ -n "$SMAPI_BUILD_DIR_RESOLVED" && -f "$SMAPI_BUILD_DIR_RESOLVED/StardewModdingAPI.dll" ]]; then
        rm -rf "$SMAPI_TARGET_DIR"
        mkdir -p "$SMAPI_TARGET_DIR"
        _smapi_target_count=0
        shopt -s nullglob
        for _smapi_dll in "$SMAPI_BUILD_DIR_RESOLVED"/*.dll; do
            _smapi_base="$(basename "$_smapi_dll")"
            if [[ -f "$PATCHED_MANAGED/$_smapi_base" ]]; then
                continue
            fi
            cp -f "$_smapi_dll" "$SMAPI_TARGET_DIR/$_smapi_base"
            _smapi_target_count=$((_smapi_target_count + 1))
        done
        shopt -u nullglob
        if [[ -f "$SMAPI_TARGET_DIR/StardewModdingAPI.dll" ]]; then
            patcher_cmd+=(--target-dir "$SMAPI_TARGET_DIR")
            log "SMAPI build target dir: $SMAPI_TARGET_DIR ($_smapi_target_count DLL(s), incl. StardewModdingAPI.dll)"
        fi
    fi
    log "Running managed mod patcher CLI on the game-patched managed set..."
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${patcher_cmd[@]}" 2>&1 | tee "$PATCH_LOG"
    patcher_status="${PIPESTATUS[0]}"
    set -e
    if (( patcher_status != 0 )); then
        error "managed patcher failed with exit code $patcher_status (log: $PATCH_LOG)"
        if [[ -f "$REPORT_PATH" ]]; then
            log "project report: $REPORT_PATH"
        fi
        exit "$patcher_status"
    fi
    if [[ ! -f "$REPORT_PATH" ]]; then
        warn "patcher succeeded but did not write the expected report: $REPORT_PATH"
    fi
    if [[ -d "$PATCHER_RAW" ]]; then
        shopt -s nullglob
        raw_dlls=("$PATCHER_RAW"/*.dll)
        shopt -u nullglob
        patched_target_count=0
        smapi_patched_count=0
        for _raw_dll in "${raw_dlls[@]}"; do
            _raw_base="$(basename "$_raw_dll")"
            if [[ -f "$SMAPI_TARGET_DIR/$_raw_base" ]]; then
                mkdir -p "$SMAPI_PATCHED_DIR"
                cp -a "$_raw_dll" "$SMAPI_PATCHED_DIR/$_raw_base"
                smapi_patched_count=$((smapi_patched_count + 1))
                log "Patched SMAPI assembly: $SMAPI_PATCHED_DIR/$_raw_base"
            else
                cp -a "$_raw_dll" "$PATCHED_MANAGED/"
                patched_target_count=$((patched_target_count + 1))
            fi
        done
        if (( patched_target_count > 0 )); then
            log "Overlaid $patched_target_count mod-patched target assembly(ies) from $PATCHER_RAW"
        fi
        if (( smapi_patched_count == 0 && patched_target_count == 0 )); then
            log "Mod patcher emitted no modified target assemblies (no patches applied)"
        fi
    fi
    # Forwarder-bearing modified mod assemblies written to <patcher-output>/mods are pipeline
    # outputs for bake/AOT/package; stage them under <patch>/patched-mods.
    rm -rf "$OUTPUT_DIR/patched-mods"
    patched_mod_copies=0
    if [[ -d "$PATCHER_RAW/mods" ]]; then
        shopt -s nullglob
        _patched_mod_dlls=("$PATCHER_RAW/mods"/*.dll)
        shopt -u nullglob
        if (( ${#_patched_mod_dlls[@]} > 0 )); then
            mkdir -p "$OUTPUT_DIR/patched-mods"
            for _pm_dll in "${_patched_mod_dlls[@]}"; do
                cp -a "$_pm_dll" "$OUTPUT_DIR/patched-mods/$(basename "$_pm_dll")"
                patched_mod_copies=$((patched_mod_copies + 1))
            done
            log "Staged $patched_mod_copies patched mod copy(ies): $PATCHER_RAW/mods -> $OUTPUT_DIR/patched-mods"
        fi
    fi
    if [[ -f "$REPORT_PATH" ]]; then
        _report_mod_copies="$(python3 - "$REPORT_PATH" <<'PY'
import json
import sys
try:
    data = json.load(open(sys.argv[1], encoding="utf-8-sig"))
    for item in data.get("modAssembliesWritten") or []:
        if isinstance(item, str) and item:
            print(item)
except Exception:
    pass
PY
)"
        if [[ -n "$_report_mod_copies" ]]; then
            while IFS= read -r _written_mod; do
                [[ -n "$_written_mod" ]] || continue
                if [[ ! -f "$OUTPUT_DIR/patched-mods/$(basename "$_written_mod")" ]]; then
                    die "Patcher wrote patched mod copy '$_written_mod' but it was not staged under $OUTPUT_DIR/patched-mods; patched targets would reference missing forwarders"
                fi
            done <<< "$_report_mod_copies"
        fi
    fi
fi

# Best-effort [HarmonyTranspiler] outcome counts from the patcher report.
transpiler_applied=""
transpiler_skipped=""
transpiler_unsupported=""
if [[ -f "$REPORT_PATH" ]]; then
    transpiler_applied="$(grep -o '"transpilerAppliedCount": *[0-9][0-9]*' "$REPORT_PATH" 2>/dev/null | head -n 1 | grep -o '[0-9][0-9]*$' || true)"
    transpiler_skipped="$(grep -o '"transpilerSkippedCount": *[0-9][0-9]*' "$REPORT_PATH" 2>/dev/null | head -n 1 | grep -o '[0-9][0-9]*$' || true)"
    transpiler_unsupported="$(grep -o '"transpilerUnsupportedCount": *[0-9][0-9]*' "$REPORT_PATH" 2>/dev/null | head -n 1 | grep -o '[0-9][0-9]*$' || true)"
    if [[ -n "$transpiler_applied" ]]; then
        log "Transpiler patches: applied=$transpiler_applied skipped=${transpiler_skipped:-0} unsupported=${transpiler_unsupported:-0}"
    fi
    if [[ -f "$PATCH_LOG" ]]; then
        _transpiler_warning_count="$(grep -c '^warning: transpiler ' "$PATCH_LOG" 2>/dev/null || true)"
        if [[ "$_transpiler_warning_count" =~ ^[1-9][0-9]*$ ]]; then
            warn "Transpiler output was skipped for ${_transpiler_warning_count} patch(es) (invalid/incompatible IL is rejected so the original method stays AOT-compilable); see $PATCH_LOG"
        fi
    fi
fi

if [[ -d "$PREPARE_DIR/overlay/managed" ]]; then
    log "Merging overlay/managed/ into patched managed set..."
    cp -a "$PREPARE_DIR/overlay/managed/." "$PATCHED_MANAGED/"
fi

# --- 3b. Optional ContentReaders.dll ---------------------------------------
content_readers_mode="skipped"
content_readers_source=""
content_readers_sha=""
content_readers_bytes=""
if [[ -n "$CONTENT_READERS" ]]; then
    cp -f "$CONTENT_READERS" "$PATCHED_MANAGED/ContentReaders.dll"
    content_readers_sha="$(sha256 "$PATCHED_MANAGED/ContentReaders.dll")"
    content_readers_bytes="$(file_size "$PATCHED_MANAGED/ContentReaders.dll")"
    content_readers_source="$CONTENT_READERS"
    content_readers_mode="installed"
    log "Installed ContentReaders.dll <- $CONTENT_READERS ($content_readers_bytes bytes, sha256 $content_readers_sha)"
fi

# --- 3b-bis. Optional SaveSerialization.dll ---------------------------------
save_serialization_mode="skipped"
save_serialization_source=""
save_serialization_sha=""
save_serialization_bytes=""
if [[ -n "$SAVE_SERIALIZATION" ]]; then
    cp -f "$SAVE_SERIALIZATION" "$PATCHED_MANAGED/SaveSerialization.dll"
    save_serialization_sha="$(sha256 "$PATCHED_MANAGED/SaveSerialization.dll")"
    save_serialization_bytes="$(file_size "$PATCHED_MANAGED/SaveSerialization.dll")"
    save_serialization_source="$SAVE_SERIALIZATION"
    if (( save_serialization_generated )); then
        save_serialization_mode="generated"
    else
        save_serialization_mode="installed"
    fi
    log "Installed SaveSerialization.dll <- $SAVE_SERIALIZATION ($save_serialization_bytes bytes, sha256 $save_serialization_sha, mode: $save_serialization_mode)"
fi

managed_dll_count="$(find "$PATCHED_MANAGED" -maxdepth 1 -type f -name '*.dll' | wc -l | tr -d ' ')"
if [[ "$managed_dll_count" == "0" ]]; then
    error "managed assembly set is empty: $PATCHED_MANAGED"
    exit 1
fi
if [[ ! -f "$PATCHED_MANAGED/Stardew Valley.dll" ]]; then
    error "patched managed set is missing Stardew Valley.dll: $PATCHED_MANAGED"
    exit 1
fi

# --- 4. Native P/Invoke stubs ----------------------------------------------
if [[ "$native_stubs_policy_source" == "generated-mgruntime" ]]; then
    log "Writing native-stubs policy $GENERATED_NATIVE_STUBS_POLICY (realLibraries default + mgruntime; resolved by libmgruntime.a)"
    cat > "$GENERATED_NATIVE_STUBS_POLICY" <<'JSON'
{
  "realLibraries": ["__Internal", "nx", "SDL2", "EGL", "GLESv2", "vulkan", "m", "c", "mgruntime"]
}
JSON
fi
# NativeStubs scans a directory; mod assemblies are not part of the patched game
# set, so stage a flat copy of game + mod DLLs for the P/Invoke scan. Mods may
# declare Windows-only P/Invokes (e.g. StardewStabilizer -> psapi.dll
# EmptyWorkingSet) that the generated zero-return stubs must cover at link time.
rm -rf "$NATIVE_STUBS_SCAN_DIR"
mkdir -p "$NATIVE_STUBS_SCAN_DIR"
cp -a "$PATCHED_MANAGED"/*.dll "$NATIVE_STUBS_SCAN_DIR/"
# Keep the runtime manifest: NativeStubs uses *.deps.json to skip .NET runtime
# assemblies (System.Private.CoreLib, System.Net.*, ...) whose P/Invokes are
# provided by the runtime/libnx rather than stubbed.
for _ns_deps in "$PATCHED_MANAGED"/*.deps.json; do
    [[ -f "$_ns_deps" ]] || continue
    cp -a "$_ns_deps" "$NATIVE_STUBS_SCAN_DIR/"
done
_native_stubs_scan_mod_dlls=0
if [[ -d "$PREPARE_DIR/mods" ]]; then
    _ns_scan_tmp="$(mktemp "${TMPDIR:-/tmp}/stardewmapi-modscan.XXXXXX")" || die "native-stubs mod scan: cannot create temporary file"
    if ! python3 "$STARDEWMAPI_NX_COMMON_DIR/mod_scan.py" "$PREPARE_DIR/mods" > "$_ns_scan_tmp"; then
        rm -f "$_ns_scan_tmp"
        die "mod_scan.py failed for $PREPARE_DIR/mods while collecting native-stubs scan inputs"
    fi
    while IFS= read -r -d '' _ns_dll; do
        _native_stubs_scan_mod_dlls=$(( _native_stubs_scan_mod_dlls + 1 ))
        _ns_name="$(basename "$_ns_dll")"
        if [[ -e "$NATIVE_STUBS_SCAN_DIR/$_ns_name" ]]; then
            _ns_name="mod${_native_stubs_scan_mod_dlls}_${_ns_name}"
        fi
        cp -a "$_ns_dll" "$NATIVE_STUBS_SCAN_DIR/$_ns_name" || { rm -f "$_ns_scan_tmp"; die "native-stubs scan: failed to stage $_ns_dll"; }
    done < "$_ns_scan_tmp"
    rm -f "$_ns_scan_tmp"
fi
log "Native stubs scan set: $(find "$NATIVE_STUBS_SCAN_DIR" -maxdepth 1 -type f -name '*.dll' | wc -l | tr -d ' ') DLL(s) (patched game managed + $_native_stubs_scan_mod_dlls mod DLL(s))"
log "Running native stubs generator over the final patched managed set (policy: $native_stubs_policy_source)..."
set +e
DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${nativestubs_cmd[@]}" 2>&1 | tee "$NATIVE_STUBS_LOG"
nativestubs_status="${PIPESTATUS[0]}"
set -e
if (( nativestubs_status != 0 )); then
    error "native stubs generator failed with exit code $nativestubs_status (log: $NATIVE_STUBS_LOG)"
    exit "$nativestubs_status"
fi
if [[ ! -f "$NATIVE_STUBS_DIR/pinvoke_stubs.c" ]]; then
    error "native stubs generator did not write $NATIVE_STUBS_DIR/pinvoke_stubs.c (log: $NATIVE_STUBS_LOG)"
    exit 1
fi
if [[ ! -f "$NATIVE_STUBS_DIR/pinvoke_stubs.h" ]]; then
    warn "native stubs generator did not write $NATIVE_STUBS_DIR/pinvoke_stubs.h"
fi
if [[ ! -f "$NATIVE_STUBS_DIR/pinvoke-report.json" ]]; then
    warn "native stubs generator did not write $NATIVE_STUBS_DIR/pinvoke-report.json"
fi

# Best-effort counts from the stub report (works for pretty or compact JSON).
stub_count=""
stub_library_count=""
if [[ -f "$NATIVE_STUBS_DIR/pinvoke-report.json" ]]; then
    stub_count="$(grep -o '"stubCount": *[0-9][0-9]*' "$NATIVE_STUBS_DIR/pinvoke-report.json" 2>/dev/null | head -n 1 | grep -o '[0-9][0-9]*$' || true)"
    stub_library_count="$(grep -o '"stubLibraryCount": *[0-9][0-9]*' "$NATIVE_STUBS_DIR/pinvoke-report.json" 2>/dev/null | head -n 1 | grep -o '[0-9][0-9]*$' || true)"
fi
log "Native stubs: $NATIVE_STUBS_DIR/pinvoke_stubs.c ($(file_size "$NATIVE_STUBS_DIR/pinvoke_stubs.c") bytes, sha256 $(sha256 "$NATIVE_STUBS_DIR/pinvoke_stubs.c"))"
log "Native stubs: stubCount=${stub_count:-unknown}, stubLibraryCount=${stub_library_count:-unknown} (report: $NATIVE_STUBS_DIR/pinvoke-report.json)"

log "Writing $SUMMARY_PATH"
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.patch/2",\n'
    printf '  "status": "complete",\n'
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "mode": "%s",\n' "$(json_escape "$patch_mode")"
    printf '  "patcherDll": "%s",\n' "$(json_escape "$RESOLVED_PATCHER")"
    printf '  "gamePatcherDll": "%s",\n' "$(json_escape "$RESOLVED_GAMEPATCHER")"
    printf '  "nativeStubsDll": "%s",\n' "$(json_escape "$RESOLVED_NATIVESTUBS")"
    printf '  "prepareDir": "%s",\n' "$(json_escape "$PREPARE_DIR")"
    printf '  "outputDir": "%s",\n' "$(json_escape "$OUTPUT_DIR")"
    printf '  "modDllCount": %s,\n' "${#mod_dlls[@]}"
    printf '  "patchedTargetOutputs": %s,\n' "$patched_target_count"
    printf '  "gamePatchedAssemblyCount": %s,\n' "$gamepatched_assembly_count"
    printf '  "managedDllCount": %s,\n' "$managed_dll_count"
    if [[ -f "$GAMEPATCHER_REPORT" ]]; then
        printf '  "gamePatcherReport": "game-patch-report.json",\n'
    else
        printf '  "gamePatcherReport": null,\n'
    fi
    if [[ -f "$GAMEPATCHER_LOG" ]]; then
        printf '  "gamePatcherLog": "gamepatcher.log",\n'
    else
        printf '  "gamePatcherLog": null,\n'
    fi
    if [[ -f "$GAMEPATCH_PASS_SUMMARY" ]]; then
        printf '  "gamePatchPasses": '
        tr -d '\n' < "$GAMEPATCH_PASS_SUMMARY"
        printf ',\n'
    else
        printf '  "gamePatchPasses": null,\n'
    fi
    printf '  "gamePatcherOutputs": ['
    if (( ${#game_raw_dlls[@]} > 0 )); then
        printf '\n'
        _first=1
        for _out_dll in "${game_raw_dlls[@]}"; do
            if (( _first == 0 )); then printf ',\n'; fi
            _first=0
            printf '    {"name": "%s", "bytes": %s, "sha256": "%s"}' \
                "$(json_escape "$(basename "$_out_dll")")" "$(file_size "$_out_dll")" "$(sha256 "$_out_dll")"
        done
        printf '\n  '
    fi
    printf '],\n'
    if [[ -f "$REPORT_PATH" ]]; then
        printf '  "patcherReport": "patch-application-report.json",\n'
    else
        printf '  "patcherReport": null,\n'
    fi
    if [[ -f "$PATCH_LOG" ]]; then
        printf '  "patcherLog": "patcher.log",\n'
    else
        printf '  "patcherLog": null,\n'
    fi
    if [[ -f "$OUTPUT_DIR/patch-plan-full.json" ]]; then
        printf '  "patcherPlan": "patch-plan.json",\n'
        printf '  "patcherPlanFull": "patch-plan-full.json",\n'
    else
        printf '  "patcherPlan": null,\n'
        printf '  "patcherPlanFull": null,\n'
    fi
    printf '  "transpilers": {\n'
    printf '    "mode": "%s",\n' "$TRANSPILERS_MODE"
    if [[ -n "$TRANSPILER_HOST" ]]; then
        printf '    "hostDll": "%s",\n' "$(json_escape "$TRANSPILER_HOST")"
    else
        printf '    "hostDll": null,\n'
    fi
    if [[ -n "$TRANSPILER_PROBE_DIR" ]]; then
        printf '    "probeDir": "%s",\n' "$(json_escape "$TRANSPILER_PROBE_DIR")"
    else
        printf '    "probeDir": null,\n'
    fi
    if [[ -n "$transpiler_applied" ]]; then
        printf '    "appliedCount": %s,\n' "$transpiler_applied"
        printf '    "skippedCount": %s,\n' "${transpiler_skipped:-0}"
        printf '    "unsupportedCount": %s,\n' "${transpiler_unsupported:-0}"
    else
        printf '    "appliedCount": null,\n'
        printf '    "skippedCount": null,\n'
        printf '    "unsupportedCount": null,\n'
    fi
    if [[ -n "$TRANSPILER_DISABLED_REASON" ]]; then
        printf '    "disabledReason": "%s"\n' "$(json_escape "$TRANSPILER_DISABLED_REASON")"
    else
        printf '    "disabledReason": null\n'
    fi
    printf '  },\n'
    printf '  "monogame": {\n'
    printf '    "mode": "%s",\n' "$monogame_mode"
    if [[ -n "$monogame_source" ]]; then
        printf '    "source": "%s",\n' "$(json_escape "$monogame_source")"
    else
        printf '    "source": null,\n'
    fi
    if [[ -n "$monogame_original_sha" ]]; then
        printf '    "originalSha256": "%s",\n' "$monogame_original_sha"
        printf '    "originalBytes": %s,\n' "$monogame_original_bytes"
    else
        printf '    "originalSha256": null,\n'
        printf '    "originalBytes": null,\n'
    fi
    if [[ -n "$monogame_installed_sha" ]]; then
        printf '    "installedSha256": "%s",\n' "$monogame_installed_sha"
        printf '    "installedBytes": %s\n' "$monogame_installed_bytes"
    else
        printf '    "installedSha256": null,\n'
        printf '    "installedBytes": null\n'
    fi
    printf '  },\n'
    printf '  "contentReaders": {\n'
    printf '    "mode": "%s",\n' "$content_readers_mode"
    if [[ -n "$content_readers_source" ]]; then
        printf '    "source": "%s",\n' "$(json_escape "$content_readers_source")"
        printf '    "installedSha256": "%s",\n' "$content_readers_sha"
        printf '    "installedBytes": %s\n' "$content_readers_bytes"
    else
        printf '    "source": null,\n'
        printf '    "installedSha256": null,\n'
        printf '    "installedBytes": null\n'
    fi
    printf '  },\n'
    printf '  "contentRoot": {\n'
    printf '    "mode": "%s",\n' "$CONTENT_ROOT_MODE"
    if (( CONTENT_ROOT_SET )); then
        printf '    "root": "%s"\n' "$(json_escape "$CONTENT_ROOT")"
    else
        printf '    "root": null\n'
    fi
    printf '  },\n'
    printf '  "zlibSaves": {\n'
    printf '    "mode": "%s",\n' "$zlib_saves_mode"
    if (( ZLIB_SAVES )); then
        printf '    "pass": "compress-saves-zlib"\n'
    else
        printf '    "pass": null\n'
    fi
    printf '  },\n'
    printf '  "jsonSaves": {\n'
    printf '    "mode": "%s",\n' "$json_saves_mode"
    if (( JSON_SAVES )); then
        printf '    "pass": "json-saves",\n'
    else
        printf '    "pass": null,\n'
    fi
    printf '    "saveSerialization": {\n'
    printf '      "mode": "%s",\n' "$save_serialization_mode"
    if [[ -n "$save_serialization_source" ]]; then
        printf '      "source": "%s",\n' "$(json_escape "$save_serialization_source")"
        printf '      "installedSha256": "%s",\n' "$save_serialization_sha"
        printf '      "installedBytes": %s\n' "$save_serialization_bytes"
    else
        printf '      "source": null,\n'
        printf '      "installedSha256": null,\n'
        printf '      "installedBytes": null\n'
    fi
    printf '    }\n'
    printf '  },\n'
    printf '  "saveTiming": {\n'
    printf '    "mode": "%s",\n' "$save_timing_mode"
    if (( SAVE_TIMING )); then
        printf '    "pass": "save-timing"\n'
    else
        printf '    "pass": null\n'
    fi
    printf '  },\n'
    printf '  "fpsProfile": {\n'
    printf '    "mode": "%s",\n' "$fps_profile_mode"
    if (( FPS_PROFILE )); then
        printf '    "pass": "fps-profile"\n'
    else
        printf '    "pass": null\n'
    fi
    printf '  },\n'
    printf '  "switchOsk": {\n'
    printf '    "mode": "%s",\n' "$switch_osk_mode"
    if (( SWITCH_OSK )); then
        printf '    "pass": "switch-osk",\n'
        printf '    "nativeEntryPoint": "stmapi_show_keyboard",\n'
        printf '    "nativeSource": "src/native/switch_osk.c"\n'
    else
        printf '    "pass": null,\n'
        printf '    "nativeEntryPoint": null,\n'
        printf '    "nativeSource": null\n'
    fi
    printf '  },\n'
    printf '  "managedDir": "game/managed",\n'
    printf '  "stardewValleyDll": {"path": "game/managed/Stardew Valley.dll", "bytes": %s, "sha256": "%s"},\n' \
        "$(file_size "$PATCHED_MANAGED/Stardew Valley.dll")" "$(sha256 "$PATCHED_MANAGED/Stardew Valley.dll")"
    if [[ -f "$PATCHED_MANAGED/MonoGame.Framework.dll" ]]; then
        printf '  "monogameDll": {"path": "game/managed/MonoGame.Framework.dll", "bytes": %s, "sha256": "%s"},\n' \
            "$(file_size "$PATCHED_MANAGED/MonoGame.Framework.dll")" "$(sha256 "$PATCHED_MANAGED/MonoGame.Framework.dll")"
    else
        printf '  "monogameDll": null,\n'
    fi
    if [[ -f "$SMAPI_PATCHED_DIR/StardewModdingAPI.dll" ]]; then
        printf '  "smapiPatchedDll": {"path": "smapi-patched/StardewModdingAPI.dll", "bytes": %s, "sha256": "%s"},\n' \
            "$(file_size "$SMAPI_PATCHED_DIR/StardewModdingAPI.dll")" "$(sha256 "$SMAPI_PATCHED_DIR/StardewModdingAPI.dll")"
    else
        printf '  "smapiPatchedDll": null,\n'
    fi
    printf '  "nativeStubs": {\n'
    printf '    "dir": "native-stubs",\n'
    printf '    "cSource": "native-stubs/pinvoke_stubs.c",\n'
    printf '    "cBytes": %s,\n' "$(file_size "$NATIVE_STUBS_DIR/pinvoke_stubs.c")"
    printf '    "cSha256": "%s",\n' "$(sha256 "$NATIVE_STUBS_DIR/pinvoke_stubs.c")"
    if [[ -f "$NATIVE_STUBS_DIR/pinvoke_stubs.h" ]]; then
        printf '    "header": "native-stubs/pinvoke_stubs.h",\n'
        printf '    "headerBytes": %s,\n' "$(file_size "$NATIVE_STUBS_DIR/pinvoke_stubs.h")"
        printf '    "headerSha256": "%s",\n' "$(sha256 "$NATIVE_STUBS_DIR/pinvoke_stubs.h")"
    else
        printf '    "header": null,\n'
        printf '    "headerBytes": null,\n'
        printf '    "headerSha256": null,\n'
    fi
    if [[ -f "$NATIVE_STUBS_DIR/pinvoke-report.json" ]]; then
        printf '    "report": "native-stubs/pinvoke-report.json",\n'
        printf '    "reportBytes": %s,\n' "$(file_size "$NATIVE_STUBS_DIR/pinvoke-report.json")"
        printf '    "reportSha256": "%s",\n' "$(sha256 "$NATIVE_STUBS_DIR/pinvoke-report.json")"
    else
        printf '    "report": null,\n'
        printf '    "reportBytes": null,\n'
        printf '    "reportSha256": null,\n'
    fi
    if [[ -n "$stub_count" ]]; then
        printf '    "stubCount": %s,\n' "$stub_count"
    else
        printf '    "stubCount": null,\n'
    fi
    if [[ -n "$stub_library_count" ]]; then
        printf '    "stubLibraryCount": %s,\n' "$stub_library_count"
    else
        printf '    "stubLibraryCount": null,\n'
    fi
    if [[ "$native_stubs_policy_source" == "generated-mgruntime" ]]; then
        printf '    "policy": "native-stubs-policy.json",\n'
        printf '    "policySource": "generated-mgruntime",\n'
        printf '    "policySha256": "%s",\n' "$(sha256 "$GENERATED_NATIVE_STUBS_POLICY")"
    elif [[ "$native_stubs_policy_source" == "explicit" ]]; then
        printf '    "policy": "%s",\n' "$(json_escape "$NATIVESTUBS_POLICY")"
        printf '    "policySource": "explicit",\n'
        printf '    "policySha256": "%s",\n' "$(sha256 "$NATIVESTUBS_POLICY")"
    else
        printf '    "policy": null,\n'
        printf '    "policySource": "default",\n'
        printf '    "policySha256": null,\n'
    fi
    printf '    "log": "native-stubs.log"\n'
    printf '  },\n'
    printf '  "overlayManagedMerged": %s,\n' "$( [[ -d "$PREPARE_DIR/overlay/managed" ]] && printf 'true' || printf 'false' )"
    printf '  "notes": [\n'
    printf '    "Game assembly patches are applied by StardewMAPI.Nx.GamePatcher.Cli to a copy of the prepared managed set; unmodified assemblies are carried through unchanged.",\n'
    printf '    "Newtonsoft.Json.dll is an optional companion target: it is patched only when present in the prepared managed set (the 1.6.15 desktop game ships none).",\n'
    printf '    "xTile.dll is a companion target (always present in the game managed set): the default xtile-draw-cache pass caches the per-tile TileSheet->Texture2D lookup in xTile.Display.XnaDisplayDevice.DrawTile, reads Tile.TileSheet/Tile.TileIndex once per tile, makes LoadTileSheet lazy (textures load on first draw with seasonal-prefix fallback; LoadTileSheets/updateSeasonalTileSheets no longer upload every location tilesheet) and adds PreloadTileSheets/GetLoadedTileSheets helpers; the patched xTile.dll is overlaid with Stardew Valley.dll and AOT-compiled.",\n'
    printf '    "The default content-cache pass hooks Game1.Draw(GameTime) to StardewMAPI.Nx.Diagnostics.ContentCacheHook.Tick() -> StardewMAPI.Nx.ModContent.ContentCacheTuning.Tick(...): on a location change it releases non-current tilesheets from the display device and preloads the current map; under newlib pressure (stmapi_mem_newlib_used_mb/_total_mb from src/native/main.c) or after enough released sheets it sweeps idle unreferenced Texture2D entries from Game1.content (weak-reference test; referenced assets are restored untouched; cache misses reload through SMAPI/Content Patcher). Knobs in aot_config.ini [mono] env: STARDEWMAPI_CONTENT_CACHE=0 disables it, STARDEWMAPI_CONTENT_CACHE_PCT/MAX/RELEASE/INTERVAL_MS/LOG tune it.",\n'
    printf '    "The mod Harmony patcher (when mod DLLs are staged) runs on the game-patched managed set; assemblies with no applied patches are copied through unchanged.",\n'
    printf '    "native-stubs/pinvoke_stubs.c is generated from the final patched managed set for the link stage (EXTRA_SOURCES); its stubs return 0 and are not runnable implementations.",\n'
    printf '    "When the mgruntime MonoGame.Framework.dll is swapped in, native-stubs-policy.json lists mgruntime as a real library so its 172 P/Invokes resolve against libmgruntime.a instead of being stubbed.",\n'
    printf '    "If monogame.mode is skipped the game desktop MonoGame.Framework.dll is kept; pass --monogame-dll with the mgruntime 3.8.6.1 Native build for the Switch link.",\n'
    printf '    "When --content-readers is set, GamePatcher runs the register-baked-content-readers pass (Game1::.ctor calls ContentReaderRegistration.Register()) and ContentReaders.dll is added to the patched managed set for the AOT stage.",\n'
    printf '    "When --content-root is set, GamePatcher runs the nsp-content-root pass: GameRunner..ctor uses the chosen root when STARDEWMAPI_NX_CONTENT_ROOT is set (NSP RomFS Content) and keeps \\"Content\\" otherwise (NRO/SD layout); LocalizedContentManager.GetContentRoot() returns /switch/StardewMAPI-nx/Content (SD mirror of ContentHashes.json).",\n'
    printf '    "When --zlib-saves is set, GamePatcher runs the compress-saves-zlib pass: StardewValley.SaveGame.getSaveEnumerator() writes the main save file as a zlib stream (Ionic.Zlib.ZlibStream.CompressBuffer, first byte 0x78, ~30x smaller) like the official Switch save; SaveGameInfo stays plain XML and SaveGame.TryReadSaveFile auto-detects zlib on load. Off by default until a hardware save+reload round-trip passes.",\n'
    printf '    "The compress-saves-zlib pass (zlibSaves.mode) is opt-in until hardware-verified; enable it with --zlib-saves once a save+reload round-trip on device has passed.",\n'
    printf '    "When --json-saves is set, GamePatcher runs the json-saves pass (mutually exclusive with --zlib-saves): SaveGame.getSaveEnumerator() writes the main save as SJ01+zlib typed JSON via SaveJsonCodec.Write, SaveGame.TryReadSaveFile reads it via SaveJsonCodec.Deserialize (plain-XML and zlib-XML saves still load through the XML fallback), SaveGameInfo stays plain XML, and SaveSerialization.dll is copied into the patched managed set for the AOT stage (jsonSaves.saveSerialization.mode generated when stage_patch ran stardewmapi-nx-save-json on the prepared game + mod DLLs, installed when --save-serialization supplied it). Off by default until a hardware save+reload round-trip passes.",\n'
    printf '    "When --save-timing is set, GamePatcher runs the diagnostic save-timing pass: StardewMAPI.Nx.Diagnostics.SaveTiming.Mark(string) calls print save-timing: <label> t=<ms>ms to stdout (launcher.log) at the save/load phase boundaries (save.main.xml.*, save.main.write.*, save.info.xml.*, save.rename.end, load.task.*, load.file.read.*, load.xml.deserialize.*, load.newgame.*, load.farmer.*, load.locations.*, load.done, load.menu.info.*). Diagnostic builds only; off by default.",\n'
    printf '    "The save-timing pass (saveTiming.mode) is a diagnostic aid; enable it with --save-timing for timing builds and leave it off for release builds.",\n'
    printf '    "When --switch-osk is set, GamePatcher runs the switch-osk pass: StardewMAPI.Nx.Diagnostics.OskBridge (P/Invoke mgruntime::stmapi_show_keyboard -> libnx swkbdShow in src/native/switch_osk.c, linked into the NRO next to main.o) is hooked into Game1.showTextEntry(TextBox), so text input fields open the Nintendo Switch system keyboard instead of the in-game TextEntryMenu; OK writes the text back and submits it, Cancel keeps the old text, and an unavailable native keyboard falls back to the in-game keyboard. Switch builds only: the launcher ELF must define stmapi_show_keyboard (check the linker map) and native-stubs must keep library mgruntime real-linked so the P/Invoke is not stubbed. Covers: name entries (farmer/farm/favorite thing on CharacterCustomization, pet/horse/child/animal names via NamingMenu, animal rename via AnimalQueryMenu, signs via TitleTextInputMenu), chat (ChatTextBox), number/seed entry (NumberSelectionMenu, AdvancedGameOptions) and options text boxes."\n'
    printf '  ]\n'
    printf '}\n'
} > "$SUMMARY_PATH"

log "Patched managed set: $PATCHED_MANAGED ($managed_dll_count DLLs, $gamepatched_assembly_count game-patched, $patched_target_count mod-patched target(s))"
log "patch stage complete: $OUTPUT_DIR"
log "manifest: $SUMMARY_PATH"
