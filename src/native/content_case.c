#include "content_case.h"

#include <errno.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef __SWITCH__
#include <sys/iosupport.h>
extern void io_debugf(const char *fmt, ...);
#endif

#define CONTENT_CASE_PATH_MAX 1024

typedef struct
{
    char *key;       /* lowercased relative asset path */
    char *canonical; /* exact-case relative asset path from ContentHashes.json */
} content_case_entry;

struct content_case_index
{
    content_case_entry *entries;
    size_t capacity;
    size_t count;
};

static char fold_ascii(char c)
{
    return (c >= 'A' && c <= 'Z') ? (char)(c - 'A' + 'a') : c;
}

static uint64_t hash_lower(const char *s)
{
    uint64_t hash = 1469598103934665603ULL;
    while (*s != '\0')
    {
        hash ^= (unsigned char)fold_ascii(*s++);
        hash *= 1099511628211ULL;
    }
    return hash;
}

static int lower_equal(const char *left, const char *right)
{
    while (*left != '\0' && *right != '\0')
    {
        if (fold_ascii(*left) != fold_ascii(*right))
            return 0;
        left++;
        right++;
    }
    return *left == '\0' && *right == '\0';
}

static char *dup_string(const char *s, size_t length)
{
    char *copy = (char *)malloc(length + 1);
    if (copy == NULL)
        return NULL;
    memcpy(copy, s, length);
    copy[length] = '\0';
    return copy;
}

static char *dup_lower(const char *s)
{
    size_t length = strlen(s);
    char *copy = (char *)malloc(length + 1);
    if (copy == NULL)
        return NULL;
    for (size_t i = 0; i <= length; i++)
        copy[i] = fold_ascii(s[i]);
    return copy;
}

static int json_hex4(const char *json, size_t length, size_t start, unsigned *out)
{
    if (start + 4 > length)
        return 0;
    unsigned value = 0;
    for (size_t k = 0; k < 4; k++)
    {
        char h = json[start + k];
        unsigned digit;
        if (h >= '0' && h <= '9')
            digit = (unsigned)(h - '0');
        else if (h >= 'a' && h <= 'f')
            digit = (unsigned)(h - 'a' + 10);
        else if (h >= 'A' && h <= 'F')
            digit = (unsigned)(h - 'A' + 10);
        else
            return 0;
        value = (value << 4) | digit;
    }
    *out = value;
    return 1;
}

static size_t json_utf8_encode(unsigned cp, unsigned char out[4])
{
    if (cp <= 0x7Fu)
    {
        out[0] = (unsigned char)cp;
        return 1;
    }
    if (cp <= 0x7FFu)
    {
        out[0] = (unsigned char)(0xC0u | (cp >> 6));
        out[1] = (unsigned char)(0x80u | (cp & 0x3Fu));
        return 2;
    }
    if (cp <= 0xFFFFu)
    {
        out[0] = (unsigned char)(0xE0u | (cp >> 12));
        out[1] = (unsigned char)(0x80u | ((cp >> 6) & 0x3Fu));
        out[2] = (unsigned char)(0x80u | (cp & 0x3Fu));
        return 3;
    }
    out[0] = (unsigned char)(0xF0u | (cp >> 18));
    out[1] = (unsigned char)(0x80u | ((cp >> 12) & 0x3Fu));
    out[2] = (unsigned char)(0x80u | ((cp >> 6) & 0x3Fu));
    out[3] = (unsigned char)(0x80u | (cp & 0x3Fu));
    return 4;
}

