// StardewMAPI-nx Mono AOT hello-world launcher.
//
// Derived from exelix11/mono-nx native/aot/source/main.c (MIT, Copyright (c) 2025 exelix)
// with extra io_debugf markers for emulator bring-up.
#include "core.h"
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

    romfsInit();

    // Mono doesn't like ':' in paths, we must cd to the romfs to trick it into loading the dll files from it
    chdir("romfs:/");

    if (!application_initialize("romfs:/aot_config.ini"))
        return 1;

    MonoDomain *domain = NULL;

    io_debugf("hello-aot: registering AOT modules");
    // Output from build.sh
    #include "mono_symbols.h"
    #undef STATIC_MONO_SYM

    mono_jit_set_aot_mode(MONO_AOT_MODE_FULL);

    application_configure_mono();

    io_debugf("hello-aot: mono_jit_init");
    domain = mono_jit_init("embedded_mono");
    if (!domain)
    {
        fatal_error("Failed to initialize mono domain\n");
        return 1;
    }

    io_debugf("hello-aot: Loading assembly %s", g_config.default_assembly);

    MonoAssembly *assembly = mono_domain_assembly_open(domain, g_config.default_assembly);
    if (!assembly)
    {
        fatal_error("Failed to load assembly");
        return 1;
    }

    char *monoargs[] = {g_config.default_assembly};

    io_debugf("hello-aot: mono_jit_exec");
    mono_jit_exec(domain, assembly, 1, monoargs);
    io_debugf("hello-aot: managed Main returned");

    mono_jit_cleanup(domain);

    romfsExit();

    application_terminate();

    io_debugf("hello-aot: application_terminate returned, calling svcExitProcess");

    // libnx's exit() path (_appletExitProcess) only calls svcExitProcess when no
    // applet session is active; with an applet session open (application_initialize
    // calls appletGetAppletType) it requests applet exit and then sleeps forever,
    // expecting the OS to terminate the process. NeXium 0.1.0 acknowledges the
    // request but never terminates the guest, so terminate explicitly with SVC 7.
    svcExitProcess();

    return 0;
}
