/*
 * StardewMAPI-nx native launcher (Nintendo Switch homebrew, mono-nx AOT).
 *
 * Derived from native/hello/main.c, which is itself derived from
 * exelix11/mono-nx native/aot/source/main.c (MIT, Copyright (c) 2025 exelix).
 * The mono-nx launcher helpers in shared/ are a verbatim copy of
 * native/hello/shared/ (exelix11/mono-nx, MIT; see shared/LICENSE) and include
 * benhoyt/inih (BSD-3-Clause; see shared/third_party/ini/ini.h). See README.md
 * for the contract, attribution and evolution notes.
 *
 * RomFS layout (staged by scripts/stage_link.sh and the Makefile):
 *   romfs:/aot_config.ini        launcher configuration (see aot_config.ini)
 *   romfs:/icudt77l.dat          ICU data (staged by scripts/stage_aot.sh)
 *   romfs:/<trimmed>.dll         ILLink-trimmed assemblies, metadata + AOT
 *   romfs:/Stardew Valley.dll    default_assembly from aot_config.ini
 *
 * The AOT objects are linked statically and registered from the generated
 * mono_aot_modules.h (scripts/stage_aot.sh), CoreLib first.
 */
#include "core.h"
#include "build_info.h"
#include "switch_saves.h"
#include "overlay.h"
#include "sd_names.h"
#include "content_case.h"
#include "managed_env.h"

#include <dirent.h>
#include <errno.h>
#include <malloc.h>
#include <pthread.h>
#include <sys/stat.h>
#include <unistd.h>

/*
 * StardewMAPI-nx: lightweight memory monitor logged to the launcher log every
 * few seconds (libnx/newlib heap via mallinfo) to diagnose heap-partition
 * pressure on hardware. Only newlib's mallinfo is read here: calling Mono GC
 * APIs (mono_gc_get_used_size) from a plain pthread crashes Mono's coop mutex
 * on a foreign thread with a small newlib stack.
 * Runs only while the native frame profiler is enabled (MGRUNTIME_PROFILE=1,
 * set by aot_config.ini / managed.env / mgruntime-profile.flag); default runs
 * keep the launcher log free of per-second profiling and memory spam.
 */
static int launcher_profile_enabled(void)
{
    const char *value = getenv("MGRUNTIME_PROFILE");
    return value != NULL && value[0] != '\0' && !(value[0] == '0' && value[1] == '\0');
}

static void *launcher_mem_monitor(void *arg)
{
    (void)arg;
    for (;;)
    {
        svcSleepThread(3000000000ULL);
        struct mallinfo mi = mallinfo();
        io_debugf("mem: newlib used=%zuMB free=%zuMB arena=%zuMB",
            mi.uordblks / (1024u * 1024u), mi.fordblks / (1024u * 1024u), mi.arena / (1024u * 1024u));
    }
    return NULL;
}

static void launcher_start_mem_monitor(void)
{
    if (!launcher_profile_enabled())
        return;
    pthread_t thread;
    if (pthread_create(&thread, NULL, launcher_mem_monitor, NULL) == 0)
        (void)pthread_detach(thread);
}

/*
 * mono_aot_modules.h expands to one STATIC_MONO_SYM(mono_aot_module_*_info);
 * per trimmed module, with mono_aot_module_System_Private_CoreLib_info first.
 * With scripts/stage_aot.sh --aot-dedup the header ends with
 * mono_aot_module_aot_instances_info: mono_aot_register_module() reads its
 * MONO_AOT_FILE_FLAG_EAGER_LOAD module info and records the container assembly
 * (aot-instances) so the runtime can lazily load it and resolve deduplicated
 * value-type generic instances; registration order after CoreLib is fine
 * because all modules are registered before mono_jit_exec().
 * The macro is #undef'd right after the include inside main().
 */
#define STATIC_MONO_SYM(x) do { \
    extern void *x; \
    mono_aot_register_module(x); \
} while (0)

/*
 * SD-card home for the managed runtime (mono-nx CoreLib has no /etc/passwd).
 * Managed code must see a rooted POSIX path: .NET's Unix Path.GetFullPath
 * treats "sdmc:/..." as a relative path (its first character is not '/'),
 * which makes FileSystem.CreateDirectory fail its Debug.Assert and
 * Environment.GetFolderPath() return "". newlib resolves device-less paths on
 * the current directory's device, so main() moves the cwd to
 * "sdmc:/switch/StardewMAPI-nx" before mono_jit_exec() (after the RomFS
 * assembly is opened); the C-side mkdir() calls below use the explicit "sdmc:"
 * prefix. Every runtime file lives under that single SD folder
 * (sdmc:/switch/StardewMAPI-nx/...), next to the NRO/NSP on the SD card.
 */
#define LAUNCHER_HOME_DIR "/switch/StardewMAPI-nx/home"
#define LAUNCHER_SD_PREFIX "sdmc:"
#define LAUNCHER_SD_ROOT_DIR "/switch/StardewMAPI-nx"
#define LAUNCHER_SD_ROOT LAUNCHER_SD_PREFIX LAUNCHER_SD_ROOT_DIR

/*
 * Create the persistent SD-card directories used by the default
 * aot_config.ini (sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-<date>-
 * <time>.log, so the per-run log directory logs/launcher/ too), by overlay
 * test configs (sdmc:/switch/StardewMAPI-nx/<log>.txt), by SWITCH-SMAPI's
 * logs/ folder (SMAPI-latest.txt, created by the managed host) and by the
 * managed home tree (HOME/XDG_* below). The one-shot staging folders
 * official-save-data/ and saves-import/ are created lazily by
 * switch_saves_import() and removed when it finishes; tmp/ is no longer
 * created (TMPDIR points at home/.cache) and a legacy one is removed by the
 * same cleanup. mkdir() fails with EEXIST on later runs, which is fine; the
 * return value is ignored.
 */
static void launcher_ensure_sdmc_log_dirs(void)
{
    (void)mkdir(LAUNCHER_SD_PREFIX "/switch", 0777);
    (void)mkdir(LAUNCHER_SD_ROOT, 0777);
    (void)mkdir(LAUNCHER_SD_ROOT "/logs", 0777);
    (void)mkdir(LAUNCHER_SD_ROOT "/logs/launcher", 0777);
    (void)mkdir(LAUNCHER_SD_ROOT "/Content", 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR, 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR "/.local", 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR "/.local/share", 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR "/.config", 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR "/.cache", 0777);
}

/*
 * NSP builds embed Content/ in the Program NCA RomFS (romfs:/Content).
 * MonoGame's native asset opens (fopen) resolve the romfs: device directly,
 * but Content/ContentHashes.json is read through .NET System.IO on the SD
 * card (managed paths resolve on the cwd device sdmc:), and the embedded
 * SMAPI host's ContentPath uses the same split. Advertise romfs:/Content to
 * the managed host (STARDEWMAPI_NX_CONTENT_ROOT) and mirror that single
 * manifest file to sdmc:/switch/StardewMAPI-nx/Content/ContentHashes.json when
 * it is missing or differs. NRO/SD builds have no romfs:/Content, so this is
 * a no-op there and the SD/NRO layout is unchanged.
 */
