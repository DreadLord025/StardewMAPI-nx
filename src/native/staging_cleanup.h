#pragma once

#include <stdbool.h>

/*
 * StardewMAPI-nx launcher: one-shot SD-card staging directories.
 *
 * The launcher used to create sdmc:/switch/StardewMAPI-nx/{official-save-data,
 * saves-import,tmp} eagerly and leave them on the SD card after the startup
 * save import. They are now created lazily (switch_saves.c) and removed again
 * when the import pass ends:
 *   - official-save-data: raw console-save mirror, created only when a console
 *     save is actually mirrored and regenerated on every boot; never user data
 *     -> always removed (also a stale mirror when the save already existed in
 *     Saves/ or nothing was mirrored);
 *   - saves-import: optional manual drop folder, never created by the launcher
 *     -> removed once every save folder in it was imported or already present;
 *     kept with its user files when an import failed or when it contains
 *     files/folders that were not recognized as a save (never delete user
 *     files not yet imported);
 *   - tmp: legacy TMPDIR folder, no longer created or used (TMPDIR now points
 *     at home/.cache) -> always removed if an older build left one behind.
 * Persistent folders (home/, Mods/, logs/, smapi-internal/, Content/) are
 * never touched here. Pure POSIX (dirent/stat/unlink/rmdir), no libnx, so it
 * is host-testable via tests/native/staging_cleanup_test.c.
 */

/* Recursively remove path (files and subdirectories). A missing path is a
 * no-op. Returns true when path no longer exists (or was already absent). */
bool staging_remove_tree(const char *path);

typedef enum {
    STAGING_ABSENT = 0,  /* path did not exist */
    STAGING_REMOVED,     /* path existed and is now gone */
    STAGING_KEPT,        /* exists and was intentionally not removed */
    STAGING_FAILED       /* existed and could not be fully removed */
} staging_status;

typedef struct {
    staging_status mirror; /* official-save-data */
    staging_status import; /* saves-import */
    staging_status tmp;    /* legacy tmp */
} staging_cleanup_result;

/* Short stable status name for log lines ("absent", "removed", "kept",
 * "remove failed"). */
const char *staging_status_name(staging_status status);

/*
 * Remove the one-shot staging directories after switch_saves_import().
 * Missing directories are fine (STAGING_ABSENT); NULL/empty paths are skipped.
 * keep_import keeps saves-import untouched (STAGING_KEPT) when an import
 * failed or it still contains files that were not imported; the console
 * mirror and legacy tmp are removed either way.
 */
staging_cleanup_result staging_cleanup(const char *mirror_dir, const char *import_dir,
                                       const char *tmp_dir, bool keep_import);
