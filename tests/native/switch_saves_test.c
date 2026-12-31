/*
 * Host self-check for src/native/switch_saves.c (launcher save import).
 * No framework; exits non-zero on failure.
 *
 * Manual example (from the repository root, run the binary in a temp dir):
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror \
 *      -I src/native -I tests/native/stub_include \
 *      tests/native/switch_saves_test.c src/native/staging_cleanup.c \
 *      tests/native/stub_include/zlib_stub.c -o switch_saves_test
 *   mkdir -p /tmp/sst && cd /tmp/sst && /path/to/switch_saves_test
 *
 * Includes the real switch_saves.c with SD_ROOT_DIR overridden to "sdroot"
 * (relative to the current directory) and wraps fsync() to count calls.
 */
#include <dirent.h>
#include <errno.h>
#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

static int g_fsync_calls;
static int host_fsync(int fd);
#define fsync host_fsync
#define SD_ROOT_DIR "sdroot"
#include "switch_saves.c"
#undef fsync

static int host_fsync(int fd)
{
    (void)fd;
    g_fsync_calls++;
    return 0;
}

/* ---- fake libnx services ---- */
static int g_reader_mode; /* 0 fail open, 1 one candidate, 2 read error, 3 no saves, 4 rc=1 EOL */
static int g_mount_result;
static int g_reader_emitted;

Result fsOpenSaveDataInfoReader(FsSaveDataInfoReader *reader, FsSaveDataSpaceId space)
{
    (void)reader;
    if (g_reader_mode == 0)
        return 0x109;
    if (space == FsSaveDataSpaceId_All)
        return 0;
    return 0x109;
}

Result fsSaveDataInfoReaderRead(FsSaveDataInfoReader *reader, FsSaveDataInfo *infos, s64 count, s64 *out_count)
{
    (void)reader;
    (void)count;
    if (g_reader_mode == 2)
        return 0xBAD;
    if (g_reader_mode == 4)
    {
        *out_count = 0;
        return 1;
    }
    if (g_reader_mode == 1 && !g_reader_emitted)
    {
        g_reader_emitted = 1;
        memset(infos, 0, sizeof(*infos));
        infos[0].application_id = 0x0100E65002BB8000ULL;
        infos[0].save_data_type = FsSaveDataType_Account;
        infos[0].save_data_rank = FsSaveDataRank_Primary;
        infos[0].save_data_space_id = (u8)FsSaveDataSpaceId_User;
        *out_count = 1;
        return 0;
    }
    *out_count = 0;
    return 0;
}

void fsSaveDataInfoReaderClose(FsSaveDataInfoReader *reader) { (void)reader; }

Result fsOpenReadOnlySaveDataFileSystem(FsFileSystem *out, FsSaveDataSpaceId space, const FsSaveDataAttribute *attr)
{
    (void)space;
    (void)attr;
    out->handle = 7;
    out->closes = 0;
    return 0;
}

int fsdevMountDevice(const char *name, FsFileSystem fs)
{
    (void)name;
    (void)fs;
    return g_mount_result;
}

int fsdevUnmountDevice(const char *name)
{
    (void)name;
    return 0;
}

void fsFsClose(FsFileSystem *fs) { fs->closes++; }

void io_debugf(const char *fmt, ...)
{
    if (getenv("SWITCH_SAVES_TEST_VERBOSE") == NULL)
        return;
    va_list ap;
    va_start(ap, fmt);
    vfprintf(stderr, fmt, ap);
    fprintf(stderr, "\n");
    va_end(ap);
}

/* ---- test helpers ---- */
static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

#define SAVES_DIR "sdroot/home/.config/StardewValley/Saves"
#define IMPORT_DIR "sdroot/saves-import"
#define MIRROR_DIR "sdroot/official-save-data"

static void rm_rf(const char *path)
{
    struct stat st;
    if (lstat(path, &st) != 0)
        return;
    if (S_ISDIR(st.st_mode))
    {
        DIR *d = opendir(path);
        if (d != NULL)
        {
            struct dirent *e;
            while ((e = readdir(d)) != NULL)
            {
                if (strcmp(e->d_name, ".") == 0 || strcmp(e->d_name, "..") == 0)
                    continue;
                char child[1024];
                (void)snprintf(child, sizeof(child), "%s/%s", path, e->d_name);
                rm_rf(child);
            }
            closedir(d);
        }
        (void)rmdir(path);
    }
    else
    {
        (void)remove(path);
    }
}

