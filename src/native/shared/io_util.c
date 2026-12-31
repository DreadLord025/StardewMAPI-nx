#include "io_util.h"
#include "log_sink.h"

#include <stdlib.h>
#include <stdarg.h>
#include <string.h>
#include <ctype.h>
#include <switch.h>

#include <unistd.h>
#include <arpa/inet.h>
#include <sys/socket.h>

#include <sys/iosupport.h>

#include <unicode/utypes.h>
#include <unicode/udata.h>
#include <unicode/ucnv.h>
#include <unicode/ulocdata.h>
#include <unicode/uclean.h>

bool io_load_file(const char *path, uint8_t **out_data, size_t *out_size)
{
    if (path == NULL || out_data == NULL || out_size == NULL)
        return false;

    FILE *file = fopen(path, "rb");
    if (!file)
        return false;

    if (fseek(file, 0, SEEK_END) != 0)
    {
        fclose(file);
        return false;
    }
    long pos = ftell(file);
    if (pos <= 0)
    {
        fclose(file);
        return false;
    }
    if (fseek(file, 0, SEEK_SET) != 0)
    {
        fclose(file);
        return false;
    }

    size_t size = (size_t)pos;
    uint8_t *data = malloc(size);
    if (!data)
    {
        fclose(file);
        return false;
    }

    size_t got = fread(data, 1, size, file);
    bool ok = got == size && !ferror(file);
    if (fclose(file) != 0)
        ok = false;
    if (!ok)
    {
        free(data);
        return false;
    }

    *out_data = data;
    *out_size = size;
    return true;
}

static uint8_t *icudt771_dat = NULL;
static size_t icudt771_dat_size = 0;

/* Parse a boolean environment variable with the same spelling as the config
 * bools (true/1/yes/on); unset, empty, 0/false/no/off and anything else are
 * false. */
static bool io_env_bool(const char *name)
{
    const char *value = getenv(name);
    if (value == NULL)
        return false;
    while (*value != '\0' && isspace((unsigned char)*value))
        value++;
    size_t len = strlen(value);
    while (len > 0 && isspace((unsigned char)value[len - 1]))
        len--;
    if (len >= 2 && (value[0] == '"' || value[0] == '\'') && value[len - 1] == value[0])
    {
        value++;
        len -= 2;
        while (len > 0 && isspace((unsigned char)value[len - 1]))
            len--;
    }
    char tmp[8];
    if (len == 0 || len >= sizeof(tmp))
        return false;
    for (size_t i = 0; i < len; i++)
        tmp[i] = (char)tolower((unsigned char)value[i]);
    tmp[len] = '\0';
    return strcmp(tmp, "true") == 0 || strcmp(tmp, "1") == 0
        || strcmp(tmp, "yes") == 0 || strcmp(tmp, "on") == 0;
}

int io_init_libicu(const char* icudata_path, bool log)
{
    /* DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1/true/yes/on switches .NET to
     * invariant globalization; "0"/"false"/unset is NOT invariant (ICU is
     * required). In invariant mode ICU data is not loaded at all, so invariant
     * builds can ship without icudt77l.dat. */
    if (io_env_bool("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"))
    {
        if (log) io_debugf("ICU disabled: DOTNET_SYSTEM_GLOBALIZATION_INVARIANT is enabled\n");
        return 1;
    }

    if (!io_load_file(icudata_path, &icudt771_dat, &icudt771_dat_size))
    {
        if (log) io_debugf("Failed to load ICU data file from %s\n", icudata_path);
        return 0;
    }

    UErrorCode status = U_ZERO_ERROR;

    // Initialize ICU with the embedded data
    udata_setCommonData(icudt771_dat, &status);
    if (U_FAILURE(status))
    {
        if (log) io_debugf("Failed to initialize ICU data: %s\n", u_errorName(status));
        free(icudt771_dat);
        icudt771_dat = NULL;
        icudt771_dat_size = 0;
        return 0;
    }

    // Verify ICU is working
    const char *version = ucnv_getDefaultName();
    if (log) io_debugf("ICU initialized successfully. Default converter: %s\n", version);

    // This check in particular is very convenient to verify that everything is loaded when using trimmed data files
    // Previously without it this function would pass but then .NET would fail due to missing data
    UVersionInfo cldrVersion = { 0, 0, 0, 0 };
    status = U_ZERO_ERROR;
    ulocdata_getCLDRVersion(cldrVersion, &status);
    if (U_FAILURE(status))
    {
        if (log)
            io_debugf("Failed to get CLDR version: %s\n", u_errorName(status));
        return 0;
    }

    if (log) io_debugf("CLDR version: %d.%d.%d.%d\n",
           cldrVersion[0], cldrVersion[1], cldrVersion[2], cldrVersion[3]);

    return 1;
}

