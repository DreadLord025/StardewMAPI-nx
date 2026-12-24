#include "sd_names.h"

#include <errno.h>
#include <stdbool.h>
#include <string.h>
#include <sys/iosupport.h>

extern void io_debugf(const char *fmt, ...);

#define SD_NAME_PATH_MAX 3600

static const devoptab_t *g_orig;
static devoptab_t g_wrapped;
static bool g_installed;

static int hex_val(char c)
{
    if (c >= '0' && c <= '9')
        return c - '0';
    if (c >= 'A' && c <= 'F')
        return c - 'A' + 10;
    if (c >= 'a' && c <= 'f')
        return c - 'a' + 10;
    return -1;
}

/* Map a UTF-8/arbitrary path to the ASCII-only name Horizon FS accepts:
 * printable ASCII except '%' is kept, other bytes become "%XX" (% -> %25). */
static const char *sd_encode(struct _reent *r, const char *path, char *out, size_t cap)
{
    static const char hex[] = "0123456789ABCDEF";
    if (path == NULL)
        return NULL;
    size_t o = 0;
    const unsigned char *p = (const unsigned char *)path;
    while (*p != 0)
    {
        unsigned char c = *p++;
        if (c == '\\')
        {
            /* Windows-style separators from mod code become POSIX path separators;
             * '\' is not a legal FAT/Horizon filename character. */
            c = '/';
        }
        if (c == '%' || c < 0x20 || c >= 0x7F)
        {
            if (o + 3 >= cap)
            {
                if (r != NULL)
                    r->_errno = ENAMETOOLONG;
                return NULL;
            }
            out[o++] = '%';
            out[o++] = hex[c >> 4];
            out[o++] = hex[c & 15];
        }
        else
        {
            if (o + 1 >= cap)
            {
                if (r != NULL)
                    r->_errno = ENAMETOOLONG;
                return NULL;
            }
            out[o++] = (char)c;
        }
    }
    out[o] = '\0';
    return out;
}

static void sd_decode_in_place(char *s)
{
    char *w = s;
    char *rd = s;
    while (*rd != '\0')
    {
        if (*rd == '%' && rd[1] != '\0' && rd[2] != '\0')
        {
            int hi = hex_val(rd[1]);
            int lo = hex_val(rd[2]);
            if (hi >= 0 && lo >= 0)
            {
                *w++ = (char)((hi << 4) | lo);
                rd += 3;
                continue;
            }
        }
        *w++ = *rd++;
    }
    *w = '\0';
}

static int w_open(struct _reent *r, void *fileStruct, const char *path, int flags, int mode)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    return g_orig->open_r(r, fileStruct, enc, flags, mode);
}

static int w_stat(struct _reent *r, const char *file, struct stat *st)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, file, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    return g_orig->stat_r(r, enc, st);
}

static int w_lstat(struct _reent *r, const char *file, struct stat *st)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, file, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    if (g_orig->lstat_r != NULL)
        return g_orig->lstat_r(r, enc, st);
    return g_orig->stat_r(r, enc, st);
}

static int w_unlink(struct _reent *r, const char *name)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, name, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    return g_orig->unlink_r(r, enc);
}

static int w_chdir(struct _reent *r, const char *name)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, name, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    return g_orig->chdir_r(r, enc);
}

static int w_rename(struct _reent *r, const char *oldName, const char *newName)
{
    char oldBuf[SD_NAME_PATH_MAX];
    char newBuf[SD_NAME_PATH_MAX];
    const char *oldEnc = sd_encode(r, oldName, oldBuf, sizeof(oldBuf));
    const char *newEnc = sd_encode(r, newName, newBuf, sizeof(newBuf));
    if (oldEnc == NULL || newEnc == NULL)
        return -1;
    return g_orig->rename_r(r, oldEnc, newEnc);
}

static int w_mkdir(struct _reent *r, const char *path, int mode)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    return g_orig->mkdir_r(r, enc, mode);
}

static int w_rmdir(struct _reent *r, const char *path)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    return g_orig->rmdir_r(r, enc);
}

static DIR_ITER *w_diropen(struct _reent *r, DIR_ITER *dirState, const char *path)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, buf, sizeof(buf));
    if (enc == NULL)
        return NULL;
    return g_orig->diropen_r(r, dirState, enc);
}

static int w_dirnext(struct _reent *r, DIR_ITER *dirState, char *filename, struct stat *filestat)
{
    int ret = g_orig->dirnext_r(r, dirState, filename, filestat);
    if (ret == 0 && filename != NULL && strchr(filename, '%') != NULL)
        sd_decode_in_place(filename);
    return ret;
}