/* Parse a JSON string starting at *cursor (which points at the opening quote) and return a malloc'd decoded copy. */
static char *parse_json_string(const char *json, size_t length, size_t *cursor)
{
    size_t i = *cursor;
    if (i >= length || json[i] != '"')
        return NULL;
    i++;

    size_t capacity = 64;
    size_t used = 0;
    char *out = (char *)malloc(capacity);
    if (out == NULL)
        return NULL;

    while (i < length)
    {
        char c = json[i++];
        if (c == '"')
        {
            out[used] = '\0';
            *cursor = i;
            return out;
        }

        unsigned char encoded[4];
        size_t encoded_len = 0;

        if (c == '\\')
        {
            if (i >= length)
                break;
            char escape = json[i++];
            unsigned char single = 0;
            switch (escape)
            {
                case '"': single = '"'; break;
                case '\\': single = '\\'; break;
                case '/': single = '/'; break;
                case 'b': single = '\b'; break;
                case 'f': single = '\f'; break;
                case 'n': single = '\n'; break;
                case 'r': single = '\r'; break;
                case 't': single = '\t'; break;
                case 'u':
                {
                    unsigned cp = 0;
                    if (!json_hex4(json, length, i, &cp))
                    {
                        free(out);
                        return NULL;
                    }
                    i += 4;
                    if (cp >= 0xD800u && cp <= 0xDBFFu)
                    {
                        unsigned low = 0;
                        if (i + 6 > length || json[i] != '\\' || json[i + 1] != 'u'
                            || !json_hex4(json, length, i + 2, &low)
                            || low < 0xDC00u || low > 0xDFFFu)
                        {
                            free(out);
                            return NULL;
                        }
                        i += 6;
                        cp = 0x10000u + ((cp - 0xD800u) << 10) + (low - 0xDC00u);
                    }
                    else if (cp >= 0xDC00u && cp <= 0xDFFFu)
                    {
                        free(out);
                        return NULL;
                    }
                    if (cp == 0)
                    {
                        /* Asset paths never contain NUL; keep the C string intact. */
                        free(out);
                        return NULL;
                    }
                    encoded_len = json_utf8_encode(cp, encoded);
                    break;
                }
                default:
                    free(out);
                    return NULL;
            }
            if (encoded_len == 0)
            {
                encoded[0] = single;
                encoded_len = 1;
            }
        }
        else
        {
            if ((unsigned char)c < 0x20)
            {
                free(out);
                return NULL;
            }
            encoded[0] = (unsigned char)c;
            encoded_len = 1;
        }

        if (used + encoded_len + 1 > capacity)
        {
            size_t next = capacity * 2;
            while (next < used + encoded_len + 1)
                next *= 2;
            char *grown = (char *)realloc(out, next);
            if (grown == NULL)
            {
                free(out);
                return NULL;
            }
            out = grown;
            capacity = next;
        }
        memcpy(out + used, encoded, encoded_len);
        used += encoded_len;
    }

    free(out);
    return NULL;
}

static void skip_ws(const char *json, size_t length, size_t *cursor)
{
    while (*cursor < length && (json[*cursor] == ' ' || json[*cursor] == '\t' || json[*cursor] == '\r' || json[*cursor] == '\n' || json[*cursor] == ','))
        (*cursor)++;
}

static int skip_json_value(const char *json, size_t length, size_t *cursor)
{
    if (*cursor >= length)
        return -1;
    if (json[*cursor] == '"')
    {
        size_t temporary = *cursor;
        char *value = parse_json_string(json, length, &temporary);
        if (value == NULL)
            return -1;
        free(value);
        *cursor = temporary;
        return 0;
    }

    while (*cursor < length && json[*cursor] != ',' && json[*cursor] != '}')
        (*cursor)++;
    return 0;
}

static int index_insert(content_case_index_t *index, const char *canonical)
{
    char *key = dup_lower(canonical);
    if (key == NULL)
        return -1;
    size_t slot = (size_t)(hash_lower(key) & (index->capacity - 1));
    for (size_t probe = 0; probe < index->capacity; probe++)
    {
        content_case_entry *entry = &index->entries[slot];
        if (entry->key == NULL)
        {
            entry->key = key;
            entry->canonical = dup_string(canonical, strlen(canonical));
            if (entry->canonical == NULL)
            {
                free(key);
                entry->key = NULL;
                return -1;
            }
            index->count++;
            return 0;
        }
        if (strcmp(entry->key, key) == 0)
        {
            /* Duplicate case-insensitive key: keep the first canonical path. */
            free(key);
            return 0;
        }
        slot = (slot + 1) & (index->capacity - 1);
    }
    free(key);
    return -1;
}