#define LAUNCHER_CONTENT_HASHES_ROMFS "romfs:/Content/ContentHashes.json"
#define LAUNCHER_CONTENT_ROOT_ROMFS "romfs:/Content"
#define LAUNCHER_CONTENT_ROOT_ENV "STARDEWMAPI_NX_CONTENT_ROOT"
#define LAUNCHER_CONTENT_DIR_SD LAUNCHER_SD_ROOT "/Content"
#define LAUNCHER_CONTENT_HASHES_SD LAUNCHER_CONTENT_DIR_SD "/ContentHashes.json"

#define LAUNCHER_SMAPI_INTERNAL_ROMFS "romfs:/smapi-internal"
#define LAUNCHER_MODS_ROMFS "romfs:/Mods"
#define LAUNCHER_SMAPI_INTERNAL_SD LAUNCHER_SD_ROOT "/smapi-internal"
#define LAUNCHER_MODS_SD LAUNCHER_SD_ROOT "/Mods"
#define LAUNCHER_MIRROR_PATH_MAX 512
#define LAUNCHER_MIRROR_MAX_DEPTH 16
#define LAUNCHER_MODS_MIRROR_ID LAUNCHER_MODS_SD "/.stardewmapi-mirror-id"
#define LAUNCHER_TICKS_PER_MS 19200ULL

/*
 * Progress state for mirroring romfs:/Mods to the SD card. The first run copies
 * the whole mod data tree (tens of thousands of small files on a large mod
 * pack), so the overlay shows file/byte progress and the launcher log records
 * it periodically. Subsequent runs skip the mirror when the RomFS tree
 * signature matches the marker written after a complete copy.
 */
static bool g_mp_tracking = false;
static int g_mp_phase = 0; /* 0 = checking existing files, 1 = copying pending files */
static unsigned g_mp_total_files = 0;
static unsigned long long g_mp_total_bytes = 0;
static unsigned g_mp_files_done = 0;
static unsigned long long g_mp_bytes_done = 0;
static unsigned long long g_mp_start_ms = 0;
static unsigned long long g_mp_last_paint_ms = 0;
static unsigned long long g_mp_last_log_ms = 0;
static char g_mp_first_error[LAUNCHER_MIRROR_PATH_MAX + 96] = "";

static unsigned long long launcher_now_ms(void)
{
    return (unsigned long long)svcGetSystemTick() / LAUNCHER_TICKS_PER_MS;
}

static void launcher_mp_log(bool force)
{
    if (!g_mp_tracking)
        return;
    unsigned long long now = launcher_now_ms();
    if (!force && now - g_mp_last_log_ms < 3000)
        return;
    g_mp_last_log_ms = now;
    io_debugf("stardewmapi-nx: romfs Mods mirror progress: %u/%u files, %llu/%llu bytes, elapsed=%llums",
        g_mp_files_done, g_mp_total_files, g_mp_bytes_done, g_mp_total_bytes, now - g_mp_start_ms);
}

static void launcher_mp_paint(bool force)
{
    if (!g_mp_tracking || !overlay_active())
        return;
    unsigned long long now = launcher_now_ms();
    if (!force && now - g_mp_last_paint_ms < 120)
        return;
    g_mp_last_paint_ms = now;

    unsigned long long pct = g_mp_total_files > 0
        ? ((unsigned long long)g_mp_files_done * 100ULL) / (unsigned long long)g_mp_total_files
        : 100ULL;
    if (pct > 100ULL)
        pct = 100ULL;

    unsigned long long mb_done = g_mp_bytes_done / (1024ULL * 1024ULL);
    unsigned long long mb_done_t = (g_mp_bytes_done * 10ULL / (1024ULL * 1024ULL)) % 10ULL;
    unsigned long long mb_total = g_mp_total_bytes / (1024ULL * 1024ULL);
    unsigned long long mb_total_t = (g_mp_total_bytes * 10ULL / (1024ULL * 1024ULL)) % 10ULL;
    unsigned long long elapsed_s = (now - g_mp_start_ms) / 1000ULL;

    char detail[192];
    (void)snprintf(detail, sizeof(detail),
        "%u / %u files   %llu.%llu / %llu.%llu MiB   %02llu:%02llu",
        g_mp_files_done, g_mp_total_files,
        mb_done, mb_done_t, mb_total, mb_total_t,
        elapsed_s / 60ULL, elapsed_s % 60ULL);

    const char *note = g_mp_first_error[0] != '\0'
        ? g_mp_first_error
        : (g_mp_phase == 1
            ? "Copying only the files that are missing or differ; later launches skip this step."
            : "Checking the existing files against the data inside this NSP.");
    const char *status = g_mp_phase == 1
        ? "Copying mod data to the SD card..."
        : "Checking mod data on the SD card...";
    overlay_progress("StardewMAPI-nx", status, (unsigned)pct, detail, note);
}

/* Return 1 when both files exist, have the same size and identical bytes. */
static int launcher_files_equal(const char *a_path, const char *b_path)
{
    unsigned char ba[16384];
    unsigned char bb[16384];
    struct stat sa;
    struct stat sb;

    if (stat(a_path, &sa) != 0 || stat(b_path, &sb) != 0)
        return 0;
    if (sa.st_size != sb.st_size)
        return 0;

    FILE *a = fopen(a_path, "rb");
    if (a == NULL)
        return 0;
    FILE *b = fopen(b_path, "rb");
    if (b == NULL)
    {
        (void)fclose(a);
        return 0;
    }

    int equal = 1;
    for (;;)
    {
        size_t na = fread(ba, 1, sizeof(ba), a);
        size_t nb = fread(bb, 1, sizeof(bb), b);
        if (na != nb || (na > 0 && memcmp(ba, bb, na) != 0))
        {
            equal = 0;
            break;
        }
        if (na < sizeof(ba))
        {
            if (ferror(a) || ferror(b))
                equal = 0;
            break;
        }
    }

    (void)fclose(a);
    (void)fclose(b);
    return equal;
}

/* Copy src_path to dst_path (newlib stdio, 128 KiB chunks); return 0 on success. */
static int launcher_copy_file(const char *src_path, const char *dst_path)
{
    static unsigned char buf[131072]; /* larger chunk: fewer fsdev write round-trips over MTP/SD */
    errno = 0;
    FILE *in = fopen(src_path, "rb");
    if (in == NULL)
    {
        io_debugf("stardewmapi-nx: romfs mirror: source open failed: %s (errno=%d)", src_path, errno);
        return -1;
    }
    errno = 0;
    FILE *out = fopen(dst_path, "wb");
    if (out == NULL)
    {
        io_debugf("stardewmapi-nx: romfs mirror: destination open failed: %s (errno=%d)", dst_path, errno);
        (void)fclose(in);
        return -1;
    }

    int ok = 1;
    for (;;)
    {
        size_t n = fread(buf, 1, sizeof(buf), in);
        if (n > 0 && fwrite(buf, 1, n, out) != n)
        {
            ok = 0;
            break;
        }
        if (g_mp_tracking && n > 0)
        {
            g_mp_bytes_done += (unsigned long long)n;
            launcher_mp_paint(false);
            launcher_mp_log(false);
        }
        if (n < sizeof(buf))
        {
            if (ferror(in))
                ok = 0;
            break;
        }
    }

    if (fclose(out) != 0)
        ok = 0;
    if (fclose(in) != 0)
        ok = 0;
    return ok ? 0 : -1;
}

