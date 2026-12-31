/*
 * Host self-check for src/native/shared/io_util.c: io_debugf long-message
 * handling (round-2 L4-F18) and io_init_libicu invariant/CLDR semantics
 * (round-2 L4-F23). No framework; exits non-zero on failure.
 *
 * Manual example:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -Wno-unused-parameter \
 *      -I src/native -I tests/native/stub_include tests/native/io_util_test.c \
 *      src/native/shared/io_util.c -o io_util_test
 *   ./io_util_test
 */
#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/types.h>
#include <unistd.h>

#include "switch.h"
#include "sys/iosupport.h"
#include "shared/io_util.h"
#include "unicode/utypes.h"

/* ---- fake libnx / ICU symbols needed by io_util.c ---- */
devoptab_t *devoptab_list[3];

static char g_svc_buf[4096];
static size_t g_svc_len;

void svcOutputDebugString(const char *str, size_t size)
{
    g_svc_len = size < sizeof(g_svc_buf) ? size : sizeof(g_svc_buf) - 1;
    memcpy(g_svc_buf, str, g_svc_len);
    g_svc_buf[g_svc_len] = '\0';
}

void svcSleepThread(u64 ns) { (void)ns; }
void mutexInit(Mutex *m) { (void)m; }
void mutexLock(Mutex *m) { (void)m; }
void mutexUnlock(Mutex *m) { (void)m; }
Result threadCreate(Thread *t, void (*entry)(void *), void *arg, void *stack, size_t stack_size, int prio, int cpuid)
{
    (void)t; (void)entry; (void)arg; (void)stack; (void)stack_size; (void)prio; (void)cpuid;
    return 0x123; /* fail: keeps logging synchronous in the test */
}
Result threadStart(Thread *t) { (void)t; return 0; }
void threadWaitForExit(Thread *t) { (void)t; }
void threadClose(Thread *t) { (void)t; }

static UErrorCode g_udata_status;
static UErrorCode g_cldr_status;
static int g_ucnv_calls;
static UVersionInfo g_cldr_value = { 77, 1, 0, 0 };

const char *u_errorName(UErrorCode code) { return code == U_ZERO_ERROR ? "U_ZERO_ERROR" : "STUB_ERROR"; }
void udata_setCommonData(const void *data, UErrorCode *status)
{
    (void)data;
    *status = g_udata_status;
}
const char *ucnv_getDefaultName(void) { g_ucnv_calls++; return "UTF-8"; }
void ulocdata_getCLDRVersion(UVersionInfo version, UErrorCode *status)
{
    memcpy(version, g_cldr_value, sizeof(g_cldr_value));
    *status = g_cldr_status;
}
void u_cleanup(void) {}

/* ---- test helpers ---- */
static int failures;
#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

static void test_io_debugf_long(void)
{
    char big[2100];
    memset(big, 'A', sizeof(big) - 1);
    memcpy(big + sizeof(big) - 4, "END", 3);
    big[sizeof(big) - 1] = '\0'; /* 2099 chars: "END" at end */

    g_svc_len = 0;
    io_debugf("x:%s", big);
    CHECK(g_svc_len == 2 + strlen(big));
    CHECK(strlen(g_svc_buf) == g_svc_len);
    CHECK(strncmp(g_svc_buf, "x:AAA", 5) == 0);
    CHECK(strcmp(g_svc_buf + g_svc_len - 3, "END") == 0);

    /* Short messages still work unchanged. */
    g_svc_len = 0;
    io_debugf("short %d", 42);
    CHECK(g_svc_len == strlen("short 42"));
    CHECK(strcmp(g_svc_buf, "short 42") == 0);
}

static void test_io_init_libicu(void)
{
    const char *path = "io_util_test_icudata.bin";
    const char *envname = "DOTNET_SYSTEM_GLOBALIZATION_INVARIANT";

    /* Invariant spellings: no ICU file required, no load attempted. */
    g_ucnv_calls = 0;
    setenv(envname, "1", 1);
    CHECK(io_init_libicu("missing-icudata.dat", false) == 1);
    CHECK(g_ucnv_calls == 0);
    setenv(envname, "true", 1);
    CHECK(io_init_libicu("missing-icudata.dat", false) == 1);
    setenv(envname, " YES ", 1);
    CHECK(io_init_libicu("missing-icudata.dat", false) == 1);
    CHECK(g_ucnv_calls == 0);

    /* Non-invariant values: ICU file is required (presence check is not enough). */
    setenv(envname, "0", 1);
    CHECK(io_init_libicu("missing-icudata.dat", false) == 0);
    setenv(envname, "false", 1);
    CHECK(io_init_libicu("missing-icudata.dat", false) == 0);
    setenv(envname, "off", 1);
    CHECK(io_init_libicu("missing-icudata.dat", false) == 0);
    unsetenv(envname);
    CHECK(io_init_libicu("missing-icudata.dat", false) == 0);

    /* Real file + ICU stubs: CLDR success and failure. */
    FILE *f = fopen(path, "wb");
    CHECK(f != NULL);
    if (f != NULL)
    {
        fwrite("icudata", 1, 7, f);
        fclose(f);
    }

    g_ucnv_calls = 0;
    g_udata_status = U_ZERO_ERROR;
    g_cldr_status = U_ZERO_ERROR;
    CHECK(io_init_libicu(path, false) == 1);
    CHECK(g_ucnv_calls == 1);
    io_dispose_libicu();

    g_udata_status = U_ZERO_ERROR;
    g_cldr_status = 5; /* CLDR failure must fail even with non-invariant env */
    setenv(envname, "0", 1);
    CHECK(io_init_libicu(path, false) == 0);
    io_dispose_libicu();

    g_udata_status = 3; /* udata_setCommonData failure fails */
    g_cldr_status = U_ZERO_ERROR;
    unsetenv(envname);
    CHECK(io_init_libicu(path, false) == 0);
    io_dispose_libicu();

    (void)remove(path);
}

int main(void)
{
    /* Silence io_debugf's printf output during the test; restore stdout for the result. */
    int saved_stdout = dup(fileno(stdout));
    FILE *devnull = freopen("/dev/null", "w", stdout);
    (void)devnull;

    test_io_debugf_long();
    test_io_init_libicu();

    fflush(stdout);
    if (saved_stdout >= 0)
    {
        (void)dup2(saved_stdout, fileno(stdout));
        close(saved_stdout);
    }
    if (failures != 0)
    {
        (void)fprintf(stderr, "io_util_test: %d failure(s)\n", failures);
        return 1;
    }
    printf("io_util_test: all checks passed\n");
    return 0;
}