content_case_index_t *content_case_index_parse(const char *json, size_t length)
{
    if (json == NULL)
        return NULL;

    size_t cursor = 0;
    while (cursor < length && json[cursor] != '{')
        cursor++;
    if (cursor >= length)
        return NULL;
    cursor++;

    char **canonical = NULL;
    size_t canonical_count = 0;
    size_t canonical_capacity = 0;
    bool malformed = false;
    bool closed = false;

    while (cursor < length)
    {
        skip_ws(json, length, &cursor);
        if (cursor >= length)
        {
            malformed = true;
            break;
        }
        if (json[cursor] == '}')
        {
            closed = true;
            cursor++;
            break;
        }
        if (json[cursor] != '"')
        {
            malformed = true;
            break;
        }

        char *key = parse_json_string(json, length, &cursor);
        if (key == NULL)
        {
            malformed = true;
            break;
        }
        skip_ws(json, length, &cursor);
        if (cursor >= length || json[cursor] != ':')
        {
            free(key);
            malformed = true;
            break;
        }
        cursor++;
        skip_ws(json, length, &cursor);
        if (cursor >= length || skip_json_value(json, length, &cursor) != 0)
        {
            free(key);
            malformed = true;
            break;
        }

        if (key[0] != '\0')
        {
            if (canonical_count == canonical_capacity)
            {
                size_t next = canonical_capacity == 0 ? 64 : canonical_capacity * 2;
                char **grown = (char **)realloc(canonical, next * sizeof(char *));
                if (grown == NULL)
                {
                    free(key);
                    malformed = true;
                    break;
                }
                canonical = grown;
                canonical_capacity = next;
            }
            canonical[canonical_count++] = key;
            continue;
        }
        free(key);
    }

    if (!closed)
        malformed = true;
    if (malformed)
    {
        for (size_t i = 0; i < canonical_count; i++)
            free(canonical[i]);
        free(canonical);
        return NULL;
    }

    size_t capacity = 16;
    while (capacity < canonical_count * 2 + 1)
        capacity *= 2;

    content_case_index_t *index = (content_case_index_t *)calloc(1, sizeof(content_case_index_t));
    if (index == NULL)
    {
        for (size_t i = 0; i < canonical_count; i++)
            free(canonical[i]);
        free(canonical);
        return NULL;
    }

    index->entries = (content_case_entry *)calloc(capacity, sizeof(content_case_entry));
    if (index->entries == NULL)
    {
        index->capacity = 0;
        for (size_t i = 0; i < canonical_count; i++)
            free(canonical[i]);
        free(canonical);
        content_case_index_free(index);
        return NULL;
    }
    index->capacity = capacity;

    for (size_t i = 0; i < canonical_count; i++)
    {
        if (index_insert(index, canonical[i]) != 0)
        {
            /* Out of memory: the index is incomplete, fail the whole load instead of
               silently installing a partial case fallback. */
            for (size_t j = 0; j < canonical_count; j++)
                free(canonical[j]);
            free(canonical);
            content_case_index_free(index);
            return NULL;
        }
    }

    for (size_t i = 0; i < canonical_count; i++)
        free(canonical[i]);
    free(canonical);
    return index;
}

content_case_index_t *content_case_index_load_file(const char *path)
{
    if (path == NULL || path[0] == '\0')
        return NULL;
    FILE *file = fopen(path, "rb");
    if (file == NULL)
        return NULL;

    if (fseek(file, 0, SEEK_END) != 0)
    {
        fclose(file);
        return NULL;
    }
    long size = ftell(file);
    if (size <= 0 || size > 16 * 1024 * 1024)
    {
        fclose(file);
        return NULL;
    }
    if (fseek(file, 0, SEEK_SET) != 0)
    {
        fclose(file);
        return NULL;
    }

    char *buffer = (char *)malloc((size_t)size + 1);
    if (buffer == NULL)
    {
        fclose(file);
        return NULL;
    }
    size_t read = fread(buffer, 1, (size_t)size, file);
    fclose(file);
    if (read != (size_t)size)
    {
        free(buffer);
        return NULL;
    }
    buffer[size] = '\0';

    content_case_index_t *index = content_case_index_parse(buffer, (size_t)size);
    free(buffer);
    return index;
}

void content_case_index_free(content_case_index_t *index)
{
    if (index == NULL)
        return;
    if (index->entries != NULL)
    {
        for (size_t i = 0; i < index->capacity; i++)
        {
            free(index->entries[i].key);
            free(index->entries[i].canonical);
        }
        free(index->entries);
    }
    free(index);
}

size_t content_case_index_count(const content_case_index_t *index)
{
    return index == NULL ? 0 : index->count;
}

static const char *index_lookup(const content_case_index_t *index, const char *relative)
{
    if (index == NULL || index->entries == NULL || index->capacity == 0)
        return NULL;
    size_t slot = (size_t)(hash_lower(relative) & (index->capacity - 1));
    for (size_t probe = 0; probe < index->capacity; probe++)
    {
        const content_case_entry *entry = &index->entries[slot];
        if (entry->key == NULL)
            return NULL;
        if (lower_equal(entry->key, relative))
            return entry->canonical;
        slot = (slot + 1) & (index->capacity - 1);
    }
    return NULL;
}