void io_dispose_libicu()
{
    u_cleanup();

    // Free the ICU data
    if (icudt771_dat)
    {
        free(icudt771_dat);
        icudt771_dat = NULL;
        icudt771_dat_size = 0;
    }
}

typedef ssize_t (*newlib_io_write_callback)(struct _reent *r, void *fd, const char *ptr, size_t len);

static bool isCustomRedirect = false;
static bool isSvcRedirect = false;

bool io_has_stdio_redirection()
{
    return isCustomRedirect;
}

static ssize_t svc_log_write(struct _reent *r, void *fd, const char *ptr, size_t len)
{
    svcOutputDebugString(ptr, len);
    return len;
}

static int logUdpSocket = -1;
static struct sockaddr_in logUdpAddress;

static ssize_t udp_log_write(struct _reent *r, void *fd, const char *ptr, size_t len)
{
    if (logUdpSocket < 0) // THe socket has been closed, we're probably exiting
        return len;

    if (len == 0)
        return 0;

    // Send no more than 256 bytes at once
    for (size_t i = 0; i < len; i += 256)
    {
        size_t chunkSize = len - i > 256 ? 256 : len - i;
        sendto(logUdpSocket, ptr + i, chunkSize, 0, (struct sockaddr *)&logUdpAddress, sizeof(logUdpAddress));
    }

    return len;
}

static FILE* file_log_handle;

// StardewMAPI-nx: batched, background-flushed launcher log (docs/research/launcher-log-buffering.md).
// Every printf/Console.WriteLine used to be one write syscall to SD (~1 ms each) from the game
// thread: ~4,400 save-timing lines per load cost 6-8 s in addlocations/characters and the 2
// fps-profile lines/s caused a ~70 ms frame every second. Log output now lands in a RAM buffer
// (memcpy under log_buf_mutex) and a low-priority libnx writer thread flushes it every 100 ms.
// Two 32 KiB buffers (64 KiB total): the writer swaps the filled buffer for the empty one under
// log_buf_mutex and writes the detached one under log_io_mutex only, so producers never wait for
// an SD write unless the buffer overflows (> 32 KiB produced within one tick or while the writer
// is starved); then the producer flushes synchronously (backpressure, order kept). Crash
// trade-off: a hard exit that skips io_stdio_finish() loses at most the two buffers (64 KiB) /
// one flush interval, instead of the old unbuffered guarantee of losing nothing.
#define LOG_BUF_CAPACITY (32u * 1024u) // per half; two halves = 64 KiB static BSS
#define LOG_FLUSH_INTERVAL_NS (100ll * 1000ll * 1000ll) // 100 ms
#define LOG_WRITER_STACK_SIZE (16u * 1024u)
// Horizon priorities: higher number = lower priority. The main thread runs at 0x2C (seen in
// hardware logs); the writer sits below it and only gets CPU when nothing else needs it.
#define LOG_WRITER_PRIORITY 0x2F

// Lock order: log_buf_mutex before log_io_mutex. The writer never holds log_io_mutex while
// locking log_buf_mutex (it drops the I/O lock before clearing log_spare_busy), so the order
// cannot deadlock. log_io_mutex serialises every write to file_log_handle.
static char log_buf_mem[2][LOG_BUF_CAPACITY];
static log_sink log_active; // producers append here (log_buf_mutex)
static log_sink log_spare;  // detached for flushing (log_buf_mutex, then log_io_mutex)
static Mutex log_buf_mutex;
static Mutex log_io_mutex;
static bool log_mutex_ready = false;
static Thread log_writer;
static bool log_writer_started = false;
static bool log_writer_stop = false;
static bool log_force_sync = false;
static bool log_spare_busy = false; // log_spare is being written (log_buf_mutex)

