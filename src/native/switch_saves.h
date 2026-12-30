#pragma once

#include <stdbool.h>

/*
 * StardewMAPI-nx launcher: read-only import of the official Switch save data
 * into the desktop-layout Saves folder used by this build
 * (sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves; the raw
 * mirror goes to sdmc:/switch/StardewMAPI-nx/official-save-data).
 *
 * The staging folders official-save-data/ (created only when a console save is
 * mirrored) and saves-import/ (optional manual drop folder, never created by
 * the launcher) are removed again when the import pass ends. saves-import/ is
 * kept when a save failed to import, was only kept because Saves/<name> already
 * exists, or when it still contains files that were not imported (user files
 * not yet imported). A legacy tmp/ folder is removed too; TMPDIR now points at
 * home/.cache. Persistent folders (home/, Mods/, logs/, smapi-internal/,
 * Content/) are never removed.
 *
 * Call once after application_initialize() (so io_debugf() reaches the SD
 * launcher log) and before mono_jit_init(). Never aborts the launcher; the
 * returned status lets the launcher surface import problems in the overlay.
 */
typedef struct switch_saves_status
{
    bool mirrored;        /* at least one console save file was mirrored */
    bool console_error;   /* a candidate official save could not be mounted/copied */
    bool unimported;      /* saves-import/ still holds files that were not imported */
    unsigned imported;    /* save folders promoted into Saves/ */
    unsigned kept;        /* save folders skipped because Saves/<name> already exists */
    unsigned failed;      /* total failed save folders (console mirror + saves-import) */
    unsigned import_failed; /* failed save folders in saves-import/ */
} switch_saves_status;

switch_saves_status switch_saves_import(void);