static int lower_starts_with(const char *text, size_t length, size_t offset, const char *prefix)
{
    size_t prefix_length = strlen(prefix);
    if (offset + prefix_length > length)
        return 0;
    for (size_t i = 0; i < prefix_length; i++)
    {
        if (fold_ascii(text[offset + i]) != fold_ascii(prefix[i]))
            return 0;
    }
    return 1;
}

/* Normalize a content request: '\' -> '/', collapse duplicate '/', drop "./" segments. */
static bool normalize_content_path(const char *path, char *out, size_t cap, bool *changed)
{
    size_t o = 0;
    const unsigned char *p = (const unsigned char *)path;
    bool seg_start = true;
    while (*p != '\0')
    {
        char c = (char)*p;
        if (c == '\\')
        {
            c = '/';
            *changed = true;
        }
        if (c == '/')
        {
            if (o == 0)
            {
                if (o + 1 >= cap)
                    return false;
                out[o++] = '/';
                p++;
                seg_start = true;
                continue;
            }
            if (out[o - 1] == '/')
            {
                *changed = true;
                p++;
                continue;
            }
            if (o + 1 >= cap)
                return false;
            out[o++] = '/';
            p++;
            seg_start = true;
            continue;
        }
        if (c == '.' && seg_start && (p[1] == '/' || p[1] == '\\'))
        {
            /* Windows-style leading "./" (or a "./" inside the path): drop the segment. */
            p += 2;
            *changed = true;
            while (*p == '/' || *p == '\\')
            {
                p++;
                *changed = true;
            }
            continue;
        }
        if (o + 1 >= cap)
            return false;
        out[o++] = c;
        p++;
        seg_start = false;
    }
    out[o] = '\0';
    return true;
}

int content_case_resolve_path(const content_case_index_t *index, const char *path, char *out, size_t capacity)
{
    if (path == NULL || out == NULL || capacity == 0)
        return 0;

    size_t raw_length = strlen(path);
    if (raw_length == 0 || raw_length >= CONTENT_CASE_PATH_MAX)
        return 0;

    char normalized[CONTENT_CASE_PATH_MAX];
    bool changed = false;
    if (!normalize_content_path(path, normalized, sizeof(normalized), &changed))
        return 0;
    size_t length = strlen(normalized);

    const char *relative = normalized;
    size_t prefix_length = 0;
    size_t content_start = (size_t)-1;
    bool leading_content = false;

    /* Locate the Content root segment ("/Content/", "Content/", or a leading path suffix). */
    for (size_t i = 0; i + 9 <= length; i++)
    {
        if (normalized[i] == '/' && lower_starts_with(normalized, length, i + 1, "content/"))
        {
            content_start = i;
            break;
        }
    }
    if (content_start != (size_t)-1)
    {
        prefix_length = content_start + 1 + 8; /* include "/Content/" */
        relative = normalized + prefix_length;
        if (memcmp(normalized + content_start + 1, "Content", 7) != 0)
            changed = true;
    }
    else if (lower_starts_with(normalized, length, 0, "content/"))
    {
        prefix_length = 8;
        relative = normalized + prefix_length;
        leading_content = true;
        if (memcmp(normalized, "Content", 7) != 0)
            changed = true;
    }
    else if (length > 0 && normalized[0] == '/')
    {
        /* Devoptab paths may already have the device prefix stripped (e.g. "/LooseSprites/Map.xnb"). */
        prefix_length = 1;
        relative = normalized + 1;
    }

    const char *canonical = index_lookup(index, relative);
    const char *tail = canonical != NULL ? canonical : relative;
    size_t tail_length = strlen(tail);
    bool use_canonical = canonical != NULL && strcmp(canonical, relative) != 0;
    if (!changed && !use_canonical)
        return 0;

    size_t total = prefix_length + tail_length;
    if (total + 1 > capacity)
        return 0;
    if (content_start != (size_t)-1)
    {
        /* Keep the device/leading prefix but canonicalise the Content root spelling. */
        size_t before = content_start + 1;
        memcpy(out, normalized, before);
        memcpy(out + before, "Content/", 8);
    }
    else if (leading_content)
    {
        memcpy(out, "Content/", 8);
    }
    else
    {
        memcpy(out, normalized, prefix_length);
    }
    memcpy(out + prefix_length, tail, tail_length);
    out[total] = '\0';
    return 1;
}

#ifdef __SWITCH__
static const devoptab_t *g_romfs_orig;
static devoptab_t g_romfs_wrapped;
static content_case_index_t *g_content_index;
static bool g_romfs_installed;

static int romfs_retry_path(const char *path, char *resolved, size_t capacity, const char **resolved_path)
{
    if (content_case_resolve_path(g_content_index, path, resolved, capacity))
    {
        *resolved_path = resolved;
        return 1;
    }
    return 0;
}