static int w_statvfs(struct _reent *r, const char *path, struct statvfs *buf)
{
    char tmp[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, tmp, sizeof(tmp));
    if (enc == NULL)
        return -1;
    if (g_orig->statvfs_r != NULL)
        return g_orig->statvfs_r(r, enc, buf);
    r->_errno = ENOSYS;
    return -1;
}

static int w_chmod(struct _reent *r, const char *path, mode_t mode)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    if (g_orig->chmod_r != NULL)
        return g_orig->chmod_r(r, enc, mode);
    r->_errno = ENOSYS;
    return -1;
}

static int w_link(struct _reent *r, const char *existing, const char *newLink)
{
    char oldBuf[SD_NAME_PATH_MAX];
    char newBuf[SD_NAME_PATH_MAX];
    const char *oldEnc = sd_encode(r, existing, oldBuf, sizeof(oldBuf));
    const char *newEnc = sd_encode(r, newLink, newBuf, sizeof(newBuf));
    if (oldEnc == NULL || newEnc == NULL)
        return -1;
    if (g_orig->link_r != NULL)
        return g_orig->link_r(r, oldEnc, newEnc);
    r->_errno = ENOSYS;
    return -1;
}

static int w_symlink(struct _reent *r, const char *target, const char *linkpath)
{
    char oldBuf[SD_NAME_PATH_MAX];
    char newBuf[SD_NAME_PATH_MAX];
    const char *oldEnc = sd_encode(r, target, oldBuf, sizeof(oldBuf));
    const char *newEnc = sd_encode(r, linkpath, newBuf, sizeof(newBuf));
    if (oldEnc == NULL || newEnc == NULL)
        return -1;
    if (g_orig->symlink_r != NULL)
        return g_orig->symlink_r(r, oldEnc, newEnc);
    r->_errno = ENOSYS;
    return -1;
}

static ssize_t w_readlink(struct _reent *r, const char *path, char *buf, size_t bufsiz)
{
    char tmp[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, tmp, sizeof(tmp));
    if (enc == NULL)
        return -1;
    if (g_orig->readlink_r != NULL)
        return g_orig->readlink_r(r, enc, buf, bufsiz);
    r->_errno = ENOSYS;
    return -1;
}

static long w_pathconf(struct _reent *r, const char *path, int name)
{
    char tmp[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, tmp, sizeof(tmp));
    if (enc == NULL)
        return -1;
    if (g_orig->pathconf_r != NULL)
        return g_orig->pathconf_r(r, enc, name);
    r->_errno = ENOSYS;
    return -1;
}

static int w_utimes(struct _reent *r, const char *path, const struct timeval times[2])
{
    char tmp[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, tmp, sizeof(tmp));
    if (enc == NULL)
        return -1;
    if (g_orig->utimes_r != NULL)
        return g_orig->utimes_r(r, enc, times);
    r->_errno = ENOSYS;
    return -1;
}

void sd_names_install(void)
{
    if (g_installed)
        return;

    int dev = -1;
    const devoptab_t *cur = NULL;
    /* Do not rely on FindDevice(): on hardware it resolved to the wrong (romfs)
     * entry; scan the newlib device table directly for the sdmc devoptab. */
    for (int i = 0; i < STD_MAX; i++)
    {
        const devoptab_t *t = devoptab_list[i];
        if (t == NULL || t->name == NULL)
            continue;
        if (strcmp(t->name, "sdmc") == 0 || strcmp(t->name, "sdmc:") == 0)
        {
            dev = i;
            cur = t;
            break;
        }
    }
    if (dev < 0 || cur == NULL)
    {
        io_debugf("stardewmapi-nx: sd name translation unavailable (sdmc devoptab not found in devoptab_list)");
        return;
    }

    g_orig = cur;
    g_wrapped = *cur;
    g_wrapped.open_r = w_open;
    g_wrapped.stat_r = w_stat;
    g_wrapped.lstat_r = w_lstat;
    g_wrapped.unlink_r = w_unlink;
    g_wrapped.chdir_r = w_chdir;
    g_wrapped.rename_r = w_rename;
    g_wrapped.mkdir_r = w_mkdir;
    g_wrapped.rmdir_r = w_rmdir;
    g_wrapped.diropen_r = w_diropen;
    g_wrapped.dirnext_r = w_dirnext;
    g_wrapped.statvfs_r = w_statvfs;
    g_wrapped.chmod_r = w_chmod;
    g_wrapped.link_r = w_link;
    g_wrapped.symlink_r = w_symlink;
    g_wrapped.readlink_r = w_readlink;
    g_wrapped.pathconf_r = w_pathconf;
    g_wrapped.utimes_r = w_utimes;
    devoptab_list[dev] = &g_wrapped;
    g_installed = true;
    io_debugf("stardewmapi-nx: sd name translation installed (sdmc devoptab %d: non-ASCII names escaped as %%XX)", dev);
}
