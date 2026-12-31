/*
 * StardewMAPI-nx - read-only import of the official Stardew Valley (Switch)
 * save data into the desktop-layout saves folder used by this build.
 *
 * Runs in the native launcher after application_initialize() (so io_debugf()
 * reaches the per-run launcher log, sdmc:/switch/StardewMAPI-nx/logs/launcher/
 * launcher-<YYYYMMDD-HHMMSS>.log) and before
 * mono_jit_init().
 *
 * Source: the console save data of every official-title Account/Primary save
 * data for this console (fsp-srv: fsOpenSaveDataInfoReader +
 * fsSaveDataInfoReaderRead), opened read-only via
 * fsOpenReadOnlySaveDataFileSystem (never mounted read-write; if the read-only
 * mount fails the candidate is skipped and the failure is logged/reported) and
 * mounted as a temporary fsdev device. The official save data filesystem is
 * only ever read, never written or committed.
 *
 * Destination: a raw mirror copy at sdmc:/switch/StardewMAPI-nx/official-save-data/
 * plus, for every directory in the mirror (or in the SD fallback import folder
 * sdmc:/switch/StardewMAPI-nx/saves-import/) that contains SaveGameInfo (or a
 * backup SaveGameInfo_old / SaveGameInfo_STARDEWVALLEYSAVETMP), a validated
 * copy under
 * sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/<name>/
 * (the directory the desktop code resolves from
 * HOME=/switch/StardewMAPI-nx/home,
 * XDG_CONFIG_HOME=/switch/StardewMAPI-nx/home/.config via
 * Program.GetSavesFolder()).
 *
 * Validation: SaveGameInfo must be well-formed <Farmer> XML and the main save
 * file must be either well-formed <SaveGame> XML after optional zlib inflation
 * or the build's own SJ01 JSON container (optionally zlib-compressed, validated
 * by a full inflate and a non-empty '{' JSON payload). A zlib header that fails
 * to inflate, empty files, garbage, malformed/truncated XML and truncated SJ01
 * are rejected (no raw fallback): the staging temp dir is removed, the save
 * counts as failed and saves-import/ is kept. If the final file pair is missing
 * or invalid, the game's backup suffixes are tried in order ("" -> "_old" ->
 * "_STARDEWVALLEYSAVETMP") and the valid pair is staged under the canonical
 * names; backup copies (_old / *_STARDEWVALLEYSAVETMP) are copied alongside.
 *
 * Extra files inside a recognized save folder (except recognized backups and
 * known DBI/JKSV metadata dot-files / startup_preferences) keep saves-import/
 * for the user; a save "kept" because Saves/<name> already exists also keeps
 * the drop-folder source. Both staging folders are removed at the end only
 * when everything in saves-import/ was consumed; official-save-data/ is always
 * removed; see staging_cleanup.c.
 *
 * ponytail: one-way, first-import-wins copy; an existing Saves/<name> folder
 * is kept as-is (the homebrew build keeps saving there) and nothing is synced
 * back to the console save. Upgrade path: a managed-side export/sync if users
 * need round-tripping.
 */
#include "shared/io_util.h"

#include <ctype.h>
#include <dirent.h>
#include <errno.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

#include <zlib.h>

#include <switch.h>

#include "staging_cleanup.h"
#include "switch_saves.h"

/* All runtime data lives under one SD folder: sdmc:/switch/StardewMAPI-nx.
 * Host tests override SD_ROOT_DIR with a relative fixture directory. */
#ifndef SD_ROOT_DIR
#define SD_ROOT_DIR       "sdmc:/switch/StardewMAPI-nx"
#endif
#define SD_HOME_DIR       SD_ROOT_DIR "/home"
#define SD_CONFIG_DIR     SD_HOME_DIR "/.config"
#define SD_APP_DIR        SD_CONFIG_DIR "/StardewValley"
#define SD_SAVES_DIR      SD_APP_DIR "/Saves"
#define SD_STAGING_ROOT   SD_ROOT_DIR
#define SD_MIRROR_DIR     SD_STAGING_ROOT "/official-save-data"
#define SD_IMPORT_DIR     SD_ROOT_DIR "/saves-import"
#define SRC_DEVICE        "stardofficial"

#define SAVE_NAME_MAX     256
#define SAVE_PATH_MAX     512
#define SAVE_SCAN_DEPTH   6
#define SAVE_COPY_BUF     32768

/* Inflating a zlib-compressed save file (see save_inflate_file). */
#define SAVE_INFLATE_MIN    (256u * 1024u)         /* initial output buffer */
#define SAVE_INFLATE_MAX    (64u * 1024u * 1024u)  /* hard cap on the inflated size */
#define SAVE_INFLATE_INPUT  16384u                 /* compressed input chunk */
#define SAVE_XML_MAX        (64u * 1024u * 1024u)  /* cap for plain-XML save files */
#define SAVE_JSON_MAX       (128u * 1024u * 1024u) /* cap for SJ01 JSON container files */

/*
 * Base application ids of the official Stardew Valley releases. Console save
 * data is owned by the base application id, not by the update (patch) id:
 *   Global (US/EU/AU/Asia): base 0100E65002BB8000, update 0100E65002BB8800
 *   Japan:                  base 01009DF004CBC000 (update id not listed here)
 * Add another regional base title id to this table if one ever appears.
 */
static const u64 g_official_title_ids[] = {
    0x0100E65002BB8000ULL, /* Stardew Valley - Global */
    0x01009DF004CBC000ULL, /* Stardew Valley - Japan */
};

static const char *const g_backup_suffixes[] = {
    "",
    "_old",
    "_STARDEWVALLEYSAVETMP",
};

typedef struct {
    unsigned files;
    unsigned long long bytes;
    unsigned failed;
} save_copy_stats;

typedef struct {
    unsigned imported;
    unsigned kept;
    unsigned failed;
} save_tally;

typedef enum {
    SAVE_PROMOTE_IMPORTED = 0,
    SAVE_PROMOTE_KEPT,
    SAVE_PROMOTE_FAILED
} save_promote_result;

static bool save_join_path(char *dst, size_t cap, const char *dir, const char *name)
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

static bool save_is_dir(const char *path)
{
    struct stat st;
    return stat(path, &st) == 0 && S_ISDIR(st.st_mode);
}

static bool save_is_file(const char *path)
{
    struct stat st;
    return stat(path, &st) == 0 && S_ISREG(st.st_mode);
}

static bool save_ensure_dir(const char *path)
{
    if (mkdir(path, 0777) == 0)
        return true;
    if (errno == EEXIST && save_is_dir(path))
        return true;
    io_debugf("switch-saves: mkdir(%s) failed (errno=%d)", path, errno);
    return false;
}

static bool save_ends_with(const char *s, const char *suffix)
{
    size_t slen = strlen(s);
    size_t suflen = strlen(suffix);
    return slen >= suflen && strcmp(s + slen - suflen, suffix) == 0;
}

static const char *save_basename(const char *path)
{
    const char *slash = strrchr(path, '/');
    return slash != NULL ? slash + 1 : path;
}

static bool save_name_is_safe(const char *name)
{
    if (name[0] == '\0' || strcmp(name, ".") == 0 || strcmp(name, "..") == 0)
        return false;
    if (strlen(name) >= SAVE_NAME_MAX)
        return false;
    return strchr(name, '/') == NULL && strchr(name, '\\') == NULL && strchr(name, ':') == NULL;
}