static void launcher_mirror_romfs_content_manifest(void)
{
    if (access(LAUNCHER_CONTENT_HASHES_ROMFS, R_OK) != 0)
        return;

    (void)setenv(LAUNCHER_CONTENT_ROOT_ENV, LAUNCHER_CONTENT_ROOT_ROMFS, 1);
    (void)mkdir(LAUNCHER_CONTENT_DIR_SD, 0777);

    if (launcher_files_equal(LAUNCHER_CONTENT_HASHES_ROMFS, LAUNCHER_CONTENT_HASHES_SD))
    {
        io_debugf("stardewmapi-nx: NSP romfs Content detected, ContentHashes.json already up to date on SD");
        return;
    }
    if (launcher_copy_file(LAUNCHER_CONTENT_HASHES_ROMFS, LAUNCHER_CONTENT_HASHES_SD) == 0)
    {
        io_debugf("stardewmapi-nx: NSP romfs Content detected, ContentHashes.json mirrored to SD");
    }
    else
    {
        io_debugf("stardewmapi-nx: NSP romfs Content detected, failed to mirror ContentHashes.json to SD");
    }
}

/*
 * NSP builds also embed SMAPI internal files and baked mod data in the Program
 * NCA RomFS (romfs:/smapi-internal, romfs:/Mods), while SMAPI and the baked
 * mod catalog keep using the POSIX-rooted SD paths
 * (/switch/StardewMAPI-nx/smapi-internal, /switch/StardewMAPI-nx/Mods; see
 * SwitchHostPaths and BakedModEntry.DirectoryPath). Mirror both RomFS trees to
 * sdmc:/switch/StardewMAPI-nx/... before Mono starts:
 *   - only when the RomFS directory exists, so NRO/SD builds are a no-op;
 *   - SD files with identical bytes are left untouched (idempotent);
 *   - missing SD files are copied and changed SD files are updated;
 *   - user-editable config files (config.json, config.user.json,
 *     SMAPI-config.json) are never overwritten when an SD copy already exists,
 *     so user settings survive a re-mirror / NSP update;
 *   - SD files that are not present in the RomFS (user mods, extra assets)
 *     are never touched, and nothing on SD is deleted.
 */

typedef struct
{
    unsigned copied;
    unsigned unchanged;
    unsigned user_kept;
    unsigned failed;
} launcher_mirror_counts;

static int launcher_is_dir(const char *path)
{
    struct stat st;
    return stat(path, &st) == 0 && S_ISDIR(st.st_mode);
}

static int launcher_is_file(const char *path)
{
    struct stat st;
    return stat(path, &st) == 0 && S_ISREG(st.st_mode);
}

static int launcher_join_path(char *dst, size_t cap, const char *dir, const char *name)
{
    size_t dlen = strlen(dir);
    size_t nlen = strlen(name);
    int slash = dlen > 0 && dir[dlen - 1] != '/';

    if (dlen + (slash ? 1u : 0u) + nlen + 1u > cap)
        return 0;

    memcpy(dst, dir, dlen);
    size_t pos = dlen;
    if (slash)
        dst[pos++] = '/';
    memcpy(dst + pos, name, nlen);
    dst[pos + nlen] = '\0';
    return 1;
}

/* mkdir -p for SD paths ("sdmc:/switch/StardewMAPI-nx/..."); existing directories are fine. */
static void launcher_mkdir_p(const char *path)
{
    char buf[LAUNCHER_MIRROR_PATH_MAX];
    size_t len = strlen(path);
    if (len == 0 || len >= sizeof(buf))
        return;

    memcpy(buf, path, len + 1);
    char *start = strchr(buf, ':');
    start = start != NULL ? start + 1 : buf;
    for (char *p = start; *p != '\0'; p++)
    {
        if (*p != '/' || p == start)
            continue;
        *p = '\0';
        if (mkdir(buf, 0777) != 0 && errno != EEXIST)
            io_debugf("stardewmapi-nx: mkdir(%s) failed (errno=%d)", buf, errno);
        *p = '/';
    }
    if (mkdir(buf, 0777) != 0 && errno != EEXIST)
        io_debugf("stardewmapi-nx: mkdir(%s) failed (errno=%d)", buf, errno);
}

static int launcher_name_equals_ci(const char *a, const char *b)
{
    while (*a != '\0' && *b != '\0')
    {
        unsigned char ca = (unsigned char)*a++;
        unsigned char cb = (unsigned char)*b++;
        if (ca >= 'A' && ca <= 'Z')
            ca = (unsigned char)(ca - 'A' + 'a');
        if (cb >= 'A' && cb <= 'Z')
            cb = (unsigned char)(cb - 'A' + 'a');
        if (ca != cb)
            return 0;
    }
    return *a == '\0' && *b == '\0';
}

/* User-editable config files whose existing SD copy is preserved by the mirror. */
static int launcher_is_user_config_name(const char *name)
{
    return launcher_name_equals_ci(name, "config.json")
        || launcher_name_equals_ci(name, "config.user.json")
        || launcher_name_equals_ci(name, "SMAPI-config.json");
}

static void launcher_mirror_file(const char *src, const char *dst, const char *name, launcher_mirror_counts *counts)
{
    struct stat st;
    unsigned long long size = stat(src, &st) == 0 && st.st_size > 0 ? (unsigned long long)st.st_size : 0ULL;

    if (launcher_files_equal(src, dst))
    {
        counts->unchanged++;
        if (g_mp_tracking)
        {
            g_mp_bytes_done += size;
            launcher_mp_paint(false);
        }
        return;
    }
    if (launcher_is_user_config_name(name) && access(dst, F_OK) == 0)
    {
        counts->user_kept++;
        if (g_mp_tracking)
        {
            g_mp_bytes_done += size;
            launcher_mp_paint(false);
        }
        return;
    }
    if (launcher_copy_file(src, dst) == 0)
    {
        counts->copied++;
        return;
    }
    /* Ensure the destination directory exists before retrying once (defensive:
     * nested RomFS directories should already have been created). */
    {
        char parent[LAUNCHER_MIRROR_PATH_MAX];
        size_t plen = strlen(dst);
        if (plen < sizeof(parent))
        {
            memcpy(parent, dst, plen + 1);
            char *slash = strrchr(parent, '/');
            if (slash != NULL && slash != parent)
            {
                *slash = '\0';
                launcher_mkdir_p(parent);
            }
        }
    }
    if (launcher_copy_file(src, dst) == 0)
    {
        counts->copied++;
        return;
    }
    {
        int err = errno;
        counts->failed++;
        if (g_mp_first_error[0] == '\0')
        {
            (void)snprintf(g_mp_first_error, sizeof(g_mp_first_error), "Copy failed: %s (errno %d)", name, err);
        }
        if (counts->failed <= 256)
        {
            io_debugf("stardewmapi-nx: romfs mirror copy failed: %s -> %s (errno=%d)", src, dst, err);
        }
    }
}

