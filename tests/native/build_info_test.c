/*
 * Host self-check for src/native/build_info.c (StardewMAPI-nx launcher startup
 * build-info log). No framework; exits non-zero on failure.
 *
 * Built twice by tests/native/launcher_buildinfo_cleanup_check.sh:
 *   - default: no STARDEWMAPI_BUILD_* defines -> every compile-time value is
 *     logged as "unknown" (fixture builds, fuzz/robustness of missing values);
 *   - EXPECT_FILLED: all defines present and FAudioLinkedVersion() stubbed ->
 *     exact component values are logged, plus the FAudio compile-time fallback.
 *
 * Manual example:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I src/native \
 *      tests/native/build_info_test.c src/native/build_info.c -o build_info_test
 *   ./build_info_test
 */
#include "build_info.h"

#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

#define MAX_LINES 32
#define MAX_LINE 768
static char g_lines[MAX_LINES][MAX_LINE];
static int g_line_count;
static int g_mono_null;

#ifdef STARDEWMAPI_BUILD_HAVE_FAUDIO
static unsigned int g_faudio_version = 250900u;
unsigned int FAudioLinkedVersion(void)
{
    return g_faudio_version;
}
#endif

void io_debugf(const char *fmt, ...)
{
    if (g_line_count < MAX_LINES)
    {
        va_list ap;
        va_start(ap, fmt);
        (void)vsnprintf(g_lines[g_line_count], sizeof(g_lines[0]), fmt, ap);
        va_end(ap);
    }
    g_line_count++;
}

char *mono_get_runtime_build_info(void)
{
    if (g_mono_null)
        return NULL;
    return strdup("9.0.23.0 (42.42.42.42424)");
}

void mono_free(void *ptr)
{
    free(ptr);
}

static int any_line(const char *needle)
{
    int n = g_line_count < MAX_LINES ? g_line_count : MAX_LINES;
    for (int i = 0; i < n; i++)
    {
        if (strstr(g_lines[i], needle) != NULL)
            return 1;
    }
    return 0;
}

static int all_prefixed(void)
{
    static const char prefix[] = "stardewmapi-nx: build info: ";
    int n = g_line_count < MAX_LINES ? g_line_count : MAX_LINES;
    for (int i = 0; i < n; i++)
    {
        if (strncmp(g_lines[i], prefix, sizeof(prefix) - 1) != 0)
            return 0;
    }
    return 1;
}

static void reset_lines(void)
{
    g_line_count = 0;
    memset(g_lines, 0, sizeof(g_lines));
}

int main(void)
{
    reset_lines();
    build_info_log();

    CHECK(g_line_count == 9);
    CHECK(all_prefixed());
    CHECK(!any_line("(null)"));

#ifdef EXPECT_FILLED
    CHECK(any_line("launcher StardewMAPI-nx 9.9.9"));
    CHECK(any_line("mono-nx SDK sdk-release-v9023 (Release, commit 1592bdd334b7baf283d5e46831345018a516605b)"));
    CHECK(any_line("Mono runtime 9.0.23.0 (42.42.42.42424) (dotnet_runtime commit 4ccf7cb0dec725094c2b55ea9300c075a4ec1867)"));
    CHECK(any_line(".NET runtime 9.0.23 (System.Private.CoreLib.dll, dotnet_runtime commit 4ccf7cb0dec725094c2b55ea9300c075a4ec1867)"));
    CHECK(any_line("MonoGame compat 3.8.3.1 (sha256 0123456789abcdef)"));
    CHECK(any_line("SDL2 2.28.5"));
    CHECK(any_line("FAudio 25.9.0"));
    CHECK(any_line("turbo-switch-vulkan 2.0 (Turbo v10 (non-diag), Mesa 26.2.3), Vulkan headers 1.3.296"));
    CHECK(any_line("libnx 4.12.0-1"));
    CHECK(!any_line("unknown"));

#ifdef STARDEWMAPI_BUILD_HAVE_FAUDIO
    /* FAudioLinkedVersion() == 0 -> compile-time fallback from the Makefile. */
    reset_lines();
    g_faudio_version = 0;
    build_info_log();
    CHECK(g_line_count == 9);
    CHECK(any_line("FAudio faudio-25.9.0-fallback"));
    g_faudio_version = 250900u;
#endif
#else
    CHECK(any_line("launcher StardewMAPI-nx unknown"));
    CHECK(any_line("mono-nx SDK unknown (unknown, commit unknown)"));
    CHECK(any_line("Mono runtime 9.0.23.0 (42.42.42.42424) (dotnet_runtime commit unknown)"));
    CHECK(any_line(".NET runtime unknown (System.Private.CoreLib.dll, dotnet_runtime commit unknown)"));
    CHECK(any_line("MonoGame compat unknown (sha256 unknown)"));
    CHECK(any_line("SDL2 unknown"));
    CHECK(any_line("FAudio unknown"));
    CHECK(any_line("turbo-switch-vulkan unknown (unknown, Mesa unknown), Vulkan headers unknown"));
    CHECK(any_line("libnx unknown"));

    /* NULL from mono_get_runtime_build_info() -> "unknown", never crashes. */
    reset_lines();
    g_mono_null = 1;
    build_info_log();
    CHECK(g_line_count == 9);
    CHECK(any_line("Mono runtime unknown (dotnet_runtime commit unknown)"));
    CHECK(!any_line("(null)"));
    g_mono_null = 0;
#endif

    if (failures != 0)
    {
        (void)fprintf(stderr, "%d check(s) failed\n", failures);
        return 1;
    }
    (void)printf("build_info_test: all checks passed\n");
    return 0;
}
