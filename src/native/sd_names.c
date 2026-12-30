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


static int sd_enoent(struct _reent *r)
{
    return (r != NULL ? r->_errno : errno) == ENOENT;
}

static bool sd_is_fat_illegal(unsigned char c)
{
    return c == ':' || c == '*' || c == '?' || c == '"'
        || c == '<' || c == '>' || c == '|';
}

/*
 * Map a UTF-8/arbitrary path to the ASCII-only name Horizon FS accepts:
 *  - printable ASCII except '%', FAT-illegal characters and a trailing
 *    '.'/space inside a component is kept;
 *  - '\' becomes '/';
 *  - everything else (including '%' and bytes <0x20 / >=0x7F) becomes "%XX".
 * Escaping '%' keeps the mapping injective: every encoded name is decoded back
 * by sd_decode_in_place(), and raw on-disk names that were not produced by this
 * encoder are detected by the round-trip check in w_dirnext() and left as-is.
 */
static bool sd_encode_path(const char *path, char *out, size_t cap)
{
    static const char hex[] = "0123456789ABCDEF";
    if (path == NULL || out == NULL || cap == 0)
        return false;
    size_t o = 0;
    const unsigned char *p = (const unsigned char *)path;
    const unsigned char *comp_start = p;
    while (*p != 0)
    {
        unsigned char c = *p;
        const unsigned char *next = p + 1;
        if (c == '\\' || c == '/')
        {
            if (o + 1 >= cap)
                return false;
            out[o++] = '/';
            p = next;
            comp_start = p;
            continue;
        }
        bool escape = c == '%' || c < 0x20 || c >= 0x7F || sd_is_fat_illegal(c);
        if (!escape && (c == '.' || c == ' ') && (*next == 0 || *next == '/' || *next == '\\'))
        {
            /* FAT/Horizon rejects trailing dots and spaces; keep "." and ".." untouched. */
            size_t clen = (size_t)(p - comp_start);
            bool dot_component = c == '.' && clen <= 2;
            for (size_t i = 0; i < clen && dot_component; i++)
            {
                if (comp_start[i] != '.')
                    dot_component = false;
            }
            if (!dot_component)
                escape = true;
        }
        if (escape)
        {
            if (o + 3 >= cap)
                return false;
            out[o++] = '%';
            out[o++] = hex[(c >> 4) & 15];
            out[o++] = hex[c & 15];
        }
        else
        {
            if (o + 1 >= cap)
                return false;
            out[o++] = (char)c;
        }
        p = next;
    }
    out[o] = '\0';
    return true;
}

/* Paths can reach the devoptab with the device prefix still attached (for
 * example mkdir("sdmc:/switch/...") from the launcher's early bring-up). The
 * ':' of a leading "sdmc:" belongs to the device name, never to a file name:
 * encoding it produced bogus "sdmc%3A/..." directories, so strip the prefix
 * and let the newlib device prefix be resolved normally. */
static const char *sd_strip_device_prefix(const char *path)
{
    if (path != NULL && strncmp(path, "sdmc:", 5) == 0)
    {
        path += 5;
        if (path[0] == '\0')
            return "/";
    }
    return path;
}

static const char *sd_encode(struct _reent *r, const char *path, char *out, size_t cap)
{
    path = sd_strip_device_prefix(path);
    if (sd_encode_path(path, out, cap))
        return out;
    if (r != NULL)
        r->_errno = ENAMETOOLONG;
    return NULL;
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

/* True when path contains bytes the encoder would rewrite; such a name may be a
 * raw on-disk name coming straight from readdir() (e.g. "report%20final.txt" or
 * a raw UTF-8 name), so wrappers retry the unencoded path when the encoded one
 * is not found. */
static bool sd_needs_raw_fallback(const char *path)
{
    for (const unsigned char *p = (const unsigned char *)path; *p != 0; p++)
    {
        if (*p == '%' || *p < 0x20 || *p >= 0x7F || sd_is_fat_illegal(*p))
            return true;
    }
    return false;
}

static int w_open(struct _reent *r, void *fileStruct, const char *path, int flags, int mode)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    int ret = g_orig->open_r(r, fileStruct, enc, flags, mode);
    if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(path))
        ret = g_orig->open_r(r, fileStruct, path, flags, mode);
    return ret;
}

static int w_stat(struct _reent *r, const char *file, struct stat *st)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, file, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    int ret = g_orig->stat_r(r, enc, st);
    if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(file))
        ret = g_orig->stat_r(r, file, st);
    return ret;
}