static void launcher_mirror_tree(const char *src_dir, const char *dst_dir, launcher_mirror_counts *counts, unsigned depth)
{
    if (depth > LAUNCHER_MIRROR_MAX_DEPTH)
    {
        counts->failed++;
        return;
    }

    DIR *dir = opendir(src_dir);
    if (dir == NULL)
    {
        io_debugf("stardewmapi-nx: opendir(%s) failed (errno=%d)", src_dir, errno);
        counts->failed++;
        return;
    }

    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL)
    {
        if (strcmp(entry->d_name, ".") == 0 || strcmp(entry->d_name, "..") == 0)
            continue;
        if (strchr(entry->d_name, '/') != NULL || strchr(entry->d_name, '\\') != NULL)
            continue;

        char src_path[LAUNCHER_MIRROR_PATH_MAX];
        char dst_path[LAUNCHER_MIRROR_PATH_MAX];
        if (!launcher_join_path(src_path, sizeof(src_path), src_dir, entry->d_name)
            || !launcher_join_path(dst_path, sizeof(dst_path), dst_dir, entry->d_name))
        {
            io_debugf("stardewmapi-nx: romfs mirror path too long under %s", src_dir);
            counts->failed++;
            continue;
        }

        if (launcher_is_dir(src_path))
        {
            launcher_mkdir_p(dst_path);
            launcher_mirror_tree(src_path, dst_path, counts, depth + 1);
        }
        else if (launcher_is_file(src_path))
        {
            launcher_mirror_file(src_path, dst_path, entry->d_name, counts);
            if (g_mp_tracking)
            {
                g_mp_files_done++;
                launcher_mp_paint(false);
                launcher_mp_log(false);
            }
        }
    }
    closedir(dir);
}

static void launcher_mirror_romfs_tree(const char *label, const char *romfs_dir, const char *sd_dir)
{
    if (!launcher_is_dir(romfs_dir))
        return;

    launcher_mkdir_p(sd_dir);
    launcher_mirror_counts counts = {0, 0, 0, 0};
    launcher_mirror_tree(romfs_dir, sd_dir, &counts, 0);
    io_debugf("stardewmapi-nx: NSP romfs %s detected, mirrored to SD (%u copied, %u up to date, %u user config kept, %u failed)",
              label, counts.copied, counts.unchanged, counts.user_kept, counts.failed);
}

typedef struct
{
    unsigned files;
    unsigned long long bytes;
    unsigned long long sig;
} launcher_tree_stats;

static unsigned long long launcher_fnv1a_update(unsigned long long h, const void *data, size_t len)
{
    const unsigned char *p = (const unsigned char *)data;
    for (size_t i = 0; i < len; i++)
    {
        h ^= (unsigned long long)p[i];
        h *= 1099511628211ULL;
    }
    return h;
}

/* Count files/bytes in src_dir and build an order-independent tree signature (path + size XOR). */
static void launcher_tree_scan(const char *src_dir, const char *rel_dir, launcher_tree_stats *stats, unsigned depth)
{
    if (depth > LAUNCHER_MIRROR_MAX_DEPTH)
        return;
    DIR *dir = opendir(src_dir);
    if (dir == NULL)
        return;
    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL)
    {
        if (strcmp(entry->d_name, ".") == 0 || strcmp(entry->d_name, "..") == 0)
            continue;
        if (strchr(entry->d_name, '/') != NULL || strchr(entry->d_name, '\\') != NULL)
            continue;
        char src_path[LAUNCHER_MIRROR_PATH_MAX];
        char rel_path[LAUNCHER_MIRROR_PATH_MAX];
        if (!launcher_join_path(src_path, sizeof(src_path), src_dir, entry->d_name))
            continue;
        int n;
        if (rel_dir != NULL && rel_dir[0] != '\0')
            n = snprintf(rel_path, sizeof(rel_path), "%s/%s", rel_dir, entry->d_name);
        else
            n = snprintf(rel_path, sizeof(rel_path), "%s", entry->d_name);
        if (n < 0 || n >= (int)sizeof(rel_path))
            continue;
        if (launcher_is_dir(src_path))
        {
            launcher_tree_scan(src_path, rel_path, stats, depth + 1);
        }
        else if (launcher_is_file(src_path))
        {
            struct stat st;
            unsigned long long size = stat(src_path, &st) == 0 && st.st_size > 0 ? (unsigned long long)st.st_size : 0ULL;
            unsigned long long h = 1469598103934665603ULL;
            h = launcher_fnv1a_update(h, rel_path, strlen(rel_path));
            h = launcher_fnv1a_update(h, &size, sizeof(size));
            stats->sig ^= h;
            stats->files++;
            stats->bytes += size;
        }
    }
    closedir(dir);
}

static bool launcher_read_mirror_id(char *out, size_t cap)
{
    FILE *f = fopen(LAUNCHER_MODS_MIRROR_ID, "r");
    if (f == NULL)
        return false;
    if (fgets(out, (int)cap, f) == NULL)
    {
        (void)fclose(f);
        return false;
    }
    (void)fclose(f);
    size_t len = strlen(out);
    while (len > 0 && (out[len - 1] == '\n' || out[len - 1] == '\r'))
        out[--len] = '\0';
    return len > 0;
}

static void launcher_write_mirror_id(unsigned long long sig)
{
    FILE *f = fopen(LAUNCHER_MODS_MIRROR_ID, "w");
    if (f == NULL)
        return;
    (void)fprintf(f, "v1 %016llx\n", sig);
    (void)fclose(f);
}

static void launcher_wait_after_mirror_error(const char *message)
{
    overlay_error("Mod data copy to SD failed", message,
        "Press A to continue anyway, + to exit (details in the launcher log)");
    PadState pad;
    padConfigureInput(1, HidNpadStyleSet_NpadStandard);
    padInitializeDefault(&pad);
    for (;;)
    {
        if (!appletMainLoop())
            break;
        padUpdate(&pad);
        u64 down = padGetButtonsDown(&pad);
        if (down & HidNpadButton_Plus)
        {
            overlay_end();
            application_force_exit();
            svcExitProcess();
        }
        if (down & HidNpadButton_A)
            break;
        svcSleepThread(16000000ULL);
    }
}

typedef struct
{
    char *rel;
    unsigned long long size;
} launcher_pending_entry;

typedef struct
{
    launcher_pending_entry *items;
    size_t count;
    size_t cap;
    unsigned long long bytes;
} launcher_pending_list;