static void mkpath(const char *path)
{
    char buf[1024];
    (void)snprintf(buf, sizeof(buf), "%s", path);
    for (char *p = buf + 1; *p != '\0'; p++)
    {
        if (*p != '/')
            continue;
        *p = '\0';
        (void)mkdir(buf, 0777);
        *p = '/';
    }
    (void)mkdir(buf, 0777);
}

static void put_bytes(const char *path, const void *data, size_t len)
{
    char dir[1024];
    (void)snprintf(dir, sizeof(dir), "%s", path);
    char *slash = strrchr(dir, '/');
    if (slash != NULL)
    {
        *slash = '\0';
        mkpath(dir);
    }
    FILE *f = fopen(path, "wb");
    if (f == NULL)
    {
        (void)fprintf(stderr, "put: cannot create %s (errno=%d)\n", path, errno);
        failures++;
        return;
    }
    if (len > 0 && fwrite(data, 1, len, f) != len)
        failures++;
    fclose(f);
}

static void put_str(const char *path, const char *s)
{
    put_bytes(path, s, strlen(s));
}

static int exists(const char *path)
{
    struct stat st;
    return stat(path, &st) == 0;
}

static void reset_sd(void)
{
    rm_rf("sdroot");
    g_reader_mode = 0;
    g_mount_result = 3;
    g_reader_emitted = 0;
    g_fsync_calls = 0;
}

static const char *VALID_FARMER =
    "\xEF\xBB\xBF<?xml version=\"1.0\" encoding=\"utf-8\"?>"
    "<Farmer xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"><name>Test</name></Farmer>";
static const char *VALID_GAME =
    "\xEF\xBB\xBF<?xml version=\"1.0\" encoding=\"utf-8\"?>"
    "<SaveGame xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"><gameVersion>1.6.15</gameVersion></SaveGame>";

/* Build a zlib stream using one stored deflate block (works with zlib_stub.c). */
static size_t build_stored_zlib(const unsigned char *payload, size_t len, unsigned char *out, size_t cap)
{
    if (len > 65535 || cap < 2 + 5 + len + 4)
        return 0;
    size_t n = 0;
    out[n++] = 0x78;
    out[n++] = 0x01;
    out[n++] = 0x01; /* BFINAL=1, BTYPE=00 */
    out[n++] = (unsigned char)(len & 0xFF);
    out[n++] = (unsigned char)((len >> 8) & 0xFF);
    unsigned nlen = (unsigned)((~len) & 0xFFFF);
    out[n++] = (unsigned char)(nlen & 0xFF);
    out[n++] = (unsigned char)((nlen >> 8) & 0xFF);
    memcpy(out + n, payload, len);
    n += len;
    /* adler32 not verified by the host stub; trailer is skipped. */
    out[n++] = 0;
    out[n++] = 0;
    out[n++] = 0;
    out[n++] = 0;
    return n;
}

static void write_sj01(const char *path, unsigned flags, const unsigned char *payload, size_t payload_len)
{
    unsigned char buf[4096];
    CHECK(payload_len + 5 <= sizeof(buf));
    memcpy(buf, "SJ01", 4);
    buf[4] = (unsigned char)flags;
    memcpy(buf + 5, payload, payload_len);
    put_bytes(path, buf, payload_len + 5);
}

static void write_valid_pair(const char *dir, const char *name)
{
    char p[512];
    (void)snprintf(p, sizeof(p), "%s/SaveGameInfo", dir);
    put_str(p, VALID_FARMER);
    (void)snprintf(p, sizeof(p), "%s/%s", dir, name);
    put_str(p, VALID_GAME);
}

