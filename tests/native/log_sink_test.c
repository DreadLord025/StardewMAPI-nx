/*
 * Host self-check for src/native/shared/log_sink.h (StardewMAPI-nx launcher
 * log batching buffer). No framework; exits non-zero on failure.
 *
 * Run from the repo root:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I src/native/shared \
 *      tests/native/log_sink_test.c -o log_sink_test
 *   ./log_sink_test
 */
#include "log_sink.h"

#include <stdio.h>
#include <string.h>

static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

typedef struct fake_file
{
    char data[4096];
    size_t len;
    unsigned long writes;
    bool fail;
    int fail_next; /* fail only the next N write calls, then succeed */
} fake_file;

static bool fake_write(void *ctx, const char *data, size_t len)
{
    fake_file *f = (fake_file *)ctx;
    f->writes++;
    if (f->fail_next > 0)
    {
        f->fail_next--;
        return false;
    }
    if (f->fail)
        return false;
    if (f->len + len > sizeof(f->data))
        return false;
    memcpy(f->data + f->len, data, len);
    f->len += len;
    return true;
}

static void reset(fake_file *f)
{
    f->len = 0;
    f->writes = 0;
    f->fail = false;
    f->fail_next = 0;
}

static void check_contents(const fake_file *f, const char *want, size_t want_len, int line)
{
    if (f->len != want_len || memcmp(f->data, want, want_len) != 0)
    {
        (void)fprintf(stderr, "FAIL line %d: got %zu bytes \"%.*s\" want %zu bytes \"%.*s\"\n",
                      line, f->len, (int)f->len, f->data, want_len, (int)want_len, want);
        failures++;
    }
}

int main(void)
{
    char buf[16];
    log_sink s;
    fake_file f;

    /* 1. Below capacity: nothing is written until flush(); flush writes it in one call. */
    reset(&f);
    log_sink_init(&s, buf, sizeof(buf), fake_write, &f);
    CHECK(log_sink_put(&s, "abc", 3));
    CHECK(log_sink_put(&s, "def\n", 4));
    CHECK(log_sink_pending(&s) == 7);
    CHECK(f.writes == 0 && f.len == 0);
    CHECK(log_sink_flush(&s));
    CHECK(f.writes == 1);
    check_contents(&f, "abcdef\n", 7, __LINE__);
    CHECK(log_sink_pending(&s) == 0);
    /* Flushing an empty buffer is a no-op. */
    CHECK(log_sink_flush(&s));
    CHECK(f.writes == 1);
    CHECK(s.flushes == 1 && s.dropped == 0);

    /* 2. Exact capacity fills without flushing; the next put flushes first (order preserved). */
    reset(&f);
    log_sink_init(&s, buf, sizeof(buf), fake_write, &f);
    CHECK(log_sink_put(&s, "0123456789abcdef", 16));
    CHECK(f.writes == 0 && log_sink_pending(&s) == 16);
    CHECK(log_sink_put(&s, "XYZ", 3));
    CHECK(f.writes == 1);
    check_contents(&f, "0123456789abcdef", 16, __LINE__);
    CHECK(log_sink_pending(&s) == 3);
    CHECK(log_sink_put(&s, "!", 1));
    CHECK(log_sink_flush(&s));
    check_contents(&f, "0123456789abcdefXYZ!", 20, __LINE__);
    CHECK(f.writes == 2);

    /* 3. A partial overflow flushes the pending bytes first, then buffers the rest. */
    reset(&f);
    log_sink_init(&s, buf, sizeof(buf), fake_write, &f);
    CHECK(log_sink_put(&s, "1234567890", 10));
    CHECK(log_sink_put(&s, "abcdefgh", 8)); /* 10 + 8 > 16 -> flush 10, buffer 8 */
    CHECK(f.writes == 1);
    check_contents(&f, "1234567890", 10, __LINE__);
    CHECK(log_sink_pending(&s) == 8);
    CHECK(log_sink_flush(&s));
    check_contents(&f, "1234567890abcdefgh", 18, __LINE__);

    /* 4. Data larger than the whole buffer: pending flushed, then written directly in one call. */
    reset(&f);
    log_sink_init(&s, buf, sizeof(buf), fake_write, &f);
    CHECK(log_sink_put(&s, "head", 4));
    char big[40];
    memset(big, 'B', sizeof(big));
    CHECK(log_sink_put(&s, big, sizeof(big)));
    CHECK(f.writes == 2);
    CHECK(f.len == 44 && memcmp(f.data, "head", 4) == 0 && f.data[43] == 'B');
    CHECK(log_sink_pending(&s) == 0);
    /* Direct write into an empty buffer writes in one call. */
    reset(&f);
    log_sink_init(&s, buf, sizeof(buf), fake_write, &f);
    CHECK(log_sink_put(&s, big, sizeof(big)));
    CHECK(f.writes == 1 && f.len == 40);
    CHECK(s.flushes == 1);

    /* 5. Failed write drops the buffered bytes and reports false; logging recovers after. */
    reset(&f);
    log_sink_init(&s, buf, sizeof(buf), fake_write, &f);
    CHECK(log_sink_put(&s, "lost", 4));
    f.fail = true;
    CHECK(!log_sink_flush(&s));
    CHECK(log_sink_pending(&s) == 0);
    CHECK(s.dropped == 4);
    f.fail = false;
    CHECK(log_sink_put(&s, "kept", 4));
    CHECK(log_sink_flush(&s));
    check_contents(&f, "kept", 4, __LINE__);
    CHECK(s.dropped == 4);

    /* 6. Empty put/flush are harmless. */
    reset(&f);
    log_sink_init(&s, buf, sizeof(buf), fake_write, &f);
    CHECK(log_sink_put(&s, "", 0));
    CHECK(log_sink_flush(&s));
    CHECK(f.writes == 0 && s.flushes == 0 && s.dropped == 0);

    /* 7. Failed flush on overflow drops the pending bytes, reports false, and the oversized
          write still lands directly in order. */
    reset(&f);
    log_sink_init(&s, buf, sizeof(buf), fake_write, &f);
    CHECK(log_sink_put(&s, "stale", 5));
    f.fail_next = 1; /* the overflow-triggered flush of "stale" fails */
    CHECK(!log_sink_put(&s, big, sizeof(big)));
    CHECK(f.writes == 2);
    CHECK(f.len == 40 && memcmp(f.data, big, 40) == 0);
    CHECK(s.flushes == 2 && s.dropped == 5);
    CHECK(log_sink_pending(&s) == 0);

    if (failures == 0)
        (void)printf("log_sink_test: PASS\n");
    return failures == 0 ? 0 : 1;
}
