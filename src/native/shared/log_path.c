#include "log_path.h"

#include <stdio.h>
#include <string.h>

#define LOG_PATH_COLLISION_LIMIT 1000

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
