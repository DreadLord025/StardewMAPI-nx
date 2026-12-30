#include "log_path.h"

#include <dirent.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>

#define LOG_PATH_COLLISION_LIMIT 1000
#define LOG_PRUNE_NAME_MAX 256
#define LOG_PRUNE_MIN_KEEP 3u

typedef struct
{
    char name[LOG_PRUNE_NAME_MAX];
    long long mtime;
    unsigned long long size;
} log_prune_entry;

static int log_prune_compare(const void *a, const void *b)
{
    const log_prune_entry *ea = (const log_prune_entry *)a;
    const log_prune_entry *eb = (const log_prune_entry *)b;
    if (ea->mtime != eb->mtime)
        return ea->mtime > eb->mtime ? -1 : 1;
    return strcmp(eb->name, ea->name);
}

int log_prune_dir(const char *dir, const char *prefix, const char *suffix,
                  unsigned keep_count, unsigned long long max_total_bytes)
{
    if (dir == NULL || dir[0] == '\0' || prefix == NULL || suffix == NULL)
        return -1;
    DIR *d = opendir(dir);
    if (d == NULL)
        return 0; /* no directory yet: nothing to prune */

    size_t pfx_len = strlen(prefix);
    size_t sfx_len = strlen(suffix);
    log_prune_entry *entries = NULL;
    size_t count = 0;
    size_t cap = 0;
    int result = 0;

    struct dirent *ent;
    while ((ent = readdir(d)) != NULL)
    {
        const char *name = ent->d_name;
        size_t nlen = strlen(name);
        if (nlen >= LOG_PRUNE_NAME_MAX || nlen < pfx_len + sfx_len)
            continue;
        if (strncmp(name, prefix, pfx_len) != 0)
            continue;
        if (strcmp(name + nlen - sfx_len, suffix) != 0)
            continue;
        char path[LOG_PATH_MAX];
        int written = snprintf(path, sizeof(path), "%s/%s", dir, name);
        if (written < 0 || (size_t)written >= sizeof(path))
            continue;
        struct stat st;
        if (stat(path, &st) != 0 || !S_ISREG(st.st_mode))
            continue;
        if (count == cap)
        {
            size_t next = cap == 0 ? 32 : cap * 2;
            log_prune_entry *grown = (log_prune_entry *)realloc(entries, next * sizeof(*grown));
            if (grown == NULL)
            {
                result = -1;
                break;
            }
            entries = grown;
            cap = next;
        }
        memcpy(entries[count].name, name, nlen + 1);
        entries[count].mtime = (long long)st.st_mtime;
        entries[count].size = st.st_size > 0 ? (unsigned long long)st.st_size : 0ULL;
        count++;
    }
    closedir(d);

    if (result == 0 && count > 0)
    {
        qsort(entries, count, sizeof(*entries), log_prune_compare);
        size_t keep = count;
        if (keep > keep_count)
            keep = keep_count;
        if (keep < LOG_PRUNE_MIN_KEEP && count > keep)
            keep = count < LOG_PRUNE_MIN_KEEP ? count : LOG_PRUNE_MIN_KEEP;
        unsigned long long total = 0;
        for (size_t i = 0; i < keep; i++)
            total += entries[i].size;
        while (keep > LOG_PRUNE_MIN_KEEP && total > max_total_bytes)
        {
            keep--;
            total -= entries[keep].size;
        }
        for (size_t i = keep; i < count; i++)
        {
            char path[LOG_PATH_MAX];
            int written = snprintf(path, sizeof(path), "%s/%s", dir, entries[i].name);
            if (written > 0 && (size_t)written < sizeof(path) && remove(path) == 0)
                result++;
        }
    }

    free(entries);
    return result;
}

int log_prune_launcher_logs(const char *dir)
{
    return log_prune_dir(dir, "launcher-", ".log",
                         LOG_LAUNCHER_KEEP_COUNT, LOG_LAUNCHER_MAX_TOTAL_BYTES);
}

static int log_path_exists(const char *path)
{
    FILE *file = fopen(path, "rb");
    if (file == NULL)
        return 0;
    (void)fclose(file);
    return 1;
}

int log_path_resolve(const char *tmpl, time_t now, char *out, size_t out_cap)
{
    if (tmpl == NULL || out == NULL || out_cap == 0)
        return -1;

    if (strchr(tmpl, '%') == NULL)
    {
        size_t len = strlen(tmpl);
        if (len + 1 > out_cap)
            return -1;
        memcpy(out, tmpl, len + 1);
        return 0;
    }

    struct tm tm_now;
    if (localtime_r(&now, &tm_now) == NULL && gmtime_r(&now, &tm_now) == NULL)
        return -1;

    size_t end = strftime(out, out_cap, tmpl, &tm_now);
    if (end == 0)
        return -1;

    if (!log_path_exists(out))
        return 0;

    /* Same-second relaunch: insert "-N" before the extension of the last component. */
    size_t base = end;
    while (base > 0 && out[base - 1] != '/' && out[base - 1] != '\\')
        base--;
    size_t insert = end;
    for (size_t i = end; i > base + 1; i--)
    {
        if (out[i - 1] == '.')
        {
            insert = i - 1;
            break;
        }
    }

    for (unsigned n = 2; n <= LOG_PATH_COLLISION_LIMIT; n++)
    {
        char candidate[LOG_PATH_MAX];
        int written = snprintf(candidate, sizeof(candidate), "%.*s-%u%s",
                               (int)insert, out, n, out + insert);
        if (written < 0 || (size_t)written >= sizeof(candidate) || (size_t)written + 1 > out_cap)
            return -1;
        if (!log_path_exists(candidate))
        {
            memcpy(out, candidate, (size_t)written + 1);
            return 0;
        }
    }
    return -1;
}
