#!/usr/bin/env bash
# Build the MonoGame DesktopVK (Vulkan) smoke NRO:mg-smoke.nro.
#
# Invoked by ../build.sh inside the stardewmapi-nx-toolchain container once
# out/libmgruntime.a, out/libSDL2.a and out/libFAudio.a exist. Can also be run
# directly inside that container:  MGRUNTIME_IN_CONTAINER=1 bash smoke/build_smoke.sh
#
# Steps (mirrors native/hello/build.sh):
#   1. dotnet build MonoGame.Framework.Native.csproj (netstandard2.1) -> MonoGame.Framework.dll
#   2. dotnet build smoke/App (net9.0) referencing it                -> mg-smoke.dll
#   3. ILLink trim mg-smoke.dll + MonoGame.Framework.dll + BCL
#   4. mono-aot-cross every trimmed DLL (full,static,direct-icalls,direct-pinvoke)
#   5. stage RomFS (DLLs + icudt77l.dat + aot_config.ini)
#   6. generate build/smoke/mono_symbols.h
#   7. compile main.c + shared/ + turbo libelf stubs
#   8. link AOT objects + libmgruntime.a + libSDL2.a + libFAudio.a + libvulkan.a + Mono/ICU
#   9. nacptool + elf2nro -> out/mg-smoke.nro
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

if [ -f /opt/devkitpro/devkita64.sh ]; then
    # shellcheck disable=SC1091
    . /opt/devkitpro/devkita64.sh
fi
PORTLIBS="${PORTLIBS:-$DEVKITPRO/portlibs/switch}"
export PATH="$DEVKITPRO/devkitA64/bin:$DEVKITPRO/tools/bin:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

MONO_NX_SDK="${MONO_NX_SDK:-/opt/mono-nx-sdk}"
MONO_NX_ROOT="$MONO_NX_SDK/dotnet_runtime"
ICU_NX_INSTALL_DIR="$MONO_NX_SDK/icu/libnx"
MONO_INC_DIR="$MONO_NX_ROOT/artifacts/bin/mono/libnx.arm64.Debug/include/mono-2.0"
MONO_DLL_DIR="$MONO_NX_ROOT/artifacts/bin/mono/libnx.arm64.Debug"
FRAMEWORK_DLL_DIR="$MONO_NX_ROOT/artifacts/bin/runtime/net9.0-libnx-Debug-arm64"
NATIVE_LIB_DIR="$MONO_NX_ROOT/artifacts/bin/native/net9.0-libnx-Debug-arm64"
MONO_LIB_DIR="$MONO_NX_ROOT/artifacts/obj/mono/libnx.arm64.Debug/out/lib"
ZLIB_LIB="$MONO_NX_ROOT/artifacts/obj/mono/libnx.arm64.Debug/_deps/fetchzlibng-build/libz.a"
ILLINK="$MONO_NX_ROOT/artifacts/bin/Mono.Linker/Debug/net9.0/illink.dll"
ILLINK_DESCRIPTORS="$MONO_NX_ROOT/src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml"
ILLINK_ATTRIBUTES="$MONO_NX_ROOT/src/mono/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.xml"
MONO_AOT_CROSS="$MONO_NX_ROOT/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross"
ICU_DAT="$ICU_NX_INSTALL_DIR/share/icu/77.1/icudt77l.dat"
SMOKE_AOT_FLAGS="${SMOKE_AOT_FLAGS:-full,static,direct-icalls,direct-pinvoke}"

for f in "$ILLINK" "$MONO_AOT_CROSS" "$ICU_DAT" "$MONO_INC_DIR/mono/jit/jit.h" \
         "$NATIVE_LIB_DIR/libSystem.Native.a" "$MONO_LIB_DIR/libmonosgen-2.0.a" "$ZLIB_LIB" \
         "$ROOT/out/libmgruntime.a" "$ROOT/out/libSDL2.a" "$ROOT/out/libFAudio.a" \
         "$ROOT/.cache/turbo/lib/libvulkan.a" "$ROOT/.cache/turbo/stubs/switch_elf_stubs.c"; do
    if [ ! -e "$f" ]; then
        echo "[mg-smoke] ERROR: missing input: $f" >&2
        exit 3
    fi
done

BUILD="$ROOT/build/smoke"
MGMANAGED="$ROOT/build/mgmanaged"
rm -rf "$BUILD"
mkdir -p "$BUILD/trimmed" "$BUILD/aot" "$BUILD/romfs" "$BUILD/objs" "$ROOT/out"

echo "[mg-smoke] dotnet: $(dotnet --version) (App uses smoke/global.json -> SDK 9.0.102)"

