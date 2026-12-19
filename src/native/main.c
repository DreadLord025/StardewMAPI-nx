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
 * Create the SD-card directories used by the default aot_config.ini
 * (sdmc:/stardew/logs/launcher.log) and by overlay test configs
 * (sdmc:/switch/StardewMAPI-nx/<log>.txt). mkdir() fails with EEXIST on later
 * runs, which is fine; the return value is intentionally ignored.
 */
static void launcher_ensure_sdmc_log_dirs(void)
{
    (void)mkdir("sdmc:/stardew", 0777);
    (void)mkdir("sdmc:/stardew/logs", 0777);
    (void)mkdir("sdmc:/switch/StardewMAPI-nx", 0777);
}

int main(int argc, char *argv[])
{
    (void)argc;
    (void)argv;

    launcher_ensure_sdmc_log_dirs();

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

    io_debugf("stardewmapi-nx: registering AOT modules");
#include "mono_aot_modules.h"
#undef STATIC_MONO_SYM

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