static bool launcher_pending_add(launcher_pending_list *list, const char *rel, unsigned long long size)
{
    if (list->count == list->cap)
    {
        size_t new_cap = list->cap == 0 ? 256 : list->cap * 2;
        launcher_pending_entry *grown = (launcher_pending_entry *)realloc(list->items, new_cap * sizeof(*grown));
        if (grown == NULL)
            return false;
        list->items = grown;
        list->cap = new_cap;
    }
    size_t len = strlen(rel);
    char *copy = (char *)malloc(len + 1);
    if (copy == NULL)
        return false;
    memcpy(copy, rel, len + 1);
    list->items[list->count].rel = copy;
    list->items[list->count].size = size;
    list->count++;
    list->bytes += size;
    return true;
}

static void launcher_pending_free(launcher_pending_list *list)
{
    for (size_t i = 0; i < list->count; i++)
        free(list->items[i].rel);
    free(list->items);
    list->items = NULL;
    list->count = 0;
    list->cap = 0;
    list->bytes = 0;
}

/* Phase 1: verify each existing SD file; queue missing/different files for phase 2. */
static void launcher_check_tree(const char *src_dir, const char *dst_dir, const char *rel_dir,
    launcher_pending_list *pending, launcher_mirror_counts *counts, unsigned depth)
{
    if (depth > LAUNCHER_MIRROR_MAX_DEPTH)
    {
        counts->failed++;
        return;
    }
    DIR *dir = opendir(src_dir);
    if (dir == NULL)
    {
        io_debugf("stardewmapi-nx: romfs mirror check: opendir(%s) failed (errno=%d)", src_dir, errno);
        counts->failed++;
        return;
    }
    struct dirent *entry;
    while ((entry = readdir(dir)) != NULL)
    {
        if (strcmp(entry->d_name, ".") == 0 || strcmp(entry->d_name, "..") == 0)
            continue;
        if (strchr(entry->d_name, '/') != NULL || strchr(entry->d_name, '\\') != NULL)
            continue;

        char src_path[LAUNCHER_MIRROR_PATH_MAX];
        char dst_path[LAUNCHER_MIRROR_PATH_MAX];
        char rel_path[LAUNCHER_MIRROR_PATH_MAX];
        if (!launcher_join_path(src_path, sizeof(src_path), src_dir, entry->d_name)
            || !launcher_join_path(dst_path, sizeof(dst_path), dst_dir, entry->d_name))
        {
            io_debugf("stardewmapi-nx: romfs mirror check: path too long under %s", src_dir);
            counts->failed++;
            continue;
        }
        int rn;
        if (rel_dir != NULL && rel_dir[0] != '\0')
            rn = snprintf(rel_path, sizeof(rel_path), "%s/%s", rel_dir, entry->d_name);
        else
            rn = snprintf(rel_path, sizeof(rel_path), "%s", entry->d_name);
        if (rn < 0 || rn >= (int)sizeof(rel_path))
        {
            counts->failed++;
            continue;
        }

        if (launcher_is_dir(src_path))
        {
            launcher_mkdir_p(dst_path);
            launcher_check_tree(src_path, dst_path, rel_path, pending, counts, depth + 1);
        }
        else if (launcher_is_file(src_path))
        {
            struct stat st;
            unsigned long long size = stat(src_path, &st) == 0 && st.st_size > 0 ? (unsigned long long)st.st_size : 0ULL;
            if (launcher_is_user_config_name(entry->d_name) && access(dst_path, F_OK) == 0)
            {
                counts->user_kept++;
            }
            else if (launcher_files_equal(src_path, dst_path))
            {
                counts->unchanged++;
            }
            else if (!launcher_pending_add(pending, rel_path, size))
            {
                io_debugf("stardewmapi-nx: romfs mirror check: out of memory queueing %s", rel_path);
                counts->failed++;
            }
            if (g_mp_tracking)
            {
                g_mp_files_done++;
                g_mp_bytes_done += size;
                launcher_mp_paint(false);
                launcher_mp_log(false);
            }
        }
    }
    closedir(dir);
}

/* Phase 2: copy the queued missing/different files. */
static void launcher_copy_pending(const launcher_pending_list *pending, launcher_mirror_counts *counts)
{
    for (size_t i = 0; i < pending->count; i++)
    {
        const char *rel = pending->items[i].rel;
        char src[LAUNCHER_MIRROR_PATH_MAX];
        char dst[LAUNCHER_MIRROR_PATH_MAX];
        int sn = snprintf(src, sizeof(src), "%s/%s", LAUNCHER_MODS_ROMFS, rel);
        int dn = snprintf(dst, sizeof(dst), "%s/%s", LAUNCHER_MODS_SD, rel);
        if (sn < 0 || sn >= (int)sizeof(src) || dn < 0 || dn >= (int)sizeof(dst))
        {
            counts->failed++;
            continue;
        }
        if (launcher_copy_file(src, dst) != 0)
        {
            /* Ensure the destination directory exists, then retry once. */
            char parent[LAUNCHER_MIRROR_PATH_MAX];
            size_t plen = strlen(dst);
            if (plen < sizeof(parent))
            {
                memcpy(parent, dst, plen + 1);
                char *slash = strrchr(parent, '/');
                if (slash != NULL && slash != parent)
                {
                    *slash = '\0';
                    launcher_mkdir_p(parent);
                }
            }
            if (launcher_copy_file(src, dst) != 0)
            {
                int err = errno;
                counts->failed++;
                const char *slash = strrchr(rel, '/');
                const char *name = slash != NULL ? slash + 1 : rel;
                if (g_mp_first_error[0] == '\0')
                    (void)snprintf(g_mp_first_error, sizeof(g_mp_first_error), "Copy failed: %s (errno %d)", name, err);
                if (counts->failed <= 256)
                    io_debugf("stardewmapi-nx: romfs mirror copy failed: %s -> %s (errno=%d)", src, dst, err);
                if (g_mp_tracking)
                {
                    g_mp_files_done++;
                    launcher_mp_paint(false);
                    launcher_mp_log(false);
                }
                continue;
            }
        }
        counts->copied++;
        if (g_mp_tracking)
        {
            g_mp_files_done++;
            launcher_mp_paint(false);
            launcher_mp_log(false);
        }
    }
}

