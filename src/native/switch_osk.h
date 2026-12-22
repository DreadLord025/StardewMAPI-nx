#pragma once

#include <stdint.h>

/*
 * StardewMAPI-nx launcher: Nintendo Switch system on-screen keyboard bridge
 * for the switch-osk GamePatcher pass (libnx swkbd library applet).
 *
 * Called from managed code through direct P/Invoke:
 *   [DllImport("mgruntime", EntryPoint = "stmapi_show_keyboard")]
 * The symbol is compiled into switch_osk.c (a launcher object linked into the
 * NRO unconditionally next to main.o); on desktop hosts the DllImport throws
 * DllNotFoundException and the managed OskBridge helper falls back to the
 * game's own in-game keyboard.
 */

/* Result codes returned by stmapi_show_keyboard(). */
#define STMAPI_OSK_OK 0
#define STMAPI_OSK_CANCELLED 1
#define STMAPI_OSK_UNAVAILABLE (-1)
#define STMAPI_OSK_BAD_INPUT (-2)

/* Flags for stmapi_show_keyboard(). */
#define STMAPI_OSK_FLAG_PASSWORD 0x1u
#define STMAPI_OSK_FLAG_NUMERIC 0x2u

/* Largest string length the swkbd applet accepts (SwkbdArgCommon::stringLenMax). */
#define STMAPI_OSK_MAX_LENGTH 500

/*
 * Shows the system keyboard and blocks until the player confirms or cancels.
 * All strings are UTF-8. On STMAPI_OSK_OK out_utf8 holds the NUL-terminated
 * result; on every other result out_utf8 is empty.
 *
 * Returns STMAPI_OSK_OK, STMAPI_OSK_CANCELLED (player pressed Cancel/Back),
 * STMAPI_OSK_UNAVAILABLE (the applet could not be launched or failed; the
 * caller should fall back to the game's own keyboard) or STMAPI_OSK_BAD_INPUT.
 *
 * Must be called from the main thread: the game calls it from Game1.Update
 * through Game1.showTextEntry while the game loop is otherwise idle, and
 * libnx swkbdShow() blocks in the applet wait/join loop.
 */
int stmapi_show_keyboard(const char *initial_utf8, char *out_utf8, int out_capacity,
                         int max_length, const char *header_utf8, uint32_t flags);