static bool save_copy_file(const char *src, const char *dst, save_copy_stats *stats)
{
    static unsigned char buffer[SAVE_COPY_BUF];
    unsigned long long bytes = 0;
    FILE *in = fopen(src, "rb");
    if (in == NULL)
    {
        io_debugf("switch-saves: open %s failed (errno=%d)", src, errno);
        if (stats != NULL)
            stats->failed++;
        return false;
    }
    FILE *out = fopen(dst, "wb");
    if (out == NULL)
    {
        io_debugf("switch-saves: create %s failed (errno=%d)", dst, errno);
        fclose(in);
        if (stats != NULL)
            stats->failed++;
        return false;
    }

    bool ok = true;
    for (;;) {
        size_t n = fread(buffer, 1, sizeof(buffer), in);
        if (n == 0)
            break;
        if (fwrite(buffer, 1, n, out) != n) {
            io_debugf("switch-saves: write %s failed (errno=%d)", dst, errno);
            ok = false;
            break;
        }
        bytes += (unsigned long long)n;
    }
    if (ferror(in)) {
        io_debugf("switch-saves: read %s failed (errno=%d)", src, errno);
        ok = false;
    }
    /* Flush the file data to the SD card before callers rename/promote it:
     * fclose alone only reaches the FS write cache, so power loss can commit
     * the rename with a 0-byte or partial file. */
    if (ok && fflush(out) != 0) {
        io_debugf("switch-saves: flush %s failed (errno=%d)", dst, errno);
        ok = false;
    }
    if (ok && fsync(fileno(out)) != 0) {
        io_debugf("switch-saves: fsync %s failed (errno=%d)", dst, errno);
        ok = false;
    }
    if (fclose(out) != 0)
        ok = false;
    fclose(in);
    if (!ok) {
        (void)remove(dst);
        if (stats != NULL)
            stats->failed++;
        return false;
    }
    if (stats != NULL) {
        stats->bytes += bytes;
        stats->files++;
    }
    return true;
}

/* True when buf starts with XML text: an optional UTF-8 BOM, then "<?xml".
 * Our build's own saves and the official SaveGameInfo are UTF-8 with a BOM. */
static bool save_is_xml_magic(const unsigned char *buf, size_t len)
{
    if (len >= 5 && memcmp(buf, "<?xml", 5) == 0)
        return true;
    if (len >= 8 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF && memcmp(buf + 3, "<?xml", 5) == 0)
        return true;
    return false;
}

/* True for a zlib (RFC 1950) stream header: CM = 8 (deflate), CINFO <= 7
 * (window <= 32 KiB), FDICT clear and the FCHECK modulo-31 condition. For
 * deflate/32 KiB this is the familiar 78 01 / 78 5E / 78 9C / 78 DA (the
 * official Switch 1.6.15.13 main save file starts 78 9C). */
static bool save_is_zlib_header(const unsigned char *buf, size_t len)
{
    if (len < 2)
        return false;
    unsigned cmf = buf[0];
    unsigned flg = buf[1];
    if ((cmf & 0x0Fu) != 8u)
        return false;
    if ((cmf >> 4) > 7u)
        return false;
    if ((flg & 0x20u) != 0u)
        return false;
    return (((cmf << 8) | flg) % 31u) == 0u;
}

/* True when buf starts with the build's SJ01 JSON-save container magic. */
static bool save_is_sj01_magic(const unsigned char *buf, size_t len)
{
    return len >= 5 && memcmp(buf, "SJ01", 4) == 0;
}

/* Read up to cap leading bytes of a file; returns 0 (after logging) on error. */
static size_t save_read_magic(const char *path, unsigned char *out, size_t cap)
{
    FILE *in = fopen(path, "rb");
    if (in == NULL)
    {
        io_debugf("switch-saves: open %s failed (errno=%d)", path, errno);
        return 0;
    }
    size_t n = fread(out, 1, cap, in);
    if (ferror(in))
    {
        io_debugf("switch-saves: read %s failed (errno=%d)", path, errno);
        n = 0;
    }
    fclose(in);
    return n;
}

/* Read a whole (non-empty, bounded) file into a malloc'd buffer. */
static bool save_read_all(const char *path, unsigned char **out_data, size_t *out_size, size_t max_size)
{
    *out_data = NULL;
    *out_size = 0;
    FILE *in = fopen(path, "rb");
    if (in == NULL)
    {
        io_debugf("switch-saves: open %s failed (errno=%d)", path, errno);
        return false;
    }
    if (fseek(in, 0, SEEK_END) != 0)
    {
        io_debugf("switch-saves: seek %s failed (errno=%d)", path, errno);
        fclose(in);
        return false;
    }
    long pos = ftell(in);
    if (pos <= 0 || (size_t)pos > max_size)
    {
        io_debugf("switch-saves: %s has invalid size %ld (empty or above %zu bytes)", path, pos, max_size);
        fclose(in);
        return false;
    }
    if (fseek(in, 0, SEEK_SET) != 0)
    {
        io_debugf("switch-saves: seek %s failed (errno=%d)", path, errno);
        fclose(in);
        return false;
    }
    size_t size = (size_t)pos;
    unsigned char *data = malloc(size);
    if (data == NULL)
    {
        io_debugf("switch-saves: out of memory reading %s (%zu bytes)", path, size);
        fclose(in);
        return false;
    }
    size_t got = fread(data, 1, size, in);
    bool ok = got == size && !ferror(in);
    fclose(in);
    if (!ok)
    {
        io_debugf("switch-saves: short read on %s (errno=%d)", path, errno);
        free(data);
        return false;
    }
    *out_data = data;
    *out_size = size;
    return true;
}

static bool save_xml_is_name_start(unsigned char c)
{
    return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_' || c == ':' || c >= 0x80;
}

static bool save_xml_is_name_char(unsigned char c)
{
    return save_xml_is_name_start(c) || (c >= '0' && c <= '9') || c == '-' || c == '.';
}

static bool save_xml_bad_byte(unsigned char c)
{
    return (c < 0x20 && c != '\t' && c != '\n' && c != '\r') || c == 0x7F;
}

static bool save_xml_skip_space(const unsigned char *data, size_t len, size_t *io_i)
{
    size_t i = *io_i;
    while (i < len && (data[i] == ' ' || data[i] == '\t' || data[i] == '\r' || data[i] == '\n'))
        i++;
    *io_i = i;
    return i < len;
}

/* Validate an XML entity reference starting at data[*io_i] == '&' and advance
 * past its ';'. Only predefined named entities and decimal/hex character
 * references are accepted (the save XML has no DTD entities). */
static bool save_xml_entity_valid(const unsigned char *data, size_t len, size_t *io_i)
{
    size_t i = *io_i;
    if (i >= len || data[i] != '&')
        return false;
    size_t max_end = i + 16; /* longest valid reference: &#x10FFFF; */
    if (max_end > len)
        max_end = len;
    size_t j = i + 1;
    while (j < max_end && data[j] != ';')
    {
        unsigned char c = data[j];
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '#'))
            return false;
        j++;
    }
    if (j >= max_end || data[j] != ';' || j == i + 1)
        return false;
    size_t n = j - (i + 1);
    const unsigned char *s = data + i + 1;
    if (s[0] == '#')
    {
        size_t k = 1;
        bool hex = false;
        if (n > 1 && (s[1] == 'x' || s[1] == 'X'))
        {
            hex = true;
            k = 2;
        }
        if (k >= n)
            return false;
        for (; k < n; k++)
        {
            unsigned char c = s[k];
            if (hex)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            }
            else if (!(c >= '0' && c <= '9'))
            {
                return false;
            }
        }
        *io_i = j + 1;
        return true;
    }
    static const char *const named[] = { "amp", "lt", "gt", "quot", "apos" };
    for (size_t t = 0; t < sizeof(named) / sizeof(named[0]); t++)
    {
        if (strlen(named[t]) == n && memcmp(s, named[t], n) == 0)
        {
            *io_i = j + 1;
            return true;
        }
    }
    return false;
}