static void launcher_mirror_romfs_mod_data(void)
{
    launcher_mirror_romfs_tree("smapi-internal", LAUNCHER_SMAPI_INTERNAL_ROMFS, LAUNCHER_SMAPI_INTERNAL_SD);

    if (!launcher_is_dir(LAUNCHER_MODS_ROMFS))
        return;

    launcher_tree_stats stats = {0, 0, 0};
    launcher_tree_scan(LAUNCHER_MODS_ROMFS, "", &stats, 0);

    char marker[64];
    char expected[64];
    (void)snprintf(expected, sizeof(expected), "v1 %016llx", stats.sig);
    if (launcher_is_dir(LAUNCHER_MODS_SD) && launcher_read_mirror_id(marker, sizeof(marker))
        && strcmp(marker, expected) == 0)
    {
        io_debugf("stardewmapi-nx: NSP romfs Mods detected, SD mirror up to date (%u files, %llu bytes, id %016llx)",
            stats.files, stats.bytes, stats.sig);
        return;
    }

    bool show_overlay = stats.files > 200 || stats.bytes > (8ULL * 1024ULL * 1024ULL);
    g_mp_tracking = true;
    g_mp_phase = 0;
    g_mp_total_files = stats.files;
    g_mp_total_bytes = stats.bytes;
    g_mp_files_done = 0;
    g_mp_bytes_done = 0;
    g_mp_first_error[0] = '\0';
    g_mp_start_ms = launcher_now_ms();
    g_mp_last_paint_ms = 0;
    g_mp_last_log_ms = 0;

    io_debugf("stardewmapi-nx: NSP romfs Mods detected, checking/mirroring to SD (%u files, %llu bytes, id %016llx)",
        stats.files, stats.bytes, stats.sig);
    if (show_overlay)
    {
        overlay_begin("StardewMAPI-nx");
        launcher_mp_paint(true);
        launcher_mp_log(true);
    }

    launcher_mkdir_p(LAUNCHER_MODS_SD);
    launcher_pending_list pending = {0, 0, 0, 0};
    launcher_mirror_counts counts = {0, 0, 0, 0};
    launcher_check_tree(LAUNCHER_MODS_ROMFS, LAUNCHER_MODS_SD, "", &pending, &counts, 0);

    g_mp_files_done = stats.files;
    g_mp_bytes_done = stats.bytes;
    if (show_overlay)
        launcher_mp_paint(true);
    launcher_mp_log(true);
    io_debugf("stardewmapi-nx: romfs Mods check complete: %u unchanged, %u need copy (%llu bytes), %u user config kept, %u failed",
        counts.unchanged, (unsigned)pending.count, pending.bytes, counts.user_kept, counts.failed);

    if (pending.count > 0)
    {
        g_mp_phase = 1;
        g_mp_total_files = (unsigned)pending.count;
        g_mp_total_bytes = pending.bytes;
        g_mp_files_done = 0;
        g_mp_bytes_done = 0;
        g_mp_start_ms = launcher_now_ms();
        g_mp_last_paint_ms = 0;
        g_mp_last_log_ms = 0;
        if (show_overlay)
            launcher_mp_paint(true);
        launcher_mp_log(true);
        launcher_copy_pending(&pending, &counts);
        g_mp_files_done = (unsigned)pending.count;
        g_mp_bytes_done = pending.bytes;
        if (show_overlay)
            launcher_mp_paint(true);
        launcher_mp_log(true);
    }

    io_debugf("stardewmapi-nx: NSP romfs Mods detected, mirrored to SD (%u copied, %u up to date, %u user config kept, %u failed)",
        counts.copied, counts.unchanged, counts.user_kept, counts.failed);

    g_mp_tracking = false;
    launcher_pending_free(&pending);
    if (counts.failed == 0)
    {
        launcher_write_mirror_id(stats.sig);
    }
    else
    {
        char msg[640];
        (void)snprintf(msg, sizeof(msg), "%u of %u files could not be copied to the SD card.\n%s",
            counts.failed, stats.files,
            g_mp_first_error[0] != '\0' ? g_mp_first_error : "See the launcher log for details.");
        io_debugf("stardewmapi-nx: romfs Mods mirror incomplete: %s", msg);
        launcher_wait_after_mirror_error(msg);
    }
    overlay_end();
}

/*
 * mono-nx CoreLib is a Debug build and has no /etc/passwd: without HOME,
 * Environment.GetFolderPath(SpecialFolder.LocalApplicationData) ->
 * PersistedFiles.GetHomeDirectory() -> TryGetHomeDirectoryFromPasswd() fails
 * with IOException and Debug.Fail() terminates the process before the game
 * (StardewValley.Program.handleException -> Program.WriteLog) can report the
 * real exception. Point HOME and the XDG base dirs at the SD-card home tree
 * and TMPDIR at a writable SD-card directory before Mono starts. TMPDIR is
 * the persistent home/.cache tree: nothing in the managed runtime used the
 * old sdmc:/switch/StardewMAPI-nx/tmp folder, so it is no longer created.
 */
static int launcher_managed_env_setenv(const char *key, const char *value, void *ctx)
{
    (void)ctx;
    return setenv(key, value, 1) == 0 ? 0 : -1;
}

/*
 * Optional SD-card environment overrides: /switch/StardewMAPI-nx/managed.env
 * (also tried as sdmc:/switch/StardewMAPI-nx/managed.env), one KEY=VALUE per
 * line, blank lines and '#' comments ignored. Applied last inside
 * launcher_set_managed_env (after built-in defaults and the *.flag toggles) so
 * STARDEWMAPI_NPC_LOD*, STARDEWMAPI_MG_*, STARDEWMAPI_SMAPI_*,
 * STARDEWMAPI_CONTENT_CACHE*, MGRUNTIME_PROFILE, ... can be A/B toggled on the
 * SD card without rebuilding. aot_config.ini [mono] env is applied later by
 * mono and still takes precedence. A missing file is silently skipped.
 */
static void launcher_apply_managed_env(void)
{
    static const char *const paths[] = {
        LAUNCHER_SD_ROOT_DIR "/managed.env",
        LAUNCHER_SD_PREFIX LAUNCHER_SD_ROOT_DIR "/managed.env",
    };

    for (size_t i = 0; i < sizeof(paths) / sizeof(paths[0]); i++)
    {
        managed_env_result result;
        if (managed_env_apply_file(paths[i], launcher_managed_env_setenv, NULL, &result) == 0)
        {
            if (result.invalid > 0)
                io_debugf("stardewmapi-nx: managed.env: applied %d override(s), ignored %d invalid line(s)",
                    result.applied, result.invalid);
            else
                io_debugf("stardewmapi-nx: managed.env: applied %d override(s)", result.applied);
            return;
        }
    }
}

