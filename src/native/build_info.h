#pragma once

/*
 * StardewMAPI-nx launcher: startup build-info log.
 *
 * Logs the launcher and component versions to the per-run launcher log
 * (io_debugf) right after application_initialize(), so every launcher log
 * starts with the exact component versions the build was made from:
 *   stardewmapi-nx: build info: launcher StardewMAPI-nx <version>
 *   stardewmapi-nx: build info: mono-nx SDK <release> (<config>, commit <sdk commit>)
 *   stardewmapi-nx: build info: Mono runtime <mono_get_runtime_build_info()> (dotnet_runtime commit <commit>)
 *   stardewmapi-nx: build info: .NET runtime <CoreLib version> (System.Private.CoreLib.dll, dotnet_runtime commit <commit>)
 *   stardewmapi-nx: build info: MonoGame compat <assembly version> (sha256 <hash>)
 *   stardewmapi-nx: build info: SDL2 <version>
 *   stardewmapi-nx: build info: FAudio <version>
 *   stardewmapi-nx: build info: turbo-switch-vulkan <version> (<variant>, Mesa <mesa>), Vulkan headers <version>
 *   stardewmapi-nx: build info: libnx <version>
 * ICU/CLDR (io_init_libicu()) and the SMAPI version (SMAPI itself) are logged
 * elsewhere.
 *
 * Compile-time values come from STARDEWMAPI_BUILD_* defines passed by the
 * Makefile / scripts/stage_link.sh; absent or empty values are logged as
 * "unknown" (fixture builds that call the Makefile directly keep working).
 * Never fatal; host-testable via tests/native/build_info_test.c.
 */
void build_info_log(void);