# --- 1. MonoGame.Framework.Native (DesktopVK managed assembly) --------------
if [ ! -f "$MGMANAGED/bin/Release/MonoGame.Framework.dll" ]; then
    echo "[mg-smoke] 1/9 dotnet build MonoGame.Framework.Native.csproj"
    dotnet build "$ROOT/build/src/MonoGame-3.8.6.1/MonoGame.Framework/MonoGame.Framework.Native.csproj" \
        -c Release -nologo -v:q \
        -p:BaseOutputPath="$MGMANAGED/bin/" -p:BaseIntermediateOutputPath="$MGMANAGED/obj/" \
        > "$BUILD/monogame-build.log" 2>&1 \
        || { echo "[mg-smoke] ERROR: MonoGame.Framework.Native build failed"; tail -30 "$BUILD/monogame-build.log" >&2; exit 1; }
fi
mkdir -p "$ROOT/smoke/App/lib"
cp "$MGMANAGED/bin/Release/MonoGame.Framework.dll" "$ROOT/smoke/App/lib/MonoGame.Framework.dll"

# --- 2. smoke app ------------------------------------------------------------
echo "[mg-smoke] 2/9 dotnet build smoke/App"
dotnet build "$ROOT/smoke/App/App.csproj" -c Debug -nologo -v:q \
    > "$BUILD/app-build.log" 2>&1 \
    || { echo "[mg-smoke] ERROR: smoke app build failed"; tail -30 "$BUILD/app-build.log" >&2; exit 1; }
SMOKE_DLL="$ROOT/smoke/App/bin/Debug/net9.0/mg-smoke.dll"
if [ ! -f "$SMOKE_DLL" ]; then
    echo "[mg-smoke] ERROR: $SMOKE_DLL missing after build" >&2
    exit 1
fi

# --- 3. ILLink trim ----------------------------------------------------------
echo "[mg-smoke] 3/9 ILLink trim"
dotnet "$ILLINK" \
    -x "$ILLINK_DESCRIPTORS" -x "$ILLINK_ATTRIBUTES" \
    --feature System.Resources.UseSystemResourceKeys true \
    -d "$MONO_DLL_DIR" -d "$FRAMEWORK_DLL_DIR" -d "$ROOT/smoke/App/lib" \
    --trim-mode link -out "$BUILD/trimmed" \
    -a "$SMOKE_DLL" > "$BUILD/illink.log" 2>&1 \
    || { echo "[mg-smoke] ERROR: ILLink failed"; tail -40 "$BUILD/illink.log" >&2; exit 1; }
echo "[mg-smoke]     trimmed DLLs: $(ls "$BUILD"/trimmed/*.dll | wc -l)"

# --- 4. mono-aot-cross every trimmed DLL -------------------------------------
echo "[mg-smoke] 4/9 mono-aot-cross ($SMOKE_AOT_FLAGS)"
AOT_LOG="$BUILD/aot/mono_aot.log"
: > "$AOT_LOG"
for file in "$BUILD"/trimmed/*.dll; do
    base="$(basename "$file")"
    echo "[mg-smoke]     AOT $base"
    "$MONO_AOT_CROSS" \
        --path="$BUILD/trimmed/" \
        --path="$MONO_DLL_DIR/" \
        --path="$FRAMEWORK_DLL_DIR/" \
        --aot="${SMOKE_AOT_FLAGS},outfile=$BUILD/aot/${base}.o,tool-prefix=aarch64-none-elf-" \
        "$file" >> "$AOT_LOG" 2>&1 \
        || { echo "[mg-smoke] ERROR: mono-aot-cross failed for $base"; tail -40 "$AOT_LOG" >&2; exit 1; }
    if [ ! -s "$BUILD/aot/${base}.o" ]; then
        echo "[mg-smoke] ERROR: no AOT object produced for $base" >&2
        exit 1
    fi
done

# --- 5. RomFS -----------------------------------------------------------------
echo "[mg-smoke] 5/9 staging RomFS"
cp "$BUILD"/trimmed/*.dll "$BUILD/romfs/"
cp "$ICU_DAT" "$BUILD/romfs/icudt77l.dat"
cp "$ROOT/smoke/aot_config.ini" "$BUILD/romfs/aot_config.ini"

# --- 6. mono_symbols.h ---------------------------------------------------------
echo "[mg-smoke] 6/9 generating build/smoke/mono_symbols.h"
sed -n "s/.*Linking symbol: '\([^']*\)'.*/\1/p" "$AOT_LOG" | sort -u > "$BUILD/aot-symbols.txt"
if [ ! -s "$BUILD/aot-symbols.txt" ]; then
    echo "[mg-smoke] ERROR: no 'Linking symbol' lines in $AOT_LOG" >&2
    exit 1
