#pragma once

#include <stdbool.h>

/*
 * Pre-game progress overlay drawn by the native launcher (libnx framebuffer
 * console) while the NSP's embedded mod data is mirrored to the SD card.
 * The launcher log already receives the same progress; the overlay exists so
 * the screen never stays black without saying what is happening.
 */

#ifdef __cplusplus
extern "C" {
#endif

/* Initialise the overlay (console) and draw the title screen. Safe to call again. */
void overlay_begin(const char *title);

/* Draw the progress screen (title, status line, ASCII bar with percent, detail, note). */
void overlay_progress(const char *title, const char *status, unsigned percent, const char *detail, const char *note);

/* Draw an error/warning screen that stays visible until the caller ends the overlay.
 * Returns true when the screen was actually drawn (false = framebuffer/console init failed). */
bool overlay_error(const char *title, const char *message, const char *hint);

/* Tear down the overlay framebuffer (call before Mono/MonoGame starts). */
void overlay_end(void);

bool overlay_active(void);

#ifdef __cplusplus
}
#endif
