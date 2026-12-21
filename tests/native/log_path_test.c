/*
 * Host self-check for src/native/shared/log_path.c (StardewMAPI-nx launcher
 * per-run log path expansion). No framework; exits non-zero on failure.
 *
 * Run from the repo root:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I src/native/shared \
 *      tests/native/log_path_test.c src/native/shared/log_path.c -o log_path_test
 *   ./log_path_test
 */
#include "log_path.h"

#include <stdio.h>
#include <string.h>
#include <time.h>

static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

#define CHECK_STR(got, want) do { \
    if (strcmp((got), (want)) != 0) { \
        (void)fprintf(stderr, "FAIL %s:%d: got \"%s\" want \"%s\"\n", __FILE__, __LINE__, (got), (want)); \
        failures++; \
    } \
} while (0)

static int touch(const char *path)
{
    FILE *file = fopen(path, "wb");
    if (file == NULL)
        return -1;
    return fclose(file);
}

int main(void)
{
    /* 2026-12-21T14:35:12Z; local time depends on TZ, so expectations below
       are computed with localtime_r for the same instant. */
    const time_t now = (time_t)1797863712;
    const char *tmpl = "log_path_test_%Y%m%d-%H%M%S.log";
    const char *tmpl_no_ext = "log_path_test_%Y";
    char out[LOG_PATH_MAX];
    char ref[LOG_PATH_MAX];
    char expected[LOG_PATH_MAX + 32];
    char base[LOG_PATH_MAX];
    char base_no_ext[LOG_PATH_MAX];
    struct tm tm_now;

    CHECK(localtime_r(&now, &tm_now) != NULL);

    /* 1. No '%': path is returned unchanged (fixed-path backward compatibility),
          even when a file with that name already exists (append, no suffix). */
    CHECK(touch("log_path_test_fixed.log") == 0);
    CHECK(log_path_resolve("log_path_test_fixed.log", now, out, sizeof(out)) == 0);
    CHECK_STR(out, "log_path_test_fixed.log");
    CHECK(remove("log_path_test_fixed.log") == 0);

    /* 2. strftime expansion of the template form. */
    CHECK(strftime(ref, sizeof(ref), "sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log", &tm_now) > 0);
    CHECK(log_path_resolve("sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log", now, out, sizeof(out)) == 0);
    CHECK_STR(out, ref);
    (void)printf("example: %s\n", out);

    /* 3. Same-second relaunch: -2, -3, ... inserted before the extension. */
    CHECK(strftime(base, sizeof(base), tmpl, &tm_now) > 0);
    CHECK(touch(base) == 0);
    CHECK(log_path_resolve(tmpl, now, out, sizeof(out)) == 0);
    (void)snprintf(expected, sizeof(expected), "%.*s-2.log", (int)(strlen(base) - 4), base);
    CHECK_STR(out, expected);
    CHECK(touch(out) == 0);
    CHECK(log_path_resolve(tmpl, now, out, sizeof(out)) == 0);
    (void)snprintf(expected, sizeof(expected), "%.*s-3.log", (int)(strlen(base) - 4), base);
    CHECK_STR(out, expected);
    CHECK(touch(out) == 0);
    CHECK(log_path_resolve(tmpl, now, out, sizeof(out)) == 0);
    (void)snprintf(expected, sizeof(expected), "%.*s-4.log", (int)(strlen(base) - 4), base);
    CHECK_STR(out, expected);
    CHECK(remove(base) == 0);
    (void)snprintf(expected, sizeof(expected), "%.*s-2.log", (int)(strlen(base) - 4), base);
    CHECK(remove(expected) == 0);
    (void)snprintf(expected, sizeof(expected), "%.*s-3.log", (int)(strlen(base) - 4), base);
    CHECK(remove(expected) == 0);

    /* 4. No extension: suffix is appended at the end. */
    CHECK(strftime(base_no_ext, sizeof(base_no_ext), tmpl_no_ext, &tm_now) > 0);
    CHECK(touch(base_no_ext) == 0);
    CHECK(log_path_resolve(tmpl_no_ext, now, out, sizeof(out)) == 0);
    (void)snprintf(expected, sizeof(expected), "%s-2", base_no_ext);
    CHECK_STR(out, expected);
    CHECK(remove(base_no_ext) == 0);

    /* 5. Buffer too small / invalid arguments fail without overrunning. */
    {
        char tiny[8];
        memset(tiny, 'X', sizeof(tiny));
        CHECK(log_path_resolve("log_path_test_fixed_too_long.log", now, tiny, sizeof(tiny)) == -1);
        CHECK(tiny[sizeof(tiny) - 1] == 'X');
        CHECK(log_path_resolve(tmpl, now, tiny, sizeof(tiny)) == -1);
        CHECK(log_path_resolve(NULL, now, out, sizeof(out)) == -1);
        CHECK(log_path_resolve(tmpl, now, out, 0) == -1);
    }

    if (failures != 0)
    {
        (void)fprintf(stderr, "%d check(s) failed\n", failures);
        return 1;
    }
    (void)printf("log_path_test: all checks passed\n");
    return 0;
}