static int w_open(struct _reent *r, void *fileStruct, const char *path, int flags, int mode)
{
    int result = g_romfs_orig->open_r(r, fileStruct, path, flags, mode);
    if (result == 0 || g_content_index == NULL)
        return result;

    char resolved[CONTENT_CASE_PATH_MAX];
    const char *resolved_path = NULL;
    if (romfs_retry_path(path, resolved, sizeof(resolved), &resolved_path))
        return g_romfs_orig->open_r(r, fileStruct, resolved_path, flags, mode);
    return result;
}

static int w_stat(struct _reent *r, const char *file, struct stat *st)
{
    int result = g_romfs_orig->stat_r(r, file, st);
    if (result == 0 || g_content_index == NULL)
        return result;

    char resolved[CONTENT_CASE_PATH_MAX];
    const char *resolved_path = NULL;
    if (romfs_retry_path(file, resolved, sizeof(resolved), &resolved_path))
        return g_romfs_orig->stat_r(r, resolved_path, st);
    return result;
}

static int w_lstat(struct _reent *r, const char *file, struct stat *st)
{
    int (*target)(struct _reent *, const char *, struct stat *) = g_romfs_orig->lstat_r != NULL ? g_romfs_orig->lstat_r : g_romfs_orig->stat_r;
    int result = target(r, file, st);
    if (result == 0 || g_content_index == NULL)
        return result;

    char resolved[CONTENT_CASE_PATH_MAX];
    const char *resolved_path = NULL;
    if (romfs_retry_path(file, resolved, sizeof(resolved), &resolved_path))
        return target(r, resolved_path, st);
    return result;
}

static DIR_ITER *w_diropen(struct _reent *r, DIR_ITER *dirState, const char *path)
{
    DIR_ITER *result = g_romfs_orig->diropen_r(r, dirState, path);
    if (result != NULL || g_content_index == NULL)
        return result;

    char resolved[CONTENT_CASE_PATH_MAX];
    const char *resolved_path = NULL;
    if (romfs_retry_path(path, resolved, sizeof(resolved), &resolved_path))
        return g_romfs_orig->diropen_r(r, dirState, resolved_path);
    return result;
}

void content_case_install(void)
{
    if (g_romfs_installed)
        return;

    const char *root = getenv("STARDEWMAPI_NX_CONTENT_ROOT");
    char hashes_path[512];
    if (root != NULL && root[0] != '\0')
        (void)snprintf(hashes_path, sizeof(hashes_path), "%s/ContentHashes.json", root);
    else
        (void)snprintf(hashes_path, sizeof(hashes_path), "romfs:/Content/ContentHashes.json");

    g_content_index = content_case_index_load_file(hashes_path);
    if (g_content_index == NULL && strcmp(hashes_path, "romfs:/Content/ContentHashes.json") != 0)
        g_content_index = content_case_index_load_file("romfs:/Content/ContentHashes.json");
    if (g_content_index == NULL)
    {
        io_debugf("stardewmapi-nx: romfs content case fallback unavailable (no ContentHashes.json at %s)", hashes_path);
        return;
    }

    int dev = -1;
    const devoptab_t *cur = NULL;
    for (int i = 0; i < STD_MAX; i++)
    {
        const devoptab_t *t = devoptab_list[i];
        if (t == NULL || t->name == NULL)
            continue;
        if (strcmp(t->name, "romfs") == 0 || strcmp(t->name, "romfs:") == 0)
        {
            dev = i;
            cur = t;
            break;
        }
    }
    if (dev < 0 || cur == NULL)
    {
        io_debugf("stardewmapi-nx: romfs content case fallback unavailable (romfs devoptab not found in devoptab_list)");
        content_case_index_free(g_content_index);
        g_content_index = NULL;
        return;
    }

    g_romfs_orig = cur;
    g_romfs_wrapped = *cur;
    g_romfs_wrapped.open_r = w_open;
    g_romfs_wrapped.stat_r = w_stat;
    g_romfs_wrapped.lstat_r = w_lstat;
    g_romfs_wrapped.diropen_r = w_diropen;
    devoptab_list[dev] = &g_romfs_wrapped;
    g_romfs_installed = true;
    io_debugf("stardewmapi-nx: romfs content case fallback installed (romfs devoptab %d: %lu entries from %s)",
        dev, (unsigned long)content_case_index_count(g_content_index), hashes_path);
}
#else
void content_case_install(void)
{
}
#endif
