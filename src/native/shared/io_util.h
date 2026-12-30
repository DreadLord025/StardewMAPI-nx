#pragma once

#include <stdio.h>
#include <stdbool.h>
#include <stdint.h>

bool io_load_file(const char* path, uint8_t** out_data, size_t* out_size);

int io_init_libicu(const char* icudata_path, bool log);

void io_dispose_libicu();

bool io_has_stdio_redirection();

int io_stdio_to_svc();

int io_stdio_to_udp(const char* host, int port);

// Redirects stdout/stderr to a log file. Output is batched in a RAM buffer and flushed by a
// low-priority background thread every ~100 ms (or synchronously when the buffer is full).
int io_stdio_to_file(const char* filename);

// Stops the background log writer, flushes the buffered log data and closes the log file.
void io_stdio_finish();

// Bytes dropped by the buffered log writer after SD write failures (diagnostic only).
unsigned long io_log_dropped_bytes(void);

// Synchronously flushes all buffered launcher log bytes to the log file. Call before
// svcExitProcess()/application_force_exit() paths that bypass atexit().
void io_log_flush(void);

// While enabled, writes bypass the RAM batch buffer and go straight to the unbuffered
// log file (early startup / crash-prone sections where the background writer thread
// may be starved and an abort() would drop the last buffered lines).
void io_log_set_synchronous(bool synchronous);

void io_debugf(const char *fmt, ...);

char* io_strdup(const char* str);