static bool file_log_sink_write(void *ctx, const char *data, size_t len)
{
    (void)ctx;
    if (!file_log_handle)
        return false;
    return fwrite(data, 1, len, file_log_handle) == len;
}

/* Called with log_buf_mutex and log_io_mutex held: report lost log bytes once on the debug
 * channel (svc) instead of silently truncating the SD log. */
static void log_report_dropped_locked(void)
{
    static unsigned long reported = 0;
    unsigned long dropped = log_active.dropped + log_spare.dropped;
    if (dropped == reported)
        return;
    reported = dropped;
    char msg[128];
    int n = snprintf(msg, sizeof(msg),
        "stardewmapi-nx: WARNING: %lu bytes of launcher log could not be written to the SD card\n", dropped);
    if (n > 0)
        svcOutputDebugString(msg, (size_t)n < sizeof(msg) ? (size_t)n : sizeof(msg) - 1);
}

unsigned long io_log_dropped_bytes(void)
{
    return log_active.dropped + log_spare.dropped;
}

static void log_swap_buffers(void)
{
    log_sink tmp = log_active;
    log_active = log_spare;
    log_spare = tmp;
}

static void log_writer_main(void *arg)
{
    (void)arg;
    for (;;)
    {
        svcSleepThread(LOG_FLUSH_INTERVAL_NS);

        bool detached = false;
        mutexLock(&log_buf_mutex);
        if (log_active.len > 0 && !log_spare_busy)
        {
            // Hand the filled buffer to the writer; producers keep appending to the other
            // buffer without waiting for the SD write below.
            log_swap_buffers();
            log_spare_busy = true;
            detached = true;
        }
        bool stop = log_writer_stop;
        mutexUnlock(&log_buf_mutex);

        if (detached)
        {
            mutexLock(&log_io_mutex);
            (void)log_sink_flush(&log_spare);
            log_report_dropped_locked();
            mutexUnlock(&log_io_mutex);

            mutexLock(&log_buf_mutex);
            log_spare_busy = false;
            mutexUnlock(&log_buf_mutex);
        }

        if (stop)
            return;
    }
}

// Flushes both buffers. Called from atexit; may race with the writer, so log_spare is left to
// the writer while log_spare_busy. io_stdio_finish() joins the writer first and has its own
// flush+close under both locks.
static void log_flush_all(void)
{
    if (!log_mutex_ready)
        return;

    mutexLock(&log_buf_mutex);
    mutexLock(&log_io_mutex);
    if (file_log_handle)
    {
        // Older data (log_spare, detached by the writer) must always be written before the
        // newer log_active bytes, even if the writer has not taken the I/O lock yet.
        if (log_spare_busy)
        {
            (void)log_sink_flush(&log_spare);
            log_spare_busy = false;
        }
        (void)log_sink_flush(&log_active);
        log_report_dropped_locked();
    }
    mutexUnlock(&log_io_mutex);
    mutexUnlock(&log_buf_mutex);
}

void io_log_flush(void)
{
    log_flush_all();
}

void io_log_set_synchronous(bool synchronous)
{
    log_force_sync = synchronous;
}