static int w_lstat(struct _reent *r, const char *file, struct stat *st)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, file, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    int (*target)(struct _reent *, const char *, struct stat *) = g_orig->lstat_r != NULL ? g_orig->lstat_r : g_orig->stat_r;
    int ret = target(r, enc, st);
    if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(file))
        ret = target(r, file, st);
    return ret;
}

static int w_unlink(struct _reent *r, const char *name)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, name, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    int ret = g_orig->unlink_r(r, enc);
    if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(name))
        ret = g_orig->unlink_r(r, name);
    return ret;
}

static int w_chdir(struct _reent *r, const char *name)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, name, buf, sizeof(buf));
    if (enc == NULL)
        return -1;
    int ret = g_orig->chdir_r(r, enc);
    if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(name))
        ret = g_orig->chdir_r(r, name);
    return ret;
}

static int w_rename(struct _reent *r, const char *oldName, const char *newName)
{
    char oldBuf[SD_NAME_PATH_MAX];
    char newBuf[SD_NAME_PATH_MAX];
    const char *oldEnc = sd_encode(r, oldName, oldBuf, sizeof(oldBuf));
    const char *newEnc = sd_encode(r, newName, newBuf, sizeof(newBuf));
    if (oldEnc == NULL || newEnc == NULL)
        return -1;
    int ret = g_orig->rename_r(r, oldEnc, newEnc);
    if (ret < 0 && sd_enoent(r))
    {
        if (sd_needs_raw_fallback(oldName) && sd_needs_raw_fallback(newName))
            ret = g_orig->rename_r(r, oldName, newName);
        else if (sd_needs_raw_fallback(oldName))
            ret = g_orig->rename_r(r, oldName, newEnc);
        else if (sd_needs_raw_fallback(newName))
            ret = g_orig->rename_r(r, oldEnc, newName);
    }
    return ret;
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
    int ret = g_orig->rmdir_r(r, enc);
    if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(path))
        ret = g_orig->rmdir_r(r, path);
    return ret;
}

static DIR_ITER *w_diropen(struct _reent *r, DIR_ITER *dirState, const char *path)
{
    char buf[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, buf, sizeof(buf));
    if (enc == NULL)
        return NULL;
    DIR_ITER *ret = g_orig->diropen_r(r, dirState, enc);
    if (ret == NULL && sd_enoent(r) && sd_needs_raw_fallback(path))
        ret = g_orig->diropen_r(r, dirState, path);
    return ret;
}

static int w_dirnext(struct _reent *r, DIR_ITER *dirState, char *filename, struct stat *filestat)
{
    int ret = g_orig->dirnext_r(r, dirState, filename, filestat);
    if (ret == 0 && filename != NULL && strchr(filename, '%') != NULL)
    {
        /* Only decode names produced by sd_encode_path(): the decoded name must
         * re-encode to the exact on-disk name. Raw external names such as
         * "report%20final.txt" stay verbatim and are reachable via the raw
         * fallback in the wrappers above. */
        char decoded[SD_NAME_PATH_MAX];
        char reencoded[SD_NAME_PATH_MAX];
        size_t len = strlen(filename);
        if (len < sizeof(decoded))
        {
            memcpy(decoded, filename, len + 1);
            sd_decode_in_place(decoded);
            if (sd_encode_path(decoded, reencoded, sizeof(reencoded))
                && strcmp(reencoded, filename) == 0)
            {
                /* decoded is never longer than the original entry. */
                memcpy(filename, decoded, strlen(decoded) + 1);
            }
        }
    }
    return ret;
}

static int w_statvfs(struct _reent *r, const char *path, struct statvfs *buf)
{
    char tmp[SD_NAME_PATH_MAX];
    const char *enc = sd_encode(r, path, tmp, sizeof(tmp));
    if (enc == NULL)
        return -1;
    if (g_orig->statvfs_r != NULL)
    {
        int ret = g_orig->statvfs_r(r, enc, buf);
        if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(path))
            ret = g_orig->statvfs_r(r, path, buf);
        return ret;
    }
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
    {
        int ret = g_orig->chmod_r(r, enc, mode);
        if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(path))
            ret = g_orig->chmod_r(r, path, mode);
        return ret;
    }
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
    {
        int ret = g_orig->link_r(r, oldEnc, newEnc);
        if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(existing))
            ret = g_orig->link_r(r, existing, newEnc);
        return ret;
    }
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
    {
        ssize_t ret = g_orig->readlink_r(r, enc, buf, bufsiz);
        if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(path))
            ret = g_orig->readlink_r(r, path, buf, bufsiz);
        return ret;
    }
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
    {
        int ret = g_orig->utimes_r(r, enc, times);
        if (ret < 0 && sd_enoent(r) && sd_needs_raw_fallback(path))
            ret = g_orig->utimes_r(r, path, times);
        return ret;
    }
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
