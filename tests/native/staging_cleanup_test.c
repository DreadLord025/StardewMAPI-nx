/*
 * Host self-check for src/native/staging_cleanup.c (StardewMAPI-nx launcher
 * one-shot SD staging directory cleanup). No framework; exits non-zero on
 * failure.
 *
 * Manual example:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I src/native \
 *      tests/native/staging_cleanup_test.c src/native/staging_cleanup.c \
 *      -o staging_cleanup_test
 *   ./staging_cleanup_test
 */
#include "staging_cleanup.h"

#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

#define P_MAX 512

static int path_exists(const char *path)
{
    struct stat st;
    return stat(path, &st) == 0;
}

static int make_dir(const char *path)
{
    if (mkdir(path, 0777) == 0 || errno == EEXIST)
        return 0;
    (void)fprintf(stderr, "mkdir(%s) failed: %s\n", path, strerror(errno));
    return -1;
}

static int make_dirs(const char *path)
{
    char buf[P_MAX];
    size_t len = strlen(path);
    if (len == 0 || len >= sizeof(buf))
        return -1;
    memcpy(buf, path, len + 1);
    for (char *p = buf + 1; *p != '\0'; p++)
    {
        if (*p != '/')
            continue;
        *p = '\0';
        if (make_dir(buf) != 0)
            return -1;
        *p = '/';
    }
    return make_dir(buf);
}

static int write_file(const char *path, const char *text)
{
    FILE *f = fopen(path, "wb");
    if (f == NULL)
        return -1;
    size_t len = strlen(text);
    int ok = fwrite(text, 1, len, f) == len;
    if (fclose(f) != 0)
        ok = 0;
    return ok ? 0 : -1;
}

static int file_has(const char *path, const char *text)
{
    FILE *f = fopen(path, "rb");
    char buf[256];
    if (f == NULL)
        return 0;
    size_t n = fread(buf, 1, sizeof(buf) - 1, f);
    fclose(f);
    buf[n] = '\0';
    return strcmp(buf, text) == 0;
}

static void join(char *dst, size_t cap, const char *a, const char *b)
{
    (void)snprintf(dst, cap, "%s/%s", a, b);
}

