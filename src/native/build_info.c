/*
 * StardewMAPI-nx launcher: startup build-info log (see build_info.h).
 *
 * Every line is prefixed "stardewmapi-nx: build info: " so a bug report can be
 * matched against the exact component versions that produced the launcher log.
 */
#include "build_info.h"

#include "shared/io_util.h"

#include <stdint.h>
#include <stdio.h>

/*
 * Compile-time component versions. The Makefile passes them as
 * -DSTARDEWMAPI_BUILD_<NAME>='"<value>"' (scripts/stage_link.sh resolves the
 * values from the staged inputs/toolchain); empty or absent -> "unknown".
 */
#ifndef STARDEWMAPI_BUILD_APP_VERSION
#define STARDEWMAPI_BUILD_APP_VERSION ""
#endif
#ifndef STARDEWMAPI_BUILD_MONO_NX_SDK_RELEASE
#define STARDEWMAPI_BUILD_MONO_NX_SDK_RELEASE ""
#endif
#ifndef STARDEWMAPI_BUILD_MONO_NX_SDK_CONFIG
#define STARDEWMAPI_BUILD_MONO_NX_SDK_CONFIG ""
#endif
#ifndef STARDEWMAPI_BUILD_MONO_NX_SDK_COMMIT
#define STARDEWMAPI_BUILD_MONO_NX_SDK_COMMIT ""
#endif
#ifndef STARDEWMAPI_BUILD_DOTNET_VERSION
#define STARDEWMAPI_BUILD_DOTNET_VERSION ""
#endif
#ifndef STARDEWMAPI_BUILD_DOTNET_COMMIT
#define STARDEWMAPI_BUILD_DOTNET_COMMIT ""
#endif
#ifndef STARDEWMAPI_BUILD_MONOGAME_VERSION
#define STARDEWMAPI_BUILD_MONOGAME_VERSION ""
#endif
#ifndef STARDEWMAPI_BUILD_MONOGAME_SHA256
#define STARDEWMAPI_BUILD_MONOGAME_SHA256 ""
#endif
#ifndef STARDEWMAPI_BUILD_SDL2_VERSION
#define STARDEWMAPI_BUILD_SDL2_VERSION ""
#endif
#ifndef STARDEWMAPI_BUILD_FAUDIO_VERSION
#define STARDEWMAPI_BUILD_FAUDIO_VERSION ""
#endif
#ifndef STARDEWMAPI_BUILD_VULKAN_VERSION
#define STARDEWMAPI_BUILD_VULKAN_VERSION ""
#endif
#ifndef STARDEWMAPI_BUILD_TURBO_VERSION
#define STARDEWMAPI_BUILD_TURBO_VERSION ""
#endif
#ifndef STARDEWMAPI_BUILD_MESA_VERSION
#define STARDEWMAPI_BUILD_MESA_VERSION ""
#endif
#ifndef STARDEWMAPI_BUILD_TURBO_VARIANT
#define STARDEWMAPI_BUILD_TURBO_VARIANT ""
#endif
#ifndef STARDEWMAPI_BUILD_LIBNX_VERSION
#define STARDEWMAPI_BUILD_LIBNX_VERSION ""
#endif

/*
 * Runtime hooks from the linked static libraries. Declared here (instead of
 * including the mono/SDL/FAudio headers) so this file also compiles on the
 * host for tests/native/build_info_test.c.
 *   mono_get_runtime_build_info(): libmonosgen-2.0.a (mono/mini/mini-runtime.c),
 *     g_strdup_printf("%s (%s)", VERSION, FULL_VERSION) -> e.g.
 *     "9.0.23.0 (42.42.42.42424)"; caller owns the string (mono_free()).
 *     Safe before mono_jit_init() (only allocates via g_malloc).
 *   FAudioLinkedVersion(): libFAudio.a (only linked when MGRUNTIME_LIB_DIR is
 *     set, hence the HAVE_FAUDIO guard), returns
 *     ABI*1000000 + MAJOR*10000 + MINOR*100 + PATCH (0 when unknown).
 */
extern char *mono_get_runtime_build_info(void);
extern void mono_free(void *ptr);
#ifdef STARDEWMAPI_BUILD_HAVE_FAUDIO
extern uint32_t FAudioLinkedVersion(void);
#endif

static const char *bi_or_unknown(const char *value)
{
    return (value != NULL && value[0] != '\0') ? value : "unknown";
}

static void bi_format_faudio(char *out, size_t cap)
{
    unsigned int linked = 0;
#ifdef STARDEWMAPI_BUILD_HAVE_FAUDIO
    linked = FAudioLinkedVersion();
#endif
    if (linked != 0)
    {
        (void)snprintf(out, cap, "%u.%u.%u",
                       (linked / 10000u) % 100u, (linked / 100u) % 100u, linked % 100u);
        return;
    }
    (void)snprintf(out, cap, "%s", bi_or_unknown(STARDEWMAPI_BUILD_FAUDIO_VERSION));
}

void build_info_log(void)
{
    char *mono_build = mono_get_runtime_build_info();
    char faudio[32];

    bi_format_faudio(faudio, sizeof(faudio));

    io_debugf("stardewmapi-nx: build info: launcher StardewMAPI-nx %s",
              bi_or_unknown(STARDEWMAPI_BUILD_APP_VERSION));
    io_debugf("stardewmapi-nx: build info: mono-nx SDK %s (%s, commit %s)",
              bi_or_unknown(STARDEWMAPI_BUILD_MONO_NX_SDK_RELEASE),
              bi_or_unknown(STARDEWMAPI_BUILD_MONO_NX_SDK_CONFIG),
              bi_or_unknown(STARDEWMAPI_BUILD_MONO_NX_SDK_COMMIT));
    io_debugf("stardewmapi-nx: build info: Mono runtime %s (dotnet_runtime commit %s)",
              bi_or_unknown(mono_build),
              bi_or_unknown(STARDEWMAPI_BUILD_DOTNET_COMMIT));
    io_debugf("stardewmapi-nx: build info: .NET runtime %s (System.Private.CoreLib.dll, dotnet_runtime commit %s)",
              bi_or_unknown(STARDEWMAPI_BUILD_DOTNET_VERSION),
              bi_or_unknown(STARDEWMAPI_BUILD_DOTNET_COMMIT));
    io_debugf("stardewmapi-nx: build info: MonoGame compat %s (sha256 %s)",
              bi_or_unknown(STARDEWMAPI_BUILD_MONOGAME_VERSION),
              bi_or_unknown(STARDEWMAPI_BUILD_MONOGAME_SHA256));
    io_debugf("stardewmapi-nx: build info: SDL2 %s",
              bi_or_unknown(STARDEWMAPI_BUILD_SDL2_VERSION));
    io_debugf("stardewmapi-nx: build info: FAudio %s", faudio);
    io_debugf("stardewmapi-nx: build info: turbo-switch-vulkan %s (%s, Mesa %s), Vulkan headers %s",
              bi_or_unknown(STARDEWMAPI_BUILD_TURBO_VERSION),
              bi_or_unknown(STARDEWMAPI_BUILD_TURBO_VARIANT),
              bi_or_unknown(STARDEWMAPI_BUILD_MESA_VERSION),
              bi_or_unknown(STARDEWMAPI_BUILD_VULKAN_VERSION));
    io_debugf("stardewmapi-nx: build info: libnx %s",
              bi_or_unknown(STARDEWMAPI_BUILD_LIBNX_VERSION));

    if (mono_build != NULL)
        mono_free(mono_build);
}
