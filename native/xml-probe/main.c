// StardewMAPI-nx Mono AOT XmlSerializer probe launcher.
//
// Derived from native/hello/main.c (which is derived from exelix11/mono-nx
// native/aot/source/main.c, MIT, Copyright (c) 2025 exelix), with probe-specific
// markers. Same flow: mount RomFS, register AOT modules, MONO_AOT_MODE_FULL,
// open /xml-probe.dll, run managed Main, clean up, then exit.
#include "core.h"
#include <sys/stat.h>
#include <unistd.h>

#define STATIC_MONO_SYM(x) do { \
    extern void* x; \
    mono_aot_register_module(x); \
} while (0)

int main(int argc, char *argv[])
{
    (void)argc;
    (void)argv;

    // Needed when using minimal ICU data to reduce the size of the binary.
    //setenv("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1", 1);

    // file_io_redirect in aot_config.ini writes xml-probe.log here; make sure
    // the folder exists on the SD card (ignore EEXIST).
    mkdir("sdmc:/switch/StardewMAPI-nx", 0777);

    romfsInit();

    // Mono doesn't like ':' in paths, we must cd to the romfs to trick it into loading the dll files from it
    chdir("romfs:/");

    if (!application_initialize("romfs:/aot_config.ini"))
        return 1;

    MonoDomain *domain = NULL;

    io_debugf("xml-probe: registering AOT modules");
    // Output from build.sh
    #include "mono_symbols.h"
    #undef STATIC_MONO_SYM

    mono_jit_set_aot_mode(MONO_AOT_MODE_FULL);

    application_configure_mono();

    io_debugf("xml-probe: mono_jit_init");
    domain = mono_jit_init("embedded_mono");
    if (!domain)
    {
        fatal_error("Failed to initialize mono domain\n");
        return 1;
    }

    io_debugf("xml-probe: Loading assembly %s", g_config.default_assembly);

    MonoAssembly *assembly = mono_domain_assembly_open(domain, g_config.default_assembly);
    if (!assembly)
    {
        fatal_error("Failed to load assembly");
        return 1;
    }

    char *monoargs[] = {g_config.default_assembly};

    io_debugf("xml-probe: mono_jit_exec");
    mono_jit_exec(domain, assembly, 1, monoargs);
    io_debugf("xml-probe: managed Main returned");

    mono_jit_cleanup(domain);

    romfsExit();

    application_terminate();

    // With exit_process_on_end = true (aot_config.ini), application_terminate()
    // calls application_force_exit() -> exit(0) and never returns: libnx sends
    // the applet-exit IPC and calls svcExitProcess, which exits cleanly on
    // hardware (a bare svcExitProcess() shows an application error instead).
    // If the option is disabled (NeXium bring-up config), terminate explicitly
    // with SVC 7, since NeXium never finishes the applet-exit path.
    if (!g_config.exit_process_on_end)
    {
        io_debugf("xml-probe: application_terminate returned, calling svcExitProcess");
        svcExitProcess();
    }

    return 0;
}
