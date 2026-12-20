/* Switch audio scheduling wraps for the MonoGame smoke launcher.
 *
 * Minimal original implementation of the SDL audio workaround described in
 * docs/research/monogame-vulkan.md and docs/research/switch-assets-input.md
 * (SDL_OpenAudioDevice period bump + SDL_SetThreadPriority core/priority
 * placement). Same technique as prior art johnuzoka/terrabuilder-nx
 * native/shared/nx_audio.c (no license file there - nothing copied).
 *
 * Linked with:
 *   -Wl,--wrap=SDL_OpenAudioDevice -Wl,--wrap=SDL_SetThreadPriority
 *
 * Why:
 *   - FAudio asks SDL for a 10 ms period (480 frames at 48 kHz). The devkitPro
 *     Switch audio driver double-buffers one period, leaving ~5 ms per mix, so
 *     audio underruns. Open the device with NX_AUDIO_SAMPLES frames instead
 *     (default 1024 = ~21 ms at 48 kHz).
 *   - SDL's mixer thread (TIME_CRITICAL) and FAudio's FACT thread (HIGH) are
 *     created with the libnx default core/priority (the game thread's: core 0,
 *     0x2C). Horizon does not time-slice equal-priority threads on one core, so
 *     the mixer only runs when the game thread blocks and audio underruns. Move
 *     those threads to core NX_AUDIO_CORE (default 2) at priority 0x2A / 0x2B.
 *
 * Both settings can be overridden with the environment variables
 * NX_AUDIO_SAMPLES (256..8192) and NX_AUDIO_CORE (0..2).
 */
#include <SDL.h>
#include <switch.h>
#include <stdlib.h>
#include <string.h>

#include "io_util.h"

#define NX_AUDIO_PRIORITY_MIXER 0x2A
#define NX_AUDIO_PRIORITY_API 0x2B

extern SDL_AudioDeviceID __real_SDL_OpenAudioDevice(const char *device, int iscapture,
    const SDL_AudioSpec *desired, SDL_AudioSpec *obtained, int allowed_changes);
extern int __real_SDL_SetThreadPriority(SDL_ThreadPriority priority);

static int nx_audio_env_int(const char *name, int fallback, int low, int high)
{
    const char *text = getenv(name);
    char *end = NULL;
    long value;

    if (text == NULL || *text == '\0')
        return fallback;
    value = strtol(text, &end, 0);
    if (end == text || *end != '\0' || value < low || value > high)
        return fallback;
    return (int)value;
}

SDL_AudioDeviceID __wrap_SDL_OpenAudioDevice(const char *device, int iscapture,
    const SDL_AudioSpec *desired, SDL_AudioSpec *obtained, int allowed_changes)
{
    SDL_AudioSpec spec;
    SDL_AudioDeviceID id;

    if (iscapture || desired == NULL || allowed_changes != 0)
        return __real_SDL_OpenAudioDevice(device, iscapture, desired, obtained, allowed_changes);

    spec = *desired;
    spec.samples = (Uint16)nx_audio_env_int("NX_AUDIO_SAMPLES", 1024, 256, 8192);
    id = __real_SDL_OpenAudioDevice(device, 0, &spec, obtained, 0);
    io_debugf("mg-audio: SDL_OpenAudioDevice %d Hz, %d ch, %u frames (requested %u) -> device %u",
        (int)spec.freq, (int)spec.channels, (unsigned)spec.samples, (unsigned)desired->samples, (unsigned)id);
    return id;
}

int __wrap_SDL_SetThreadPriority(SDL_ThreadPriority priority)
{
    Handle self;
    Result core_rc;
    Result priority_rc;
    int core;
    int level;

    if (priority != SDL_THREAD_PRIORITY_TIME_CRITICAL && priority != SDL_THREAD_PRIORITY_HIGH)
        return __real_SDL_SetThreadPriority(priority);

    core = nx_audio_env_int("NX_AUDIO_CORE", 2, 0, 2);
    level = priority == SDL_THREAD_PRIORITY_TIME_CRITICAL ? NX_AUDIO_PRIORITY_MIXER : NX_AUDIO_PRIORITY_API;
    self = threadGetCurHandle();
    core_rc = svcSetThreadCoreMask(self, (s32)core, 1u << (u32)core);
    priority_rc = svcSetThreadPriority(self, (u32)level);
    io_debugf("mg-audio: thread %s -> core %d priority 0x%X (rc=0x%x/0x%x)",
        priority == SDL_THREAD_PRIORITY_TIME_CRITICAL ? "mixer" : "api", core, level,
        (unsigned)core_rc, (unsigned)priority_rc);
    return R_SUCCEEDED(core_rc) && R_SUCCEEDED(priority_rc) ? 0 : -1;
}