/* Bounded XML well-formedness check for the save files: optional BOM / XML
 * declaration / comments / DOCTYPE, a single root element named <root ...>
 * containing at least one nested element, balanced start/end tags (attributes,
 * quoted values, entities, CDATA, comments and processing instructions are
 * scanned), and only whitespace after the root end tag. Rejects mismatched or
 * unclosed tags, a truncated document, garbage outside the root, NUL/control
 * bytes and entity syntax errors. The tag stack is a fixed 256-entry array on
 * the launcher stack (no allocation, depth bounded). */
static bool save_xml_valid(const unsigned char *data, size_t len, const char *root)
{
    if (data == NULL || len == 0 || root == NULL)
        return false;
    size_t i = 0;
    if (len >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        i = 3;
    size_t root_len = strlen(root);
    if (root_len == 0)
        return false;

    enum { SAVE_XML_MAX_DEPTH = 256 };
    size_t stack_off[SAVE_XML_MAX_DEPTH];
    size_t stack_len[SAVE_XML_MAX_DEPTH];
    unsigned depth = 0;
    bool seen_root = false;
    bool root_closed = false;
    bool root_has_child = false;

    while (i < len)
    {
        unsigned char c = data[i];
        if (c == '<')
        {
            if (i + 1 >= len)
                return false;
            unsigned char n = data[i + 1];
            if (n == '?')
            {
                i += 2;
                bool closed = false;
                while (i + 1 < len)
                {
                    if (data[i] == '?' && data[i + 1] == '>')
                    {
                        i += 2;
                        closed = true;
                        break;
                    }
                    if (save_xml_bad_byte(data[i]))
                        return false;
                    i++;
                }
                if (!closed)
                    return false;
                continue;
            }
            if (n == '!')
            {
                if (i + 4 <= len && memcmp(data + i, "<!--", 4) == 0)
                {
                    i += 4;
                    bool closed = false;
                    while (i + 2 < len)
                    {
                        if (data[i] == '-' && data[i + 1] == '-' && data[i + 2] == '>')
                        {
                            i += 3;
                            closed = true;
                            break;
                        }
                        if (save_xml_bad_byte(data[i]))
                            return false;
                        i++;
                    }
                    if (!closed)
                        return false;
                    continue;
                }
                if (i + 9 <= len && memcmp(data + i, "<![CDATA[", 9) == 0)
                {
                    if (depth == 0)
                        return false;
                    i += 9;
                    bool closed = false;
                    while (i + 2 < len)
                    {
                        if (data[i] == ']' && data[i + 1] == ']' && data[i + 2] == '>')
                        {
                            i += 3;
                            closed = true;
                            break;
                        }
                        if (save_xml_bad_byte(data[i]))
                            return false;
                        i++;
                    }
                    if (!closed)
                        return false;
                    continue;
                }
                if (i + 9 <= len && memcmp(data + i, "<!DOCTYPE", 9) == 0 && depth == 0 && !seen_root)
                {
                    i += 9;
                    int bracket = 0;
                    int quote = 0;
                    bool closed = false;
                    while (i < len)
                    {
                        unsigned char d = data[i++];
                        if (save_xml_bad_byte(d))
                            return false;
                        if (quote != 0)
                        {
                            if (d == (unsigned char)quote)
                                quote = 0;
                            continue;
                        }
                        if (d == '"' || d == '\'')
                        {
                            quote = d;
                            continue;
                        }
                        if (d == '[')
                        {
                            bracket++;
                            continue;
                        }
                        if (d == ']')
                        {
                            if (bracket > 0)
                                bracket--;
                            continue;
                        }
                        if (d == '>' && bracket == 0)
                        {
                            closed = true;
                            break;
                        }
                    }
                    if (!closed)
                        return false;
                    continue;
                }
                return false;
            }
            if (n == '/')
            {
                i += 2;
                if (depth == 0 || i >= len || !save_xml_is_name_start(data[i]))
                    return false;
                size_t name_off = i;
                i++;
                while (i < len && save_xml_is_name_char(data[i]))
                    i++;
                size_t name_len = i - name_off;
                if (!save_xml_skip_space(data, len, &i) || data[i] != '>')
                    return false;
                i++;
                depth--;
                if (name_len != stack_len[depth]
                    || memcmp(data + stack_off[depth], data + name_off, name_len) != 0)
                    return false;
                if (depth == 0)
                    root_closed = true;
                continue;
            }

            /* Opening tag. */
            if (root_closed || !save_xml_is_name_start(n))
                return false;
            if (depth == 0 && seen_root)
                return false;
            if (depth >= SAVE_XML_MAX_DEPTH)
                return false;
            size_t name_off = i + 1;
            size_t name_end = name_off + 1;
            while (name_end < len && save_xml_is_name_char(data[name_end]))
                name_end++;
            size_t name_len = name_end - name_off;
            if (depth == 0)
            {
                if (name_len != root_len || memcmp(data + name_off, root, root_len) != 0)
                    return false;
                seen_root = true;
            }
            else if (depth == 1)
            {
                root_has_child = true;
            }
            i = name_end;
            bool self_close = false;
            for (;;)
            {
                if (!save_xml_skip_space(data, len, &i))
                    return false;
                if (data[i] == '>')
                {
                    i++;
                    break;
                }
                if (data[i] == '/')
                {
                    if (i + 1 >= len || data[i + 1] != '>')
                        return false;
                    i += 2;
                    self_close = true;
                    break;
                }
                if (!save_xml_is_name_start(data[i]))
                    return false;
                i++;
                while (i < len && save_xml_is_name_char(data[i]))
                    i++;
                if (!save_xml_skip_space(data, len, &i) || data[i] != '=')
                    return false;
                i++;
                if (!save_xml_skip_space(data, len, &i) || (data[i] != '"' && data[i] != '\''))
                    return false;
                unsigned char quote = data[i++];
                bool attr_closed = false;
                while (i < len)
                {
                    unsigned char d = data[i];
                    if (d == quote)
                    {
                        i++;
                        attr_closed = true;
                        break;
                    }
                    if (d == '<' || save_xml_bad_byte(d))
                        return false;
                    if (d == '&')
                    {
                        if (!save_xml_entity_valid(data, len, &i))
                            return false;
                        continue;
                    }
                    i++;
                }
                if (!attr_closed)
                    return false;
            }
            if (self_close)
            {
                if (depth == 0)
                    root_closed = true; /* rejected below: root has no child element */
                continue;
            }
            stack_off[depth] = name_off;
            stack_len[depth] = name_len;
            depth++;
            continue;
        }

        if (save_xml_bad_byte(c))
            return false;
        if (root_closed || depth == 0)
        {
            if (!(c == ' ' || c == '\t' || c == '\r' || c == '\n'))
                return false;
            i++;
            continue;
        }
        if (c == '&')
        {
            if (!save_xml_entity_valid(data, len, &i))
                return false;
            continue;
        }
        i++;
    }

    return seen_root && root_closed && depth == 0 && root_has_child;
}

/* Inflate a zlib stream (RFC 1950) from src_path into a malloc'd buffer that
 * grows from SAVE_INFLATE_MIN up to SAVE_INFLATE_MAX. Returns true on success
 * (the caller frees *out_data); logs and returns false on read errors, bad
 * streams, truncated streams, allocation failures and over-cap outputs. */
static bool save_inflate_file(const char *src_path, unsigned char **out_data, size_t *out_size)
{
    *out_data = NULL;
    *out_size = 0;

    FILE *in = fopen(src_path, "rb");
    if (in == NULL)
    {
        io_debugf("switch-saves: inflate open %s failed (errno=%d)", src_path, errno);
        return false;
    }

    size_t cap = SAVE_INFLATE_MIN;
    size_t len = 0;
    unsigned char *buf = malloc(cap);
    if (buf == NULL)
    {
        io_debugf("switch-saves: inflate out of memory (%u bytes)", (unsigned)cap);
        fclose(in);
        return false;
    }

    z_stream zs;
    memset(&zs, 0, sizeof(zs));
    int zr = inflateInit(&zs);
    if (zr != Z_OK)
    {
        io_debugf("switch-saves: inflateInit failed (%d)", zr);
        free(buf);
        fclose(in);
        return false;
    }

    static unsigned char inbuf[SAVE_INFLATE_INPUT];
    bool ok = false;
    bool eof = false;
    for (;;) {
        if (zs.avail_in == 0 && !eof) {
            size_t n = fread(inbuf, 1, sizeof(inbuf), in);
            if (ferror(in)) {
                io_debugf("switch-saves: inflate read %s failed (errno=%d)", src_path, errno);
                break;
            }
            if (n == 0)
                eof = true;
            zs.next_in = inbuf;
            zs.avail_in = (uInt)n;
        }
        if (len == cap) {
            if (cap >= SAVE_INFLATE_MAX) {
                io_debugf("switch-saves: inflated size exceeds %u bytes cap for %s",
                          (unsigned)SAVE_INFLATE_MAX, src_path);
                break;
            }
            size_t new_cap = cap * 2u;
            if (new_cap > SAVE_INFLATE_MAX)
                new_cap = SAVE_INFLATE_MAX;
            unsigned char *grown = realloc(buf, new_cap);
            if (grown == NULL) {
                io_debugf("switch-saves: inflate out of memory (%u bytes)", (unsigned)new_cap);
                break;
            }
            buf = grown;
            cap = new_cap;
        }
        uInt room = (uInt)(cap - len);
        zs.next_out = buf + len;
        zs.avail_out = room;
        zr = inflate(&zs, Z_NO_FLUSH);
        len += (size_t)(room - zs.avail_out);
        if (zr == Z_STREAM_END) {
            ok = true;
            break;
        }
        if (zr != Z_OK) {
            /* Z_BUF_ERROR while room == 0 is handled at the top of the loop; any
               other non-Z_OK (including a truncated stream at EOF) is a failure. */
            if (zr == Z_BUF_ERROR && zs.avail_in == 0 && eof && room > 0)
                io_debugf("switch-saves: inflate %s is truncated (after %zu bytes)", src_path, len);
            else
                io_debugf("switch-saves: inflate %s failed (%d) after %zu bytes", src_path, zr, len);
            break;
        }
        if (zs.avail_in == 0 && eof && room > 0 && zs.avail_out > 0) {
            /* Deflate stream ended without Z_STREAM_END (truncated zlib stream). */
            io_debugf("switch-saves: inflate %s ended without zlib stream end (truncated, %zu bytes)", src_path, len);
            break;
        }
    }
    inflateEnd(&zs);
    fclose(in);
    if (!ok) {
        free(buf);
        return false;
    }
    *out_data = buf;
    *out_size = len;
    return true;
}

/* Inflate an in-memory zlib stream (RFC 1950) with the same bounded output
 * rules as save_inflate_file (used for the SJ01 container's compressed JSON
 * payload). Returns true on success; caller frees *out_data. */
static bool save_inflate_buffer(const unsigned char *src, size_t src_len, const char *label,
                                unsigned char **out_data, size_t *out_size)
{
    *out_data = NULL;
    *out_size = 0;
    if (src == NULL || src_len == 0)
    {
        io_debugf("switch-saves: inflate %s failed (empty compressed payload)", label);
        return false;
    }

    size_t cap = SAVE_INFLATE_MIN;
    size_t len = 0;
    unsigned char *buf = malloc(cap);
    if (buf == NULL)
    {
        io_debugf("switch-saves: inflate out of memory (%u bytes)", (unsigned)cap);
        return false;
    }

    z_stream zs;
    memset(&zs, 0, sizeof(zs));
    int zr = inflateInit(&zs);
    if (zr != Z_OK)
    {
        io_debugf("switch-saves: inflateInit failed (%d)", zr);
        free(buf);
        return false;
    }

    zs.next_in = (unsigned char *)src;
    zs.avail_in = (uInt)src_len;
    bool ok = false;
    for (;;) {
        if (len == cap) {
            if (cap >= SAVE_INFLATE_MAX) {
                io_debugf("switch-saves: inflated size exceeds %u bytes cap for %s",
                          (unsigned)SAVE_INFLATE_MAX, label);
                break;
            }
            size_t new_cap = cap * 2u;
            if (new_cap > SAVE_INFLATE_MAX)
                new_cap = SAVE_INFLATE_MAX;
            unsigned char *grown = realloc(buf, new_cap);
            if (grown == NULL) {
                io_debugf("switch-saves: inflate out of memory (%u bytes)", (unsigned)new_cap);
                break;
            }
            buf = grown;
            cap = new_cap;
        }
        uInt room = (uInt)(cap - len);
        zs.next_out = buf + len;
        zs.avail_out = room;
        zr = inflate(&zs, Z_NO_FLUSH);
        len += (size_t)(room - zs.avail_out);
        if (zr == Z_STREAM_END) {
            ok = true;
            break;
        }
        if (zr != Z_OK) {
            if (zr == Z_BUF_ERROR && zs.avail_in == 0 && room > 0)
                io_debugf("switch-saves: inflate %s is truncated (after %zu bytes)", label, len);
            else
                io_debugf("switch-saves: inflate %s failed (%d) after %zu bytes", label, zr, len);
            break;
        }
        if (zs.avail_in == 0 && room > 0 && zs.avail_out > 0) {
            io_debugf("switch-saves: inflate %s ended without zlib stream end (truncated, %zu bytes)", label, len);
            break;
        }
    }
    inflateEnd(&zs);
    if (!ok) {
        free(buf);
        return false;
    }
    *out_data = buf;
    *out_size = len;
    return true;
}

/* Write an in-memory buffer to dst (wb), flush to storage (fsync) and remove a
 * partial file on failure. Returns true only after the data reached the SD FS. */
static bool save_write_buffer(const char *dst, const unsigned char *data, size_t size, save_copy_stats *stats)
{
    FILE *out = fopen(dst, "wb");
    if (out == NULL)
    {
        io_debugf("switch-saves: create %s failed (errno=%d)", dst, errno);
        if (stats != NULL)
            stats->failed++;
        return false;
    }
    bool ok = (size == 0) || (fwrite(data, 1, size, out) == size);
    if (!ok)
        io_debugf("switch-saves: write %s failed (errno=%d)", dst, errno);
    if (ok && fflush(out) != 0)
    {
        io_debugf("switch-saves: flush %s failed (errno=%d)", dst, errno);
        ok = false;
    }
    /* Power-loss safety: flush the file's data to the SD card before the caller
     * renames the staging directory into Saves/ (fflush only reaches the FS
     * write cache; first-import-wins would otherwise keep a 0-byte/partial file). */
    if (ok && fsync(fileno(out)) != 0)
    {
        io_debugf("switch-saves: fsync %s failed (errno=%d)", dst, errno);
        ok = false;
    }
    if (fclose(out) != 0)
        ok = false;
    if (!ok) {
        (void)remove(dst);
        if (stats != NULL)
            stats->failed++;
        return false;
    }
    if (stats != NULL) {
        stats->bytes += (unsigned long long)size;
        stats->files++;
    }
    return true;
}

/* Import one validated file from a save folder into the staged Saves/.import-<name>/ dir.
 * Accepted formats:
 *   - plain XML (optional UTF-8 BOM + "<?xml") that passes save_xml_valid(root)
 *   - zlib header + successful full inflation to XML that passes save_xml_valid(root)
 *   - the build's own SJ01 JSON-save container for the main <SaveGame> file:
 *     "SJ01" + flags byte (only bit 0 = zlib-compressed JSON is defined) +
 *     payload; compressed payloads must fully inflate within the cap, and the
 *     JSON payload must start with '{'. The validated container is staged
 *     byte-identically.
 * Anything else (empty file, truncated/garbage, zlib inflate failure, non-XML inflated
 * data, corrupt XML, wrong root, truncated/garbage SJ01) is rejected: no raw fallback, so a
 * corrupt save is never promoted as success and the user's source stays in saves-import/. */
static bool save_import_file(const char *src, const char *dst, save_copy_stats *stats, const char *root)
{
    unsigned char magic[8];
    size_t n = save_read_magic(src, magic, sizeof(magic));

    if (save_is_sj01_magic(magic, n))
    {
        if (strcmp(root, "SaveGame") != 0)
        {
            io_debugf("switch-saves: file %s: SJ01 container is only valid for the main save, not <%s>",
                      save_basename(src), root);
            return false;
        }
        unsigned char *raw = NULL;
        size_t raw_size = 0;
        if (!save_read_all(src, &raw, &raw_size, SAVE_JSON_MAX) || raw_size < 5)
        {
            io_debugf("switch-saves: file %s: cannot read SJ01 container; rejecting", save_basename(src));
            free(raw);
            return false;
        }
        unsigned flags = raw[4];
        if ((flags & ~0x01u) != 0)
        {
            io_debugf("switch-saves: file %s: SJ01 container has unknown flags 0x%02x; rejecting",
                      save_basename(src), flags);
            free(raw);
            return false;
        }
        bool shape_ok = false;
        if ((flags & 0x01u) != 0)
        {
            unsigned char *json = NULL;
            size_t json_size = 0;
            if (save_inflate_buffer(raw + 5, raw_size - 5, save_basename(src), &json, &json_size))
            {
                shape_ok = json_size > 0 && json[0] == '{';
                free(json);
            }
            if (!shape_ok)
                io_debugf("switch-saves: file %s: SJ01 compressed JSON is truncated or not a JSON object; rejecting",
                          save_basename(src));
        }
        else
        {
            shape_ok = raw_size > 5 && raw[5] == '{';
            if (!shape_ok)
                io_debugf("switch-saves: file %s: SJ01 plain JSON is empty or not a JSON object; rejecting",
                          save_basename(src));
        }
        if (!shape_ok)
        {
            free(raw);
            return false;
        }
        bool ok = save_write_buffer(dst, raw, raw_size, stats);
        io_debugf("switch-saves: file %s: SJ01 container (%s) validated, %s",
                  save_basename(src), (flags & 0x01u) != 0 ? "zlib" : "plain",
                  ok ? "copied" : "WRITE FAILED");
        free(raw);
        return ok;
    }

    if (save_is_zlib_header(magic, n))
    {
        unsigned char *xml = NULL;
        size_t xml_size = 0;
        if (!save_inflate_file(src, &xml, &xml_size))
        {
            io_debugf("switch-saves: file %s: zlib inflate failed; rejecting corrupt save file", save_basename(src));
            return false;
        }
        if (!save_is_xml_magic(xml, xml_size) || !save_xml_valid(xml, xml_size, root))
        {
            io_debugf("switch-saves: file %s: inflated %zu bytes are not well-formed <%s> XML; rejecting",
                      save_basename(src), xml_size, root);
            free(xml);
            return false;
        }
        bool ok = save_write_buffer(dst, xml, xml_size, stats);
        io_debugf("switch-saves: file %s: zlib inflated to %zu bytes, XML %s",
                  save_basename(src), xml_size, ok ? "written" : "WRITE FAILED");
        free(xml);
        return ok;
    }

    if (save_is_xml_magic(magic, n))
    {
        unsigned char *data = NULL;
        size_t size = 0;
        if (!save_read_all(src, &data, &size, SAVE_XML_MAX))
        {
            io_debugf("switch-saves: file %s: cannot read plain XML save file; rejecting", save_basename(src));
            return false;
        }
        if (!save_xml_valid(data, size, root))
        {
            io_debugf("switch-saves: file %s: not well-formed <%s> XML (empty/truncated/corrupt); rejecting",
                      save_basename(src), root);
            free(data);
            return false;
        }
        bool ok = save_write_buffer(dst, data, size, stats);
        io_debugf("switch-saves: file %s: plain XML validated, %s", save_basename(src), ok ? "copied" : "WRITE FAILED");
        free(data);
        return ok;
    }

    io_debugf("switch-saves: file %s: empty or not XML / zlib-compressed XML; rejecting", save_basename(src));
    return false;
}

static void save_copy_tree(const char *src, const char *dst, save_copy_stats *stats, unsigned depth)
{
    if (depth > 16)
    {
        io_debugf("switch-saves: mirror tree too deep at %s", src);
        if (stats != NULL)
            stats->failed++;
        return;
    }
    DIR *d = opendir(src);
    if (d == NULL)
    {
        io_debugf("switch-saves: opendir(%s) failed (errno=%d)", src, errno);
        if (stats != NULL)
            stats->failed++;
        return;
    }
    struct dirent *ent;
    while ((ent = readdir(d)) != NULL) {
        if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0)
            continue;
        char sp[SAVE_PATH_MAX];
        char dp[SAVE_PATH_MAX];
        if (!save_join_path(sp, sizeof(sp), src, ent->d_name) ||
            !save_join_path(dp, sizeof(dp), dst, ent->d_name))
        {
            io_debugf("switch-saves: mirror path too long under %s", src);
            if (stats != NULL)
                stats->failed++;
            continue;
        }
        if (save_is_dir(sp)) {
            if (!save_ensure_dir(dp)) {
                if (stats != NULL)
                    stats->failed++;
                continue;
            }
            save_copy_tree(sp, dp, stats, depth + 1);
        } else if (save_is_file(sp)) {
            (void)save_copy_file(sp, dp, stats); /* counts files/bytes/failed in stats */
        }
    }
    closedir(d);
}

