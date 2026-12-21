#!/usr/bin/env bash
# Build the StardewMAPI-nx XmlSerializer AOT probe NRO (mono-nx SDK rel-3).
#
# Run from the host (Git Bash on Windows or Linux):
#   bash native/xml-probe/build.sh
#
# On the host this re-executes itself inside the pinned toolchain image
# (stardewmapi-nx-toolchain:20260219-rel3) with this directory mounted at /work.
# Inside the container it:
#   1. dotnet build App/App.csproj (net9.0) -> App/bin/Debug/net9.0/xml-probe.dll
#   2. ILLink trims xml-probe.dll + framework against the mono-nx SDK Debug BCL
#      (illink.descriptors.xml preserves the probe's serialized type graph;
#      System.Xml.XmlResolver.IsNetworkingEnabledByDefault=false trims the
#      XmlUrlResolver -> System.Net.* stack, whose OpenSSL P/Invokes are not in
#      the link set and are unused by the probe)
#   3. mono-aot-cross compiles every trimmed DLL (full,static,direct-icalls,direct-pinvoke)
#   4. Stages trimmed DLLs + icudt77l.dat + aot_config.ini into the RomFS
#   5. Generates build/mono_symbols.h from the mono-aot-cross logs
#   6. Compiles main.c + shared/ and links with Mono/ICU/native libs (MONO_AOT_MODE_FULL)
#   7. Packages out/xml-probe.nro with nacptool + elf2nro
#
# Environment overrides (container side; all optional):
#   MONO_NX_SDK              default /opt/mono-nx-sdk
#   XMLPROBE_AOT_FLAGS       --aot= options without outfile/tool-prefix
#                            default full,static,direct-icalls,direct-pinvoke
#   XMLPROBE_DOTNET_PROPS    extra `dotnet build` arguments, e.g.
#                            "-p:DefineConstants=XMLPROBE_FORCE_REFLECTION"
#   XMLPROBE_ILLINK_FEATURE  link-time feature switch, e.g.
#                            "System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported=false"
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [ ! -d /opt/mono-nx-sdk ]; then
    # Host side: run inside the pinned toolchain image.
    if command -v cygpath >/dev/null 2>&1; then
        HOST_DIR="$(cygpath -m "$SCRIPT_DIR")"
    else
        HOST_DIR="$SCRIPT_DIR"
    fi
    IMAGE="${STARDEWMAPI_NX_TOOLCHAIN_IMAGE:-stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023}"
    echo "[xml-probe] host: launching $IMAGE with $HOST_DIR mounted at /work"
    # Forward the optional build overrides into the container (docker run does not inherit them).
    ENV_ARGS=()
    for var in XMLPROBE_AOT_FLAGS XMLPROBE_DOTNET_PROPS XMLPROBE_ILLINK_FEATURE MONO_NX_SDK; do
        if [ -n "${!var:-}" ]; then
            ENV_ARGS+=(-e "$var=${!var}")
        fi
    done
    MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
        "${ENV_ARGS[@]}" \
        -v "$HOST_DIR:/work" -w /work "$IMAGE" \
        /bin/bash /work/build.sh
    status=$?
    if [ "$status" -ne 0 ]; then
        echo "[xml-probe] ERROR: container build failed (exit $status)" >&2
        exit "$status"
    fi
    NRO_PATH="$SCRIPT_DIR/out/xml-probe.nro"
    if [ ! -f "$NRO_PATH" ]; then
        echo "[xml-probe] ERROR: expected output not found: $NRO_PATH" >&2
        exit 1
    fi
    echo "[xml-probe] built: $NRO_PATH ($(wc -c < "$NRO_PATH" | tr -d '[:space:]') bytes)"
    exit 0
fi

# ---------------------------------------------------------------------------
# Container side.
# ---------------------------------------------------------------------------
cd "$SCRIPT_DIR"

if [ -f /opt/devkitpro/devkita64.sh ]; then
    # shellcheck disable=SC1091
    . /opt/devkitpro/devkita64.sh
fi

MONO_NX_SDK="${MONO_NX_SDK:-/opt/mono-nx-sdk}"
MONO_NX_ROOT="$MONO_NX_SDK/dotnet_runtime"
# SDK configuration folder: Release (v9.0.23 Release+LLVM SDK, default when
# present) or Debug (legacy rel-3 SDK); MONO_NX_CONFIG=Release|Debug overrides.
case "${MONO_NX_CONFIG:-auto}" in
    Release|Debug) ;;
    auto)
        if [ -d "$MONO_NX_ROOT/artifacts/bin/runtime/net9.0-libnx-Release-arm64" ]; then MONO_NX_CONFIG=Release; else MONO_NX_CONFIG=Debug; fi
        ;;
    *) echo "[xml-probe] ERROR: MONO_NX_CONFIG must be Release, Debug or auto" >&2; exit 2 ;;
