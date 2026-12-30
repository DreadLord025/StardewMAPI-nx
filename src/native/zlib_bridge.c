/*
 * StardewMAPI-nx: native zlib bridge for the SJ01 save container.
 *
 * SaveJsonCodec compresses/decompresses the typed-JSON save payload through
 * the portlibs zlib (already linked into the launcher for the official Switch
 * save importer) instead of the managed Ionic.Zlib stream. The managed
 * Ionic.Zlib path stays as the desktop/fallback implementation.
 *
 * Managed callers P/Invoke stmapi_zlib_compress / stmapi_zlib_decompress /
 * stmapi_zlib_free via [DllImport("mgruntime")] (same pattern as webp_bridge.c).
 * Returned buffers are malloc'ed with newlib and must be released with
 * stmapi_zlib_free; on any error 0 is returned and *out_buf stays NULL.
 */
#include <stdbool.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <zlib.h>

#define STMAPI_ZLIB_MAX_INPUT ((size_t)0x7FFFFFFFu)
/* StardewMAPI-nx: keep a single decompressed save well below the newlib heap
 * budget (the managed side copies the result into a byte[] of the same size).
 * 128 MiB covers real modded saves while bounding zlib-bomb allocations. */
#define STMAPI_ZLIB_MAX_OUTPUT ((size_t)128u * 1024u * 1024u)
#define STMAPI_ZLIB_INITIAL_OUTPUT ((size_t)256u * 1024u)
#define STMAPI_ZLIB_CHUNK ((size_t)1u << 30)

int stmapi_zlib_compress(const uint8_t *src, size_t src_len, uint8_t **out_buf, size_t *out_len)
{
    if (out_buf == NULL || out_len == NULL)
        return 0;
    *out_buf = NULL;
    *out_len = 0;
    if (src == NULL || src_len == 0 || src_len > STMAPI_ZLIB_MAX_INPUT)
        return 0;

    uLongf bound = compressBound((uLong)src_len);
    uint8_t *dst = (uint8_t *)malloc((size_t)bound);
    if (dst == NULL)
        return 0;
    if (compress2((Bytef *)dst, &bound, (const Bytef *)src, (uLong)src_len, Z_BEST_COMPRESSION) != Z_OK)
    {
        free(dst);
        return 0;
    }
    *out_buf = dst;
    *out_len = (size_t)bound;
    return 1;
}

int stmapi_zlib_decompress(const uint8_t *src, size_t src_len, uint8_t **out_buf, size_t *out_len)
{
    if (out_buf == NULL || out_len == NULL)
        return 0;
    *out_buf = NULL;
    *out_len = 0;
    if (src == NULL || src_len == 0 || src_len > STMAPI_ZLIB_MAX_INPUT)
        return 0;

    z_stream stream;
    memset(&stream, 0, sizeof(stream));
    if (inflateInit(&stream) != Z_OK)
        return 0;

    /* Start small regardless of the compressed input size: never reserve a
     * huge buffer up front from an untrusted payload length. */
    size_t capacity = STMAPI_ZLIB_INITIAL_OUTPUT;
    uint8_t *dst = (uint8_t *)malloc(capacity);
    if (dst == NULL)
    {
        inflateEnd(&stream);
        return 0;
    }

    stream.next_in = (Bytef *)src;
    stream.avail_in = (uInt)src_len;
    size_t total = 0;
    int status = Z_OK;
    for (;;)
    {
        if (total == capacity)
        {
            if (capacity >= STMAPI_ZLIB_MAX_OUTPUT)
            {
                status = Z_MEM_ERROR;
                break;
            }
            size_t next = capacity <= STMAPI_ZLIB_MAX_OUTPUT / 2u ? capacity * 2u : STMAPI_ZLIB_MAX_OUTPUT;
            uint8_t *grown = (uint8_t *)realloc(dst, next);
            if (grown == NULL)
            {
                status = Z_MEM_ERROR;
                break;
            }
            dst = grown;
            capacity = next;
        }

        size_t room = capacity - total;
        if (room > STMAPI_ZLIB_CHUNK)
            room = STMAPI_ZLIB_CHUNK;
        stream.next_out = dst + total;
        stream.avail_out = (uInt)room;

        status = inflate(&stream, Z_NO_FLUSH);
        total += room - (size_t)stream.avail_out;
        if (status == Z_STREAM_END)
            break;
        if (status == Z_OK)
            continue;
        if (status == Z_BUF_ERROR && stream.avail_out == 0)
            continue;
        break;
    }

    bool ok = status == Z_STREAM_END;
    inflateEnd(&stream);
    if (!ok)
    {
        free(dst);
        return 0;
    }
    *out_buf = dst;
    *out_len = total;
    return 1;
}

void stmapi_zlib_free(void *buffer)
{
    free(buffer);
}
