/* Minimal host zlib stub for switch_saves host tests.
 * Supports ONLY zlib streams made of stored (uncompressed) deflate blocks
 * (BTYPE=0), which is enough to exercise the bounded inflater loops and
 * validation paths without linking a real zlib on the host. */
#pragma once

#include <stddef.h>

typedef unsigned int uInt;

typedef struct z_stream_s {
    const unsigned char *next_in;
    uInt avail_in;
    unsigned char *next_out;
    uInt avail_out;
    unsigned long total_in;
    unsigned long total_out;
    const char *msg;
    void *state;
} z_stream;

#define Z_OK 0
#define Z_STREAM_END 1
#define Z_BUF_ERROR (-5)
#define Z_DATA_ERROR (-3)
#define Z_NO_FLUSH 0

int inflateInit(z_stream *zs);
int inflate(z_stream *zs, int flush);
int inflateEnd(z_stream *zs);
