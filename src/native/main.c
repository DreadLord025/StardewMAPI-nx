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

#include <dirent.h>
#include <errno.h>
#include <sys/stat.h>
#include <unistd.h>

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

/* Copy src_path to dst_path (newlib stdio, 16 KiB chunks); return 0 on success. */
static int launcher_copy_file(const char *src_path, const char *dst_path)
{
    unsigned char buf[16384];
    FILE *in = fopen(src_path, "rb");
    if (in == NULL)
        return -1;
    FILE *out = fopen(dst_path, "wb");
    if (out == NULL)
    {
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
#define LAUNCHER_SMAPI_INTERNAL_ROMFS "romfs:/smapi-internal"
#define LAUNCHER_MODS_ROMFS "romfs:/Mods"
#define LAUNCHER_SMAPI_INTERNAL_SD LAUNCHER_SD_ROOT "/smapi-internal"
#define LAUNCHER_MODS_SD LAUNCHER_SD_ROOT "/Mods"
#define LAUNCHER_MIRROR_PATH_MAX 512
#define LAUNCHER_MIRROR_MAX_DEPTH 16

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
    if (launcher_files_equal(src, dst))
    {
        counts->unchanged++;
        return;
    }
    if (launcher_is_user_config_name(name) && access(dst, F_OK) == 0)
    {
        counts->user_kept++;
        return;
    }
    if (launcher_copy_file(src, dst) == 0)
    {
        counts->copied++;
    }
    else
    {
        counts->failed++;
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

static void launcher_mirror_romfs_mod_data(void)
{
    launcher_mirror_romfs_tree("smapi-internal", LAUNCHER_SMAPI_INTERNAL_ROMFS, LAUNCHER_SMAPI_INTERNAL_SD);
    launcher_mirror_romfs_tree("Mods", LAUNCHER_MODS_ROMFS, LAUNCHER_MODS_SD);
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
    };

    for (size_t i = 0; i < sizeof(env) / sizeof(env[0]); i++)
    {
        (void)setenv(env[i].name, env[i].value, 1);
    }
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

    /* NSP builds: romfs:/Content -> STARDEWMAPI_NX_CONTENT_ROOT + SD manifest mirror. */
    launcher_mirror_romfs_content_manifest();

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

    application_configure_mono();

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