static void launcher_set_managed_env(void)
{
    static const struct
    {
        const char *name;
        const char *value;
    } env[] = {
        { "HOME", LAUNCHER_HOME_DIR },
        { "XDG_DATA_HOME", LAUNCHER_HOME_DIR "/.local/share" },
        { "XDG_CONFIG_HOME", LAUNCHER_HOME_DIR "/.config" },
        { "XDG_CACHE_HOME", LAUNCHER_HOME_DIR "/.cache" },
        { "TMPDIR", LAUNCHER_HOME_DIR "/.cache" },
        // StardewMAPI-nx: Mesa's on-disk shader cache compresses entries with
        // libzstd; on the exhausted 1.5 GiB newlib heap ZSTD_compress crashed
        // during new-game map loads. The cache is optional and only adds SD
        // writes + memory pressure, so disable it for the Switch runtime.
        { "MESA_SHADER_CACHE_DISABLE", "true" },
    };

    for (size_t i = 0; i < sizeof(env) / sizeof(env[0]); i++)
    {
        (void)setenv(env[i].name, env[i].value, 1);
    }

    /*
     * Diagnostic toggle: a file at /switch/StardewMAPI-nx/mgruntime-profile.flag
     * on the SD card enables the native mgruntime frame profiler (MGG_Profile,
     * always compiled into libmgruntime.a and runtime-gated by MGRUNTIME_PROFILE)
     * without editing aot_config.ini or rebuilding: its one 'mg-profile:' line
     * per second appears in the launcher log. A '[mono] env = MGRUNTIME_PROFILE=...'
     * in aot_config.ini is applied later and takes precedence; remove the flag
     * (or set MGRUNTIME_PROFILE=0) to turn it off again.
     */
    if (access(LAUNCHER_SD_ROOT_DIR "/mgruntime-profile.flag", F_OK) == 0
        || access("sdmc:" LAUNCHER_SD_ROOT_DIR "/mgruntime-profile.flag", F_OK) == 0)
    {
        (void)setenv("MGRUNTIME_PROFILE", "1", 1);
        io_debugf("stardewmapi-nx: " LAUNCHER_SD_ROOT_DIR "/mgruntime-profile.flag present, MGRUNTIME_PROFILE=1 (mg-profile enabled)");
    }

    /*
     * Diagnostic toggle: a file at /switch/StardewMAPI-nx/smapi-profile.flag
     * enables the managed SMAPI per-update profiler (StardewModdingAPI
     * Framework.UpdateProfiler, runtime-gated by STARDEWMAPI_SMAPI_PROFILE):
     * one 'smapi-profile:' line and one 'smapi-profile-events:' line per second
     * in the launcher log. A '[mono] env = STARDEWMAPI_SMAPI_PROFILE=...' in
     * aot_config.ini is applied later and takes precedence; remove the flag
     * (or set the env var to 0) to turn it off again.
     */
    if (access(LAUNCHER_SD_ROOT_DIR "/smapi-profile.flag", F_OK) == 0
        || access("sdmc:" LAUNCHER_SD_ROOT_DIR "/smapi-profile.flag", F_OK) == 0)
    {
        (void)setenv("STARDEWMAPI_SMAPI_PROFILE", "1", 1);
        io_debugf("stardewmapi-nx: " LAUNCHER_SD_ROOT_DIR "/smapi-profile.flag present, STARDEWMAPI_SMAPI_PROFILE=1 (smapi-profile enabled)");
    }

    /*
     * A/B kill switch: a file at /switch/StardewMAPI-nx/smapi-legacy-update.flag
     * restores the legacy allocating SMAPI update paths (same effect as
     * STARDEWMAPI_SMAPI_FAST_UPDATE=0 in aot_config.ini) without rebuilding, so
     * the fast-update optimizations can be compared on the same NRO.
     */
    if (access(LAUNCHER_SD_ROOT_DIR "/smapi-legacy-update.flag", F_OK) == 0
        || access("sdmc:" LAUNCHER_SD_ROOT_DIR "/smapi-legacy-update.flag", F_OK) == 0)
    {
        (void)setenv("STARDEWMAPI_SMAPI_FAST_UPDATE", "0", 1);
        io_debugf("stardewmapi-nx: " LAUNCHER_SD_ROOT_DIR "/smapi-legacy-update.flag present, STARDEWMAPI_SMAPI_FAST_UPDATE=0 (legacy SMAPI update paths)");
    }

    /* SD-card KEY=VALUE overrides last; aot_config.ini [mono] env is applied later by mono and wins. */
    launcher_apply_managed_env();
}

/*
 * Managed-callable thread helpers (direct P/Invoke: [DllImport("mgruntime", EntryPoint = "<name>")], resolved at
 * link time to these launcher symbols). Used by SaveSerialization's parallel JSON decode to put its helper threads
 * on application cores 1 and 2 (Horizon app mode: process core mask 0x7 = cores 0-2; core 0 runs the game main
 * loop at priority 0x2C; pthreads start at 0x3B, time-sliced, with the whole 0x7 mask).
 * Return 0 on success, negative on failure. A thread must change its own mask (setting another running thread's
 * mask can hang, per Horizon behaviour).
 */
int stmapi_sched_getcpu(void)
{
    return (int)svcGetCurrentProcessorNumber();
}

int stmapi_thread_pin(int core)
{
    if (core < 0 || core > 2)
        return -1;
    Result rc = svcSetThreadCoreMask(CUR_THREAD_HANDLE, core, 1u << (u32)core);
    return R_SUCCEEDED(rc) ? 0 : -2;
}

int stmapi_thread_set_priority(int prio)
{
    if (prio < 0 || prio > 0x3F)
        return -1;
    Result rc = svcSetThreadPriority(CUR_THREAD_HANDLE, (u32)prio);
    return R_SUCCEEDED(rc) ? 0 : -2;
}

/* out[0] = current core, out[1] = priority, out[2] = preferred/ideal core, out[3] = affinity mask. */
int stmapi_thread_info(int *out4)
{
    if (out4 == NULL)
        return -1;
    s32 prio = -1;
    s32 core = -1;
    u64 mask = 0;
    Result rc1 = svcGetThreadPriority(&prio, CUR_THREAD_HANDLE);
    Result rc2 = svcGetThreadCoreMask(&core, &mask, CUR_THREAD_HANDLE);
    if (R_FAILED(rc1) || R_FAILED(rc2))
        return -2;
    out4[0] = (int)svcGetCurrentProcessorNumber();
    out4[1] = (int)prio;
    out4[2] = (int)core;
    out4[3] = (int)(u32)mask;
    return 0;
}

/*
 * Managed-callable newlib heap statistics for StardewMAPI.Nx.ModContent.ContentCacheTuning
 * (direct P/Invoke: [DllImport("mgruntime", EntryPoint = "stmapi_mem_newlib_used_mb" / "..._total_mb")],
 * resolved at link time to these launcher symbols like stmapi_thread_pin). mallinfo() reads the newlib
 * arena (the same source as the launcher "mem:" monitor above); fake_heap_start/end delimit the libnx
 * heap region handed to newlib by src/native/shared/heap.c. The content-cache sweep uses
 * used*100 >= total*threshold to decide when newlib is under pressure.
 */
extern char *fake_heap_start;
extern char *fake_heap_end;

int stmapi_mem_newlib_used_mb(void)
{
    struct mallinfo mi = mallinfo();
    return (int)(mi.uordblks >> 20);
}

int stmapi_mem_newlib_total_mb(void)
{
    if (fake_heap_end == NULL || fake_heap_start == NULL || fake_heap_end <= fake_heap_start)
        return 0;
    return (int)((size_t)(fake_heap_end - fake_heap_start) >> 20);
}

