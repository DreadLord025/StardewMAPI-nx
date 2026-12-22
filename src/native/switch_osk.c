/*
 * StardewMAPI-nx - Nintendo Switch system on-screen keyboard bridge.
 *
 * Wraps libnx's synchronous swkbd wrapper (swkbdCreate / swkbdConfigMakePresetDefault /
 * swkbdShow / swkbdClose) behind one flat UTF-8 entry point that managed code reaches
 * with a direct P/Invoke ([DllImport("mgruntime", EntryPoint = "stmapi_show_keyboard")];
 * the switch-osk GamePatcher pass injects the caller into Stardew Valley.dll as
 * StardewMAPI.Nx.Diagnostics.OskBridge, hooked at Game1.showTextEntry(TextBox)).
 *
 * Behaviour:
 *   - swkbdShow() launches the swkbd library applet in LibAppletMode_AllForeground and
 *     blocks until the player confirms or cancels; the game main thread is the caller,
 *     so the game loop simply pauses for the duration of the keyboard (same as any
 *     title that opens the system keyboard from its update loop).
 *   - OK        -> R_SUCCEEDED, out_utf8 holds the UTF-8 string (may be empty).
 *   - Cancel    -> libnx swkbdShow() reports LibnxError_LibAppletBadExit (the applet
 *                  exits normally with CloseResult != 0); mapped to STMAPI_OSK_CANCELLED
 *                  so the game keeps the old text instead of re-opening its own keyboard.
 *   - any other -> STMAPI_OSK_UNAVAILABLE; the managed helper falls back to the game's
 *                  in-game TextEntryMenu so text entry still works (e.g. under NeXium or
 *                  an environment that refuses to launch the applet).
 *   - libnx initialises the applet service lazily (appletCreateLibraryApplet service guard),
 *     so no explicit applet/hid setup is needed; the launcher already initialised applet
 *     in application_initialize() for focus handling.
 *
 * Settings per field: single line (Return button disabled, so no '\n' is produced),
 * initial text = current TextBox text, stringLenMax = field limit (clamped to the
 * swkbd maximum of 500), cursor at the end, dictionary enabled, background blurred.
 * STMAPI_OSK_FLAG_PASSWORD enables password mode; STMAPI_OSK_FLAG_NUMERIC selects the
 * NumPad keyboard (numbersOnly text boxes: random seed, number selection menus).
 */
#include "shared/io_util.h"

#include <stdint.h>
#include <string.h>

#include <switch.h>

#include "switch_osk.h"

int stmapi_show_keyboard(const char *initial_utf8, char *out_utf8, int out_capacity,
                         int max_length, const char *header_utf8, uint32_t flags)
{
    if (out_utf8 == NULL || out_capacity < 2)
        return STMAPI_OSK_BAD_INPUT;

    out_utf8[0] = '\0';

    if (max_length <= 0 || max_length > STMAPI_OSK_MAX_LENGTH)
        max_length = STMAPI_OSK_MAX_LENGTH;

    SwkbdConfig config;
    Result rc = swkbdCreate(&config, 0);
    if (R_FAILED(rc)) {
        io_debugf("switch-osk: swkbdCreate failed: %08X", (unsigned)rc);
        return STMAPI_OSK_UNAVAILABLE;
    }

    swkbdConfigMakePresetDefault(&config);
    swkbdConfigSetReturnButtonFlag(&config, 0);
    swkbdConfigSetStringLenMax(&config, (u32)max_length);
    swkbdConfigSetStringLenMin(&config, 0);
    swkbdConfigSetInitialCursorPos(&config, 1);
    swkbdConfigSetBlurBackground(&config, 1);
    if ((flags & STMAPI_OSK_FLAG_PASSWORD) != 0)
        swkbdConfigSetPasswordFlag(&config, 1);
    if ((flags & STMAPI_OSK_FLAG_NUMERIC) != 0) {
        swkbdConfigSetType(&config, SwkbdType_NumPad);
        swkbdConfigSetDicFlag(&config, 0);
    }
    if (header_utf8 != NULL && header_utf8[0] != '\0')
        swkbdConfigSetHeaderText(&config, header_utf8);
    if (initial_utf8 != NULL && initial_utf8[0] != '\0')
        swkbdConfigSetInitialText(&config, initial_utf8);

    io_debugf("switch-osk: opening system keyboard (max=%d flags=0x%X)", max_length, (unsigned)flags);
    rc = swkbdShow(&config, out_utf8, (size_t)out_capacity);
    swkbdClose(&config);

    if (R_SUCCEEDED(rc)) {
        out_utf8[out_capacity - 1] = '\0';
        io_debugf("switch-osk: system keyboard accepted (%u bytes)", (unsigned)strlen(out_utf8));
        return STMAPI_OSK_OK;
    }

    out_utf8[0] = '\0';
    if (R_VALUE(rc) == (u32)MAKERESULT(Module_Libnx, LibnxError_LibAppletBadExit)) {
        io_debugf("switch-osk: system keyboard cancelled (%08X)", (unsigned)rc);
        return STMAPI_OSK_CANCELLED;
    }

    io_debugf("switch-osk: system keyboard failed: %08X", (unsigned)rc);
    return STMAPI_OSK_UNAVAILABLE;
}
