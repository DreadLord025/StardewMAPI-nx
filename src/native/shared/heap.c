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
	// holds only managed state. On a full-memory Horizon heap (~3.1 GiB) keep
	// the 50/50 split (hardware: ~1574 MB libnx + ~1570 MB mono); on a
	// constrained heap (NeXium's 1.5 GiB OverrideHeap, applet-sized heaps)
	// give libnx 2/3 (1 GiB libnx / 512 MB mono) so device memory/audio fit.
	// Verified in NeXium: 50/50 OOMs at the first swapchain recreation,
	// 2/3 reaches the Stardew title-screen render loop.
	size_t newlib_size = (size <= 0x80000000ull) ? (size * 2) / 3 : size / 2;
	mono_heap_start = (((intptr_t)addr + newlib_size) + (0x400000 - 1)) & ~(0x400000 - 1);
	mono_heap_end   = (intptr_t)addr + size;

    libnx_heap_start = (intptr_t)addr;
    libnx_heap_end = mono_heap_start;

    // Newlib
    extern char* fake_heap_start;
    extern char* fake_heap_end;

    fake_heap_start = (char*)libnx_heap_start;
    fake_heap_end   = (char*)libnx_heap_end;

    // Note that even tho we set the pointers newlib's heap is still not ready cause libnx hasn't called the thread init function yet. We can't use malloc yet.
	mono_nx_fakemmap_init(mono_heap_start, mono_heap_end);
}