/* Name of the main save file inside a save folder: the largest regular file
 * that is not SaveGameInfo* and not a backup/temp variant (*_old,
 * *_STARDEWVALLEYSAVETMP). If only a backup variant exists, its suffix is
 * stripped to derive the canonical save name (the game's own fallback order). */
static bool save_find_main_file(const char *dir, char *out, size_t cap)
{
    DIR *d = opendir(dir);
    if (d == NULL)
        return false;

    bool found = false;
    unsigned long long best = 0;
    struct dirent *ent;
    while ((ent = readdir(d)) != NULL) {
        const char *name = ent->d_name;
        if (strcmp(name, "SaveGameInfo") == 0)
            continue;
        if (save_ends_with(name, "_old") || save_ends_with(name, "_STARDEWVALLEYSAVETMP"))
            continue;
        if (strlen(name) >= cap)
            continue;
        char path[SAVE_PATH_MAX];
        if (!save_join_path(path, sizeof(path), dir, name))
            continue;
        struct stat st;
        if (stat(path, &st) != 0 || !S_ISREG(st.st_mode))
            continue;
        if (!found || (unsigned long long)st.st_size > best) {
            best = (unsigned long long)st.st_size;
            strcpy(out, name);
            found = true;
        }
    }
    if (!found)
    {
        rewinddir(d);
        while ((ent = readdir(d)) != NULL) {
            const char *name = ent->d_name;
            if (strncmp(name, "SaveGameInfo", 12) == 0)
                continue;
            size_t name_len = strlen(name);
            size_t suffix_len = 0;
            if (save_ends_with(name, "_old"))
                suffix_len = 4;
            else if (save_ends_with(name, "_STARDEWVALLEYSAVETMP"))
                suffix_len = 21;
            if (suffix_len == 0 || name_len <= suffix_len)
                continue;
            size_t base_len = name_len - suffix_len;
            if (base_len >= cap)
                continue;
            char candidate[SAVE_NAME_MAX];
            if (base_len >= sizeof(candidate))
                continue;
            memcpy(candidate, name, base_len);
            candidate[base_len] = '\0';
            if (!save_name_is_safe(candidate))
                continue;
            char path[SAVE_PATH_MAX];
            if (!save_join_path(path, sizeof(path), dir, name))
                continue;
            struct stat st;
            if (stat(path, &st) != 0 || !S_ISREG(st.st_mode))
                continue;
            if (!found || (unsigned long long)st.st_size > best) {
                best = (unsigned long long)st.st_size;
                strcpy(out, candidate);
                found = true;
            }
        }
    }
    closedir(d);
    return found;
}

