#pragma once

/*
 * StardewMAPI-nx launcher: read-only import of the official Switch save data
 * into the desktop-layout Saves folder used by this build
 * (sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves; the raw
 * mirror goes to sdmc:/switch/StardewMAPI-nx/official-save-data).
 *
 * The staging folders official-save-data/ (created only when a console save is
 * mirrored) and saves-import/ (optional manual drop folder, never created by
 * the launcher) are removed again when the import pass ends. saves-import/ is
 * kept when a save failed to import or when it still contains files that were
 * not recognized as a save (user files not yet imported). A legacy tmp/ folder
 * is removed too; TMPDIR now points at home/.cache. Persistent folders
 * (home/, Mods/, logs/, smapi-internal/, Content/) are never removed.
 *
 * Call once after application_initialize() (so io_debugf() reaches the SD
 * launcher log) and before mono_jit_init(). Never aborts the launcher.
 */
void switch_saves_import(void);
