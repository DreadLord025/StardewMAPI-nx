/*
 * StardewMAPI-nx launcher: one-shot SD-card staging directory cleanup
 * (see staging_cleanup.h).
 */
#include "staging_cleanup.h"

#include <dirent.h>
#include <stdio.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

#define STAGING_PATH_MAX 512

static bool staging_join(char *dst, size_t cap, const char *dir, const char *name)
{
    size_t dlen = strlen(dir);
    size_t nlen = strlen(name);
    bool slash = dlen > 0 && dir[dlen - 1] != '/';

    if (dlen + (slash ? 1u : 0u) + nlen + 1u > cap)
        return false;

    memcpy(dst, dir, dlen);
    size_t pos = dlen;
    if (slash)
        dst[pos++] = '/';
    memcpy(dst + pos, name, nlen);
    dst[pos + nlen] = '\0';
    return true;
}

bool staging_remove_tree(const char *path)
{
    if (path == NULL || path[0] == '\0')
        return false;

    struct stat st;
    if (stat(path, &st) != 0)
        return true; /* already gone */

    if (S_ISDIR(st.st_mode))
    {
        DIR *d = opendir(path);
        if (d != NULL)
        {
            struct dirent *ent;
            while ((ent = readdir(d)) != NULL)
            {
                if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0)
                    continue;
                char child[STAGING_PATH_MAX];
                if (!staging_join(child, sizeof(child), path, ent->d_name))
                    continue;
                (void)staging_remove_tree(child);
            }
            closedir(d);
        }
        (void)rmdir(path);
    }
    else
    {
        (void)remove(path);
    }

    return stat(path, &st) != 0;
}

static staging_status staging_remove_status(const char *path)
{
    struct stat st;
    if (path == NULL || path[0] == '\0' || stat(path, &st) != 0)
        return STAGING_ABSENT;
    return staging_remove_tree(path) ? STAGING_REMOVED : STAGING_FAILED;
}

const char *staging_status_name(staging_status status)
{
    switch (status)
    {
        case STAGING_ABSENT: return "absent";
        case STAGING_REMOVED: return "removed";
        case STAGING_KEPT: return "kept";
        case STAGING_FAILED: return "remove failed";
    }
    return "unknown";
}

staging_cleanup_result staging_cleanup(const char *mirror_dir, const char *import_dir,
                                       const char *tmp_dir, bool keep_import)
{
    staging_cleanup_result result;

    result.mirror = staging_remove_status(mirror_dir);

    if (import_dir == NULL || import_dir[0] == '\0')
    {
        result.import = STAGING_ABSENT;
    }
    else
    {
        struct stat st;
        if (stat(import_dir, &st) != 0)
            result.import = STAGING_ABSENT;
        else if (keep_import)
            result.import = STAGING_KEPT;
        else
            result.import = staging_remove_tree(import_dir) ? STAGING_REMOVED : STAGING_FAILED;
    }

    result.tmp = staging_remove_status(tmp_dir);
    return result;
}