/* DBI/JKSV export metadata that commonly sits next to save folders. These are
 * not user save content and must not keep saves-import/ alive forever. */
static bool save_metadata_ignorable(const char *name)
{
    if (name[0] == '.')
        return true;
    if (strcmp(name, "startup_preferences") == 0)
        return true;
    return false;
}

static bool save_backup_name_is_imported(const char *name, const char *target)
{
    /* Backup variants copied next to the imported pair (target = canonical save name). */
    for (size_t i = 1; i < sizeof(g_backup_suffixes) / sizeof(g_backup_suffixes[0]); i++)
    {
        const char *suffix = g_backup_suffixes[i];
        char buf[SAVE_NAME_MAX];
        if (snprintf(buf, sizeof(buf), "SaveGameInfo%s", suffix) < (int)sizeof(buf)
            && strcmp(name, buf) == 0)
            return true;
        if (snprintf(buf, sizeof(buf), "%s%s", target, suffix) < (int)sizeof(buf)
            && strcmp(name, buf) == 0)
            return true;
    }
    return false;
}

static save_promote_result save_promote_folder(const char *dir, save_tally *tally, bool *has_extras)
{
    if (has_extras != NULL)
        *has_extras = false;

    char target[SAVE_NAME_MAX];
    if (!save_find_main_file(dir, target, sizeof(target))) {
        const char *base = save_basename(dir);
        if (!save_name_is_safe(base)) {
            io_debugf("switch-saves: cannot derive a save name from %s", dir);
            tally->failed++;
            return SAVE_PROMOTE_FAILED;
        }
        strcpy(target, base);
    }
    if (!save_name_is_safe(target) || strcmp(target, "SaveGameInfo") == 0) {
        io_debugf("switch-saves: unsafe save folder name '%s' from %s", target, dir);
        tally->failed++;
        return SAVE_PROMOTE_FAILED;
    }

    char final_path[SAVE_PATH_MAX];
    if (!save_join_path(final_path, sizeof(final_path), SD_SAVES_DIR, target)) {
        io_debugf("switch-saves: path too long for Saves/%s", target);
        tally->failed++;
        return SAVE_PROMOTE_FAILED;
    }
    if (save_is_dir(final_path)) {
        io_debugf("switch-saves: Saves/%s already exists, kept (source %s)", target, dir);
        tally->kept++;
        return SAVE_PROMOTE_KEPT;
    }

    char tmp_name[SAVE_NAME_MAX];
    if (strlen(target) + 9u > sizeof(tmp_name)) {
        tally->failed++;
        return SAVE_PROMOTE_FAILED;
    }
    memcpy(tmp_name, ".import-", 8);
    memcpy(tmp_name + 8, target, strlen(target) + 1u);
    char tmp_path[SAVE_PATH_MAX];
    if (!save_join_path(tmp_path, sizeof(tmp_path), SD_SAVES_DIR, tmp_name)) {
        tally->failed++;
        return SAVE_PROMOTE_FAILED;
    }

    /* The desktop loader needs SaveGameInfo and the main save file <target> as
     * well-formed XML. Try the final pair first, then the game's own backups
     * ("" -> "_old" -> "_STARDEWVALLEYSAVETMP") so a valid backup is used when
     * the final file is missing or corrupt. */
    const char *used_suffix = NULL;
    save_copy_stats stats = { 0, 0, 0 };
    for (size_t i = 0; i < sizeof(g_backup_suffixes) / sizeof(g_backup_suffixes[0]); i++)
    {
        const char *suffix = g_backup_suffixes[i];
        char src_info[SAVE_PATH_MAX];
        char src_main[SAVE_PATH_MAX];
        char info_name[SAVE_NAME_MAX];
        char main_name[SAVE_NAME_MAX];
        if (snprintf(info_name, sizeof(info_name), "SaveGameInfo%s", suffix) >= (int)sizeof(info_name)
            || snprintf(main_name, sizeof(main_name), "%s%s", target, suffix) >= (int)sizeof(main_name))
            continue;
        if (!save_join_path(src_info, sizeof(src_info), dir, info_name) || !save_is_file(src_info))
            continue;
        if (!save_join_path(src_main, sizeof(src_main), dir, main_name) || !save_is_file(src_main))
            continue;

        (void)staging_remove_tree(tmp_path);
        save_ensure_dir(tmp_path);
        if (!save_is_dir(tmp_path)) {
            io_debugf("switch-saves: cannot create %s", tmp_path);
            tally->failed++;
            return SAVE_PROMOTE_FAILED;
        }

        save_copy_stats attempt = { 0, 0, 0 };
        char dst_path[SAVE_PATH_MAX];
        bool ok = false;
        if (save_join_path(dst_path, sizeof(dst_path), tmp_path, "SaveGameInfo"))
            ok = save_import_file(src_info, dst_path, &attempt, "Farmer");
        if (ok && save_join_path(dst_path, sizeof(dst_path), tmp_path, target))
            ok = save_import_file(src_main, dst_path, &attempt, "SaveGame");
        if (ok && attempt.files == 2)
        {
            used_suffix = suffix;
            stats = attempt;
            if (suffix[0] != '\0')
                io_debugf("switch-saves: save '%s' imported from backup suffix '%s'", target, suffix);
            break;
        }
        io_debugf("switch-saves: import attempt for '%s' with suffix '%s' failed (%u file(s) staged)",
                  target, suffix, attempt.files);
    }

    if (used_suffix == NULL)
    {
        io_debugf("switch-saves: import of '%s' from %s failed (no valid SaveGameInfo + main XML pair)",
                  target, dir);
        (void)staging_remove_tree(tmp_path);
        tally->failed++;
        return SAVE_PROMOTE_FAILED;
    }

    /* Preserve recognised backup copies alongside the imported pair so the game
     * can use them too and they are not lost when saves-import/ is cleaned. */
    for (size_t i = 1; i < sizeof(g_backup_suffixes) / sizeof(g_backup_suffixes[0]); i++)
    {
        const char *suffix = g_backup_suffixes[i];
        char src_path[SAVE_PATH_MAX];
        char dst_path[SAVE_PATH_MAX];
        char name_buf[SAVE_NAME_MAX];
        const char *names[2] = { "SaveGameInfo", target };
        for (size_t k = 0; k < 2; k++)
        {
            if (snprintf(name_buf, sizeof(name_buf), "%s%s", names[k], suffix) >= (int)sizeof(name_buf))
                continue;
            if (!save_join_path(src_path, sizeof(src_path), dir, name_buf) || !save_is_file(src_path))
                continue;
            if (!save_join_path(dst_path, sizeof(dst_path), tmp_path, name_buf))
                continue;
            save_copy_stats backup_stats = { 0, 0, 0 };
            if (!save_copy_file(src_path, dst_path, &backup_stats))
            {
                io_debugf("switch-saves: could not copy backup %s (source kept)", name_buf);
                if (has_extras != NULL)
                    *has_extras = true;
                else
                    tally->failed++; /* console mirror: surface through console_error */
            }
        }
    }

    /* Count any other files/folders that were not consumed: they keep saves-import/.
     * Only a regular file that was actually copied/imported counts as consumed:
     * a directory named like a backup (<Farm>_old/, SaveGameInfo_old/) is user
     * data and always keeps saves-import/. Known DBI/JKSV/macOS metadata files
     * (.dbi_save_info.ini, .DS_Store, ._*, startup_preferences) are ignored. */
    unsigned skipped = 0;
    DIR *d = opendir(dir);
    if (d != NULL) {
        struct dirent *ent;
        while ((ent = readdir(d)) != NULL) {
            if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0)
                continue;
            char ent_path[SAVE_PATH_MAX];
            bool is_regular = save_join_path(ent_path, sizeof(ent_path), dir, ent->d_name)
                && save_is_file(ent_path);
            if (is_regular && save_metadata_ignorable(ent->d_name))
                continue;
            if (!is_regular)
            {
                skipped++;
                continue;
            }
            char imported_name[SAVE_NAME_MAX];
            bool consumed = false;
            if (strcmp(ent->d_name, "SaveGameInfo") == 0 || strcmp(ent->d_name, target) == 0)
            {
                /* Only consumed when the canonical pair (suffix "") was the one imported. */
                consumed = used_suffix[0] == '\0';
            }
            if (!consumed && used_suffix[0] != '\0')
            {
                if (snprintf(imported_name, sizeof(imported_name), "SaveGameInfo%s", used_suffix) < (int)sizeof(imported_name)
                    && strcmp(ent->d_name, imported_name) == 0)
                    consumed = true;
                if (snprintf(imported_name, sizeof(imported_name), "%s%s", target, used_suffix) < (int)sizeof(imported_name)
                    && strcmp(ent->d_name, imported_name) == 0)
                    consumed = true;
            }
            if (!consumed && save_backup_name_is_imported(ent->d_name, target))
                consumed = true;
            if (!consumed)
                skipped++;
        }
        closedir(d);
    }
    if (skipped > 0)
    {
        io_debugf("switch-saves: %u extra item(s) in %s not imported; saves-import/ will be kept", skipped, dir);
        if (has_extras != NULL)
            *has_extras = true;
    }

    if (rename(tmp_path, final_path) != 0) {
        io_debugf("switch-saves: rename %s -> %s failed (errno=%d)", tmp_path, final_path, errno);
        (void)staging_remove_tree(tmp_path);
        tally->failed++;
        return SAVE_PROMOTE_FAILED;
    }
    io_debugf("switch-saves: imported save '%s' (%u files, %llu bytes) from %s",
              target, stats.files, stats.bytes, dir);
    tally->imported++;
    return SAVE_PROMOTE_IMPORTED;
}

