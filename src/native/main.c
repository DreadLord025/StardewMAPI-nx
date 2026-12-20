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

#include <sys/stat.h>
#include <unistd.h>

/*
 * mono_aot_modules.h expands to one STATIC_MONO_SYM(mono_aot_module_*_info);
 * per trimmed module, with mono_aot_module_System_Private_CoreLib_info first.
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
 * the current directory's device, so main() moves the cwd to "sdmc:/" before
 * mono_jit_exec() (after the RomFS assembly is opened); the C-side mkdir()
 * calls below use the explicit "sdmc:" prefix.
 */
#define LAUNCHER_HOME_DIR "/stardew/home"
#define LAUNCHER_SD_PREFIX "sdmc:"

/*
 * Create the SD-card directories used by the default aot_config.ini
 * (sdmc:/stardew/logs/launcher.log), by overlay test configs
 * (sdmc:/switch/StardewMAPI-nx/<log>.txt) and by the managed home tree
 * (HOME/XDG_* below). mkdir() fails with EEXIST on later runs, which is fine;
 * the return value is intentionally ignored.
 */
static void launcher_ensure_sdmc_log_dirs(void)
{
    (void)mkdir("sdmc:/stardew", 0777);
    (void)mkdir("sdmc:/stardew/logs", 0777);
    (void)mkdir("sdmc:/switch/StardewMAPI-nx", 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR, 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR "/.local", 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR "/.local/share", 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR "/.config", 0777);
    (void)mkdir(LAUNCHER_SD_PREFIX LAUNCHER_HOME_DIR "/.cache", 0777);
    (void)mkdir("sdmc:/stardew/tmp", 0777);
}

/*
 * mono-nx CoreLib is a Debug build and has no /etc/passwd: without HOME,
 * Environment.GetFolderPath(SpecialFolder.LocalApplicationData) ->
 * PersistedFiles.GetHomeDirectory() -> TryGetHomeDirectoryFromPasswd() fails
 * with IOException and Debug.Fail() terminates the process before the game
 * (StardewValley.Program.handleException -> Program.WriteLog) can report the
 * real exception. Point HOME and the XDG base dirs at the SD-card home tree
 * and TMPDIR at a writable SD-card directory before Mono starts.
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
        { "TMPDIR", "/stardew/tmp" },
    };

    for (size_t i = 0; i < sizeof(env) / sizeof(env[0]); i++)
    {
        (void)setenv(env[i].name, env[i].value, 1);
    }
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
     * Managed code sees POSIX-rooted SD paths (HOME=/stardew/home,
     * XDG_*=...). newlib resolves device-less paths on the current
     * directory's device, so move the cwd from the RomFS to sdmc:/stardew
     * (the packaged content root, sdmc:/stardew/Content) now that the entry
     * assembly is opened; dependent assemblies still come from the romfs:/
     * assemblies path set above.
     */
    if (chdir("sdmc:/stardew") != 0)
    {
        io_debugf("stardewmapi-nx: chdir(sdmc:/stardew) failed (managed SD paths will not resolve)");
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
