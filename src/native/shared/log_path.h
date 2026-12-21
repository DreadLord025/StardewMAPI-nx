/*
 * log_path.h - per-run launcher log path expansion (StardewMAPI-nx).
 *
 * file_io_redirect in aot_config.ini may contain strftime tokens, e.g.
 *   sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log
 * They are expanded once at start-up (local time) so every launch writes its
 * own log file under logs/launcher/ (kept out of logs/, where SMAPI's
 * PurgeNormalLogs() enumerates and stats top-level files).
 */
#pragma once

#include <stddef.h>
#include <time.h>

/* Stack buffer size for a resolved redirect path (shared/core.c). */
#define LOG_PATH_MAX 512

/*
 * Resolve a file_io_redirect template into a concrete path in out.
 * - No '%' in tmpl: out is the unchanged template (a fixed path keeps its
 *   historical append behaviour; no collision suffix is added).
 * - Otherwise out = strftime(tmpl, localtime(now)) (gmtime fallback if
 *   localtime_r fails).
 * - If the expanded path already exists (same-second relaunch), "-2", "-3", ...
 *   is inserted before the extension of the final path component.
 * Returns 0 on success, -1 if the result does not fit in out_cap / LOG_PATH_MAX
 * or no unique name is found.
 */
int log_path_resolve(const char *tmpl, time_t now, char *out, size_t out_cap);