static bool save_dir_has_info(const char *root)
{
    static const char *const info_names[] = {
        "SaveGameInfo",
        "SaveGameInfo_old",
        "SaveGameInfo_STARDEWVALLEYSAVETMP",
    };
    for (size_t i = 0; i < sizeof(info_names) / sizeof(info_names[0]); i++)
    {
        char info[SAVE_PATH_MAX];
        if (save_join_path(info, sizeof(info), root, info_names[i]) && save_is_file(info))
            return true;
    }
    return false;
}

/* Any directory that contains SaveGameInfo (or its _old/tmp backup) is a save
 * folder; otherwise recurse into subdirectories. When unimported is not NULL
 * it is set for any unknown file (or unreadable/too-deep directory) that is
 * not part of a recognized save folder, for saves that were only kept because
 * the target already exists, or when a save folder still contains unconsumed
 * extras, so saves-import/ is kept instead of deleting user files. */
static void save_scan_dir(const char *root, unsigned depth, save_tally *tally, bool *unimported)
{
    if (depth > SAVE_SCAN_DEPTH) {
        if (unimported != NULL)
            *unimported = true;
        return;
    }
    if (save_dir_has_info(root)) {
        bool extras = false;
        save_promote_result result = save_promote_folder(root, tally, &extras);
        if (unimported != NULL && (result == SAVE_PROMOTE_KEPT || extras))
            *unimported = true;
        return;
    }
    DIR *d = opendir(root);
    if (d == NULL) {
        if (unimported != NULL)
            *unimported = true;
        return;
    }
    struct dirent *ent;
    while ((ent = readdir(d)) != NULL) {
        if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0)
            continue;
        char child[SAVE_PATH_MAX];
        if (!save_join_path(child, sizeof(child), root, ent->d_name)) {
            if (unimported != NULL)
                *unimported = true;
            continue;
        }
        if (save_is_dir(child))
            save_scan_dir(child, depth + 1, tally, unimported);
        else if (unimported != NULL && !save_metadata_ignorable(ent->d_name))
            *unimported = true;
    }
    closedir(d);
}

