# StardewMAPI-nx native launcher Makefile (Nintendo Switch homebrew NRO).
#
# Contract with scripts/stage_link.sh (see README.md for the full table):
#   Inputs:  TARGET, APP_TITLE, APP_AUTHOR, APP_VERSION, MONO_NX_SDK,
#            MONO_NX_ROOT, AOT_DIR, AOT_OBJECTS, AOT_HEADER, ROMFS_DIR/ROMFS,
#            OVERLAY_DIR, NATIVE_OVERLAY_DIR, OUT_DIR, BUILD_DIR, optional
#            ICON, DEVKITPRO, PORTLIBS, CROSS.
#   Build info (optional; empty -> "unknown" in the launcher log):
#            BUILD_INFO_APP_VERSION, BUILD_INFO_MONO_NX_SDK_RELEASE,
#            BUILD_INFO_MONO_NX_SDK_COMMIT, BUILD_INFO_DOTNET_VERSION,
#            BUILD_INFO_DOTNET_COMMIT, BUILD_INFO_MONOGAME_VERSION,
#            BUILD_INFO_MONOGAME_SHA256, BUILD_INFO_SDL2_VERSION,
#            BUILD_INFO_FAUDIO_VERSION, BUILD_INFO_VULKAN_VERSION,
#            BUILD_INFO_TURBO_VERSION, BUILD_INFO_TURBO_VARIANT,
#            BUILD_INFO_MESA_VERSION, BUILD_INFO_LIBNX_VERSION
#            (stage_link.sh passes all but APP_VERSION/SDL2, which are
#            derived here).
#   Outputs: $(OUT_DIR)/$(TARGET).nro   (elf2nro: HOMEBREW 0x0, NRO0 0x10)
#            $(OUT_DIR)/$(TARGET).elf   (aarch64 ELF, static PIE)
#            $(OUT_DIR)/$(TARGET).map   (GNU ld map)
#            $(BUILD_DIR)/$(TARGET).nacp
#
# Optional hooks (CLI variables or environment; stage_link.sh forwards the
# ones listed in its hook loop):
#   DEFAULT_ASSEMBLY, LAUNCHER_LOG
#                          literal overrides for default_assembly / file_io_redirect
#                          in a generated romfs:/aot_config.ini (template,
#                          NATIVE_OVERLAY_DIR/aot_config.ini, or an externally
#                          staged config when overrides are given). The staged
#                          config is regenerated when the source/overrides change
#                          (tracked by $(BUILD_DIR)/aot_config.stamp); '&', '|',
#                          quotes etc. in the values are written literally.
#   ALLOW_DEFAULT_ASSEMBLY_OVERRIDE=1
#                          bypass the safety check that refuses to set a
#                          default_assembly other than /BakedMods.dll when the
#                          staged RomFS contains BakedMods.dll (baked build).
#                          LAUNCHER_LOG may contain strftime tokens (the
#                          template default is a per-run dated file under
#                          logs/launcher/); the launcher expands them at start-up.
#   EXTRA_SOURCES          extra C sources (e.g. P/Invoke stubs) compiled with
#                          the launcher flags and linked into the NRO.
#   EXTRA_CFLAGS           extra compiler flags (e.g. -I include dirs).
#   EXTRA_LDFLAGS          extra linker flags.
#   EXTRA_LIBS             extra archives/libraries placed inside the link
#                          group (after the mono/ICU/native libs).
#   MGRUNTIME_LIB_DIR      MonoGame DesktopVK static runtime dir containing
#   MGRUNTIME_INCLUDE_DIR  libmgruntime.a, libSDL2.a and libFAudio.a; adds
#                          -L/-I and links the three archives.
#   VULKAN_LIB_DIR         turbo-switch-vulkan dir containing libvulkan.a;
#   VULKAN_HEADERS_DIR     Khronos Vulkan-Headers root; adds -L/-I and links
#                          -lvulkan -lexpat -lzstd.
#   AOT_METHOD_TABLES      default 1: places the AOT objects' .data.rel.ro
#                          method tables in .mono_aot_method_tables before
#                          .rodata (aot-method-tables.ld + a generated -specs
#                          wrapper) so R_AARCH64_CALL26 method calls stay in
#                          range for large AOT sets. 0 links without it.
#   BCL_NATIVE_STUBS       default 1: compiles and links stubs/bcl_native_stubs.c
#                          (weak zero-return stubs for BCL-native symbols the
#                          mono-nx SDK archives do not define). 0 disables them.
#
# The recipe follows the verified native/hello/build.sh link order (mono-nx
# SDK rel-3): AOT objects, System.*.Native, ICU, libmonosgen-2.0, mono
# component stubs, zlib, then libnx/libm/libstdc++.

SHELL := /bin/bash

NATIVE_DIR ?= $(patsubst %/,%,$(dir $(abspath $(lastword $(MAKEFILE_LIST)))))

TARGET ?= StardewMAPI-nx
APP_TITLE ?= StardewMAPI-nx
APP_AUTHOR ?= StardewMAPI-nx contributors
APP_VERSION ?= 0.0.0-dev

MONO_NX_SDK ?= /opt/mono-nx-sdk
MONO_NX_ROOT ?= $(MONO_NX_SDK)/dotnet_runtime
DEVKITPRO ?= /opt/devkitpro
PORTLIBS ?= $(DEVKITPRO)/portlibs/switch
CROSS ?= aarch64-none-elf-
CC := $(CROSS)gcc

