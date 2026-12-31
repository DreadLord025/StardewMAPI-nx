/* Host implementation of the minimal stored-block zlib inflater stub. */
#include "zlib.h"

#include <stdlib.h>
#include <string.h>

int inflateInit(z_stream *zs)
{
    if (zs == NULL)
        return Z_DATA_ERROR;
    memset(zs, 0, sizeof(*zs));
    return Z_OK;
}

int inflateEnd(z_stream *zs)
{
    if (zs != NULL)
        zs->state = NULL;
    return Z_OK;
}

/* Each inflate() call parses fresh from next_in; tests keep the whole stream
 * in one input chunk and output buffers large enough for the payload. */
int inflate(z_stream *zs, int flush)
{
    (void)flush;
    if (zs == NULL)
        return Z_DATA_ERROR;
    const unsigned char *in = zs->next_in;
    size_t avail = zs->avail_in;
    size_t pos = 0;
    if (avail < 2)
        return Z_BUF_ERROR;
    unsigned cmf = in[0], flg = in[1];
    if ((cmf & 0x0F) != 8 || (cmf >> 4) > 7 || (flg & 0x20) != 0 || (((cmf << 8) | flg) % 31) != 0)
        return Z_DATA_ERROR;
    pos = 2;
    size_t out_pos = 0;
    for (;;) {
        if (pos >= avail) {
            /* Truncated before the final stored block. */
            zs->avail_in = 0;
            zs->next_in = in + avail;
            return Z_OK;
        }
        unsigned char hdr = in[pos++];
        unsigned bfinal = hdr & 1u;
        unsigned btype = (hdr >> 1) & 3u;
        if (btype != 0)
            return Z_DATA_ERROR;
        if (pos + 4 > avail)
            return Z_DATA_ERROR;
        unsigned len = (unsigned)in[pos] | ((unsigned)in[pos + 1] << 8);
        unsigned nlen = (unsigned)in[pos + 2] | ((unsigned)in[pos + 3] << 8);
        pos += 4;
        if ((len ^ 0xFFFFu) != nlen)
            return Z_DATA_ERROR;
        if (pos + len > avail)
            return Z_DATA_ERROR;
        if (out_pos + len > zs->avail_out)
            return Z_BUF_ERROR;
        if (zs->next_out != NULL)
            memcpy(zs->next_out + out_pos, in + pos, len);
        out_pos += len;
        pos += len;
        if (bfinal) {
            /* Skip/ignore the 4-byte adler32 trailer if present. */
            zs->avail_in = (uInt)(avail - pos);
            zs->next_in = in + pos;
            zs->avail_out -= (uInt)out_pos;
            zs->total_out += out_pos;
            return Z_STREAM_END;
        }
    }
}