static bool save_title_is_official(u64 title_id)
{
    for (size_t i = 0; i < sizeof(g_official_title_ids) / sizeof(g_official_title_ids[0]); i++) {
        if (g_official_title_ids[i] == title_id)
            return true;
    }
    return false;
}

/* Open the official save data READ-ONLY. If the read-only mount is unavailable
 * the candidate is skipped: official save data is never mounted read-write. */
static bool save_mount_info(const FsSaveDataInfo *info, FsSaveDataSpaceId space, FsFileSystem *out)
{
    FsSaveDataAttribute attr;
    memset(&attr, 0, sizeof(attr));
    attr.application_id = info->application_id;
    attr.uid = info->uid;
    attr.save_data_type = FsSaveDataType_Account;
    attr.save_data_rank = FsSaveDataRank_Primary;

    Result rc = fsOpenReadOnlySaveDataFileSystem(out, space, &attr);
    io_debugf("switch-saves: fsOpenReadOnlySaveDataFileSystem(tid=%016llx space=%d) -> %08X",
              (unsigned long long)info->application_id, (int)space, rc);
    if (R_SUCCEEDED(rc))
        return true;

    io_debugf("switch-saves: read-only mount unavailable (rc=%08X); skipping this official save (never mounted read-write)", rc);
    return false;
}

/* Mirror every official-title Account/Primary save data on this console into
 * SD_MIRROR_DIR and import each of them. Returns true when at least one file
 * was copied; *had_error is set when a candidate could not be mounted/copied. */