AOT_DIR ?= $(abspath $(NATIVE_DIR)/../../build/aot)
AOT_OBJECTS ?= $(AOT_DIR)/obj
AOT_HEADER ?= $(AOT_DIR)/mono_aot_modules.h

BUILD_DIR ?= $(NATIVE_DIR)/build
OUT_DIR ?= $(NATIVE_DIR)/out
ROMFS_DIR ?= $(BUILD_DIR)/romfs
ROMFS ?= $(ROMFS_DIR)
ifneq ($(strip $(ROMFS)),$(strip $(ROMFS_DIR)))
ROMFS_DIR := $(ROMFS)
endif

OVERLAY_DIR ?=
NATIVE_OVERLAY_DIR ?=
ICON ?=
DEFAULT_ASSEMBLY ?=
LAUNCHER_LOG ?=

# Metadata and hook values come from stage_link.sh/CLI command-line variables.
# Do not export them into recipe environments: GNU make expands recursive
# command-line variables while building the child environment, so an
# APP_VERSION='1$(shell ...)' value would execute before any recipe runs.
unexport APP_TITLE APP_AUTHOR APP_VERSION ICON DEFAULT_ASSEMBLY LAUNCHER_LOG

# Validate APP_TITLE/APP_AUTHOR/APP_VERSION without expanding them first
# ($(value ...) returns the raw recursive value, so $(shell ...) inside a
# crafted value cannot run during validation). Only letters, digits, space and
# harmless punctuation are accepted; $, quotes, backticks, backslashes and
# control characters are rejected before BUILD_INFO_CFLAGS or nacptool can
# expand them.
NATIVE_META_BAD = $(filter bad,$(shell v='$(subst ','\'',$(value $(1)))'; if [ -z "$$v" ] || [ "$$(printf '%s' "$$v" | wc -l)" -ne 0 ] || ! printf '%s' "$$v" | grep -Eq '^[ A-Za-z0-9._+~:@,&-]+$$'; then echo bad; else echo ok; fi))
$(if $(call NATIVE_META_BAD,APP_TITLE),$(error APP_TITLE has forbidden characters; use letters, digits, spaces and ._+~:@,&-))
$(if $(call NATIVE_META_BAD,APP_AUTHOR),$(error APP_AUTHOR has forbidden characters; use letters, digits, spaces and ._+~:@,&-))
$(if $(call NATIVE_META_BAD,APP_VERSION),$(error APP_VERSION has forbidden characters; use letters, digits, spaces and ._+~:@,&-))

# Optional link hooks (see header).
EXTRA_SOURCES ?=
EXTRA_CFLAGS ?=
EXTRA_LDFLAGS ?=
EXTRA_LIBS ?=
MGRUNTIME_LIB_DIR ?=
MGRUNTIME_INCLUDE_DIR ?=
VULKAN_LIB_DIR ?=
VULKAN_HEADERS_DIR ?=
AOT_METHOD_TABLES ?= 1
BCL_NATIVE_STUBS ?= 1

# mono-nx SDK layout. Configuration folder: Release (v9.0.23 Release+LLVM SDK,
# default) or Debug (legacy rel-3 SDK). MONO_NX_CONFIG=auto resolves Release
# when the Release runtime archive exists in the SDK tree, else Debug;
# stage_link.sh passes the resolved value explicitly.
MONO_NX_CONFIG ?= auto
ifeq ($(strip $(MONO_NX_CONFIG)),auto)
ifneq ($(wildcard $(MONO_NX_ROOT)/artifacts/obj/mono/libnx.arm64.Release/out/lib/libmonosgen-2.0.a),)
MONO_NX_SDK_CONFIG := Release
else
MONO_NX_SDK_CONFIG := Debug
endif
else
MONO_NX_SDK_CONFIG := $(strip $(MONO_NX_CONFIG))
endif

# Build info: component versions logged by build_info.c at launcher start-up
# ("stardewmapi-nx: build info: ..." lines in the per-run launcher log).
# scripts/stage_link.sh resolves them from the staged inputs/toolchain and
# passes BUILD_INFO_<NAME>=... (see README.md); a direct make invocation
# (fixture builds) leaves them empty and the launcher logs "unknown". Values
# are embedded as string literals with -DNAME='"value"' and must not contain
# single quotes. SDL2 and APP_VERSION are derived here.
BUILD_INFO_APP_VERSION ?= $(APP_VERSION)
BUILD_INFO_MONO_NX_SDK_RELEASE ?=
BUILD_INFO_MONO_NX_SDK_COMMIT ?=
BUILD_INFO_DOTNET_VERSION ?=
BUILD_INFO_DOTNET_COMMIT ?=
BUILD_INFO_MONOGAME_VERSION ?=
BUILD_INFO_MONOGAME_SHA256 ?=
BUILD_INFO_FAUDIO_VERSION ?=
BUILD_INFO_VULKAN_VERSION ?=
BUILD_INFO_TURBO_VERSION ?=
BUILD_INFO_TURBO_VARIANT ?=
BUILD_INFO_MESA_VERSION ?=
BUILD_INFO_LIBNX_VERSION ?=
BUILD_INFO_SDL2_VERSION ?= $(shell f="$(PORTLIBS)/include/SDL2/SDL_version.h"; [ -f "$$f" ] && awk '$$1 == "#define" && $$2 ~ /^SDL_(MAJOR_VERSION|MINOR_VERSION|PATCHLEVEL)$$/ { printf "%s%s", sep, $$3; sep="." }' "$$f")
BUILD_INFO_CFLAGS := \
	-DSTARDEWMAPI_BUILD_APP_VERSION='"$(BUILD_INFO_APP_VERSION)"' \
	-DSTARDEWMAPI_BUILD_MONO_NX_SDK_RELEASE='"$(BUILD_INFO_MONO_NX_SDK_RELEASE)"' \
	-DSTARDEWMAPI_BUILD_MONO_NX_SDK_CONFIG='"$(MONO_NX_SDK_CONFIG)"' \
	-DSTARDEWMAPI_BUILD_MONO_NX_SDK_COMMIT='"$(BUILD_INFO_MONO_NX_SDK_COMMIT)"' \
	-DSTARDEWMAPI_BUILD_DOTNET_VERSION='"$(BUILD_INFO_DOTNET_VERSION)"' \
	-DSTARDEWMAPI_BUILD_DOTNET_COMMIT='"$(BUILD_INFO_DOTNET_COMMIT)"' \
	-DSTARDEWMAPI_BUILD_MONOGAME_VERSION='"$(BUILD_INFO_MONOGAME_VERSION)"' \
	-DSTARDEWMAPI_BUILD_MONOGAME_SHA256='"$(BUILD_INFO_MONOGAME_SHA256)"' \
	-DSTARDEWMAPI_BUILD_SDL2_VERSION='"$(BUILD_INFO_SDL2_VERSION)"' \
	-DSTARDEWMAPI_BUILD_FAUDIO_VERSION='"$(BUILD_INFO_FAUDIO_VERSION)"' \
	-DSTARDEWMAPI_BUILD_VULKAN_VERSION='"$(BUILD_INFO_VULKAN_VERSION)"' \
	-DSTARDEWMAPI_BUILD_TURBO_VERSION='"$(BUILD_INFO_TURBO_VERSION)"' \
	-DSTARDEWMAPI_BUILD_TURBO_VARIANT='"$(BUILD_INFO_TURBO_VARIANT)"' \
	-DSTARDEWMAPI_BUILD_MESA_VERSION='"$(BUILD_INFO_MESA_VERSION)"' \
	-DSTARDEWMAPI_BUILD_LIBNX_VERSION='"$(BUILD_INFO_LIBNX_VERSION)"'
ifneq ($(strip $(MGRUNTIME_LIB_DIR)),)
BUILD_INFO_CFLAGS += -DSTARDEWMAPI_BUILD_HAVE_FAUDIO=1
endif

ICU_NX_INSTALL_DIR := $(MONO_NX_SDK)/icu/libnx
MONO_INC_DIR := $(MONO_NX_ROOT)/artifacts/bin/mono/libnx.arm64.$(MONO_NX_SDK_CONFIG)/include/mono-2.0
# Managed framework TFM folder: net10.0 when the SDK ships the .NET 10 runtime
# framework directory (net10 Release SDK), else net9.0 (v9.0.23 / rel-3 SDK).
MONO_NX_TFM := $(if $(wildcard $(MONO_NX_ROOT)/artifacts/bin/runtime/net10.0-libnx-$(MONO_NX_SDK_CONFIG)-arm64/System.Collections.dll),net10.0,net9.0)
NATIVE_LIB_DIR := $(MONO_NX_ROOT)/artifacts/bin/native/$(MONO_NX_TFM)-libnx-$(MONO_NX_SDK_CONFIG)-arm64
MONO_LIB_DIR := $(MONO_NX_ROOT)/artifacts/obj/mono/libnx.arm64.$(MONO_NX_SDK_CONFIG)/out/lib
ZLIB_LIB := $(MONO_NX_ROOT)/artifacts/obj/mono/libnx.arm64.$(MONO_NX_SDK_CONFIG)/_deps/fetchzlibng-build/libz.a

SDK_REQUIRED := \
	$(MONO_INC_DIR)/mono/jit/jit.h \
	$(NATIVE_LIB_DIR)/libSystem.Native.a \
	$(NATIVE_LIB_DIR)/libSystem.Globalization.Native.a \
	$(NATIVE_LIB_DIR)/libSystem.IO.Compression.Native.a \
	$(MONO_LIB_DIR)/libmonosgen-2.0.a \
	$(MONO_LIB_DIR)/libmono-component-debugger-stub-static.a \
	$(MONO_LIB_DIR)/libmono-component-diagnostics_tracing-stub-static.a \
	$(MONO_LIB_DIR)/libmono-component-hot_reload-stub-static.a \
	$(MONO_LIB_DIR)/libmono-component-marshal-ilgen-static.a \
	$(ZLIB_LIB) \
	$(ICU_NX_INSTALL_DIR)/include/unicode/utypes.h \
	$(ICU_NX_INSTALL_DIR)/lib/libicui18n.a \
	$(ICU_NX_INSTALL_DIR)/lib/libicuuc.a \
	$(ICU_NX_INSTALL_DIR)/lib/libicudata.a

ARCH_FLAGS := -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE
BASE_CFLAGS := -g -O2 -std=gnu17 -ffunction-sections -fdata-sections \
	$(ARCH_FLAGS) -D__SWITCH__ -DU_DISABLE_RENAMING=1 -DDLSHIM_DISABLE=1
# Our launcher sources are kept warning-clean under -Wall -Wextra -Wpedantic.
# The verbatim exelix11/mono-nx shared/ helpers disable unused-parameter only.
LAUNCHER_CFLAGS := $(BASE_CFLAGS) -Wall -Wextra -Wpedantic $(BUILD_INFO_CFLAGS)
SHARED_CFLAGS := $(BASE_CFLAGS) -Wall -Wextra -Wno-unused-parameter

INCLUDES := \
	-I$(NATIVE_DIR) \
	-I$(NATIVE_DIR)/shared \
	-I$(dir $(AOT_HEADER))
# Third-party headers (libnx, mono, ICU, portlibs) are system headers: they are
# included with -isystem so -Wall -Wextra -Wpedantic only diagnoses our sources.
SYSTEM_INCLUDES := \
	-isystem $(MONO_INC_DIR) \
	-isystem $(ICU_NX_INSTALL_DIR)/include \
	-isystem $(DEVKITPRO)/libnx/include \
	-isystem $(PORTLIBS)/include

CONDITIONAL_INCLUDES :=
CONDITIONAL_LDFLAGS :=
CONDITIONAL_LIBS :=
NATIVE_OVERLAY_OBJS :=
NATIVE_OVERLAY_LIBS :=
ifneq ($(strip $(NATIVE_OVERLAY_DIR)),)
CONDITIONAL_INCLUDES += -I$(NATIVE_OVERLAY_DIR)
NATIVE_OVERLAY_OBJS := $(wildcard $(NATIVE_OVERLAY_DIR)/*.o)
NATIVE_OVERLAY_LIBS := $(wildcard $(NATIVE_OVERLAY_DIR)/*.a)
endif
ifneq ($(strip $(MGRUNTIME_INCLUDE_DIR)),)
CONDITIONAL_INCLUDES += -I$(MGRUNTIME_INCLUDE_DIR)
endif
ifneq ($(strip $(MGRUNTIME_LIB_DIR)),)
CONDITIONAL_LDFLAGS += -L$(MGRUNTIME_LIB_DIR)
CONDITIONAL_LIBS += \
	$(MGRUNTIME_LIB_DIR)/libmgruntime.a \
	$(MGRUNTIME_LIB_DIR)/libSDL2.a \
	$(MGRUNTIME_LIB_DIR)/libFAudio.a
endif
ifneq ($(strip $(VULKAN_HEADERS_DIR)),)
CONDITIONAL_INCLUDES += -I$(VULKAN_HEADERS_DIR)/include
endif
ifneq ($(strip $(VULKAN_LIB_DIR)),)
CONDITIONAL_LDFLAGS += -L$(VULKAN_LIB_DIR)
CONDITIONAL_LIBS += -lvulkan -lexpat -lzstd
endif
# Native image codec bridges for ModContentImages (src/native/webp_bridge.c,
# png_bridge.c): libwebp and libpng16 from devkitPro portlibs, linked statically
# into the launcher/NRO; libpng uses the portlibs zlib (PORTLIB_ZLIB) linked in
# the same group.
CONDITIONAL_LIBS += -lwebp -lpng16

# AOT method tables: mono-aot-cross encodes method addresses as CALL26
# displacements. libnx switch.ld puts the AOT objects' .data.rel.ro (the
# method tables) in the RELRO data segment after .text + .rodata, which is
# beyond +/-128 MiB of .text for the full Stardew Valley AOT set. Two layers:
#   - scripts/stage_aot.sh renames each AOT object's .data.rel.ro table to
#     .text.mono_aot_tables, so switch.ld's .text rule places it right after
#     the module's own code (direct entries within the module span; no 128 MiB
#     total-.text limit, no runtime change; docs/research/call26-mitigation.md).
#   - for older object sets that still carry .data.rel.ro, the augmenting
#     script aot-method-tables.ld moves the tables into
#     .mono_aot_method_tables before .rodata; a -specs wrapper (generated from
#     aot-method-tables.specs with the absolute .ld path) is required so
#     binutils 2.45 sees the augmenting -T before switch.ld (INSERT BEFORE
#     fails when the augmenting script follows the main linker script).
AOT_METHOD_TABLES_LD_BASE := $(NATIVE_DIR)/aot-method-tables.ld
AOT_METHOD_TABLES_LLVM_LD := $(NATIVE_DIR)/aot-method-tables-llvm.ld
AOT_METHOD_TABLES_SPECS_TEMPLATE := $(NATIVE_DIR)/aot-method-tables.specs
AOT_METHOD_TABLES_SPECS := $(BUILD_DIR)/aot-method-tables.specs
AOT_METHOD_TABLES_SPECS_DEP :=
AOT_METHOD_TABLES_LD := $(AOT_METHOD_TABLES_LD_BASE)
AOT_METHOD_TABLES_LD_DEPS := $(AOT_METHOD_TABLES_LD_BASE)
AOT_METHOD_TABLES_LD_TARGET :=
# Opt-in LLVM AOT (scripts/stage_aot.sh --llvm) emits a *-llvm.o sidecar next
# to every LLVM-compiled main object. Modules compiled with the standard Mono
# AOT backend as an LLVM fallback (llvm.fallbackModules in aot-manifest.json,
# file names starting with a digit such as 0Harmony.dll) have no sidecar and
# link from their main object only. Sidecars keep absolute pointers in .rodata,
# so when any sidecar is present the Makefile builds a combined augmenting
# script
# (aot-method-tables.ld + aot-method-tables-llvm.ld) that puts the sidecar
# .data/.rodata into a writable .mono_llvm_rodata section before .data.rel.ro.
# Non-LLVM links keep using the original script unchanged.
AOT_LLVM_SIDECARS := $(wildcard $(AOT_OBJECTS)/*-llvm.o)
ifneq ($(strip $(AOT_LLVM_SIDECARS)),)
AOT_METHOD_TABLES_LD := $(BUILD_DIR)/aot-method-tables.ld
AOT_METHOD_TABLES_LD_TARGET := $(BUILD_DIR)/aot-method-tables.ld
AOT_METHOD_TABLES_LD_DEPS := $(AOT_METHOD_TABLES_LD_BASE) $(AOT_METHOD_TABLES_LLVM_LD)
endif
AOT_LLVM_NOTE := $(if $(strip $(AOT_LLVM_SIDECARS)), incl. $(words $(AOT_LLVM_SIDECARS)) LLVM sidecar(s))
ifeq ($(strip $(AOT_METHOD_TABLES)),0)
else
CONDITIONAL_LDFLAGS += -specs=$(AOT_METHOD_TABLES_SPECS)
AOT_METHOD_TABLES_SPECS_DEP := $(AOT_METHOD_TABLES_SPECS)
endif

# BCL-native stubs: the mono-nx SDK rel-3 archives do not define the 105
# native symbols referenced by the AOT objects (86 CryptoNative_* and 17
# NetSecurityNative_* from System.Net.Security.dll whose OpenSSL/GSS shims
# are not shipped, plus eglGetProcAddress and gnu_get_libc_version from
# SkiaSharp.dll). stubs/bcl_native_stubs.c provides weak zero-return stubs;
# --gc-sections drops the unused ones.
BCL_NATIVE_STUBS_SOURCE := $(NATIVE_DIR)/stubs/bcl_native_stubs.c
ifeq ($(strip $(BCL_NATIVE_STUBS)),0)
BCL_NATIVE_STUBS_SOURCES :=
else
BCL_NATIVE_STUBS_SOURCES := $(BCL_NATIVE_STUBS_SOURCE)
endif

LAUNCHER_SOURCES := main.c build_info.c overlay.c sd_names.c content_case.c managed_env.c staging_cleanup.c switch_saves.c switch_osk.c webp_bridge.c png_bridge.c zlib_bridge.c
SHARED_SOURCES := \
	shared/core.c \
	shared/heap.c \
	shared/io_shims.c \
	shared/io_util.c \
	shared/log_path.c \
	shared/third_party/ini/ini.c

LAUNCHER_OBJS := $(patsubst %.c,$(BUILD_DIR)/obj/%.o,$(LAUNCHER_SOURCES))
SHARED_OBJS := $(patsubst %.c,$(BUILD_DIR)/obj/%.o,$(SHARED_SOURCES))
ALL_EXTRA_SOURCES := $(EXTRA_SOURCES) $(BCL_NATIVE_STUBS_SOURCES)
EXTRA_OBJS := $(addprefix $(BUILD_DIR)/obj/extra/,$(notdir $(patsubst %.c,%.o,$(ALL_EXTRA_SOURCES))))

AOT_OBJ_FILES := $(wildcard $(AOT_OBJECTS)/*.o)
# AOT_OBJ_FILES can include obj/aot-instances.dll.o when stage_aot.sh
# --aot-dedup is enabled: the Mono AOT dedup container module
# (mono_aot_module_aot_instances_info, EAGER_LOAD), emitted by the combined
# mono-aot-cross dedup pass. It is linked and its .data.rel.ro method tables are
# placed in .mono_aot_method_tables by aot-method-tables.ld like every other
# obj/*.o, and registered from mono_aot_modules.h; aot-instances.dll itself is
# not needed in RomFS.

# .NET 10 splits brotli out of libSystem.IO.Compression.Native.a (44 KB) into
# separate archives (enc -> dec -> common); v9 SDKs keep it inside the
# compression archive and ship none of the three, so they are added only when
# present.
BROTLI_LIBS := $(if $(wildcard $(NATIVE_LIB_DIR)/libbrotlienc.a),$(NATIVE_LIB_DIR)/libbrotlienc.a $(NATIVE_LIB_DIR)/libbrotlidec.a $(NATIVE_LIB_DIR)/libbrotlicommon.a)
NATIVE_LIBS := \
	$(NATIVE_LIB_DIR)/libSystem.IO.Compression.Native.a \
	$(BROTLI_LIBS) \
	$(NATIVE_LIB_DIR)/libSystem.Globalization.Native.a \
	$(NATIVE_LIB_DIR)/libSystem.Native.a
ICU_LIBS := \
	$(ICU_NX_INSTALL_DIR)/lib/libicui18n.a \
	$(ICU_NX_INSTALL_DIR)/lib/libicuuc.a \
	$(ICU_NX_INSTALL_DIR)/lib/libicudata.a
# zlib (devkitPro portlibs/switch zlib 1.3.1): the launcher inflates the
# zlib-compressed official Switch main save file (switch_saves.c). Listed
# before MONO_LIBS so the launcher and mono link one zlib implementation; the
# mono zlib-ng archive at $(ZLIB_LIB) is only consulted for symbols this lacks.
# The matching <zlib.h> is already on the include path via $(PORTLIBS)/include.
PORTLIB_ZLIB := $(PORTLIBS)/lib/libz.a
MONO_LIBS := \
	$(MONO_LIB_DIR)/libmonosgen-2.0.a \
	$(MONO_LIB_DIR)/libmono-component-debugger-stub-static.a \
	$(MONO_LIB_DIR)/libmono-component-diagnostics_tracing-stub-static.a \
	$(MONO_LIB_DIR)/libmono-component-hot_reload-stub-static.a \
	$(MONO_LIB_DIR)/libmono-component-marshal-ilgen-static.a \
	$(ZLIB_LIB)

LDFLAGS := \
	-specs=$(DEVKITPRO)/libnx/switch.specs \
	-g $(ARCH_FLAGS) \
	-Wl,-Map,$(OUT_DIR)/$(TARGET).map \
	-L$(PORTLIBS)/lib -L$(DEVKITPRO)/libnx/lib \
	$(CONDITIONAL_LDFLAGS) \
	$(EXTRA_LDFLAGS)

NRO := $(OUT_DIR)/$(TARGET).nro
ELF := $(OUT_DIR)/$(TARGET).elf
NACP := $(BUILD_DIR)/$(TARGET).nacp

.PHONY: all clean check-sdk check-inputs check-romfs install-romfs-config

all: $(NRO)

$(OUT_DIR) $(BUILD_DIR) $(BUILD_DIR)/obj/extra:
	@mkdir -p $@

check-sdk:
	@missing=0; \
	for f in $(SDK_REQUIRED); do \
		if [ ! -e "$$f" ]; then echo "ERROR: missing mono-nx SDK file: $$f" >&2; missing=1; fi; \
	done; \
	if [ "$$missing" -ne 0 ]; then \
		echo "ERROR: MONO_NX_SDK=$(MONO_NX_SDK) / MONO_NX_ROOT=$(MONO_NX_ROOT) is incomplete; set MONO_NX_SDK or use the pinned toolchain image" >&2; \
		exit 1; \
	fi
	@command -v "$(CC)" >/dev/null 2>&1 || { echo "ERROR: '$(CC)' not found in PATH (source devkitPro env / set DEVKITPRO)" >&2; exit 1; }
	@command -v nacptool >/dev/null 2>&1 || { echo "ERROR: 'nacptool' not found in PATH (devkitPro tools/bin)" >&2; exit 1; }
	@command -v elf2nro >/dev/null 2>&1 || { echo "ERROR: 'elf2nro' not found in PATH (devkitPro tools/bin)" >&2; exit 1; }

check-inputs:
	@if [ ! -f "$(AOT_HEADER)" ]; then \
		echo "ERROR: AOT registration header not found: $(AOT_HEADER) (run scripts/stage_aot.sh first)" >&2; exit 1; \
	fi
	@if ! ls "$(AOT_OBJECTS)"/*.o >/dev/null 2>&1; then \
		echo "ERROR: no AOT objects (*.o) in $(AOT_OBJECTS) (run scripts/stage_aot.sh first)" >&2; exit 1; \
	fi
	@if grep -q 'mono_aot_module_aot_instances_info' "$(AOT_HEADER)" 2>/dev/null && [ ! -f "$(AOT_OBJECTS)/aot-instances.dll.o" ]; then \
		echo "ERROR: $(AOT_HEADER) registers the Mono AOT dedup container (mono_aot_module_aot_instances_info) but $(AOT_OBJECTS)/aot-instances.dll.o is missing (re-run scripts/stage_aot.sh --aot-dedup)" >&2; exit 1; \
	fi
	@for s in $(AOT_LLVM_SIDECARS); do m="$${s%-llvm.o}.o"; if [ ! -f "$$m" ]; then \
		echo "ERROR: LLVM sidecar without its main object: $$s (expected $$m; re-run scripts/stage_aot.sh --llvm and link the complete obj/ directory)" >&2; exit 1; fi; done

check-romfs:
	@if [ ! -s "$(ROMFS_DIR)/icudt77l.dat" ]; then \
		echo "ERROR: RomFS ICU data missing or empty: $(ROMFS_DIR)/icudt77l.dat (scripts/stage_aot.sh stages it into its romfs/)" >&2; exit 1; \
	fi

# aot_config.ini precedence: staged $(ROMFS_DIR)/aot_config.ini (from overlay
# romfs / patch romfs) > $(NATIVE_OVERLAY_DIR)/aot_config.ini > template.
# DEFAULT_ASSEMBLY / LAUNCHER_LOG rewrite the matching template lines;
# LAUNCHER_LOG may contain strftime tokens (%Y%m%d-%H%M%S), expanded by the
# launcher at start-up, and keep '%' intact through sed.
install-romfs-config:
	@mkdir -p "$(ROMFS_DIR)"; \
	stamp="$(BUILD_DIR)/aot_config.stamp"; \
	dest="$(ROMFS_DIR)/aot_config.ini"; \
	da='$(subst ','\'',$(value DEFAULT_ASSEMBLY))'; \
	log='$(subst ','\'',$(value LAUNCHER_LOG))'; \
	overlay_dir='$(subst ','\'',$(value NATIVE_OVERLAY_DIR))'; \
	case "$$da$$log" in *$$'\n'*|*$$'\r'*) \
		echo "ERROR: DEFAULT_ASSEMBLY/LAUNCHER_LOG must not contain CR/LF" >&2; exit 1;; \
	esac; \
	overlay_cfg=""; \
	if [ -n "$$overlay_dir" ] && [ -f "$$overlay_dir/aot_config.ini" ]; then \
		overlay_cfg="$$overlay_dir/aot_config.ini"; \
	fi; \
	stamp_kind=""; stamp_key=""; \
	if [ -f "$$stamp" ]; then \
		stamp_kind="$$(sed -n '1p' "$$stamp")"; \
		case "$$stamp_kind" in \
			staged|generated) stamp_key="$$(tail -n +2 "$$stamp")";; \
			*) stamp_kind="staged"; stamp_key="$$(cat "$$stamp")";; \
		esac; \
	fi; \
	kind="generated"; \
	if [ -f "$$dest" ]; then \
		if [ ! -f "$$stamp" ]; then \
			if [ -z "$$da" ] && [ -z "$$log" ]; then \
				effective="$$(awk -F' = ' '/^default_assembly = / { print $$2; exit }' "$$dest")"; \
				if [ -f "$(ROMFS_DIR)/BakedMods.dll" ] && [ "$$effective" != "/BakedMods.dll" ] \
					&& [ -z "$(strip $(ALLOW_DEFAULT_ASSEMBLY_OVERRIDE))" ]; then \
					echo "ERROR: $(ROMFS_DIR)/BakedMods.dll is staged but default_assembly is '$$effective' (not /BakedMods.dll); fix the config or set ALLOW_DEFAULT_ASSEMBLY_OVERRIDE=1" >&2; \
					exit 1; \
				fi; \
				echo "[native] romfs: keeping staged aot_config.ini"; \
				exit 0; \
			fi; \
			kind="staged"; \
		else \
			kind="$$stamp_kind"; \
		fi; \
	fi; \
	if [ "$$kind" = "staged" ] && [ -f "$$dest" ]; then \
		src="$$dest"; \
	elif [ -n "$$overlay_cfg" ]; then \
		src="$$overlay_cfg"; \
	else \
		src="$(NATIVE_DIR)/aot_config.ini"; \
	fi; \
	if [ ! -f "$$src" ]; then \
		echo "ERROR: aot_config.ini template missing: $$src" >&2; exit 1; \
	fi; \
	effective="$$da"; \
	if [ -z "$$effective" ]; then \
		effective="$$(awk -F' = ' '/^default_assembly = / { print $$2; exit }' "$$src")"; \
	fi; \
	if [ -f "$(ROMFS_DIR)/BakedMods.dll" ] && [ "$$effective" != "/BakedMods.dll" ] \
		&& [ -z "$(strip $(ALLOW_DEFAULT_ASSEMBLY_OVERRIDE))" ]; then \
		echo "ERROR: $(ROMFS_DIR)/BakedMods.dll is staged but default_assembly would be '$$effective' (a stale DEFAULT_ASSEMBLY env/hook must not disable the baked SMAPI bootstrap /BakedMods.dll); unset DEFAULT_ASSEMBLY or set ALLOW_DEFAULT_ASSEMBLY_OVERRIDE=1" >&2; \
		exit 1; \
	fi; \
	key="$$(cat "$$src"; printf '\n-- DEFAULT_ASSEMBLY --\n%s\n-- LAUNCHER_LOG --\n%s\n' "$$da" "$$log")"; \
	if [ -f "$$dest" ] && [ -f "$$stamp" ] && [ "$$stamp_kind" = "$$kind" ] && [ "$$stamp_key" = "$$key" ]; then \
		echo "[native] romfs: aot_config.ini up to date"; \
		exit 0; \
	fi; \
	echo "[native] romfs: generating aot_config.ini from $$src"; \
	tmp="$$dest.tmp.$$$$"; \
	DA="$$da" LOGVL="$$log" awk '\
		BEGIN { da = ENVIRON["DA"]; logv = ENVIRON["LOGVL"]; n_da = 0; n_log = 0; } \
		/^default_assembly = / && da != "" { print "default_assembly = " da; n_da++; next } \
		/^file_io_redirect = / && logv != "" { print "file_io_redirect = " logv; n_log++; next } \
		{ print } \
		END { \
			if (da != "" && n_da != 1) { print "ERROR: expected exactly one default_assembly line in config" > "/dev/stderr"; exit 1 } \
			if (logv != "" && n_log != 1) { print "ERROR: expected exactly one file_io_redirect line in config" > "/dev/stderr"; exit 1 } \
		}' "$$src" > "$$tmp" || { rm -f "$$tmp"; exit 1; }; \
	mv "$$tmp" "$$dest"; \
	if [ "$$kind" = "staged" ]; then \
		key="$$(cat "$$dest"; printf '\n-- DEFAULT_ASSEMBLY --\n%s\n-- LAUNCHER_LOG --\n%s\n' "$$da" "$$log")"; \
	fi; \
	printf '%s\n%s' "$$kind" "$$key" > "$$stamp.tmp" && mv "$$stamp.tmp" "$$stamp"

$(LAUNCHER_OBJS): $(BUILD_DIR)/obj/%.o: $(NATIVE_DIR)/%.c
	@mkdir -p $(dir $@)
	$(CC) $(LAUNCHER_CFLAGS) $(INCLUDES) $(SYSTEM_INCLUDES) $(CONDITIONAL_INCLUDES) $(EXTRA_CFLAGS) -c $< -o $@

$(SHARED_OBJS): $(BUILD_DIR)/obj/%.o: $(NATIVE_DIR)/%.c
	@mkdir -p $(dir $@)
	$(CC) $(SHARED_CFLAGS) $(INCLUDES) $(SYSTEM_INCLUDES) $(CONDITIONAL_INCLUDES) $(EXTRA_CFLAGS) -c $< -o $@

ifneq ($(wildcard $(AOT_HEADER)),)
$(LAUNCHER_OBJS): $(AOT_HEADER)
endif

define EXTRA_COMPILE_RULE
$(BUILD_DIR)/obj/extra/$(notdir $(patsubst %.c,%.o,$(1))): $(1) | $(BUILD_DIR)/obj/extra
	@mkdir -p $$(dir $$@)
	$$(CC) $$(LAUNCHER_CFLAGS) $$(INCLUDES) $$(SYSTEM_INCLUDES) $$(CONDITIONAL_INCLUDES) $$(EXTRA_CFLAGS) -c $$< -o $$@
endef
$(foreach src,$(ALL_EXTRA_SOURCES),$(eval $(call EXTRA_COMPILE_RULE,$(src))))

$(BUILD_DIR)/aot-method-tables.ld: $(AOT_METHOD_TABLES_LD_DEPS) | $(BUILD_DIR)
	@mkdir -p $(dir $@)
	@echo "[native] generating $(notdir $@) (aot-method-tables.ld + aot-method-tables-llvm.ld for LLVM AOT sidecars)"
	@cat $(AOT_METHOD_TABLES_LD_BASE) $(AOT_METHOD_TABLES_LLVM_LD) > $@

$(AOT_METHOD_TABLES_SPECS): $(AOT_METHOD_TABLES_SPECS_TEMPLATE) $(AOT_METHOD_TABLES_LD_DEPS) $(AOT_METHOD_TABLES_LD_TARGET) | $(BUILD_DIR)
	@mkdir -p $(dir $@)
	@echo "[native] generating $(notdir $@) (-T $(AOT_METHOD_TABLES_LD) before switch.ld)"
	@sed 's|@AOT_METHOD_TABLES_LD@|$(AOT_METHOD_TABLES_LD)|g' "$(AOT_METHOD_TABLES_SPECS_TEMPLATE)" > "$@"

$(ELF): $(LAUNCHER_OBJS) $(SHARED_OBJS) $(EXTRA_OBJS) $(NATIVE_OVERLAY_OBJS) $(NATIVE_OVERLAY_LIBS) $(AOT_OBJ_FILES) $(AOT_METHOD_TABLES_SPECS_DEP) $(AOT_METHOD_TABLES_LD_TARGET) | $(OUT_DIR) check-sdk check-inputs check-romfs install-romfs-config
	@echo "[native] linking $@ ($(words $(AOT_OBJ_FILES)) AOT object(s)$(AOT_LLVM_NOTE))"
	$(CC) $(LDFLAGS) \
		$(LAUNCHER_OBJS) $(SHARED_OBJS) $(EXTRA_OBJS) \
		$(NATIVE_OVERLAY_OBJS) \
		-Wl,--start-group \
			$(AOT_OBJ_FILES) \
			$(NATIVE_LIBS) \
			$(ICU_LIBS) \
			$(PORTLIB_ZLIB) \
			$(MONO_LIBS) \
			$(NATIVE_OVERLAY_LIBS) \
			$(CONDITIONAL_LIBS) \
			$(EXTRA_LIBS) \
		-Wl,--end-group \
		-pthread -lnx -lm -lstdc++ \
		-o $@
	@echo "[native] built $(ELF)"

# Staged RomFS files are prerequisites of the NRO: changing aot_config.ini, the
# ICU data, DLLs or Content/ (or adding/removing a file) reruns elf2nro.
# A phony prerequisite is used instead of listing the files: make splits
# prerequisites on whitespace, while game assets include spaces (for example
# 'Stardew Valley.dll'), which would produce bogus targets like
# 'romfs/Stardew'. Re-running elf2nro on every link is cheap.
.PHONY: romfs-changed
romfs-changed:
	@:

$(NRO): $(ELF) romfs-changed | $(BUILD_DIR) check-sdk install-romfs-config
	@icon='$(subst ','\'',$(value ICON))'; \
	title='$(subst ','\'',$(value APP_TITLE))'; \
	author='$(subst ','\'',$(value APP_AUTHOR))'; \
	version='$(subst ','\'',$(value APP_VERSION))'; \
	if [ -n "$$icon" ] && [ ! -f "$$icon" ]; then \
		echo "ERROR: icon file not found: $$icon" >&2; exit 1; \
	fi; \
	if [ ! -f "$(ROMFS_DIR)/aot_config.ini" ]; then \
		echo "WARN: $(ROMFS_DIR)/aot_config.ini is missing; the launcher will fail to load its config" >&2; \
	fi; \
	if [ -n "$$icon" ]; then \
		printf '[native] nacptool %s / %s / %s (icon: %s)\n' "$$title" "$$author" "$$version" "$$icon"; \
	else \
		printf '[native] nacptool %s / %s / %s\n' "$$title" "$$author" "$$version"; \
	fi; \
	nacptool --create "$$title" "$$author" "$$version" "$(NACP)" || exit 1; \
	if [ -n "$$icon" ]; then \
		elf2nro "$(ELF)" "$(NRO)" --nacp="$(NACP)" --romfsdir="$(ROMFS_DIR)" --icon="$$icon" || exit 1; \
	else \
		elf2nro "$(ELF)" "$(NRO)" --nacp="$(NACP)" --romfsdir="$(ROMFS_DIR)" || exit 1; \
	fi; \
	echo "[native] built $(NRO) ($$(wc -c < "$(NRO)" | tr -d '[:space:]') bytes)"

clean:
	rm -rf "$(BUILD_DIR)" "$(OUT_DIR)"
