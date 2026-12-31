#include <switch.h>
#include <io_util.h>

// Store the values here for debugging since we can't print during heap init
static intptr_t mono_heap_start, mono_heap_end, libnx_heap_start, libnx_heap_end;

void heap_debug()
{
    io_debugf("libnx heap: %p-%p (%zu MB)", 
        (void*)libnx_heap_start, (void*)libnx_heap_end, (size_t)(libnx_heap_end - libnx_heap_start) / 1024 / 1024);
    io_debugf("mono heap: %p-%p (%zu MB)", 
        (void*)mono_heap_start, (void*)mono_heap_end, (size_t)(mono_heap_end - mono_heap_start) / 1024 / 1024);
}

// Custom symbol exported by mono
void mono_nx_fakemmap_init(intptr_t memory_start, intptr_t memory_end);

// Heap init code for libnx, except we steal half the memory from newlib for the custom mono fake mmap allocator.
void __libnx_initheap(void)
{
    void*  addr;
    size_t size = 0;
    size_t mem_available = 0, mem_used = 0;
    extern size_t __nx_heap_size;

    if (envHasHeapOverride()) {
        addr = envGetHeapOverrideAddr();
        size = envGetHeapOverrideSize();
    }
    else {
        if (__nx_heap_size==0) {
            svcGetInfo(&mem_available, InfoType_TotalMemorySize, CUR_PROCESS_HANDLE, 0);
            svcGetInfo(&mem_used, InfoType_UsedMemorySize, CUR_PROCESS_HANDLE, 0);
            if (mem_available > mem_used+0x200000)
                size = (mem_available - mem_used - 0x200000) & ~0x1FFFFF;
            if (size==0)
                size = 0x2000000*16;
        }
        else {
            size = __nx_heap_size;
        }

        Result rc = svcSetHeapSize(&addr, size);

        if (R_FAILED(rc))
            diagAbortWithResult(MAKERESULT(Module_Libnx, LibnxError_HeapAllocFailed));
    }

	// Give libnx half the heap and mono the other half, Align the mono side to 4MB because we know that's the biggest granularity it needs.
    // TODO: Consider a better split for this. In practice it's compilcated because mono might allocate internal data structures via malloc, any mesa/opengl allocations are also handled by libnx.
	// Split sizes are aligned below (libnx side to 4MB). NVK's Horizon backend
	// allocates all GPU/device memory (VMA blocks, swapchain images) with
	// memalign() from the newlib heap, and MonoGame's XACT wave-bank import
	// keeps ~466 MiB of native FAudio copies there too, while the mono heap
	// holds only managed state: always give libnx 2/3.
	// Verified in NeXium: 50/50 OOMs at the first swapchain recreation,
	// 2/3 reaches the Stardew title-screen render loop.
	// StardewMAPI-nx: hardware memory-monitor runs (2026-12-25) with the 137-mod
	// pack measured newlib ~960 MB used at the end of LoadContent and managed
	// SGen ~931 MB at that point with the 2/3 split (2092 MB libnx / 1044 MB
	// mono); the managed heap then hit its 1044 MB arena limit and the game
	// exited during the title load. Ogg Vorbis cue PCM (~550 MB of newlib use
	// in that run) is now decoded lazily on first playback, freeing ~550 MB of
	// newlib at startup. Split 58/42: ~1819 MB newlib (base ~960 MB + NVK/GPU
	// growth + lazy cue PCM as cues play) and ~1317 MB mono (< 1568 MB that ran
	// the full title/new game in the previous 50/50 build, > 1044 MB + headroom).
	// Split 50/50 (1568 MB / 1568 MB) with lazy Ogg Vorbis: the 58/42 run
	// (1820/1316) reached the title screen (newlib 1224 MB) but new-game creation
	// exhausted the 1316 MB Mono fake heap ("Fake heap Failed to allocate 6356992
	// bytes, not enough contiguous free pages"). With 50/50, new-game creation
	// exhausted BOTH heaps: newlib 1553 of 1568 MB and Mono fake heap failed to
	// allocate 24924160 bytes at the first farm load (Content Patcher loading maps
	// for every location). The fix for that class of failure is lazy/streamed audio
	// (XACT Wave Bank.xwb is ~460 MB of native FAudio copies; lazy Ogg PCM buffers
	// are evicted when idle) plus a split that favours Mono: 42/58 gives newlib
	// ~1317 MB (was 1224 MB at new-game start before the farm-location maps grew
	// it) and Mono ~1819 MB (+251 MB over the 50/50 limit).
	// bp33 (42/58 + lazy XACT WaveBank): title ready at newlib 745 MB, new-game
	// start newlib 760 MB / managed 1247 MB; farm location creation grew newlib to
	// 1277 MB and then vmaCreateImage(2496x2496) failed with VK_ERROR_OUT_OF_DEVICE_MEMORY
	// against the 1320 MB newlib cap while the 1816 MB Mono heap had not failed.
	// Split 47/53 for the full-memory (~3.1 GiB) heap: ~1474 MB newlib
	// (+154 MB for farm textures) / ~1662 MB Mono.
	// Constrained heaps (<= 2 GiB: applet mode, hbmenu heap override,
	// emulator) keep the fork's rule of giving newlib/libnx 2/3: Mesa/NVK,
	// SDL and FAudio device memory allocate from the newlib heap and even
	// 50/50 OOMs at OpenGL/swapchain creation on those smaller heaps.
	size_t newlib_size = (size <= 0x80000000ull) ? (size * 2) / 3 : (size * 47) / 100;
	intptr_t split = (((intptr_t)addr + (intptr_t)newlib_size) + (0x400000 - 1)) & ~(0x400000 - 1);
	intptr_t end = (intptr_t)addr + (intptr_t)size;
	const intptr_t min_mono_size = 0x400000; /* 4 MiB */

	// Small heap overrides (or unlucky alignment) can push the aligned split past
	// the end of the heap (or leave less than min_mono_size for Mono): align the
	// split down to a 4 MiB boundary that still leaves at least min_mono_size for
	// Mono, and if the heap is too small for that give all memory to newlib with
	// an empty Mono range (mono_nx_fakemmap_init is not called in that case).
	if (split > end || end - split < min_mono_size)
	{
		intptr_t max_split = end - min_mono_size;
		intptr_t aligned = max_split & ~(0x400000 - 1);
		if (aligned > (intptr_t)addr)
			split = aligned;
		else
			split = end; /* too small for Mono: all memory to newlib, empty Mono range */
	}
	if (split < (intptr_t)addr)
		split = (intptr_t)addr;
	if (split > end)
		split = end;

	mono_heap_start = split;
	mono_heap_end   = end;

    libnx_heap_start = (intptr_t)addr;
    libnx_heap_end = mono_heap_start;

    // Newlib
    extern char* fake_heap_start;
    extern char* fake_heap_end;

    fake_heap_start = (char*)libnx_heap_start;
    fake_heap_end   = (char*)libnx_heap_end;

    // Note that even tho we set the pointers newlib's heap is still not ready cause libnx hasn't called the thread init function yet. We can't use malloc yet.
	// An empty Mono range (split == end on a tiny heap) must not be passed to
	// mono_nx_fakemmap_init: it asserts memory_end > memory_start.
	if (mono_heap_end > mono_heap_start)
		mono_nx_fakemmap_init(mono_heap_start, mono_heap_end);
}