static void test_xml_validator(void)
{
    const char *good =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
        "<!-- comment --><Farmer a=\"1 &amp; 2\" b='x'><x/><y><![CDATA[<z>]]>&#10;&lt;</y>"
        "<?pi data?></Farmer>\n";
    CHECK(save_xml_valid((const unsigned char *)good, strlen(good), "Farmer"));
    const char *minimal = "<SaveGame><a/></SaveGame>";
    CHECK(save_xml_valid((const unsigned char *)minimal, strlen(minimal), "SaveGame"));

    const char *bad_tags = "<?xml version=\"1.0\"?><Farmer><unclosed></Farmer>";
    CHECK(!save_xml_valid((const unsigned char *)bad_tags, strlen(bad_tags), "Farmer"));
    const char *mismatch = "<?xml version=\"1.0\"?><Farmer><a></Farmer>";
    CHECK(!save_xml_valid((const unsigned char *)mismatch, strlen(mismatch), "Farmer"));
    const char *garbage_root = "<Farmer>garbage</Farmer>";
    CHECK(!save_xml_valid((const unsigned char *)garbage_root, strlen(garbage_root), "Farmer"));
    const char *no_close = "<SaveGame><a></a>";
    CHECK(!save_xml_valid((const unsigned char *)no_close, strlen(no_close), "SaveGame"));
    const char *trailing = "<Farmer><a/></Farmer><Farmer/>";
    CHECK(!save_xml_valid((const unsigned char *)trailing, strlen(trailing), "Farmer"));
    const char *trailing_text = "<Farmer><a/></Farmer>oops";
    CHECK(!save_xml_valid((const unsigned char *)trailing_text, strlen(trailing_text), "Farmer"));
    const char *wrong_root = "<SaveGame><a/></SaveGame>";
    CHECK(!save_xml_valid((const unsigned char *)wrong_root, strlen(wrong_root), "Farmer"));
    const char *self_root = "<Farmer/>";
    CHECK(!save_xml_valid((const unsigned char *)self_root, strlen(self_root), "Farmer"));
    const char *bad_entity = "<Farmer><a>&bogus;</a></Farmer>";
    CHECK(!save_xml_valid((const unsigned char *)bad_entity, strlen(bad_entity), "Farmer"));
    const char *bare_amp = "<Farmer><a>a & b</a></Farmer>";
    CHECK(!save_xml_valid((const unsigned char *)bare_amp, strlen(bare_amp), "Farmer"));
    const char *bad_attr = "<Farmer a=\"unterminated><a/></Farmer>";
    CHECK(!save_xml_valid((const unsigned char *)bad_attr, strlen(bad_attr), "Farmer"));
    const char *empty = "";
    CHECK(!save_xml_valid((const unsigned char *)empty, 0, "Farmer"));

    unsigned char with_nul[64];
    const char *nul_src = "<Farmer><a>a</a></Farmer>";
    memcpy(with_nul, nul_src, strlen(nul_src));
    with_nul[14] = 0;
    CHECK(!save_xml_valid(with_nul, strlen(nul_src), "Farmer"));
    unsigned char with_ctrl[64];
    const char *ctrl_src = "<Farmer><a>a</a></Farmer>";
    memcpy(with_ctrl, ctrl_src, strlen(ctrl_src));
    with_ctrl[14] = 0x01;
    CHECK(!save_xml_valid(with_ctrl, strlen(ctrl_src), "Farmer"));
}