int main(void)
{
    char root[] = "/tmp/staging_cleanup_test_XXXXXX";
    if (mkdtemp(root) == NULL)
    {
        (void)fprintf(stderr, "mkdtemp failed: %s\n", strerror(errno));
        return 1;
    }

    char base[P_MAX], mirror[P_MAX], import_dir[P_MAX], tmp_dir[P_MAX];
    join(base, sizeof(base), root, "StardewMAPI-nx");
    join(mirror, sizeof(mirror), base, "official-save-data");
    join(import_dir, sizeof(import_dir), base, "saves-import");
    join(tmp_dir, sizeof(tmp_dir), base, "tmp");
    CHECK(make_dirs(base) == 0);

    /* Persistent folders/files that must survive every cleanup. */
    char p_home[P_MAX], p_save[P_MAX], p_saveinfo[P_MAX], p_mods[P_MAX], p_mod[P_MAX];
    char p_logs[P_MAX], p_log[P_MAX], p_smapi[P_MAX], p_smapi_file[P_MAX];
    char p_content[P_MAX], p_content_file[P_MAX];
    join(p_home, sizeof(p_home), base, "home/.config/StardewValley/Saves/Farm_1");
    join(p_saveinfo, sizeof(p_saveinfo), p_home, "SaveGameInfo");
    join(p_mods, sizeof(p_mods), base, "Mods");
    join(p_mod, sizeof(p_mod), p_mods, "mod.dll");
    join(p_logs, sizeof(p_logs), base, "logs/launcher");
    join(p_log, sizeof(p_log), p_logs, "launcher.log");
    join(p_smapi, sizeof(p_smapi), base, "smapi-internal");
    join(p_smapi_file, sizeof(p_smapi_file), p_smapi, "SMAPI.config.json");
    join(p_content, sizeof(p_content), base, "Content");
    join(p_content_file, sizeof(p_content_file), p_content, "ContentHashes.json");
    p_save[0] = '\0';
    (void)p_save;
    CHECK(make_dirs(p_home) == 0);
    CHECK(write_file(p_saveinfo, "save") == 0);
    CHECK(make_dirs(p_mods) == 0);
    CHECK(write_file(p_mod, "mod") == 0);
    CHECK(make_dirs(p_logs) == 0);
    CHECK(write_file(p_log, "log") == 0);
    CHECK(make_dirs(p_smapi) == 0);
    CHECK(write_file(p_smapi_file, "cfg") == 0);
    CHECK(make_dirs(p_content) == 0);
    CHECK(write_file(p_content_file, "hashes") == 0);

    /* 1. All three one-shot dirs present with nested content -> all removed. */
    {
        char d[P_MAX], f[P_MAX];
        join(d, sizeof(d), mirror, "Saves/Farm_1");
        CHECK(make_dirs(d) == 0);
        join(f, sizeof(f), d, "SaveGameInfo");
        CHECK(write_file(f, "mirror") == 0);
        join(d, sizeof(d), import_dir, "JKSV/Farm_2");
        CHECK(make_dirs(d) == 0);
        join(f, sizeof(f), d, "SaveGameInfo");
        CHECK(write_file(f, "import") == 0);
        join(d, sizeof(d), tmp_dir, "a/b");
        CHECK(make_dirs(d) == 0);
        join(f, sizeof(f), d, "tmp.bin");
        CHECK(write_file(f, "tmp") == 0);

        staging_cleanup_result r = staging_cleanup(mirror, import_dir, tmp_dir, false);
        CHECK(r.mirror == STAGING_REMOVED);
        CHECK(r.import == STAGING_REMOVED);
        CHECK(r.tmp == STAGING_REMOVED);
        CHECK(!path_exists(mirror));
        CHECK(!path_exists(import_dir));
        CHECK(!path_exists(tmp_dir));
    }

    /* 2. Stale mirror only (nothing to import / save already existed) -> removed. */
    {
        char d[P_MAX], f[P_MAX];
        join(d, sizeof(d), mirror, "Saves");
        CHECK(make_dirs(d) == 0);
        join(f, sizeof(f), d, "old.tmp");
        CHECK(write_file(f, "stale") == 0);
        staging_cleanup_result r = staging_cleanup(mirror, import_dir, tmp_dir, false);
        CHECK(r.mirror == STAGING_REMOVED);
        CHECK(r.import == STAGING_ABSENT);
        CHECK(r.tmp == STAGING_ABSENT);
        CHECK(!path_exists(mirror));
    }

    /* 3. Missing dirs (nothing ever created) -> absent, no dirs created. */
    {
        staging_cleanup_result r = staging_cleanup(mirror, import_dir, tmp_dir, false);
        CHECK(r.mirror == STAGING_ABSENT);
        CHECK(r.import == STAGING_ABSENT);
        CHECK(r.tmp == STAGING_ABSENT);
        CHECK(!path_exists(mirror));
        CHECK(!path_exists(import_dir));
        CHECK(!path_exists(tmp_dir));
    }

    /* 4. Failed/unimported saves-import -> kept; mirror and tmp still removed. */
    {
        char d[P_MAX], f[P_MAX];
        join(d, sizeof(d), mirror, "Farm_1");
        CHECK(make_dirs(d) == 0);
        join(f, sizeof(f), d, "SaveGameInfo");
        CHECK(write_file(f, "mirror") == 0);
        join(d, sizeof(d), import_dir, "Farm_3");
        CHECK(make_dirs(d) == 0);
        join(f, sizeof(f), d, "SaveGameInfo");
        CHECK(write_file(f, "user-import") == 0);
        join(d, sizeof(d), tmp_dir, "x");
        CHECK(make_dirs(d) == 0);
        join(f, sizeof(f), d, "y");
        CHECK(write_file(f, "tmp") == 0);

        staging_cleanup_result r = staging_cleanup(mirror, import_dir, tmp_dir, true);
        CHECK(r.mirror == STAGING_REMOVED);
        CHECK(r.import == STAGING_KEPT);
        CHECK(r.tmp == STAGING_REMOVED);
        CHECK(!path_exists(mirror));
        CHECK(!path_exists(tmp_dir));
        join(f, sizeof(f), import_dir, "Farm_3/SaveGameInfo");
        CHECK(file_has(f, "user-import"));
    }

    /* 5. Once the user fixes/removes the files, the kept folder is removed. */
    {
        staging_cleanup_result r = staging_cleanup(mirror, import_dir, tmp_dir, false);
        CHECK(r.mirror == STAGING_ABSENT);
        CHECK(r.import == STAGING_REMOVED);
        CHECK(r.tmp == STAGING_ABSENT);
        CHECK(!path_exists(import_dir));
    }

    /* 6. tmp is a regular file (legacy oddity) -> removed as well. */
    {
        CHECK(write_file(tmp_dir, "not-a-dir") == 0);
        staging_cleanup_result r = staging_cleanup(mirror, import_dir, tmp_dir, false);
        CHECK(r.mirror == STAGING_ABSENT);
        CHECK(r.import == STAGING_ABSENT);
        CHECK(r.tmp == STAGING_REMOVED);
        CHECK(!path_exists(tmp_dir));
    }

    /* 7. NULL/empty paths and missing paths never fail or delete anything. */
    {
        staging_cleanup_result r = staging_cleanup(NULL, NULL, NULL, false);
        CHECK(r.mirror == STAGING_ABSENT);
        CHECK(r.import == STAGING_ABSENT);
        CHECK(r.tmp == STAGING_ABSENT);
        r = staging_cleanup("", "", "", true);
        CHECK(r.mirror == STAGING_ABSENT);
        CHECK(r.import == STAGING_ABSENT);
        CHECK(r.tmp == STAGING_ABSENT);
        CHECK(!staging_remove_tree(NULL));
        CHECK(!staging_remove_tree(""));
        CHECK(staging_remove_tree("/tmp/staging_cleanup_test_missing_path_does_not_exist"));
        CHECK(strcmp(staging_status_name(STAGING_ABSENT), "absent") == 0);
        CHECK(strcmp(staging_status_name(STAGING_REMOVED), "removed") == 0);
        CHECK(strcmp(staging_status_name(STAGING_KEPT), "kept") == 0);
        CHECK(strcmp(staging_status_name(STAGING_FAILED), "remove failed") == 0);
    }

    /* Persistent folders were never touched by any cleanup. */
    CHECK(file_has(p_saveinfo, "save"));
    CHECK(file_has(p_mod, "mod"));
    CHECK(file_has(p_log, "log"));
    CHECK(file_has(p_smapi_file, "cfg"));
    CHECK(file_has(p_content_file, "hashes"));

    /* 8. staging_remove_tree removes a nested tree and reports missing paths. */
    {
        char d[P_MAX], f[P_MAX];
        join(d, sizeof(d), root, "direct/a/b");
        CHECK(make_dirs(d) == 0);
        join(f, sizeof(f), d, "file");
        CHECK(write_file(f, "x") == 0);
        CHECK(staging_remove_tree(d));
        CHECK(!path_exists(d));
        CHECK(staging_remove_tree(d));
    }

    CHECK(staging_remove_tree(root));
    CHECK(!path_exists(root));

    if (failures != 0)
    {
        (void)fprintf(stderr, "%d check(s) failed\n", failures);
        return 1;
    }
    (void)printf("staging_cleanup_test: all checks passed\n");
    return 0;
}
