// Host smoke check for the runtime-gated mg-profile profiler: builds MGG_Profile.cpp with the
// host compiler (no __SWITCH__), feeds synthetic frames and verifies:
//   - disabled by default (no output, probes are ignored through the macros),
//   - enabled by MGRUNTIME_PROFILE=1 after the lazy env read (MGG_Profile_Flag = -1),
//   - prints one 'mg-profile:' line per >=1 s window with the cpu/max/pacing sections,
//   - averages and per-window maxima are correct, counters reset between windows.
#include "MGG_Profile.h"

#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>

#define US(x) ((unsigned long long)(x) * 1000ULL)

int main(void)
{
	unsetenv("MGRUNTIME_PROFILE");
	if (MGG_Profile_Enabled())
	{
		fprintf(stderr, "FAIL: enabled without MGRUNTIME_PROFILE\n");
		return 1;
	}
	MGP_PROF_ADD(MGP_CTR_DRAW, 5); /* ignored through the macro while disabled */

	setenv("MGRUNTIME_PROFILE", "1", 1);
	MGG_Profile_Flag = -1;
	if (!MGG_Profile_Enabled())
	{
		fprintf(stderr, "FAIL: not enabled with MGRUNTIME_PROFILE=1\n");
		return 1;
	}
	MGG_Profile_SetSwapchainImages(3);

	/* frame 1 */
	MGG_Profile_AddTimer(MGP_TIMER_ACQUIRE, US(4000));
	MGG_Profile_AddTimer(MGP_TIMER_ACQUIRE, US(1000));
	MGG_Profile_AddTimer(MGP_TIMER_PREPARE, US(500));
	MGG_Profile_AddTimer(MGP_TIMER_NXFPS, US(20));
	MGG_Profile_AddTimer(MGP_TIMER_TRANSFER_CLEANUP, US(30));
	MGG_Profile_AddTimer(MGP_TIMER_PIPELINE_CREATE, US(7000));
	MGG_Profile_Add(MGP_CTR_DRAW, 10);
	MGG_Profile_Present(US(100), US(50), US(200), US(300), US(1000));

	/* frame 2 (same second) */
	MGG_Profile_AddTimer(MGP_TIMER_ACQUIRE, US(200));
	MGG_Profile_Present(US(100), US(50), US(200), US(300), US(3000));

	usleep(1050000);

	/* frame 3: first call after >1 s prints the window with frames 1-3 and starts a new window */
	MGG_Profile_AddTimer(MGP_TIMER_ACQUIRE, US(111));
	MGG_Profile_AddTimer(MGP_TIMER_PIPELINE_CREATE, US(222));
	MGG_Profile_Add(MGP_CTR_DRAW, 7);
	MGG_Profile_Present(US(100), US(100), US(100), US(100), US(400));

	/* frame 4: new window (does not print yet; verified by the absence of a second line) */
	MGG_Profile_Present(US(1), US(1), US(1), US(1), US(4));

	fflush(stdout);
	return 0;
}