fi
{
    echo "/* Generated by native/mgruntime/smoke/build_smoke.sh from mono_aot.log. Do not edit. */"
    # CoreLib must be registered first.
    grep 'CoreLib' "$BUILD/aot-symbols.txt" | sed 's/^/STATIC_MONO_SYM(/; s/$/);/' || true
    grep -v 'CoreLib' "$BUILD/aot-symbols.txt" | sed 's/^/STATIC_MONO_SYM(/; s/$/);/' || true
} > "$BUILD/mono_symbols.h"
echo "[mg-smoke]     modules: $(wc -l < "$BUILD/aot-symbols.txt")"

# --- 7. launcher + shared + turbo stubs ---------------------------------------
echo "[mg-smoke] 7/9 compiling launcher"
ARCH_FLAGS=(-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE)
CFLAGS=(
    -g -Wall -Wextra -O2 -ffunction-sections -fdata-sections
    "${ARCH_FLAGS[@]}"
    -D__SWITCH__ -DU_DISABLE_RENAMING=1 -DDLSHIM_DISABLE=1
    -I"$BUILD" -I"$ROOT/smoke/shared"
    -I"$MONO_INC_DIR" -I"$ICU_NX_INSTALL_DIR/include"
    -I"$DEVKITPRO/libnx/include" -I"$PORTLIBS/include"
)
# main.c is our own C: keep -Wall -Wextra clean. The vendored mono-nx
# shared/ sources use devoptab callback signatures with intentionally unused
# parameters, so silence -Wunused-parameter there only.
CFLAGS_SHARED=("${CFLAGS[@]}" -Wno-unused-parameter)
CC="${CC:-aarch64-none-elf-gcc}"
"$CC" "${CFLAGS[@]}" -c "$ROOT/smoke/main.c" -o "$BUILD/objs/main.o"
"$CC" "${CFLAGS_SHARED[@]}" -c "$ROOT/smoke/shared/core.c" -o "$BUILD/objs/core.o"
"$CC" "${CFLAGS_SHARED[@]}" -c "$ROOT/smoke/shared/heap.c" -o "$BUILD/objs/heap.o"
"$CC" "${CFLAGS_SHARED[@]}" -c "$ROOT/smoke/shared/io_shims.c" -o "$BUILD/objs/io_shims.o"
"$CC" "${CFLAGS_SHARED[@]}" -c "$ROOT/smoke/shared/io_util.c" -o "$BUILD/objs/io_util.o"
"$CC" "${CFLAGS_SHARED[@]}" -c "$ROOT/smoke/shared/third_party/ini/ini.c" -o "$BUILD/objs/ini.o"
"$CC" "${CFLAGS_SHARED[@]}" -c "$ROOT/.cache/turbo/stubs/switch_elf_stubs.c" -o "$BUILD/objs/switch_elf_stubs.o"

# --- 8. link -------------------------------------------------------------------
echo "[mg-smoke] 8/9 linking build/smoke/mg-smoke.elf"
LDFLAGS=(
    -specs="$DEVKITPRO/libnx/switch.specs"
    -g "${ARCH_FLAGS[@]}"
    -Wl,-Map,"$BUILD/mg-smoke.map" -Wl,--gc-sections
    -L"$PORTLIBS/lib" -L"$DEVKITPRO/libnx/lib" -L"$ROOT/.cache/turbo/lib"
)
LIBS=(
    "$BUILD"/aot/*.o
    "$BUILD"/objs/*.o
    -Wl,--start-group
    "$ROOT/out/libmgruntime.a"
    "$ROOT/out/libSDL2.a"
    "$ROOT/out/libFAudio.a"
    -lvulkan -lexpat -lzstd -lz -lnx -lstdc++ -lm -pthread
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
    -Wl,--end-group
)
"$CC" "${LDFLAGS[@]}" "${LIBS[@]}" -o "$BUILD/mg-smoke.elf"

# --- 9. package ---------------------------------------------------------------
echo "[mg-smoke] 9/9 packaging out/mg-smoke.nro"
nacptool --create "StardewMAPI-nx MonoGame Vulkan Smoke" "StardewMAPI-nx" "1.0.0" "$BUILD/mg-smoke.nacp"
elf2nro "$BUILD/mg-smoke.elf" "$ROOT/out/mg-smoke.nro" --nacp="$BUILD/mg-smoke.nacp" --romfsdir="$BUILD/romfs"
aarch64-none-elf-size "$BUILD/mg-smoke.elf"
ls -l "$BUILD/mg-smoke.elf" "$BUILD/mg-smoke.nacp" "$ROOT/out/mg-smoke.nro"
sha256sum "$BUILD/mg-smoke.elf" "$ROOT/out/mg-smoke.nro"
echo "[mg-smoke] done: out/mg-smoke.nro ($(wc -c < "$ROOT/out/mg-smoke.nro" | tr -d '[:space:]') bytes)"