esac
ICU_NX_INSTALL_DIR="$MONO_NX_SDK/icu/libnx"
MONO_INC_DIR="$MONO_NX_ROOT/artifacts/bin/mono/libnx.arm64.$MONO_NX_CONFIG/include/mono-2.0"
MONO_DLL_DIR="$MONO_NX_ROOT/artifacts/bin/mono/libnx.arm64.$MONO_NX_CONFIG"
FRAMEWORK_DLL_DIR="$MONO_NX_ROOT/artifacts/bin/runtime/net9.0-libnx-$MONO_NX_CONFIG-arm64"
NATIVE_LIB_DIR="$MONO_NX_ROOT/artifacts/bin/native/net9.0-libnx-$MONO_NX_CONFIG-arm64"
MONO_LIB_DIR="$MONO_NX_ROOT/artifacts/obj/mono/libnx.arm64.$MONO_NX_CONFIG/out/lib"
ZLIB_LIB="$MONO_NX_ROOT/artifacts/obj/mono/libnx.arm64.$MONO_NX_CONFIG/_deps/fetchzlibng-build/libz.a"
ILLINK="$MONO_NX_ROOT/artifacts/bin/Mono.Linker/$MONO_NX_CONFIG/net9.0/illink.dll"
ILLINK_DESCRIPTORS="$MONO_NX_ROOT/src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml"
ILLINK_ATTRIBUTES="$MONO_NX_ROOT/src/mono/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.xml"
MONO_AOT_CROSS="$MONO_NX_ROOT/artifacts/bin/mono/linux.x64.$MONO_NX_CONFIG/cross/linux-x64/libnx-arm64/mono-aot-cross"
ICU_DAT="$ICU_NX_INSTALL_DIR/share/icu/77.1/icudt77l.dat"
XMLPROBE_AOT_FLAGS="${XMLPROBE_AOT_FLAGS:-full,static,direct-icalls,direct-pinvoke}"

PORTLIBS="${PORTLIBS:-$DEVKITPRO/portlibs/switch}"
export PATH="$DEVKITPRO/devkitA64/bin:$DEVKITPRO/tools/bin:$PATH"

for f in "$ILLINK" "$MONO_AOT_CROSS" "$ICU_DAT" "$MONO_INC_DIR/mono/jit/jit.h" \
         "$NATIVE_LIB_DIR/libSystem.Native.a" "$MONO_LIB_DIR/libmonosgen-2.0.a" "$ZLIB_LIB" \
         illink.descriptors.xml; do
    if [ ! -e "$f" ]; then
        echo "[xml-probe] ERROR: missing file: $f" >&2
        exit 3
    fi
done

rm -rf build out
mkdir -p build/trimmed build/aot build/romfs out

echo "[xml-probe] dotnet: $(dotnet --version)"
echo "[xml-probe] 1/7 dotnet build App/App.csproj"
# shellcheck disable=SC2086
dotnet build App/App.csproj -c Debug -nologo -v:q ${XMLPROBE_DOTNET_PROPS:-}

echo "[xml-probe] 2/7 ILLink trim"
ILLINK_FEATURE_ARGS=()
if [ -n "${XMLPROBE_ILLINK_FEATURE:-}" ]; then
    feature_name="${XMLPROBE_ILLINK_FEATURE%%=*}"
    feature_value="${XMLPROBE_ILLINK_FEATURE#*=}"
    if [ "$feature_name" = "$XMLPROBE_ILLINK_FEATURE" ] || [ -z "$feature_value" ]; then
        echo "[xml-probe] ERROR: XMLPROBE_ILLINK_FEATURE must be Name=true|false" >&2
        exit 3
    fi
    echo "[xml-probe]     feature switch: $feature_name=$feature_value"
    ILLINK_FEATURE_ARGS=(--feature "$feature_name" "$feature_value")
fi
dotnet "$ILLINK" \
    -x "$ILLINK_DESCRIPTORS" -x "$ILLINK_ATTRIBUTES" \
    -x illink.descriptors.xml \
    --feature System.Resources.UseSystemResourceKeys true \
    --feature System.Xml.XmlResolver.IsNetworkingEnabledByDefault false \
    "${ILLINK_FEATURE_ARGS[@]}" \
    -d "$MONO_DLL_DIR" -d "$FRAMEWORK_DLL_DIR" -d App/bin/Debug/net9.0 \
    --trim-mode link \
    -out build/trimmed \
    -a App/bin/Debug/net9.0/xml-probe.dll > build/illink.log 2>&1 || { tail -40 build/illink.log >&2; exit 1; }
echo "[xml-probe]     trimmed DLLs: $(ls build/trimmed/*.dll | wc -l)"

