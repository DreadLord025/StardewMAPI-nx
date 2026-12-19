# Shared mono-nx launcher sources

These files are copied verbatim from [exelix11/mono-nx](https://github.com/exelix11/mono-nx)
(`native/shared/`, `master` @ `285b277de16711344126cd90c2a21cfbd0d5d714`), MIT licensed —
see `LICENSE` in this directory.

| File | Purpose |
|---|---|
| `core.c`, `core.h` | `application_initialize` (INI config, ICU data, stdio redirection), `application_configure_mono`, `application_terminate`, fatal error handling, console helpers |
| `heap.c` | `__libnx_initheap` override: splits the libnx heap 50/50 between newlib and mono's fake-mmap arena |
| `io_util.c`, `io_util.h` | stdio redirection to `svcOutputDebugString` / UDP / file, ICU data loading, `io_debugf` |
| `io_shims.c` | `pread` / `pwrite` shims for newlib |
| `dl_shim.h`, `dl_shim_base.h` | declarations used by `core.h` (empty when `DLSHIM_DISABLE=1`, which is how this AOT launcher is built) |
| `third_party/ini/ini.c`, `ini.h` | [benhoyt/inih](https://github.com/benhoyt/inih) INI parser (BSD-3-Clause, see file headers) |

Not copied: `dl_shim*.c` (disabled in the AOT launcher — P/Invokes are resolved
by `direct-pinvoke` at AOT time) and the SDL/imgui/OpenGL shims (not used by the
hello-world demo).
