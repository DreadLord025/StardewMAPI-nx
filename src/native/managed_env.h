/*
 * StardewMAPI-nx: SD-card managed.env parser (KEY=VALUE lines).
 *
 * launcher_set_managed_env() reads /switch/StardewMAPI-nx/managed.env (or
 * sdmc:/switch/StardewMAPI-nx/managed.env) after the built-in defaults so
 * runtime knobs (STARDEWMAPI_NPC_LOD*, STARDEWMAPI_MG_*, STARDEWMAPI_SMAPI_*,
 * STARDEWMAPI_CONTENT_CACHE*, MGRUNTIME_PROFILE, ...) can be A/B toggled on
 * the SD card without editing aot_config.ini or rebuilding. aot_config.ini
 * [mono] env is applied later by mono and still wins.
 *
 * Plain libc, kept separate from main.c so tests/native/managed_env_test.c can
 * compile and exercise the exact parser on the host.
 */
#ifndef STARDEWMAPI_MANAGED_ENV_H
#define STARDEWMAPI_MANAGED_ENV_H

#ifdef __cplusplus
extern "C" {
#endif

/* Callback invoked for every valid KEY=VALUE line; return 0 on success, non-zero on failure. */
typedef int (*managed_env_set_fn)(const char *key, const char *value, void *ctx);

typedef struct managed_env_result
{
    int applied; /* valid lines whose set callback returned 0 */
    int invalid; /* malformed lines (no KEY=VALUE, bad key, overlong) or failed callback */
} managed_env_result;

/*
 * Parses one line in place: strips CR/LF and surrounding whitespace (and a
 * leading UTF-8 BOM on the first line), skips blank and '#' comment lines,
 * splits at the first '=', trims the key and leading value whitespace, strips
 * matching surrounding quotes and an unquoted inline '#'/';' comment (a comment
 * starts at the value start or after whitespace), and validates the key as
 * [A-Za-z_][A-Za-z0-9_]*.
 * Returns 1 when a key/value pair was found, 0 for blank/comment, -1 invalid.
 */
int managed_env_parse_line(char *line, char **key_out, char **value_out);

/* Parses a NUL-terminated buffer in place (lines separated by '\n' or '\r\n'). */
void managed_env_apply_buffer(char *text, managed_env_set_fn set_fn, void *ctx, managed_env_result *out);

/*
 * Opens path, reads lines (lines up to 1024 bytes are valid; longer lines are
 * consumed and counted invalid) and applies each valid KEY=VALUE line via
 * set_fn. Returns 0 when the file was opened and fully read, -1 when it could
 * not be opened or a read error occurred (missing file is not an error for the
 * launcher, it just logs nothing).
 */
int managed_env_apply_file(const char *path, managed_env_set_fn set_fn, void *ctx, managed_env_result *out);

#ifdef __cplusplus
}
#endif

#endif /* STARDEWMAPI_MANAGED_ENV_H */