echo "[xml-probe] 3/7 mono-aot-cross ($XMLPROBE_AOT_FLAGS)"
AOT_LOG="build/aot/mono_aot.log"
AOT_TIMES="build/aot/aot-times.txt"
: > "$AOT_LOG"
: > "$AOT_TIMES"
for file in build/trimmed/*.dll; do
    base="$(basename "$file")"
    echo "[xml-probe]     AOT $base"
    aot_start=$(date +%s)
    "$MONO_AOT_CROSS" \
        --path=build/trimmed/ \
        --path="$MONO_DLL_DIR/" \
        --path="$FRAMEWORK_DLL_DIR/" \
        --aot="${XMLPROBE_AOT_FLAGS},outfile=build/aot/${base}.o,tool-prefix=aarch64-none-elf-" \
        "$file" >> "$AOT_LOG" 2>&1 || { echo "[xml-probe] ERROR: mono-aot-cross failed for $base"; tail -40 "$AOT_LOG" >&2; exit 1; }
    aot_end=$(date +%s)
    if [ ! -s "build/aot/${base}.o" ]; then
        echo "[xml-probe] ERROR: no AOT object produced for $base" >&2
        exit 1
    fi
    printf '%s\t%s\n' "$((aot_end - aot_start))" "$base" >> "$AOT_TIMES"
done

echo "[xml-probe] 4/7 staging RomFS"
cp build/trimmed/*.dll build/romfs/
cp "$ICU_DAT" build/romfs/icudt77l.dat
cp aot_config.ini build/romfs/aot_config.ini

echo "[xml-probe] 5/7 generating build/mono_symbols.h"
sed -n "s/.*Linking symbol: '\([^']*\)'.*/\1/p" "$AOT_LOG" | sort -u > build/aot-symbols.txt
if [ ! -s build/aot-symbols.txt ]; then
    echo "[xml-probe] ERROR: no 'Linking symbol' lines in $AOT_LOG" >&2
    exit 1
fi
{
    echo "/* Generated by native/xml-probe/build.sh from build/aot/mono_aot.log. Do not edit. */"
    # CoreLib must be registered first.
    grep 'CoreLib' build/aot-symbols.txt | sed 's/^/STATIC_MONO_SYM(/; s/$/);/' || true
    grep -v 'CoreLib' build/aot-symbols.txt | sed 's/^/STATIC_MONO_SYM(/; s/$/);/' || true
} > build/mono_symbols.h
echo "[xml-probe]     modules: $(wc -l < build/aot-symbols.txt)"

echo "[xml-probe] 6/7 compiling launcher"
CFLAGS=(
    -g -Wall -O2 -ffunction-sections
    -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE
    -D__SWITCH__ -DU_DISABLE_RENAMING=1 -DDLSHIM_DISABLE=1
    -Ibuild -Ishared
    -I"$MONO_INC_DIR" -I"$ICU_NX_INSTALL_DIR/include"
    -I"$DEVKITPRO/libnx/include" -I"$PORTLIBS/include"
)
LDFLAGS=(
    -specs="$DEVKITPRO/libnx/switch.specs"
    -g -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE
    -Wl,-Map,build/xml-probe.map
    -L"$PORTLIBS/lib" -L"$DEVKITPRO/libnx/lib"
)
LIBS=(
    build/aot/*.o
    "$NATIVE_LIB_DIR/libSystem.IO.Compression.Native.a"
    "$NATIVE_LIB_DIR/libSystem.Globalization.Native.a"
    "$NATIVE_LIB_DIR/libSystem.Native.a"
    "$ICU_NX_INSTALL_DIR/lib/libicui18n.a"
    "$ICU_NX_INSTALL_DIR/lib/libicuuc.a"
    "$ICU_NX_INSTALL_DIR/lib/libicudata.a"
    "$MONO_LIB_DIR/libmonosgen-2.0.a"
    "$MONO_LIB_DIR/libmono-component-debugger-stub-static.a"
    "$MONO_LIB_DIR/libmono-component-diagnostics_tracing-stub-static.a"
    "$MONO_LIB_DIR/libmono-component-hot_reload-stub-static.a"
    "$MONO_LIB_DIR/libmono-component-marshal-ilgen-static.a"
    "$ZLIB_LIB"
    -pthread -lnx -lm -lstdc++
)
aarch64-none-elf-gcc "${CFLAGS[@]}" \
    main.c shared/core.c shared/heap.c shared/io_shims.c shared/io_util.c shared/third_party/ini/ini.c \
    "${LDFLAGS[@]}" "${LIBS[@]}" -o build/xml-probe.elf

echo "[xml-probe] 7/7 packaging out/xml-probe.nro"
nacptool --create "StardewMAPI-nx XML Probe" "StardewMAPI-nx" "1.0.0" build/xml-probe.nacp
elf2nro build/xml-probe.elf out/xml-probe.nro --nacp=build/xml-probe.nacp --romfsdir=build/romfs

ls -l build/xml-probe.elf build/xml-probe.nacp out/xml-probe.nro
echo "[xml-probe] done: out/xml-probe.nro ($(wc -c < out/xml-probe.nro | tr -d '[:space:]') bytes)"