static void test_sj01_import(void)
{
    const char *json = "{\"save\":\"x\"}";

    /* Plain SJ01 (flags=0). */
    reset_sd();
    put_str(IMPORT_DIR "/Farm_123/SaveGameInfo", VALID_FARMER);
    write_sj01(IMPORT_DIR "/Farm_123/Farm_123", 0, (const unsigned char *)json, strlen(json));
    switch_saves_status s = switch_saves_import();
    CHECK(s.imported == 1 && s.failed == 0 && s.import_failed == 0);
    CHECK(!exists(IMPORT_DIR));
    CHECK(exists(SAVES_DIR "/Farm_123/Farm_123"));
    CHECK(g_fsync_calls == 2);
    {
        unsigned char got[64];
        size_t n = save_read_magic(SAVES_DIR "/Farm_123/Farm_123", got, sizeof(got));
        CHECK(n == 5 + strlen(json));
        CHECK(memcmp(got, "SJ01", 4) == 0 && got[4] == 0 && got[5] == '{');
    }

    /* Compressed SJ01 (flags=1, stored-block zlib payload). */
    reset_sd();
    put_str(IMPORT_DIR "/Farm_123/SaveGameInfo", VALID_FARMER);
    {
        unsigned char payload[64], z[128];
        size_t zlen = build_stored_zlib((const unsigned char *)json, strlen(json), z, sizeof(z));
        CHECK(zlen > 0);
        memcpy(payload, z, zlen);
        write_sj01(IMPORT_DIR "/Farm_123/Farm_123", 1, payload, zlen);
    }
    s = switch_saves_import();
    CHECK(s.imported == 1 && s.failed == 0 && s.import_failed == 0);
    CHECK(!exists(IMPORT_DIR));
    CHECK(exists(SAVES_DIR "/Farm_123/Farm_123"));
    CHECK(g_fsync_calls == 2);

    /* Truncated compressed SJ01: rejected, source kept. */
    reset_sd();
    put_str(IMPORT_DIR "/Farm_123/SaveGameInfo", VALID_FARMER);
    {
        unsigned char payload[64], z[128];
        size_t zlen = build_stored_zlib((const unsigned char *)json, strlen(json), z, sizeof(z));
        CHECK(zlen > 6);
        memcpy(payload, z, 6); /* header + block header only, payload cut off */
        write_sj01(IMPORT_DIR "/Farm_123/Farm_123", 1, payload, 6);
    }
    s = switch_saves_import();
    CHECK(s.imported == 0 && s.failed == 1 && s.import_failed == 1);
    CHECK(exists(IMPORT_DIR));
    CHECK(!exists(SAVES_DIR "/Farm_123"));

    /* Unknown flag bit: rejected. */
    reset_sd();
    put_str(IMPORT_DIR "/Farm_123/SaveGameInfo", VALID_FARMER);
    write_sj01(IMPORT_DIR "/Farm_123/Farm_123", 0x02, (const unsigned char *)json, strlen(json));
    s = switch_saves_import();
    CHECK(s.imported == 0 && s.failed == 1 && s.import_failed == 1);
    CHECK(exists(IMPORT_DIR));

    /* Plain SJ01 whose payload is not a JSON object: rejected. */
    reset_sd();
    put_str(IMPORT_DIR "/Farm_123/SaveGameInfo", VALID_FARMER);
    write_sj01(IMPORT_DIR "/Farm_123/Farm_123", 0, (const unsigned char *)"nope", 4);
    s = switch_saves_import();
    CHECK(s.imported == 0 && s.failed == 1 && s.import_failed == 1);
}

static void test_malformed_xml_rejected(void)
{
    reset_sd();
    put_str(IMPORT_DIR "/Farm_1/SaveGameInfo", "<?xml version=\"1.0\"?><Farmer><unclosed></Farmer>");
    put_str(IMPORT_DIR "/Farm_1/Farm_1", "<?xml version=\"1.0\"?><SaveGame><not-closed></SaveGame>");
    switch_saves_status s = switch_saves_import();
    CHECK(s.imported == 0 && s.failed == 1 && s.import_failed == 1);
    CHECK(exists(IMPORT_DIR));
    CHECK(!exists(SAVES_DIR "/Farm_1"));
}

static void test_backup_directory_is_extra(void)
{
    reset_sd();
    write_valid_pair(IMPORT_DIR "/Farm_1", "Farm_1");
    put_str(IMPORT_DIR "/Farm_1/Farm_1_old/user.dat", "previous save copy");
    switch_saves_status s = switch_saves_import();
    CHECK(s.imported == 1 && s.failed == 0 && s.import_failed == 0);
    CHECK(s.unimported);
    CHECK(exists(IMPORT_DIR "/Farm_1/Farm_1_old/user.dat"));
    CHECK(exists(SAVES_DIR "/Farm_1/SaveGameInfo"));
    CHECK(!exists(SAVES_DIR "/Farm_1/Farm_1_old"));

    /* Backup-named directory SaveGameInfo_old as well. */
    reset_sd();
    write_valid_pair(IMPORT_DIR "/Farm_2", "Farm_2");
    put_str(IMPORT_DIR "/Farm_2/SaveGameInfo_old/user.dat", "x");
    s = switch_saves_import();
    CHECK(s.imported == 1 && s.unimported);
    CHECK(exists(IMPORT_DIR));
}

