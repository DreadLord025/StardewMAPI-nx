#pragma once

/*
 * log_sink: RAM batching buffer for the launcher log file (see io_util.c).
 *
 * Header-only on purpose: the launcher Makefile compiles a fixed SHARED_SOURCES
 * list, so the buffering logic lives here and is shared by io_util.c and the
 * host self-check tests/native/log_sink_test.c.
 *
 * Not thread-safe: io_util.c serialises every call with libnx Mutexes and calls
 * log_sink_flush from a low-priority background thread (double-buffered: the active
 * buffer is flushed under the I/O lock after being swapped with the spare one). All
 * data sits in the caller-provided buffer until log_sink_flush() hands it to write()
 * in one call (one SD write syscall per flush instead of one per printf line).
 */

#include <stdbool.h>
#include <stddef.h>
#include <string.h>

/* Must write all len bytes and return true, or return false on error. */
typedef bool (*log_sink_write_fn)(void *ctx, const char *data, size_t len);

typedef struct log_sink
{
    char *buf;
    size_t cap;
    size_t len;
    log_sink_write_fn write;
    void *ctx;
    unsigned long flushes; /* flush/direct-write calls made */
    unsigned long dropped; /* bytes lost after a failed write */
} log_sink;

static inline void log_sink_init(log_sink *s, char *buf, size_t cap, log_sink_write_fn write, void *ctx)
{
    s->buf = buf;
    s->cap = cap;
    s->len = 0;
    s->write = write;
    s->ctx = ctx;
    s->flushes = 0;
    s->dropped = 0;
}

static inline size_t log_sink_pending(const log_sink *s)
{
    return s->len;
}

/* Writes the buffered bytes in one call and empties the buffer. A failed write
   drops the bytes (the buffer is still emptied so logging keeps working if the
   SD card goes away). Returns false if the write failed. */
static inline bool log_sink_flush(log_sink *s)
{
    if (s->len == 0)
        return true;

    size_t len = s->len;
    s->len = 0;
    s->flushes++;
    if (!s->write(s->ctx, s->buf, len))
    {
        s->dropped += len;
        return false;
    }

    return true;
}

/* Appends data to the buffer. When the buffer would overflow, the pending data
   is flushed synchronously first (backpressure: the caller blocks for one SD
   write only when the producer outpaces the background writer). Data larger
   than the whole buffer bypasses it and is written directly. Returns false if
   any bytes from this call were dropped or failed to write. */
static inline bool log_sink_put(log_sink *s, const char *data, size_t len)
{
    if (len == 0)
        return true;

    bool ok = true;
    if (len > s->cap - s->len)
        ok = log_sink_flush(s);

    if (len > s->cap)
    {
        s->flushes++;
        if (!s->write(s->ctx, data, len))
        {
            s->dropped += len;
            return false;
        }
        return ok;
    }

    memcpy(s->buf + s->len, data, len);
    s->len += len;
    return ok;
}
