#!/bin/bash
# Host check for launcher_copy_file() in src/native/main.c (round-2 L1-F27 /
# L10-F03): the temp+rename fallback must preserve the previous destination
# (backup + restore) and fsync the temp file before the rename.
# Extracts the real function from main.c and links it with intercepted
# rename()/remove()/fsync().
# Run: bash tests/native/launcher_copy_check.sh
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
CC="${CC:-gcc}"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/launcher-copy-check.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT
GEN="$WORK/gen_test.c"

{
cat <<'EOF'
#include <errno.h>
#include <stdarg.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

#define LAUNCHER_MIRROR_PATH_MAX 512
static bool g_mp_tracking = false;
static unsigned long long g_mp_bytes_done = 0;
static void launcher_mp_paint(bool force) { (void)force; }
static void launcher_mp_log(bool force) { (void)force; }
static void io_debugf(const char *fmt, ...)
{
    (void)fmt;
    va_list ap;
    va_start(ap, fmt);
    va_end(ap);
}

static int g_refuse_overwrite;
static int g_fail_tmp_rename_after_first;
static int g_tmp_rename_calls;
static int g_fail_restore;
static int g_removed_dst;
static int g_fsync_calls;
static const char *g_dst_path;

static int wrap_rename(const char *a, const char *b)
{
    size_t blen = strlen(b);
    if (g_dst_path != NULL && strcmp(b, g_dst_path) == 0)
    {
        int a_is_tmp = strlen(a) >= 4 && strcmp(a + strlen(a) - 4, ".tmp") == 0;
        int a_is_bak = strlen(a) >= 4 && strcmp(a + strlen(a) - 4, ".bak") == 0;
        if (a_is_tmp)
        {
            g_tmp_rename_calls++;
            if (g_refuse_overwrite && access(b, F_OK) == 0)
                { errno = EIO; return -1; }
            if (g_fail_tmp_rename_after_first && g_tmp_rename_calls >= 2)
                { errno = EIO; return -1; }
        }
        if (a_is_bak && g_fail_restore)
            { errno = EIO; return -1; }
    }
    (void)blen;
    return rename(a, b);
}

static int wrap_remove(const char *path)
{
    if (g_dst_path != NULL && strcmp(path, g_dst_path) == 0)
        g_removed_dst++;
    return remove(path);
}

static int wrap_fsync(int fd)
{
    (void)fd;
    g_fsync_calls++;
    return 0;
}

#define rename wrap_rename
#define remove wrap_remove
#define fsync wrap_fsync

/* ---- extracted verbatim from src/native/main.c ---- */
EOF
awk '
  /^static int launcher_copy_file\(/ { inside = 1; depth = 0; seen = 0 }
  inside {
    print
    n = gsub(/\{/, "{")
    depth += n
    if (n > 0) seen = 1
    m = gsub(/\}/, "}")
    depth -= m
    if (seen && depth == 0) exit
  }
' "$ROOT/src/native/main.c"
cat <<'EOF'
/* ---- end extracted function ---- */
#undef rename
#undef remove
#undef fsync

static int failures;
#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

static void put(const char *path, const char *s)
{
    FILE *f = fopen(path, "wb");
    if (f == NULL) { failures++; return; }
    fwrite(s, 1, strlen(s), f);
    fclose(f);
}

static int exists(const char *path)
{
    return access(path, F_OK) == 0;
}

static int file_equals(const char *path, const char *want)
{
    char buf[64];
    FILE *f = fopen(path, "rb");
    if (f == NULL) return 0;
    size_t n = fread(buf, 1, sizeof(buf) - 1, f);
    fclose(f);
    buf[n] = '\0';
    return strcmp(buf, want) == 0;
}

static void setup(const char *tag, char *src, char *dst, char *dst_tmp, char *dst_bak)
{
    (void)snprintf(src, 512, "%s_src", tag);
    (void)snprintf(dst, 512, "%s_dst", tag);
    (void)snprintf(dst_tmp, 512, "%s_dst.tmp", tag);
    (void)snprintf(dst_bak, 512, "%s_dst.bak", tag);
    remove(src); remove(dst); remove(dst_tmp); remove(dst_bak);
    put(src, "NEW");
    put(dst, "OLD");
    g_refuse_overwrite = 0;
    g_fail_tmp_rename_after_first = 0;
    g_tmp_rename_calls = 0;
    g_fail_restore = 0;
    g_removed_dst = 0;
    g_fsync_calls = 0;
    g_dst_path = dst;
}

int main(void)
{
    char src[512], dst[512], dst_tmp[512], dst_bak[512];

    /* Normal replace (rename overwrites). */
    setup("a", src, dst, dst_tmp, dst_bak);
    CHECK(launcher_copy_file(src, dst) == 0);
    CHECK(file_equals(dst, "NEW"));
    CHECK(!exists(dst_tmp) && !exists(dst_bak));
    CHECK(g_fsync_calls == 1);
    CHECK(g_removed_dst == 0);

    /* FS refuses rename over existing dst: backup + install succeeds. */
    setup("b", src, dst, dst_tmp, dst_bak);
    g_refuse_overwrite = 1;
    CHECK(launcher_copy_file(src, dst) == 0);
    CHECK(file_equals(dst, "NEW"));
    CHECK(!exists(dst_tmp) && !exists(dst_bak));
    CHECK(g_fsync_calls == 1);
    CHECK(g_removed_dst == 0);

    /* Refuse overwrite AND second rename fails: previous dst is restored. */
    setup("c", src, dst, dst_tmp, dst_bak);
    g_refuse_overwrite = 1;
    g_fail_tmp_rename_after_first = 1;
    CHECK(launcher_copy_file(src, dst) == -1);
    CHECK(file_equals(dst, "OLD"));
    CHECK(!exists(dst_tmp) && !exists(dst_bak));
    CHECK(g_fsync_calls == 1);
    CHECK(g_removed_dst == 0);

    /* Backup restore also fails: previous copy stays in dst.bak, never deleted. */
    setup("d", src, dst, dst_tmp, dst_bak);
    g_refuse_overwrite = 1;
    g_fail_tmp_rename_after_first = 1;
    g_fail_restore = 1;
    CHECK(launcher_copy_file(src, dst) == -1);
    CHECK(!exists(dst));
    CHECK(file_equals(dst_bak, "OLD"));
    CHECK(!exists(dst_tmp));
    CHECK(g_fsync_calls == 1);
    CHECK(g_removed_dst == 0);

    remove(src); remove(dst); remove(dst_tmp); remove(dst_bak);
    if (failures != 0)
    {
        (void)fprintf(stderr, "launcher_copy_check: %d failure(s)\n", failures);
        return 1;
    }
    printf("launcher_copy_check: all checks passed\n");
    return 0;
}
EOF
} > "$GEN"

cd "$WORK"
"$CC" -std=gnu17 -Wall -Wextra -Wpedantic -Werror "$GEN" -o launcher_copy_test
./launcher_copy_test