static ssize_t file_log_write(struct _reent *r, void *fd, const char *ptr, size_t len)
{
    if (len == 0)
        return 0;

    mutexLock(&log_buf_mutex);
    if (!file_log_handle)
    {
        mutexUnlock(&log_buf_mutex);
        return -1;
    }

    if (!log_writer_started || log_force_sync)
    {
        // threadCreate failed or synchronous early-startup mode: write-through.
        bool ok = fwrite(ptr, 1, len, file_log_handle) == len;
        mutexUnlock(&log_buf_mutex);
        return ok ? (ssize_t)len : -1;
    }

    if (len <= log_active.cap - log_active.len)
    {
        // Common path: memcpy only; never waits for the writer's SD write.
        bool ok = log_sink_put(&log_active, ptr, len);
        mutexUnlock(&log_buf_mutex);
        return ok ? (ssize_t)len : -1;
    }

    // Buffer overflow (producer outpaced the 100 ms writer): flush synchronously for
    // backpressure and to keep line order, then append. Rare: requires > 32 KiB per tick.
    // If the writer detached log_spare but has not flushed it yet, flush that older buffer
    // here first (under log_io_mutex) so old lines can never appear after newer ones.
    mutexLock(&log_io_mutex);
    bool ok = true;
    if (log_spare_busy)
    {
        if (!log_sink_flush(&log_spare))
            ok = false;
        log_spare_busy = false;
    }
    log_swap_buffers();
    log_spare_busy = true;
    if (!log_sink_flush(&log_spare))
        ok = false;
    log_spare_busy = false;
    if (!log_sink_put(&log_active, ptr, len))
        ok = false;
    log_report_dropped_locked();
    mutexUnlock(&log_io_mutex);
    mutexUnlock(&log_buf_mutex);
    return ok ? (ssize_t)len : -1;
}

static int redirect_newlib_io(newlib_io_write_callback callback)
{
    if (isCustomRedirect)
        return -1;

    isCustomRedirect = true;

    static devoptab_t dbgSvc = {
        .name = "ioredirect",
    };

    dbgSvc.write_r = callback;

    devoptab_list[STD_ERR] = &dbgSvc;
    devoptab_list[STD_OUT] = &dbgSvc;

    setvbuf(stderr, NULL, _IOLBF, 0);
    setvbuf(stdout, NULL, _IOLBF, 0);

    return 0;
}

int io_stdio_to_svc()
{
    if (redirect_newlib_io(svc_log_write) < 0)
        return -1;

    isSvcRedirect = true;

    printf("Enabled print to svc redirection\n");

    return 0;
}

void io_stdio_finish()
{
    if (logUdpSocket >= 0)
    {
        close(logUdpSocket);
        logUdpSocket = -1;
    }

    if (log_writer_started)
    {
        // The writer wakes at the next LOG_FLUSH_INTERVAL_NS tick (<= 100 ms), flushes any
        // buffer it detached and exits.
        mutexLock(&log_buf_mutex);
        log_writer_stop = true;
        mutexUnlock(&log_buf_mutex);
        threadWaitForExit(&log_writer);
        threadClose(&log_writer);
        log_writer_started = false;
    }

    if (file_log_handle)
    {
        // Flush and close under both locks so a late printf on another thread either lands
        // before the flush or sees file_log_handle == NULL.
        mutexLock(&log_buf_mutex);
        mutexLock(&log_io_mutex);
        if (file_log_handle)
        {
            if (log_spare_busy)
            {
                (void)log_sink_flush(&log_spare);
                log_spare_busy = false;
            }
            (void)log_sink_flush(&log_active);
            log_report_dropped_locked();
            fflush(file_log_handle);
            fclose(file_log_handle);
            file_log_handle = NULL;
        }
        mutexUnlock(&log_io_mutex);
        mutexUnlock(&log_buf_mutex);
    }
}

int io_stdio_to_udp(const char *host, int port)
{
    if (logUdpSocket >= 0)
        return -1;

    logUdpSocket = socket(AF_INET, SOCK_DGRAM, 0);
    if (logUdpSocket < 0)
        return -1;

    memset(&logUdpAddress, 0, sizeof(logUdpAddress));
    logUdpAddress.sin_family = AF_INET;
    logUdpAddress.sin_port = htons(port);
    logUdpAddress.sin_addr.s_addr = inet_addr(host);

    if (redirect_newlib_io(udp_log_write) < 0)
    {
        close(logUdpSocket);
        logUdpSocket = -1;
        return -1;
    }

    return 0;
}

