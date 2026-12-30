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

/*
 * Delete old log files in dir whose names start with prefix and end with
 * suffix, keeping the newest keep_count files and at most max_total_bytes
 * (but always at least 3 files when they exist). Newest = highest mtime,
 * ties broken by name (timestamped launcher names sort the same way).
 * Returns the number of files removed, or -1 on error (out of memory / no dir).
 * Never touches files that do not match prefix+suffix.
 */
int log_prune_dir(const char *dir, const char *prefix, const char *suffix,
                  unsigned keep_count, unsigned long long max_total_bytes);

/* Retention policy for the per-run launcher logs (logs/launcher/launcher-*.log):
 * keep the newest 20 files within a 32 MiB total budget (minimum 3). */
#define LOG_LAUNCHER_KEEP_COUNT 20u
#define LOG_LAUNCHER_MAX_TOTAL_BYTES (32ULL * 1024ULL * 1024ULL)
int log_prune_launcher_logs(const char *dir);
