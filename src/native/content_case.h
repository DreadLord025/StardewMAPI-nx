#pragma once

#include <stddef.h>

/*
 * Case-insensitive and backslash-tolerant lookup for the game's Content tree
 * on the case-sensitive romfs: (Switch NSP builds) and for Windows-style
 * asset paths passed through the managed content loader.
 *
 * The index is built once from the embedded Content/ContentHashes.json manifest
 * (keys are the exact-case asset paths relative to the Content root, e.g.
 * "LooseSprites/map.xnb", "TileSheets/Objects_2.xnb"); lookups lowercase the
 * requested suffix and return the canonical path. The lookup table is immutable
 * after load and safe to call from multiple threads.
 *
 * content_case_install() is the launcher hook: it loads romfs:/Content/
 * ContentHashes.json and wraps the newlib "romfs" devoptab so open/stat retry
 * the canonical path when the exact path fails (case-only mismatches and
 * backslash separators). It is a no-op when the manifest or devoptab is
 * unavailable, and compiles to an empty function on non-Switch hosts so the
 * index/resolver can be unit-tested on the host.
 */

typedef struct content_case_index content_case_index_t;

/* Parse a JSON object of "path": "hash" entries (ContentHashes.json). Returns NULL on malformed input. */
content_case_index_t *content_case_index_parse(const char *json, size_t length);

/* Read a ContentHashes.json file into an index. Returns NULL when the file cannot be read or parsed. */
content_case_index_t *content_case_index_load_file(const char *path);

void content_case_index_free(content_case_index_t *index);

/* Number of canonical paths in the index. */
size_t content_case_index_count(const content_case_index_t *index);

/*
 * Resolve path against the index. On success (a different canonical path, or
 * one whose backslash separators were normalized) writes the resolved path to
 * out and returns 1. Returns 0 (and leaves out untouched) when nothing changed,
 * the path does not exist in the index, or out is too small. index may be NULL
 * to normalize backslash separators only.
 */
int content_case_resolve_path(const content_case_index_t *index, const char *path, char *out, size_t capacity);

/* Launcher hook: load romfs:/Content/ContentHashes.json and wrap the romfs devoptab. */
void content_case_install(void);
