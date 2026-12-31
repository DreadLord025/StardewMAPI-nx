/*
 * Host self-check for src/native/shared/heap.c (libnx heap split between
 * newlib and the Mono fake mmap range). No framework; exits non-zero on failure.
 *
 * Manual example:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror \
 *      -I tests/native/stub_include tests/native/heap_test.c \
 *      src/native/shared/heap.c -o heap_test
 *   ./heap_test
 */
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>

#include "switch.h"

/* ---- stub libnx / io_util symbols used by heap.c ---- */
size_t __nx_heap_size;

static int g_override;
static void *g_override_addr;
static size_t g_override_size;
static int g_mono_init_calls;
static intptr_t g_mono_start;
static intptr_t g_mono_end;

bool envHasHeapOverride(void) { return g_override != 0; }
void *envGetHeapOverrideAddr(void) { return g_override_addr; }
size_t envGetHeapOverrideSize(void) { return g_override_size; }

Result svcGetInfo(u64 *out, u32 id, Handle handle, u64 id0)
{
    (void)handle;
    (void)id0;
    if (out != NULL)
        *out = (id == InfoType_TotalMemorySize) ? 0x100000000ULL : 0ULL;
    return 0;
}

Result svcSetHeapSize(void **out, size_t size)
{
    *out = (void *)0x200000000ULL;
    (void)size;
    return 0;
}

void diagAbortWithResult(Result rc)
{
    (void)fprintf(stderr, "unexpected diagAbortWithResult(0x%X)\n", (unsigned)rc);
    abort();
}

void io_debugf(const char *fmt, ...)
{
    (void)fmt;
}

void mono_nx_fakemmap_init(intptr_t memory_start, intptr_t memory_end)
{
    g_mono_init_calls++;
    g_mono_start = memory_start;
    g_mono_end = memory_end;
    if (!(memory_end > memory_start)) {
        (void)fprintf(stderr, "heap_test: mono_nx_fakemmap_init called with empty/inverted range\n");
        abort();
    }
}

/* newlib globals set by heap.c. */
char *fake_heap_start;
char *fake_heap_end;

void __libnx_initheap(void);

static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

static void run_heap(void *addr, size_t size)
{
    g_override = 1;
    g_override_addr = addr;
    g_override_size = size;
    g_mono_init_calls = 0;
    g_mono_start = 0;
    g_mono_end = 0;
    __libnx_initheap();
}

int main(void)
{
    const uintptr_t base = 0x100000000ULL;
    const size_t four_mb = 0x400000;

    /* Constrained 1.5 GiB heap: fork rule gives newlib 2/3, Mono 1/3. */
    run_heap((void *)base, 0x60000000ULL);
    CHECK(g_mono_init_calls == 1);
    CHECK((uintptr_t)fake_heap_start == base);
    CHECK((uintptr_t)fake_heap_end - (uintptr_t)fake_heap_start == 0x40000000ULL);
    CHECK(g_mono_start == (intptr_t)(base + 0x40000000ULL));
    CHECK(g_mono_end == (intptr_t)(base + 0x60000000ULL));
    CHECK(g_mono_end - g_mono_start == 0x20000000ULL);

    /* Exactly 2 GiB is still constrained: newlib ~2/3 (aligned up to 4 MiB). */
    run_heap((void *)base, 0x80000000ULL);
    CHECK(g_mono_init_calls == 1);
    {
        uintptr_t newlib = (uintptr_t)fake_heap_end - (uintptr_t)fake_heap_start;
        CHECK(newlib >= (0x80000000ULL * 2ULL) / 3ULL);
        CHECK(newlib < (0x80000000ULL * 2ULL) / 3ULL + four_mb);
        CHECK(g_mono_start == (intptr_t)fake_heap_end);
    }

    /* Large heap (> 2 GiB) keeps the tuned 47/53 split. */
    run_heap((void *)base, 0xC0000000ULL);
    CHECK(g_mono_init_calls == 1);
    {
        size_t want = (size_t)(((0xC0000000ULL * 47ULL) / 100ULL + four_mb - 1) & ~(four_mb - 1));
        CHECK((size_t)((uintptr_t)fake_heap_end - (uintptr_t)fake_heap_start) == want);
        CHECK(g_mono_start == (intptr_t)fake_heap_end);
        CHECK(g_mono_end == (intptr_t)(base + 0xC0000000ULL));
    }

    /* Tiny 2 MiB heap: all memory to newlib, empty Mono range, no assert. */
    run_heap((void *)base, 0x200000ULL);
    CHECK(g_mono_init_calls == 0);
    CHECK((uintptr_t)fake_heap_start == base);
    CHECK((uintptr_t)fake_heap_end == base + 0x200000ULL);

    /* Exactly 4 MiB: too small to leave 4 MiB for Mono -> all newlib. */
    run_heap((void *)base, four_mb);
    CHECK(g_mono_init_calls == 0);
    CHECK((uintptr_t)fake_heap_end == base + four_mb);

    /* 8 MiB: aligned fallback gives each side 4 MiB. */
    run_heap((void *)base, 2 * four_mb);
    CHECK(g_mono_init_calls == 1);
    CHECK((uintptr_t)fake_heap_start == base);
    CHECK((uintptr_t)fake_heap_end == base + four_mb);
    CHECK(g_mono_start == (intptr_t)(base + four_mb));
    CHECK(g_mono_end == (intptr_t)(base + 2 * four_mb));

    /* 6 MiB (2/3 split leaves only 2 MiB for Mono): aligned fallback must not
     * invert or call init with an empty range; all memory to newlib. */
    run_heap((void *)base, 0x600000ULL);
    CHECK(g_mono_init_calls == 0);
    CHECK((uintptr_t)fake_heap_start == base);
    CHECK((uintptr_t)fake_heap_end == base + 0x600000ULL);

    /* Non-4MiB-aligned base with a 9 MiB heap still produces a valid aligned
     * split leaving >= 4 MiB for Mono. */
    run_heap((void *)(base + 0x1000ULL), 0x900000ULL);
    CHECK(g_mono_init_calls == 1);
    CHECK(((uintptr_t)g_mono_start & (four_mb - 1)) == 0);
    CHECK(g_mono_start >= (intptr_t)(base + 0x1000ULL));
    CHECK(g_mono_end - g_mono_start >= (intptr_t)four_mb);
    CHECK(g_mono_end == (intptr_t)(base + 0x1000ULL + 0x900000ULL));

    if (failures != 0)
    {
        (void)fprintf(stderr, "heap_test: %d failure(s)\n", failures);
        return 1;
    }
    printf("heap_test: all checks passed\n");
    return 0;
}
