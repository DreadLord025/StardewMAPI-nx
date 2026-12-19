// StardewMAPI-nx smoke test: minimal libnx homebrew NRO.
//
// Prints "StardewMAPI-nx smoke OK" on the libnx console and emits the same
// marker to the svc debug output so an emulator (NeXium) test loop can verify
// that NRO loading, console rendering, input and applet exit all work.
//
// Press PLUS to exit back to the homebrew menu (or close the emulator window).

#include <stdio.h>
#include <string.h>

#include <switch.h>

static void smoke_log(const char *message)
{
    svcOutputDebugString(message, strlen(message));
}

int main(int argc, char *argv[])
{
    (void)argc;
    (void)argv;

    consoleInit(NULL);

    padConfigureInput(1, HidNpadStyleSet_NpadStandard);
    PadState pad;
    padInitializeDefault(&pad);

    printf("StardewMAPI-nx smoke OK\n");
    consoleUpdate(NULL);

    smoke_log("StardewMAPI-nx smoke OK\n");

    // Stay alive so the console output can be observed, then exit on PLUS.
    while (appletMainLoop()) {
        padUpdate(&pad);

        const u64 kDown = padGetButtonsDown(&pad);
        if (kDown & HidNpadButton_Plus) {
            break;
        }

        consoleUpdate(NULL);
    }

    smoke_log("StardewMAPI-nx smoke exiting\n");

    consoleExit(NULL);
    return 0;
}