static bool save_mirror_from_console(save_tally *tally, bool *had_error)
{
    static const FsSaveDataSpaceId reader_spaces[] = {
        FsSaveDataSpaceId_All,
        FsSaveDataSpaceId_User,
        FsSaveDataSpaceId_SdUser,
    };
    bool mirrored = false;
    bool all_reader_ok = false;
    bool any_reader_opened = false;
    unsigned total_candidates = 0;
    unsigned mounted = 0;

    for (size_t s = 0; s < sizeof(reader_spaces) / sizeof(reader_spaces[0]); s++) {
        if (reader_spaces[s] != FsSaveDataSpaceId_All && all_reader_ok)
            break; /* All already enumerated every save-data space */

        FsSaveDataInfoReader reader;
        Result rc = fsOpenSaveDataInfoReader(&reader, reader_spaces[s]);
        io_debugf("switch-saves: fsOpenSaveDataInfoReader(%d) -> %08X", (int)reader_spaces[s], rc);
        if (R_FAILED(rc))
            continue;
        any_reader_opened = true;
        if (reader_spaces[s] == FsSaveDataSpaceId_All)
            all_reader_ok = true;

        unsigned seen = 0;
        unsigned candidates = 0;
        FsSaveDataInfo infos[16];
        for (;;) {
            s64 count = 0;
            rc = fsSaveDataInfoReaderRead(&reader, infos, 16, &count);
            if (R_FAILED(rc)) {
                /* Some FS implementations (e.g. NeXium) report end-of-list as
                 * result 1 with count 0 instead of result 0; a console with no
                 * Stardew save must not be reported as a failed save import. */
                if (rc == 1 && count == 0) {
                    io_debugf("switch-saves: reader %d returned result 1 with count 0 (emulator end-of-list); stopping enumeration",
                              (int)reader_spaces[s]);
                    break;
                }
                io_debugf("switch-saves: fsSaveDataInfoReaderRead -> %08X", rc);
                if (had_error != NULL)
                    *had_error = true;
                break;
            }
            if (count <= 0)
                break;
            for (s64 i = 0; i < count; i++) {
                const FsSaveDataInfo *info = &infos[i];
                seen++;
                if (!save_title_is_official(info->application_id))
                    continue;
                candidates++;
                FsSaveDataSpaceId space = (FsSaveDataSpaceId)info->save_data_space_id;
                io_debugf("switch-saves: candidate app=%016llx space=%u type=%u rank=%u index=%u save_data_id=%016llx uid=%016llx%016llx size=%llu",
                          (unsigned long long)info->application_id,
                          (unsigned)info->save_data_space_id, (unsigned)info->save_data_type,
                          (unsigned)info->save_data_rank, (unsigned)info->save_data_index,
                          (unsigned long long)info->save_data_id,
                          (unsigned long long)info->uid.uid[0], (unsigned long long)info->uid.uid[1],
                          (unsigned long long)info->size);
                if (info->save_data_type != FsSaveDataType_Account)
                    continue;
                if (info->save_data_rank != FsSaveDataRank_Primary)
                    continue;
                if (space != FsSaveDataSpaceId_User && space != FsSaveDataSpaceId_SdUser)
                    continue;

                FsFileSystem sdfs;
                if (!save_mount_info(info, space, &sdfs)) {
                    if (had_error != NULL)
                        *had_error = true;
                    continue;
                }
                int dev = fsdevMountDevice(SRC_DEVICE, sdfs);
                io_debugf("switch-saves: fsdevMountDevice(%s) -> %d", SRC_DEVICE, dev);
                if (dev < 0) {
                    fsFsClose(&sdfs); /* caller still owns the handle when mount failed */
                    if (had_error != NULL)
                        *had_error = true;
                    continue;
                }
                mounted++;

                bool prep_ok = staging_remove_tree(SD_MIRROR_DIR);
                if (!save_ensure_dir(SD_STAGING_ROOT) || !save_ensure_dir(SD_MIRROR_DIR))
                    prep_ok = false;
                if (!prep_ok && had_error != NULL)
                    *had_error = true;
                save_copy_stats stats = { 0, 0, 0 };
                if (prep_ok)
                    save_copy_tree(SRC_DEVICE ":/", SD_MIRROR_DIR, &stats, 0);
                int unmount_rc = fsdevUnmountDevice(SRC_DEVICE);
                if (unmount_rc != 0) {
                    io_debugf("switch-saves: fsdevUnmountDevice(%s) -> %d", SRC_DEVICE, unmount_rc);
                    if (had_error != NULL)
                        *had_error = true;
                }
                io_debugf("switch-saves: mirrored official save data: %u files, %llu bytes, %u failed",
                          stats.files, stats.bytes, stats.failed);
                if (stats.files > 0) {
                    mirrored = true;
                    save_scan_dir(SD_MIRROR_DIR, 0, tally, NULL);
                }
                /* A mounted candidate that produced zero files or lost any
                 * file/directory/mkdir during the mirror is a real error: do not
                 * let it look like "no official save on this console". */
                if (stats.files == 0 || stats.failed > 0) {
                    io_debugf("switch-saves: console save mirror incomplete or empty (%u files, %u failed)",
                              stats.files, stats.failed);
                    if (had_error != NULL)
                        *had_error = true;
                }
            }
        }
        total_candidates += candidates;
        fsSaveDataInfoReaderClose(&reader);
        io_debugf("switch-saves: reader %d: %u entries, %u official-title candidate(s)",
                  (int)reader_spaces[s], seen, candidates);
    }
    if (!any_reader_opened) {
        io_debugf("switch-saves: no save-data info reader could be opened");
        if (had_error != NULL)
            *had_error = true;
    }
    if (total_candidates > 0 && mounted == 0 && had_error != NULL)
        *had_error = true;
    return mirrored;
}

switch_saves_status switch_saves_import(void)
{
    switch_saves_status status;
    memset(&status, 0, sizeof(status));
    io_debugf("switch-saves: start");

    /* Parent first: SD_STAGING_ROOT is sdmc:/switch/StardewMAPI-nx (normally
     * already created by launcher_ensure_sdmc_log_dirs()); the config tree
     * hangs off it. */
    save_ensure_dir(SD_STAGING_ROOT);
    save_ensure_dir(SD_HOME_DIR);
    save_ensure_dir(SD_CONFIG_DIR);
    save_ensure_dir(SD_APP_DIR);
    save_ensure_dir(SD_SAVES_DIR);

    save_tally tally = { 0, 0, 0 };
    bool mirror_error = false;
    status.mirrored = save_mirror_from_console(&tally, &mirror_error);

    /* Failures, kept-only saves or unrecognized/extra content in the
     * user-supplied saves-import/ folder keep that folder so the user can
     * inspect/fix the files; failures from the console mirror do not (the
     * mirror is regenerated on every boot anyway). */
    unsigned import_failed = 0;
    bool import_unimported = false;
    if (save_is_dir(SD_IMPORT_DIR)) {
        save_tally import_tally = { 0, 0, 0 };
        save_scan_dir(SD_IMPORT_DIR, 0, &import_tally, &import_unimported);
        tally.imported += import_tally.imported;
        tally.kept += import_tally.kept;
        tally.failed += import_tally.failed;
        import_failed = import_tally.failed;
    }
    /* Any failure during the console-mirror import (or its copy) must reach
     * status.console_error: mirror_error covers FS/read errors, and failed
     * save-folder promotions in the mirror are counted in tally.failed above
     * import_failed. */
    bool console_failed = mirror_error || (tally.failed > import_failed);

    io_debugf("switch-saves: done (console mirror=%s, imported=%u, kept=%u, failed=%u)",
              status.mirrored ? "yes" : "no", tally.imported, tally.kept, tally.failed);

    /* Remove the one-shot staging folders: official-save-data/ always,
     * saves-import/ only when everything in it was consumed (imported),
     * legacy tmp/ always. */
    bool keep_import = import_failed > 0 || import_unimported;
    staging_cleanup_result cleanup = staging_cleanup(SD_MIRROR_DIR, SD_IMPORT_DIR,
                                                     SD_ROOT_DIR "/tmp", keep_import);
    const char *import_status = staging_status_name(cleanup.import);
    if (cleanup.import == STAGING_KEPT) {
        import_status = import_failed > 0
            ? "kept (import failures; fix or remove the files and reboot)"
            : "kept (kept or extra files not imported; fix or remove them and reboot)";
    }
    io_debugf("switch-saves: cleanup: official-save-data=%s, saves-import=%s, tmp=%s",
              staging_status_name(cleanup.mirror), import_status, staging_status_name(cleanup.tmp));

    status.console_error = console_failed;
    status.unimported = import_unimported;
    status.imported = tally.imported;
    status.kept = tally.kept;
    status.failed = tally.failed;
    status.import_failed = import_failed;
    return status;
}