static void test_metadata_files_ignored_in_save_folder(void)
{
    reset_sd();
    write_valid_pair(IMPORT_DIR "/Farm_3", "Farm_3");
    put_str(IMPORT_DIR "/Farm_3/.DS_Store", "junk");
    put_str(IMPORT_DIR "/Farm_3/._Farm_3", "appledouble");
    put_str(IMPORT_DIR "/Farm_3/startup_preferences", "<prefs/>");
    put_str(IMPORT_DIR "/Farm_3/.dbi_save_info.ini", "[info]\n");
    switch_saves_status s = switch_saves_import();
    CHECK(s.imported == 1 && s.failed == 0 && s.import_failed == 0);
    CHECK(!s.unimported);
    CHECK(!exists(IMPORT_DIR));
    CHECK(exists(SAVES_DIR "/Farm_3/SaveGameInfo"));

    /* A real unknown file still keeps saves-import/. */
    reset_sd();
    write_valid_pair(IMPORT_DIR "/Farm_4", "Farm_4");
    put_str(IMPORT_DIR "/Farm_4/notes.txt", "keep me");
    s = switch_saves_import();
    CHECK(s.imported == 1 && s.unimported);
    CHECK(exists(IMPORT_DIR "/Farm_4/notes.txt"));
}

static void test_fsync_with_backup_copies(void)
{
    reset_sd();
    write_valid_pair(IMPORT_DIR "/Farm_5", "Farm_5");
    put_str(IMPORT_DIR "/Farm_5/SaveGameInfo_old", VALID_FARMER);
    put_str(IMPORT_DIR "/Farm_5/Farm_5_old", VALID_GAME);
    switch_saves_status s = switch_saves_import();
    CHECK(s.imported == 1 && s.failed == 0);
    /* 2 staged pair files + 2 backup copies, each fsync()ed before success. */
    CHECK(g_fsync_calls == 4);
    CHECK(exists(SAVES_DIR "/Farm_5/Farm_5_old"));
}

static void test_console_mirror_errors(void)
{
    switch_saves_status s;

    /* All reader opens fail -> console_error. */
    reset_sd();
    g_reader_mode = 0;
    s = switch_saves_import();
    CHECK(s.console_error);
    CHECK(!s.mirrored);

    /* Candidate found, mount succeeds, mirror copy fails (host opendir fails):
     * 0 files + failed>0 must be console_error, not "no official saves". */
    reset_sd();
    g_reader_mode = 1;
    g_mount_result = 3;
    s = switch_saves_import();
    CHECK(s.console_error);
    CHECK(!s.mirrored);

    /* Mount failure -> console_error. */
    reset_sd();
    g_reader_mode = 1;
    g_mount_result = -1;
    s = switch_saves_import();
    CHECK(s.console_error);

    /* Reader read error -> console_error. */
    reset_sd();
    g_reader_mode = 2;
    s = switch_saves_import();
    CHECK(s.console_error);

    /* No saves at all -> no error. */
    reset_sd();
    g_reader_mode = 3;
    s = switch_saves_import();
    CHECK(!s.console_error);
    CHECK(!s.mirrored);

    /* NeXium rc=1/count=0 end-of-list -> no error. */
    reset_sd();
    g_reader_mode = 4;
    s = switch_saves_import();
    CHECK(!s.console_error);
}

int main(void)
{
    test_xml_validator();
    test_sj01_import();
    test_malformed_xml_rejected();
    test_backup_directory_is_extra();
    test_metadata_files_ignored_in_save_folder();
    test_fsync_with_backup_copies();
    test_console_mirror_errors();

    reset_sd();
    if (failures != 0)
    {
        (void)fprintf(stderr, "switch_saves_test: %d failure(s)\n", failures);
        return 1;
    }
    printf("switch_saves_test: all checks passed\n");
    return 0;
}
