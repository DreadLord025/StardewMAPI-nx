#pragma once

/*
 * StardewMAPI-nx launcher: read-only import of the official Switch save data
 * into the desktop-layout Saves folder used by this build.
 *
 * Call once after application_initialize() (so io_debugf() reaches the SD
 * launcher log) and before mono_jit_init(). Never aborts the launcher.
 */
void switch_saves_import(void);