int main(int argc, char *argv[])
{
    (void)argc;
    (void)argv;

    launcher_ensure_sdmc_log_dirs();
    launcher_set_managed_env();

    Result rc = romfsInit();
    if (R_FAILED(rc))
    {
        io_debugf("stardewmapi-nx: romfsInit failed: %08X", rc);
        return 1;
    }

    /*
     * Mono does not like ':' in paths: chdir to the RomFS so that the trimmed
     * DLLs (default_assembly = /...) and icudt77l.dat resolve from romfs:/.
     */
    if (chdir("romfs:/") != 0)
    {
        io_debugf("stardewmapi-nx: chdir(romfs:/) failed");
        romfsExit();
        return 1;
    }

    if (!application_initialize("romfs:/aot_config.ini"))
    {
        romfsExit();
        return 1;
    }

    /* Log the launcher and component versions into the per-run launcher log. */
    build_info_log();

    /*
     * Horizon FS rejects non-ASCII file names (ENOENT), so escape non-ASCII
     * bytes as "%XX" in the newlib sdmc devoptab for the launcher mirror and
     * all later managed SMAPI/mod file I/O; directory listings are decoded
     * back to the original UTF-8 names.
     */
    sd_names_install();

    /* NSP builds: romfs:/Content -> STARDEWMAPI_NX_CONTENT_ROOT + SD manifest mirror. */
    launcher_mirror_romfs_content_manifest();

    /*
     * Case-insensitive, backslash-tolerant lookup for romfs:/Content: build the
     * index once from the embedded ContentHashes.json and wrap the romfs devoptab
     * so asset requests whose name differs only by case (LooseSprites/Map vs
     * LooseSprites/map.xnb, Tilesheets/Objects_2 vs TileSheets/Objects_2) resolve
     * on the case-sensitive RomFS like they do on Windows/SD FAT.
     */
    content_case_install();

    /*
     * NSP builds: mirror romfs:/smapi-internal and romfs:/Mods data to the SD
     * paths SMAPI reads (/switch/StardewMAPI-nx/smapi-internal and
     * /switch/StardewMAPI-nx/Mods). No-op when the RomFS carries no mod data
     * (NRO/SD layout).
     */
    launcher_mirror_romfs_mod_data();

    /*
     * Read-only import of the official Stardew Valley save data into the
     * desktop-layout Saves folder
     * (sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves) before
     * Mono starts, then removes the one-shot SD staging folders. Logs to the
     * per-run launcher log via io_debugf(); never fatal.
     */
    switch_saves_import();
    overlay_end();

    /*
     * Make the trimmed RomFS DLLs resolvable after the cwd moves to the SD
     * card for managed code: aot_config.ini's assembly_dir "/" resolves
     * against the cwd device, so register the device-prefixed RomFS path as
     * the assembly search path (mono-nx fork: mono_set_dir's config_dir is
     * ignored, mono_set_assemblies_path is the supported hook).
     */
    mono_set_assemblies_path("romfs:/");

    io_debugf("stardewmapi-nx: registering AOT modules");
#include "mono_aot_modules.h"
#undef STATIC_MONO_SYM

    {
        const char *home = getenv("HOME");
        io_debugf("stardewmapi-nx: managed HOME=%s", home != NULL ? home : "(unset)");
    }

    /* Full AOT only: no JIT and no interpreter. */
    mono_jit_set_aot_mode(MONO_AOT_MODE_FULL);

    /*
     * Horizon starts the main thread with a single-core affinity mask (observed 0x1:
     * core 0 only). Threads created later (Mono GC workers, SDL/mgruntime helpers,
     * SMAPI threads) inherit that mask, leaving cores 1-2 idle while the game runs on
     * one core. Widen the main thread to all application cores (0-2, mask 0x7) before
     * mono_jit_init so the scheduler can spread work; dedicated helper threads
     * (audio mixer, SaveSerialization workers, log writer) still pin themselves.
     */
    application_configure_mono();

    {
        s32 cur_ideal = -1;
        u64 cur_mask = 0;
        if (R_SUCCEEDED(svcGetThreadCoreMask(&cur_ideal, &cur_mask, CUR_THREAD_HANDLE)) && cur_mask != 0x7)
        {
            Result set_rc = svcSetThreadCoreMask(CUR_THREAD_HANDLE, 0, 0x7);
            io_debugf("stardewmapi-nx: main thread core mask 0x%llX -> 0x7 (rc=%08X)",
                (unsigned long long)cur_mask, set_rc);
        }
    }

    {
        s32 prio = -1;
        s32 ideal_core = -1;
        u64 mask = 0;
        if (R_SUCCEEDED(svcGetThreadPriority(&prio, CUR_THREAD_HANDLE))
            && R_SUCCEEDED(svcGetThreadCoreMask(&ideal_core, &mask, CUR_THREAD_HANDLE)))
        {
            io_debugf("stardewmapi-nx: main thread core=%u prio=0x%X ideal_core=%d mask=0x%llX",
                (unsigned)svcGetCurrentProcessorNumber(), (unsigned)prio, (int)ideal_core, (unsigned long long)mask);
        }
    }

    io_debugf("stardewmapi-nx: mono_jit_init");
    MonoDomain *domain = mono_jit_init("embedded_mono");
    if (domain == NULL)
    {
        fatal_error("Failed to initialize mono domain\n");
        return 1;
    }

    launcher_start_mem_monitor();

    char *assembly_name = g_config.default_assembly;
    if (assembly_name == NULL || assembly_name[0] == '\0')
    {
        fatal_error("default_assembly is missing from aot_config.ini\n");
        return 1;
    }

    io_debugf("stardewmapi-nx: Loading assembly %s", assembly_name);
    MonoAssembly *assembly = mono_domain_assembly_open(domain, assembly_name);
    if (assembly == NULL)
    {
        fatal_error("Failed to load assembly\n");
        return 1;
    }

    char *monoargs[] = { assembly_name };

    /*
     * Managed code sees POSIX-rooted SD paths (HOME=/switch/StardewMAPI-nx/home,
     * XDG_*=...). newlib resolves device-less paths on the current
     * directory's device, so move the cwd from the RomFS to
     * sdmc:/switch/StardewMAPI-nx (the packaged content root,
     * sdmc:/switch/StardewMAPI-nx/Content) now that the entry assembly is
     * opened; dependent assemblies still come from the romfs:/ assemblies path
     * set above.
     */
    if (chdir(LAUNCHER_SD_ROOT) != 0)
    {
        io_debugf("stardewmapi-nx: chdir(" LAUNCHER_SD_ROOT ") failed (managed SD paths will not resolve)");
    }

    io_debugf("stardewmapi-nx: mono_jit_exec");
    mono_jit_exec(domain, assembly, 1, monoargs);
    io_debugf("stardewmapi-nx: managed Main returned");

    mono_jit_cleanup(domain);

    romfsExit();

    application_terminate();

    /*
     * With exit_process_on_end = true (the aot_config.ini default)
     * application_terminate() calls application_force_exit() -> exit(0): libnx
     * sends the applet-exit IPC and calls svcExitProcess, which exits cleanly
     * on hardware (a bare svcExitProcess() shows an application error instead).
     * When the option is disabled (e.g. emulator bring-up configs), terminate
     * explicitly with SVC 7 because NeXium 0.1.0 acknowledges the applet-exit
     * IPC but never terminates the guest.
     */
    if (!g_config.exit_process_on_end)
    {
        io_debugf("stardewmapi-nx: application_terminate returned, calling svcExitProcess");
        svcExitProcess();
    }

    return 0;
}