int io_stdio_to_file(const char* filename)
{
    // Called from application_initialize (main), after libnx has started the thread/scheduler
    // services, so threadCreate works here.
    file_log_handle = fopen(filename, "a");
    if (!file_log_handle)
        return -1;

    // StardewMAPI-nx: the FILE* itself stays unbuffered; batching is done by log_sink above
    // (one write syscall per flush instead of per line). The header is written synchronously
    // so the log file exists on disk before anything is buffered.
    (void)setvbuf(file_log_handle, NULL, _IONBF, 0);
    fprintf(file_log_handle, "--- starting log ---\n");

    if (!log_mutex_ready)
    {
        mutexInit(&log_buf_mutex);
        mutexInit(&log_io_mutex);
        log_mutex_ready = true;
    }
    log_sink_init(&log_active, log_buf_mem[0], sizeof(log_buf_mem[0]), file_log_sink_write, NULL);
    log_sink_init(&log_spare, log_buf_mem[1], sizeof(log_buf_mem[1]), file_log_sink_write, NULL);
    log_spare_busy = false;
    log_writer_stop = false;

    // Start the writer before redirecting stdio so no output can arrive while the buffers and
    // mutexes are half-initialised. stack_mem NULL: libnx allocates the stack + TLS/reent block.
    // libnx threadCreate() only creates the thread in a paused state: threadStart() is required
    // (without it the writer never runs, the buffer never flushes and io_stdio_finish() hangs
    // forever in threadWaitForExit()).
    bool started = R_SUCCEEDED(threadCreate(&log_writer, log_writer_main, NULL, NULL,
                                            LOG_WRITER_STACK_SIZE, LOG_WRITER_PRIORITY, -2));
    if (started)
    {
        if (R_SUCCEEDED(threadStart(&log_writer)))
        {
            log_writer_started = true;
        }
        else
        {
            (void)threadClose(&log_writer);
            started = false;
        }
    }

    if (redirect_newlib_io(file_log_write) < 0)
    {
        if (started)
        {
            mutexLock(&log_buf_mutex);
            log_writer_stop = true;
            mutexUnlock(&log_buf_mutex);
            threadWaitForExit(&log_writer);
            threadClose(&log_writer);
            log_writer_started = false;
        }
        fclose(file_log_handle);
        file_log_handle = NULL;
        return -1;
    }

    // If threadCreate failed the log stays synchronous (old behaviour, no data loss).
    if (started)
    {
        atexit(log_flush_all);
        io_debugf("stardewmapi-nx: log writer thread started (prio 0x2F)");
    }
    else
    {
        io_debugf("stardewmapi-nx: log writer thread failed, log writes are synchronous");
    }

    return 0;
}

/* Longest io_debugf line we allocate dynamically; longer messages fall back to
 * the truncated stack buffer instead of unbounded allocation. */
#define IO_DEBUGF_MAX_DYNAMIC (256u * 1024u)

void io_debugf(const char *fmt, ...)
{
    char buffer[512];
    char *heap_buffer = NULL;
    const char *text = buffer;
    size_t text_len = 0;

    va_list args;
    va_start(args, fmt);
    va_list args_copy;
    va_copy(args_copy, args);
    int needed = vsnprintf(buffer, sizeof(buffer), fmt, args);
    va_end(args);
    if (needed < 0)
    {
        va_end(args_copy);
        return;
    }
    if ((size_t)needed < sizeof(buffer))
    {
        text_len = (size_t)needed;
    }
    else
    {
        size_t cap = (size_t)needed + 1u;
        if (cap <= IO_DEBUGF_MAX_DYNAMIC && (heap_buffer = (char *)malloc(cap)) != NULL)
        {
            int written = vsnprintf(heap_buffer, cap, fmt, args_copy);
            if (written >= 0 && (size_t)written < cap)
            {
                text = heap_buffer;
                text_len = (size_t)written;
            }
            else
            {
                free(heap_buffer);
                heap_buffer = NULL;
                text_len = strlen(buffer);
            }
        }
        else
        {
            text_len = strlen(buffer);
        }
    }
    va_end(args_copy);

    if (!isSvcRedirect)
        svcOutputDebugString(text, text_len);

    printf("%s\n", text);
    free(heap_buffer);
}

char* io_strdup(const char* str)
{
    if (!str) return NULL;
    int len = strlen(str);

    char* res = malloc(len + 1);
    strcpy(res, str);

    return res;
}