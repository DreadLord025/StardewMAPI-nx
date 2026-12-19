/*
 * StardewMAPI-nx - Phase 2 item 2: raw Vulkan (NVK + VK_NN_vi_surface) smoke test NRO.
 *
 * Linked against the prebuilt turbo-switch-vulkan v2.0 libvulkan.a (Mesa 26.2.3
 * NVK, loaderless, VK_NN_vi_surface WSI). No shaders and no pipeline are used:
 * the test only proves that instance + VI surface + physical device + device +
 * swapchain + render pass + command buffer submission + vkQueuePresentKHR work
 * on the target (and it exercises the same swapchain parameters MonoGame
 * DesktopVK's MGG_Vulkan.cpp requests: RGBA8 UNORM / BGRA8 UNORM, FIFO,
 * imageCount 3, COLOR_ATTACHMENT|TRANSFER_DST|TRANSFER_SRC usage).
 *
 * Flow:
 *   1. VkInstance with VK_KHR_surface + VK_NN_vi_surface (apiVersion 1.0).
 *   2. VkSurfaceKHR from vkCreateViSurfaceNN(nwindowGetDefault()).
 *   3. Physical device + graphics queue family that can present.
 *   4. Logical device with VK_KHR_swapchain + one queue.
 *   5. Swapchain sized to nwindowGetDimensions() (WSI pins 3 images, FIFO).
 *   6. Render pass with one CLEAR attachment + one command buffer per frame.
 *   7. Clear to a smoothly cycling solid colour, submit, present; 300 frames
 *      (~5 s at 60 Hz FIFO) then exit. PLUS exits early.
 *   8. Applet exit (__nx_applet_exit_mode = 1 + exit(0)) at the end: clean on
 *      hardware (a bare svcExitProcess() shows an application error there; see
 *      docs/research/hello-aot-nro.md section 4.3).
 *
 * Logs go to stdout (libnx console screen, or the nxlink socket when launched
 * with `nxlink -s`), to svcOutputDebugString (NeXium NEXIUM_DIAG=lite +
 * NEXIUM_LOG_LEVEL=debug) and to the SD-card trace file sdmc:/vk-smoke.log.
 *
 * The libnx console registers a framebuffer on the default NWindow, so it is
 * released with consoleExit() before the swapchain is created (the WSI calls
 * nwindowSetDimensions()/nwindowConfigureBuffer() on that same NWindow) and
 * restored afterwards to show the final PASS/FAIL summary.
 */

#include <switch.h>
#include <switch/runtime/nxlink.h>

#include <math.h>
#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define VK_USE_PLATFORM_VI_NN 1
#include <vulkan/vulkan.h>
#include <vulkan/vulkan_vi.h>

/*
 * Request the application profile (full memory) like the NVK triangle example
 * (danfromtico/vulkan-triangle-test-switch): NVK setup needs more memory than
 * the default applet profile provides. __nx_heap_size = 0 lets libnx size the
 * heap from svcGetInfo (or the loader's heap override).
 */
u32 __nx_applet_type = AppletType_Application;
size_t __nx_heap_size = 0;
/* libnx internal (defined in its runtime): 1 = send applet-exit IPC and then
 * svcExitProcess when the process exits (see exelix11/mono-nx core.c). */
extern u32 __nx_applet_exit_mode;

#define SMOKE_FRAMES 300u
#define SMOKE_REPORT_EVERY 60u
#define MAX_SWAPCHAIN_IMAGES 8u
#define MAX_EXTENSIONS 64u
#define MAX_QUEUE_FAMILIES 16u
#define MAX_SURFACE_FORMATS 32u
#define MAX_PRESENT_MODES 16u
#define LOG_BUF_SIZE 320
#define TRACE_PATH "sdmc:/vk-smoke.log"

typedef struct VkSmoke {
    VkInstance instance;
    VkSurfaceKHR surface;
    VkPhysicalDevice physical_device;
    uint32_t queue_family;
    VkDevice device;
    VkQueue queue;

    VkSwapchainKHR swapchain;
    VkFormat format;
    VkColorSpaceKHR color_space;
    VkExtent2D extent;
    VkPresentModeKHR present_mode;
    uint32_t image_count;
    VkImage images[MAX_SWAPCHAIN_IMAGES];
    VkImageView views[MAX_SWAPCHAIN_IMAGES];
    VkFramebuffer framebuffers[MAX_SWAPCHAIN_IMAGES];
    VkRenderPass render_pass;
    VkSemaphore render_semaphores[MAX_SWAPCHAIN_IMAGES];

    VkCommandPool command_pool;
    VkCommandBuffer command_buffer;
    VkSemaphore acquire_semaphore;
    VkFence frame_fence;

    uint32_t frames_presented;
    uint32_t submissions;
} VkSmoke;

static bool g_console_active = false;

/* ------------------------------------------------------------------------- */
/* Logging                                                                   */
/* ------------------------------------------------------------------------- */

static void smoke_write(const char *text)
{
    const size_t len = strlen(text);
    if (len == 0)
        return;

    /* NeXium (NEXIUM_DIAG=lite + debug log level) and debuggers. */
    svcOutputDebugString(text, len);

    /* libnx console screen (or the nxlink socket when stdout is redirected).
     * Only write while the console is alive: after consoleExit(NULL) the
     * stdout devoptab still points at the libnx console renderer, whose
     * framebuffer was released (ConsoleSwRenderer_drawChar writes through a
     * NULL framebuffer pointer -> Data Abort on real hardware, crash report
     * 0x4A8 for 010000000000100d in atmosphere/crash_reports/). NeXium
     * tolerated the write, so this only reproduced on Switch. */
    if (g_console_active) {
        fputs(text, stdout);
        fflush(stdout);
        consoleUpdate(NULL);
    }

    /* SD-card trace file so hardware runs without a PC still leave a log. */
    FILE *f = fopen(TRACE_PATH, "a");
    if (f) {
        fwrite(text, 1, len, f);
        fclose(f);
    }
}

static void smoke_log(const char *fmt, ...) __attribute__((format(printf, 1, 2)));

static void smoke_log(const char *fmt, ...)
{
    char buf[LOG_BUF_SIZE];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);
    smoke_write(buf);
}

/* ------------------------------------------------------------------------- */
/* Vulkan name helpers                                                       */
/* ------------------------------------------------------------------------- */

static const char *vk_result_name(VkResult r)
{
    switch (r) {
    case VK_SUCCESS: return "VK_SUCCESS";
    case VK_NOT_READY: return "VK_NOT_READY";
    case VK_TIMEOUT: return "VK_TIMEOUT";
    case VK_INCOMPLETE: return "VK_INCOMPLETE";
    case VK_SUBOPTIMAL_KHR: return "VK_SUBOPTIMAL_KHR";
    case VK_ERROR_OUT_OF_HOST_MEMORY: return "VK_ERROR_OUT_OF_HOST_MEMORY";
    case VK_ERROR_OUT_OF_DEVICE_MEMORY: return "VK_ERROR_OUT_OF_DEVICE_MEMORY";
    case VK_ERROR_INITIALIZATION_FAILED: return "VK_ERROR_INITIALIZATION_FAILED";
    case VK_ERROR_DEVICE_LOST: return "VK_ERROR_DEVICE_LOST";
    case VK_ERROR_SURFACE_LOST_KHR: return "VK_ERROR_SURFACE_LOST_KHR";
    case VK_ERROR_OUT_OF_DATE_KHR: return "VK_ERROR_OUT_OF_DATE_KHR";
    case VK_ERROR_NATIVE_WINDOW_IN_USE_KHR: return "VK_ERROR_NATIVE_WINDOW_IN_USE_KHR";
    case VK_ERROR_FORMAT_NOT_SUPPORTED: return "VK_ERROR_FORMAT_NOT_SUPPORTED";
    case VK_ERROR_LAYER_NOT_PRESENT: return "VK_ERROR_LAYER_NOT_PRESENT";
    case VK_ERROR_EXTENSION_NOT_PRESENT: return "VK_ERROR_EXTENSION_NOT_PRESENT";
    case VK_ERROR_INCOMPATIBLE_DRIVER: return "VK_ERROR_INCOMPATIBLE_DRIVER";
    default: return "VK_ERROR_<other>";
    }
}

static const char *vk_format_name(VkFormat f)
{
    switch (f) {
    case VK_FORMAT_R8G8B8A8_UNORM: return "VK_FORMAT_R8G8B8A8_UNORM";
    case VK_FORMAT_B8G8R8A8_UNORM: return "VK_FORMAT_B8G8R8A8_UNORM";
    case VK_FORMAT_R8G8B8A8_SRGB: return "VK_FORMAT_R8G8B8A8_SRGB";
    case VK_FORMAT_B8G8R8A8_SRGB: return "VK_FORMAT_B8G8R8A8_SRGB";
    case VK_FORMAT_R5G6B5_UNORM_PACK16: return "VK_FORMAT_R5G6B5_UNORM_PACK16";
    default: return "VK_FORMAT_<other>";
    }
}

static const char *vk_present_mode_name(VkPresentModeKHR m)
{
    switch (m) {
    case VK_PRESENT_MODE_IMMEDIATE_KHR: return "IMMEDIATE";
    case VK_PRESENT_MODE_MAILBOX_KHR: return "MAILBOX";
    case VK_PRESENT_MODE_FIFO_KHR: return "FIFO";
    case VK_PRESENT_MODE_FIFO_RELAXED_KHR: return "FIFO_RELAXED";
    default: return "OTHER";
    }
}

static const char *vk_color_space_name(VkColorSpaceKHR cs)
{
    switch (cs) {
    case VK_COLOR_SPACE_SRGB_NONLINEAR_KHR: return "SRGB_NONLINEAR";
    default: return "OTHER";
    }
}

/* Log a failed VkResult and return false; VK_SUCCESS returns true. */
static bool vk_ok(VkResult r, const char *what)
{
    if (r == VK_SUCCESS)
        return true;
    smoke_log("[vk-smoke] FAILED %s -> %s (%d)\n", what, vk_result_name(r), (int)r);
    return false;
}

/* ------------------------------------------------------------------------- */
/* 1. Instance                                                               */
/* ------------------------------------------------------------------------- */

static bool create_instance(VkSmoke *s)
{
    VkResult r;
    uint32_t version = 0;

    r = vkEnumerateInstanceVersion(&version);
    if (r == VK_SUCCESS) {
        smoke_log("[vk-smoke] vkEnumerateInstanceVersion: %u.%u.%u\n",
                  VK_API_VERSION_MAJOR(version), VK_API_VERSION_MINOR(version),
                  VK_API_VERSION_PATCH(version));
    } else {
        smoke_log("[vk-smoke] vkEnumerateInstanceVersion -> %s (%d)\n",
                  vk_result_name(r), (int)r);
    }

    uint32_t ext_total = 0;
    r = vkEnumerateInstanceExtensionProperties(NULL, &ext_total, NULL);
    if (!vk_ok(r, "vkEnumerateInstanceExtensionProperties(count)"))
        return false;
    if (ext_total == 0) {
        smoke_log("[vk-smoke] FAILED vkEnumerateInstanceExtensionProperties reported 0 extensions\n");
        return false;
    }

    VkExtensionProperties exts[MAX_EXTENSIONS];
    uint32_t ext_count = ext_total < MAX_EXTENSIONS ? ext_total : MAX_EXTENSIONS;
    r = vkEnumerateInstanceExtensionProperties(NULL, &ext_count, exts);
    if (r != VK_SUCCESS && r != VK_INCOMPLETE) {
        smoke_log("[vk-smoke] FAILED vkEnumerateInstanceExtensionProperties(list) -> %s (%d)\n",
                  vk_result_name(r), (int)r);
        return false;
    }

    bool have_surface = false;
    bool have_vi_surface = false;
    for (uint32_t i = 0; i < ext_count; i++) {
        smoke_log("[vk-smoke]   instance ext[%u]: %s (spec %u)\n", i,
                  exts[i].extensionName, exts[i].specVersion);
        if (strcmp(exts[i].extensionName, VK_KHR_SURFACE_EXTENSION_NAME) == 0)
            have_surface = true;
        if (strcmp(exts[i].extensionName, VK_NN_VI_SURFACE_EXTENSION_NAME) == 0)
            have_vi_surface = true;
    }
    if (!have_surface || !have_vi_surface) {
        smoke_log("[vk-smoke] FAILED required instance extension missing:%s%s\n",
                  have_surface ? "" : " VK_KHR_surface",
                  have_vi_surface ? "" : " VK_NN_vi_surface");
        return false;
    }

    VkApplicationInfo app;
    memset(&app, 0, sizeof(app));
    app.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO;
    app.pApplicationName = "vk-smoke";
    app.applicationVersion = 1;
    app.pEngineName = "none";
    app.engineVersion = 1;
    app.apiVersion = VK_API_VERSION_1_0;

    const char *enabled_exts[] = {
        VK_KHR_SURFACE_EXTENSION_NAME,
        VK_NN_VI_SURFACE_EXTENSION_NAME,
    };

    VkInstanceCreateInfo ci;
    memset(&ci, 0, sizeof(ci));
    ci.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO;
    ci.pApplicationInfo = &app;
    ci.enabledExtensionCount = 2;
    ci.ppEnabledExtensionNames = enabled_exts;

    smoke_log("[vk-smoke] vkCreateInstance(api=1.0, ext=%s + %s)\n",
              enabled_exts[0], enabled_exts[1]);
    r = vkCreateInstance(&ci, NULL, &s->instance);
    if (!vk_ok(r, "vkCreateInstance"))
        return false;
    smoke_log("[vk-smoke] instance created\n");
    return true;
}

/* ------------------------------------------------------------------------- */
/* 2. Surface                                                                */
/* ------------------------------------------------------------------------- */

static bool create_surface(VkSmoke *s)
{
    NWindow *nw = nwindowGetDefault();
    if (nw == NULL) {
        smoke_log("[vk-smoke] FAILED nwindowGetDefault() returned NULL\n");
        return false;
    }

    uint32_t width = 0, height = 0;
    Result rc = nwindowGetDimensions(nw, &width, &height);
    smoke_log("[vk-smoke] nwindowGetDimensions(default NWindow) -> rc=0x%08x %ux%u\n",
              (unsigned)rc, width, height);

    VkViSurfaceCreateInfoNN ci;
    memset(&ci, 0, sizeof(ci));
    ci.sType = VK_STRUCTURE_TYPE_VI_SURFACE_CREATE_INFO_NN;
    ci.pNext = NULL;
    ci.flags = 0;
    ci.window = nw;

    VkResult r = vkCreateViSurfaceNN(s->instance, &ci, NULL, &s->surface);
    if (!vk_ok(r, "vkCreateViSurfaceNN"))
        return false;
    smoke_log("[vk-smoke] VkSurfaceKHR created via vkCreateViSurfaceNN(default NWindow)\n");
    return true;
}

/* ------------------------------------------------------------------------- */
/* 3. Physical device + queue family                                         */
/* ------------------------------------------------------------------------- */

static bool pick_physical_device(VkSmoke *s)
{
    VkResult r;
    uint32_t count = 0;

    r = vkEnumeratePhysicalDevices(s->instance, &count, NULL);
    if (!vk_ok(r, "vkEnumeratePhysicalDevices(count)"))
        return false;
    if (count == 0) {
        smoke_log("[vk-smoke] FAILED vkEnumeratePhysicalDevices reported 0 devices\n");
        return false;
    }

    VkPhysicalDevice devs[8];
    uint32_t listed = count < 8 ? count : 8;
    r = vkEnumeratePhysicalDevices(s->instance, &listed, devs);
    if (r != VK_SUCCESS && r != VK_INCOMPLETE) {
        smoke_log("[vk-smoke] FAILED vkEnumeratePhysicalDevices(list) -> %s (%d)\n",
                  vk_result_name(r), (int)r);
        return false;
    }
    if (listed == 0) {
        smoke_log("[vk-smoke] FAILED vkEnumeratePhysicalDevices returned no entries\n");
        return false;
    }
    s->physical_device = devs[0];

    VkPhysicalDeviceProperties props;
    memset(&props, 0, sizeof(props));
    vkGetPhysicalDeviceProperties(s->physical_device, &props);
    smoke_log("[vk-smoke] physical device[0]: %s\n", props.deviceName);
    smoke_log("[vk-smoke]   api=%u.%u.%u driver=0x%08x (%u.%u.%u) vendor=0x%04x device=0x%04x type=%d\n",
              VK_API_VERSION_MAJOR(props.apiVersion), VK_API_VERSION_MINOR(props.apiVersion),
              VK_API_VERSION_PATCH(props.apiVersion), props.driverVersion,
              (props.driverVersion >> 22) & 0x3ffu, (props.driverVersion >> 12) & 0x3ffu,
              props.driverVersion & 0xfffu, props.vendorID, props.deviceID,
              (int)props.deviceType);

    uint32_t q_total = 0;
    vkGetPhysicalDeviceQueueFamilyProperties(s->physical_device, &q_total, NULL);
    if (q_total == 0) {
        smoke_log("[vk-smoke] FAILED no queue families\n");
        return false;
    }
    VkQueueFamilyProperties qprops[MAX_QUEUE_FAMILIES];
    uint32_t q_count = q_total < MAX_QUEUE_FAMILIES ? q_total : MAX_QUEUE_FAMILIES;
    vkGetPhysicalDeviceQueueFamilyProperties(s->physical_device, &q_count, qprops);

    s->queue_family = UINT32_MAX;
    for (uint32_t i = 0; i < q_count; i++) {
        VkBool32 present = VK_FALSE;
        VkResult sr = vkGetPhysicalDeviceSurfaceSupportKHR(s->physical_device, i,
                                                           s->surface, &present);
        const bool graphics = (qprops[i].queueFlags & VK_QUEUE_GRAPHICS_BIT) != 0;
        const bool can_present = (sr == VK_SUCCESS && present == VK_TRUE);
        smoke_log("[vk-smoke] qf[%u] flags=0x%x queues=%u graphics=%s present=%s\n",
                  i, (unsigned)qprops[i].queueFlags, qprops[i].queueCount,
                  graphics ? "yes" : "no",
                  can_present ? "yes" : (sr == VK_SUCCESS ? "no" : vk_result_name(sr)));
        if (graphics && can_present && s->queue_family == UINT32_MAX)
            s->queue_family = i;
    }

    if (s->queue_family == UINT32_MAX) {
        smoke_log("[vk-smoke] FAILED no queue family with GRAPHICS + present support\n");
        return false;
    }
    smoke_log("[vk-smoke] selected queue family %u (graphics + present)\n", s->queue_family);
    return true;
}

/* ------------------------------------------------------------------------- */
/* 4. Logical device                                                         */
/* ------------------------------------------------------------------------- */

static bool device_has_extension(VkPhysicalDevice pd, const char *name)
{
    uint32_t total = 0;
    VkResult r = vkEnumerateDeviceExtensionProperties(pd, NULL, &total, NULL);
    if (r != VK_SUCCESS || total == 0) {
        smoke_log("[vk-smoke] vkEnumerateDeviceExtensionProperties(count) -> %s (%d), count=%u\n",
                  vk_result_name(r), (int)r, total);
        return false;
    }

    /* NVK advertises ~200 device extensions, so fetch the full list (the
     * first 64 entries do not contain VK_KHR_swapchain). */
    VkExtensionProperties *exts = (VkExtensionProperties *)malloc((size_t)total * sizeof(*exts));
    if (exts == NULL) {
        smoke_log("[vk-smoke] FAILED out of memory allocating %u extension properties\n", total);
        return false;
    }
    uint32_t count = total;
    r = vkEnumerateDeviceExtensionProperties(pd, NULL, &count, exts);
    if (r != VK_SUCCESS && r != VK_INCOMPLETE) {
        smoke_log("[vk-smoke] FAILED vkEnumerateDeviceExtensionProperties(list) -> %s (%d)\n",
                  vk_result_name(r), (int)r);
        free(exts);
        return false;
    }

    bool found = false;
    for (uint32_t i = 0; i < count; i++) {
        if (strcmp(exts[i].extensionName, name) == 0) {
            found = true;
            smoke_log("[vk-smoke] device extension %s: present (index %u of %u)\n",
                      name, i, total);
            break;
        }
    }
    free(exts);
    if (!found)
        smoke_log("[vk-smoke] device extension %s: MISSING (%u device extensions reported)\n",
                  name, total);
    return found;
}

static bool create_device(VkSmoke *s)
{
    if (!device_has_extension(s->physical_device, VK_KHR_SWAPCHAIN_EXTENSION_NAME)) {
        smoke_log("[vk-smoke] FAILED physical device does not advertise %s\n",
                  VK_KHR_SWAPCHAIN_EXTENSION_NAME);
        return false;
    }

    const float priority = 1.0f;
    VkDeviceQueueCreateInfo qci;
    memset(&qci, 0, sizeof(qci));
    qci.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO;
    qci.queueFamilyIndex = s->queue_family;
    qci.queueCount = 1;
    qci.pQueuePriorities = &priority;

    const char *device_exts[] = { VK_KHR_SWAPCHAIN_EXTENSION_NAME };

    VkDeviceCreateInfo ci;
    memset(&ci, 0, sizeof(ci));
    ci.sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO;
    ci.queueCreateInfoCount = 1;
    ci.pQueueCreateInfos = &qci;
    ci.enabledExtensionCount = 1;
    ci.ppEnabledExtensionNames = device_exts;

    smoke_log("[vk-smoke] vkCreateDevice(ext=%s, 1 graphics+present queue)\n", device_exts[0]);
    VkResult r = vkCreateDevice(s->physical_device, &ci, NULL, &s->device);
    if (!vk_ok(r, "vkCreateDevice"))
        return false;

    vkGetDeviceQueue(s->device, s->queue_family, 0, &s->queue);
    if (s->queue == VK_NULL_HANDLE) {
        smoke_log("[vk-smoke] FAILED vkGetDeviceQueue returned NULL\n");
        return false;
    }
    smoke_log("[vk-smoke] device + queue created\n");
    return true;
}

/* ------------------------------------------------------------------------- */
/* 5-6. Swapchain, image views, render pass, framebuffers, render semaphores */
/* ------------------------------------------------------------------------- */

static VkCompositeAlphaFlagBitsKHR pick_composite_alpha(VkCompositeAlphaFlagsKHR supported)
{
    if (supported & VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR)
        return VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR;
    if (supported & VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR)
        return VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR;
    if (supported & VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR)
        return VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR;
    if (supported & VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR)
        return VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR;
    return VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR;
}

/* Destroy everything that depends on the swapchain images (not the swapchain). */
static void destroy_render_targets(VkSmoke *s)
{
    if (s->device != VK_NULL_HANDLE) {
        for (uint32_t i = 0; i < MAX_SWAPCHAIN_IMAGES; i++) {
            if (s->framebuffers[i] != VK_NULL_HANDLE) {
                vkDestroyFramebuffer(s->device, s->framebuffers[i], NULL);
                s->framebuffers[i] = VK_NULL_HANDLE;
            }
            if (s->views[i] != VK_NULL_HANDLE) {
                vkDestroyImageView(s->device, s->views[i], NULL);
                s->views[i] = VK_NULL_HANDLE;
            }
            if (s->render_semaphores[i] != VK_NULL_HANDLE) {
                vkDestroySemaphore(s->device, s->render_semaphores[i], NULL);
                s->render_semaphores[i] = VK_NULL_HANDLE;
            }
        }
        if (s->render_pass != VK_NULL_HANDLE) {
            vkDestroyRenderPass(s->device, s->render_pass, NULL);
            s->render_pass = VK_NULL_HANDLE;
        }
    }
    s->image_count = 0;
}

/*
 * Query the surface, create the swapchain (retiring old_swapchain on success)
 * and create all objects that depend on its images.
 */
static bool create_swapchain_objects(VkSmoke *s, VkSwapchainKHR old_swapchain)
{
    VkResult r;

    VkSurfaceCapabilitiesKHR caps;
    memset(&caps, 0, sizeof(caps));
    r = vkGetPhysicalDeviceSurfaceCapabilitiesKHR(s->physical_device, s->surface, &caps);
    if (!vk_ok(r, "vkGetPhysicalDeviceSurfaceCapabilitiesKHR"))
        return false;

    smoke_log("[vk-smoke] surface caps: imageCount=%u..%u currentExtent=%ux%u minExtent=%ux%u maxExtent=%ux%u\n",
              caps.minImageCount, caps.maxImageCount,
              caps.currentExtent.width, caps.currentExtent.height,
              caps.minImageExtent.width, caps.minImageExtent.height,
              caps.maxImageExtent.width, caps.maxImageExtent.height);
    smoke_log("[vk-smoke]   currentTransform=%u compositeAlpha=0x%x usage=0x%x\n",
              (unsigned)caps.currentTransform, (unsigned)caps.supportedCompositeAlpha,
              (unsigned)caps.supportedUsageFlags);

    if (caps.minImageCount == 0) {
        smoke_log("[vk-smoke] FAILED surface reports minImageCount=0\n");
        return false;
    }
    if (caps.currentExtent.width == 0 || caps.currentExtent.height == 0) {
        smoke_log("[vk-smoke] FAILED surface currentExtent is 0x0\n");
        return false;
    }

    /* Surface formats: prefer RGBA8 UNORM, then BGRA8 UNORM, both with
     * SRGB_NONLINEAR (the pair MonoGame DesktopVK accepts and the only two
     * formats the NVK Switch WSI advertises). */
    uint32_t format_total = 0;
    r = vkGetPhysicalDeviceSurfaceFormatsKHR(s->physical_device, s->surface, &format_total, NULL);
    if (!vk_ok(r, "vkGetPhysicalDeviceSurfaceFormatsKHR(count)"))
        return false;
    if (format_total == 0) {
        smoke_log("[vk-smoke] FAILED surface reports 0 formats\n");
        return false;
    }
    VkSurfaceFormatKHR formats[MAX_SURFACE_FORMATS];
    uint32_t format_count = format_total < MAX_SURFACE_FORMATS ? format_total : MAX_SURFACE_FORMATS;
    r = vkGetPhysicalDeviceSurfaceFormatsKHR(s->physical_device, s->surface, &format_count, formats);
    if (r != VK_SUCCESS && r != VK_INCOMPLETE) {
        smoke_log("[vk-smoke] FAILED vkGetPhysicalDeviceSurfaceFormatsKHR(list) -> %s (%d)\n",
                  vk_result_name(r), (int)r);
        return false;
    }
    for (uint32_t i = 0; i < format_count; i++) {
        smoke_log("[vk-smoke]   surface format[%u]: %s (%d) colorSpace=%s (%d)\n", i,
                  vk_format_name(formats[i].format), (int)formats[i].format,
                  vk_color_space_name(formats[i].colorSpace), (int)formats[i].colorSpace);
    }

    VkSurfaceFormatKHR chosen_format = formats[0];
    bool have_format = false;
    static const VkFormat format_prefs[] = {
        VK_FORMAT_R8G8B8A8_UNORM,
        VK_FORMAT_B8G8R8A8_UNORM,
    };
    for (size_t p = 0; p < sizeof(format_prefs) / sizeof(format_prefs[0]) && !have_format; p++) {
        for (uint32_t i = 0; i < format_count; i++) {
            if (formats[i].format == format_prefs[p] &&
                formats[i].colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR) {
                chosen_format = formats[i];
                have_format = true;
                break;
            }
        }
    }
    if (!have_format) {
        for (uint32_t i = 0; i < format_count; i++) {
            if (formats[i].colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR) {
                chosen_format = formats[i];
                have_format = true;
                break;
            }
        }
    }
    /* If still not found, formats[0] is the only fallback. */

    /* Present modes: FIFO (vsync, 60 Hz) preferred; IMMEDIATE is the WSI's only
     * other mode and is used only if FIFO is somehow absent. */
    uint32_t mode_total = 0;
    r = vkGetPhysicalDeviceSurfacePresentModesKHR(s->physical_device, s->surface, &mode_total, NULL);
    if (!vk_ok(r, "vkGetPhysicalDeviceSurfacePresentModesKHR(count)"))
        return false;
    if (mode_total == 0) {
        smoke_log("[vk-smoke] FAILED surface reports 0 present modes\n");
        return false;
    }
    VkPresentModeKHR modes[MAX_PRESENT_MODES];
    uint32_t mode_count = mode_total < MAX_PRESENT_MODES ? mode_total : MAX_PRESENT_MODES;
    r = vkGetPhysicalDeviceSurfacePresentModesKHR(s->physical_device, s->surface, &mode_count, modes);
    if (r != VK_SUCCESS && r != VK_INCOMPLETE) {
        smoke_log("[vk-smoke] FAILED vkGetPhysicalDeviceSurfacePresentModesKHR(list) -> %s (%d)\n",
                  vk_result_name(r), (int)r);
        return false;
    }
    VkPresentModeKHR chosen_mode = modes[0];
    for (uint32_t i = 0; i < mode_count; i++) {
        smoke_log("[vk-smoke]   present mode[%u]: %s (%d)\n", i,
                  vk_present_mode_name(modes[i]), (int)modes[i]);
    }
    for (uint32_t i = 0; i < mode_count; i++) {
        if (modes[i] == VK_PRESENT_MODE_FIFO_KHR) {
            chosen_mode = VK_PRESENT_MODE_FIFO_KHR;
            break;
        }
    }

    /* Extent: the WSI reports currentExtent == nwindowGetDimensions(); clamp
     * to the advertised range like MonoGame does. */
    VkExtent2D extent = caps.currentExtent;
    if (extent.width == UINT32_MAX || extent.height == UINT32_MAX) {
        uint32_t w = 0, h = 0;
        nwindowGetDimensions(nwindowGetDefault(), &w, &h);
        extent.width = w;
        extent.height = h;
    }
    if (extent.width < caps.minImageExtent.width)
        extent.width = caps.minImageExtent.width;
    if (extent.width > caps.maxImageExtent.width)
        extent.width = caps.maxImageExtent.width;
    if (extent.height < caps.minImageExtent.height)
        extent.height = caps.minImageExtent.height;
    if (extent.height > caps.maxImageExtent.height)
        extent.height = caps.maxImageExtent.height;
    if (extent.width == 0 || extent.height == 0) {
        smoke_log("[vk-smoke] FAILED clamped swapchain extent is 0x0\n");
        return false;
    }

    /* Image count: the WSI pins minImageCount == maxImageCount == 3 (one
     * dequeued NWindow slot). Use the surface minimum and clamp to max. */
    uint32_t min_image_count = caps.minImageCount < 2 ? 2 : caps.minImageCount;
    if (caps.maxImageCount != 0 && min_image_count > caps.maxImageCount)
        min_image_count = caps.maxImageCount;

    /* Same usage set as MonoGame's swapchain; only request what is supported. */
    VkImageUsageFlags usage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
    if (caps.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_SRC_BIT)
        usage |= VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
    if (caps.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_DST_BIT)
        usage |= VK_IMAGE_USAGE_TRANSFER_DST_BIT;

    const VkCompositeAlphaFlagBitsKHR composite_alpha = pick_composite_alpha(caps.supportedCompositeAlpha);

    VkSwapchainCreateInfoKHR ci;
    memset(&ci, 0, sizeof(ci));
    ci.sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR;
    ci.surface = s->surface;
    ci.minImageCount = min_image_count;
    ci.imageFormat = chosen_format.format;
    ci.imageColorSpace = chosen_format.colorSpace;
    ci.imageExtent = extent;
    ci.imageArrayLayers = 1;
    ci.imageUsage = usage;
    ci.imageSharingMode = VK_SHARING_MODE_EXCLUSIVE;
    ci.preTransform = caps.currentTransform;
    ci.compositeAlpha = composite_alpha;
    ci.presentMode = chosen_mode;
    ci.clipped = VK_TRUE;
    ci.oldSwapchain = old_swapchain;

    smoke_log("[vk-smoke] vkCreateSwapchainKHR: %ux%u format=%s colorSpace=%s presentMode=%s minImageCount=%u usage=0x%x compositeAlpha=0x%x\n",
              extent.width, extent.height, vk_format_name(chosen_format.format),
              vk_color_space_name(chosen_format.colorSpace), vk_present_mode_name(chosen_mode),
              min_image_count, (unsigned)usage, (unsigned)composite_alpha);

    VkSwapchainKHR new_swapchain = VK_NULL_HANDLE;
    r = vkCreateSwapchainKHR(s->device, &ci, NULL, &new_swapchain);
    if (!vk_ok(r, "vkCreateSwapchainKHR"))
        return false;

    if (old_swapchain != VK_NULL_HANDLE)
        vkDestroySwapchainKHR(s->device, old_swapchain, NULL);
    s->swapchain = new_swapchain;
    s->format = chosen_format.format;
    s->color_space = chosen_format.colorSpace;
    s->extent = extent;
    s->present_mode = chosen_mode;

    uint32_t image_count = 0;
    r = vkGetSwapchainImagesKHR(s->device, s->swapchain, &image_count, NULL);
    if (!vk_ok(r, "vkGetSwapchainImagesKHR(count)"))
        return false;
    if (image_count == 0 || image_count > MAX_SWAPCHAIN_IMAGES) {
        smoke_log("[vk-smoke] FAILED unexpected swapchain image count %u (max %u)\n",
                  image_count, MAX_SWAPCHAIN_IMAGES);
        return false;
    }
    r = vkGetSwapchainImagesKHR(s->device, s->swapchain, &image_count, s->images);
    if (!vk_ok(r, "vkGetSwapchainImagesKHR(list)"))
        return false;
    s->image_count = image_count;
    smoke_log("[vk-smoke] swapchain created: %u images of %ux%u\n",
              image_count, extent.width, extent.height);

    /* Single-subpass render pass: CLEAR + STORE, UNDEFINED -> PRESENT_SRC_KHR. */
    VkAttachmentDescription color;
    memset(&color, 0, sizeof(color));
    color.format = s->format;
    color.samples = VK_SAMPLE_COUNT_1_BIT;
    color.loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
    color.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
    color.stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
    color.stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
    color.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    color.finalLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;

    VkAttachmentReference color_ref;
    memset(&color_ref, 0, sizeof(color_ref));
    color_ref.attachment = 0;
    color_ref.layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;

    VkSubpassDescription subpass;
    memset(&subpass, 0, sizeof(subpass));
    subpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
    subpass.colorAttachmentCount = 1;
    subpass.pColorAttachments = &color_ref;

    VkSubpassDependency dep;
    memset(&dep, 0, sizeof(dep));
    dep.srcSubpass = VK_SUBPASS_EXTERNAL;
    dep.dstSubpass = 0;
    dep.srcStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    dep.dstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    dep.srcAccessMask = 0;
    dep.dstAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;

    VkRenderPassCreateInfo rpci;
    memset(&rpci, 0, sizeof(rpci));
    rpci.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
    rpci.attachmentCount = 1;
    rpci.pAttachments = &color;
    rpci.subpassCount = 1;
    rpci.pSubpasses = &subpass;
    rpci.dependencyCount = 1;
    rpci.pDependencies = &dep;

    r = vkCreateRenderPass(s->device, &rpci, NULL, &s->render_pass);
    if (!vk_ok(r, "vkCreateRenderPass"))
        return false;

    for (uint32_t i = 0; i < s->image_count; i++) {
        VkImageViewCreateInfo vci;
        memset(&vci, 0, sizeof(vci));
        vci.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
        vci.image = s->images[i];
        vci.viewType = VK_IMAGE_VIEW_TYPE_2D;
        vci.format = s->format;
        vci.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
        vci.subresourceRange.baseMipLevel = 0;
        vci.subresourceRange.levelCount = 1;
        vci.subresourceRange.baseArrayLayer = 0;
        vci.subresourceRange.layerCount = 1;

        r = vkCreateImageView(s->device, &vci, NULL, &s->views[i]);
        if (!vk_ok(r, "vkCreateImageView"))
            return false;

        VkFramebufferCreateInfo fci;
        memset(&fci, 0, sizeof(fci));
        fci.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
        fci.renderPass = s->render_pass;
        fci.attachmentCount = 1;
        fci.pAttachments = &s->views[i];
        fci.width = s->extent.width;
        fci.height = s->extent.height;
        fci.layers = 1;

        r = vkCreateFramebuffer(s->device, &fci, NULL, &s->framebuffers[i]);
        if (!vk_ok(r, "vkCreateFramebuffer"))
            return false;

        VkSemaphoreCreateInfo sci;
        memset(&sci, 0, sizeof(sci));
        sci.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;
        r = vkCreateSemaphore(s->device, &sci, NULL, &s->render_semaphores[i]);
        if (!vk_ok(r, "vkCreateSemaphore(render)"))
            return false;
    }
    smoke_log("[vk-smoke] render pass + %u framebuffers + %u render semaphores created\n",
              s->image_count, s->image_count);
    return true;
}

/* Tear down swapchain-dependent objects and build a fresh swapchain. */
static bool recreate_swapchain(VkSmoke *s)
{
    VkResult r = vkDeviceWaitIdle(s->device);
    if (!vk_ok(r, "vkDeviceWaitIdle(recreate swapchain)"))
        return false;
    VkSwapchainKHR old_swapchain = s->swapchain;
    destroy_render_targets(s);
    smoke_log("[vk-smoke] recreating swapchain (old swapchain handed to vkCreateSwapchainKHR)\n");
    return create_swapchain_objects(s, old_swapchain);
}

/* ------------------------------------------------------------------------- */
/* Command pool, command buffer, acquire semaphore, frame fence              */
/* ------------------------------------------------------------------------- */

static bool create_frame_objects(VkSmoke *s)
{
    VkResult r;

    VkCommandPoolCreateInfo pci;
    memset(&pci, 0, sizeof(pci));
    pci.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
    pci.flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
    pci.queueFamilyIndex = s->queue_family;
    r = vkCreateCommandPool(s->device, &pci, NULL, &s->command_pool);
    if (!vk_ok(r, "vkCreateCommandPool"))
        return false;

    VkCommandBufferAllocateInfo ai;
    memset(&ai, 0, sizeof(ai));
    ai.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
    ai.commandPool = s->command_pool;
    ai.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
    ai.commandBufferCount = 1;
    r = vkAllocateCommandBuffers(s->device, &ai, &s->command_buffer);
    if (!vk_ok(r, "vkAllocateCommandBuffers"))
        return false;

    VkSemaphoreCreateInfo sci;
    memset(&sci, 0, sizeof(sci));
    sci.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;
    r = vkCreateSemaphore(s->device, &sci, NULL, &s->acquire_semaphore);
    if (!vk_ok(r, "vkCreateSemaphore(acquire)"))
        return false;

    /* Signalled initially so the first vkWaitForFences returns immediately. */
    VkFenceCreateInfo fci;
    memset(&fci, 0, sizeof(fci));
    fci.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
    fci.flags = VK_FENCE_CREATE_SIGNALED_BIT;
    r = vkCreateFence(s->device, &fci, NULL, &s->frame_fence);
    if (!vk_ok(r, "vkCreateFence(frame)"))
        return false;

    smoke_log("[vk-smoke] command pool + 1 command buffer + sync objects created\n");
    return true;
}

/* ------------------------------------------------------------------------- */
/* Render loop                                                               */
/* ------------------------------------------------------------------------- */

/* Smooth red -> green -> blue -> red solid colour cycle over SMOKE_FRAMES. */
static void smoke_color(uint32_t frame, float rgba[4])
{
    const float two_pi = 6.28318530718f;
    const float t = (float)(frame % SMOKE_FRAMES) / (float)SMOKE_FRAMES;
    const float third = 1.0f / 3.0f;

    rgba[0] = 0.5f + 0.5f * cosf(two_pi * t);
    rgba[1] = 0.5f + 0.5f * cosf(two_pi * (t + third));
    rgba[2] = 0.5f + 0.5f * cosf(two_pi * (t + 2.0f * third));
    rgba[3] = 1.0f;
}

static bool record_clear(VkSmoke *s, uint32_t image_index, const float rgba[4])
{
    VkResult r = vkResetCommandBuffer(s->command_buffer, 0);
    if (!vk_ok(r, "vkResetCommandBuffer"))
        return false;

    VkCommandBufferBeginInfo bi;
    memset(&bi, 0, sizeof(bi));
    bi.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
    bi.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    r = vkBeginCommandBuffer(s->command_buffer, &bi);
    if (!vk_ok(r, "vkBeginCommandBuffer"))
        return false;

    VkClearValue clear;
    memset(&clear, 0, sizeof(clear));
    clear.color.float32[0] = rgba[0];
    clear.color.float32[1] = rgba[1];
    clear.color.float32[2] = rgba[2];
    clear.color.float32[3] = rgba[3];

    VkRenderPassBeginInfo rp;
    memset(&rp, 0, sizeof(rp));
    rp.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
    rp.renderPass = s->render_pass;
    rp.framebuffer = s->framebuffers[image_index];
    rp.renderArea.offset.x = 0;
    rp.renderArea.offset.y = 0;
    rp.renderArea.extent = s->extent;
    rp.clearValueCount = 1;
    rp.pClearValues = &clear;

    vkCmdBeginRenderPass(s->command_buffer, &rp, VK_SUBPASS_CONTENTS_INLINE);
    vkCmdEndRenderPass(s->command_buffer);

    r = vkEndCommandBuffer(s->command_buffer);
    if (!vk_ok(r, "vkEndCommandBuffer"))
        return false;
    return true;
}

static bool render_loop(VkSmoke *s, PadState *pad)
{
    uint32_t frame = 0;
    uint32_t submissions = 0;
    uint32_t recreate_attempts = 0;
    bool logged_suboptimal = false;
    float rgba[4];

    smoke_log("[vk-smoke] render loop: %u frames at %s, PLUS exits early\n",
              SMOKE_FRAMES, vk_present_mode_name(s->present_mode));

    while (frame < SMOKE_FRAMES) {
        if (!appletMainLoop()) {
            smoke_log("[vk-smoke] appletMainLoop() ended at frame %u\n", frame);
            break;
        }
        padUpdate(pad);
        if (padGetButtonsDown(pad) & HidNpadButton_Plus) {
            smoke_log("[vk-smoke] PLUS pressed at frame %u, exiting early\n", frame);
            break;
        }

        /* Wait for the previous submit before reusing its semaphores/fence. */
        VkResult r = vkWaitForFences(s->device, 1, &s->frame_fence, VK_TRUE, UINT64_MAX);
        if (!vk_ok(r, "vkWaitForFences(frame)"))
            return false;

        uint32_t image_index = 0;
        r = vkAcquireNextImageKHR(s->device, s->swapchain, UINT64_MAX,
                                  s->acquire_semaphore, VK_NULL_HANDLE, &image_index);
        if (r == VK_ERROR_OUT_OF_DATE_KHR) {
            smoke_log("[vk-smoke] vkAcquireNextImageKHR -> OUT_OF_DATE at frame %u, recreating swapchain\n", frame);
            if (++recreate_attempts > 8) {
                smoke_log("[vk-smoke] FAILED swapchain recreation loop\n");
                return false;
            }
            if (!recreate_swapchain(s))
                return false;
            continue; /* fence is still signalled: nothing was submitted */
        }
        if (r != VK_SUCCESS && r != VK_SUBOPTIMAL_KHR) {
            smoke_log("[vk-smoke] FAILED vkAcquireNextImageKHR -> %s (%d)\n",
                      vk_result_name(r), (int)r);
            return false;
        }
        if (image_index >= s->image_count) {
            smoke_log("[vk-smoke] FAILED vkAcquireNextImageKHR returned image %u (count %u)\n",
                      image_index, s->image_count);
            return false;
        }

        r = vkResetFences(s->device, 1, &s->frame_fence);
        if (!vk_ok(r, "vkResetFences(frame)"))
            return false;

        smoke_color(frame, rgba);
        if (!record_clear(s, image_index, rgba))
            return false;

        VkPipelineStageFlags wait_stage = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
        VkSubmitInfo si;
        memset(&si, 0, sizeof(si));
        si.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
        si.waitSemaphoreCount = 1;
        si.pWaitSemaphores = &s->acquire_semaphore;
        si.pWaitDstStageMask = &wait_stage;
        si.commandBufferCount = 1;
        si.pCommandBuffers = &s->command_buffer;
        si.signalSemaphoreCount = 1;
        si.pSignalSemaphores = &s->render_semaphores[image_index];

        r = vkQueueSubmit(s->queue, 1, &si, s->frame_fence);
        if (!vk_ok(r, "vkQueueSubmit"))
            return false;
        submissions++;

        VkPresentInfoKHR pi;
        memset(&pi, 0, sizeof(pi));
        pi.sType = VK_STRUCTURE_TYPE_PRESENT_INFO_KHR;
        pi.waitSemaphoreCount = 1;
        pi.pWaitSemaphores = &s->render_semaphores[image_index];
        pi.swapchainCount = 1;
        pi.pSwapchains = &s->swapchain;
        pi.pImageIndices = &image_index;

        r = vkQueuePresentKHR(s->queue, &pi);
        if (r == VK_ERROR_OUT_OF_DATE_KHR) {
            smoke_log("[vk-smoke] vkQueuePresentKHR -> OUT_OF_DATE at frame %u, recreating swapchain\n", frame);
            if (++recreate_attempts > 8) {
                smoke_log("[vk-smoke] FAILED swapchain recreation loop\n");
                return false;
            }
            if (!recreate_swapchain(s))
                return false;
        } else if (r != VK_SUCCESS && r != VK_SUBOPTIMAL_KHR) {
            smoke_log("[vk-smoke] FAILED vkQueuePresentKHR -> %s (%d)\n",
                      vk_result_name(r), (int)r);
            return false;
        } else if (r == VK_SUBOPTIMAL_KHR && !logged_suboptimal) {
            logged_suboptimal = true;
            smoke_log("[vk-smoke] vkQueuePresentKHR -> SUBOPTIMAL (continuing)\n");
        } else {
            recreate_attempts = 0;
        }

        frame++;
        if (frame == 1 || frame == SMOKE_FRAMES || (frame % SMOKE_REPORT_EVERY) == 0) {
            smoke_log("[vk-smoke] frame %u/%u presented (image %u, clear %.2f %.2f %.2f)\n",
                      frame, SMOKE_FRAMES, image_index, rgba[0], rgba[1], rgba[2]);
        }
    }

    VkResult r = vkDeviceWaitIdle(s->device);
    if (!vk_ok(r, "vkDeviceWaitIdle(end)"))
        return false;

    s->frames_presented = frame;
    s->submissions = submissions;
    smoke_log("[vk-smoke] render loop done: %u frames presented, %u submissions\n", frame, submissions);
    return true;
}

/* ------------------------------------------------------------------------- */
/* Cleanup                                                                   */
/* ------------------------------------------------------------------------- */

static void vk_smoke_destroy(VkSmoke *s)
{
    if (s->device != VK_NULL_HANDLE)
        (void)vkDeviceWaitIdle(s->device);

    destroy_render_targets(s);

    if (s->device != VK_NULL_HANDLE) {
        if (s->frame_fence != VK_NULL_HANDLE) {
            vkDestroyFence(s->device, s->frame_fence, NULL);
            s->frame_fence = VK_NULL_HANDLE;
        }
        if (s->acquire_semaphore != VK_NULL_HANDLE) {
            vkDestroySemaphore(s->device, s->acquire_semaphore, NULL);
            s->acquire_semaphore = VK_NULL_HANDLE;
        }
        if (s->command_pool != VK_NULL_HANDLE) {
            vkDestroyCommandPool(s->device, s->command_pool, NULL);
            s->command_pool = VK_NULL_HANDLE;
            s->command_buffer = VK_NULL_HANDLE;
        }
        if (s->swapchain != VK_NULL_HANDLE) {
            vkDestroySwapchainKHR(s->device, s->swapchain, NULL);
            s->swapchain = VK_NULL_HANDLE;
        }
    }

    if (s->surface != VK_NULL_HANDLE) {
        if (s->instance != VK_NULL_HANDLE)
            vkDestroySurfaceKHR(s->instance, s->surface, NULL);
        s->surface = VK_NULL_HANDLE;
    }
    if (s->device != VK_NULL_HANDLE) {
        vkDestroyDevice(s->device, NULL);
        s->device = VK_NULL_HANDLE;
    }
    if (s->instance != VK_NULL_HANDLE) {
        vkDestroyInstance(s->instance, NULL);
        s->instance = VK_NULL_HANDLE;
    }
}

/* ------------------------------------------------------------------------- */
/* main                                                                      */
/* ------------------------------------------------------------------------- */

int main(int argc, char *argv[])
{
    (void)argc;
    (void)argv;

    remove(TRACE_PATH);

    consoleInit(NULL);
    g_console_active = true;

    /* `nxlink -s` passes the host address in the last argv entry, which libnx
     * parses into __nxlink_host. Connect and redirect stdout/stderr to the
     * host socket when present; without nxlink this fails immediately with
     * ENETUNREACH and changes nothing. */
    {
        const int nxlink_sock = nxlinkConnectToHost(true, true);
        smoke_log(nxlink_sock >= 0
                      ? "[vk-smoke] nxlink: stdout/stderr redirected to host\n"
                      : "[vk-smoke] nxlink: no host (logging to console + sdmc:/vk-smoke.log)\n");
    }

    PadState pad;
    padConfigureInput(1, HidNpadStyleSet_NpadStandard);
    padInitializeDefault(&pad);

    smoke_log("[vk-smoke] StardewMAPI-nx Vulkan (NVK) smoke test - Phase 2 item 2\n");
    smoke_log("[vk-smoke] driver: libvulkan.a from turbo-switch-vulkan v2.0 (Mesa 26.2.3 NVK, VK_NN_vi_surface WSI)\n");

    VkSmoke ctx;
    memset(&ctx, 0, sizeof(ctx));
    ctx.queue_family = UINT32_MAX;

    bool ok = create_instance(&ctx);
    if (ok)
        ok = create_surface(&ctx);
    if (ok)
        ok = pick_physical_device(&ctx);
    if (ok)
        ok = create_device(&ctx);

    if (ok) {
        /* libnx's console keeps a framebuffer registered on the default NWindow
         * (framebufferCreate -> nwindowConfigureBuffer); the WSI's
         * vkCreateSwapchainKHR calls nwindowSetDimensions() on that same
         * NWindow, which fails while buffers are registered. Release the
         * console first, like danfromtico/vulkan-triangle-test-switch. */
        smoke_log("[vk-smoke] releasing libnx console so the WSI can own the default NWindow\n");
        consoleExit(NULL);
        g_console_active = false;
        ok = create_swapchain_objects(&ctx, VK_NULL_HANDLE);
    }
    if (ok)
        ok = create_frame_objects(&ctx);
    if (ok)
        ok = render_loop(&ctx, &pad);

    /* Save the swapchain description before cleanup tears it down (PASS line). */
    const uint32_t swapchain_images = ctx.image_count;
    const VkFormat swapchain_format = ctx.format;
    const VkPresentModeKHR swapchain_present_mode = ctx.present_mode;
    const VkExtent2D swapchain_extent = ctx.extent;

    smoke_log("[vk-smoke] cleaning up\n");
    vk_smoke_destroy(&ctx);

    /* Restore the console for the final summary (the swapchain is gone, so the
     * default NWindow is free again). */
    if (!g_console_active) {
        consoleInit(NULL);
        g_console_active = true;
    }

    if (ok) {
        smoke_log("[vk-smoke] PASS: %ux%u, %s, %s, %u swapchain images, %u frames presented\n",
                  swapchain_extent.width, swapchain_extent.height,
                  vk_format_name(swapchain_format), vk_present_mode_name(swapchain_present_mode),
                  swapchain_images, ctx.frames_presented);
    } else {
        smoke_log("[vk-smoke] FAILED - see log above (also in %s). Press + to exit.\n", TRACE_PATH);
        while (appletMainLoop()) {
            padUpdate(&pad);
            if (padGetButtonsDown(&pad) & HidNpadButton_Plus)
                break;
            svcSleepThread(16000000ULL);
        }
    }

    smoke_log("[vk-smoke] exiting via applet exit (ok=%d)\n", ok ? 1 : 0);

    /* Hardware-verified exit path (see docs/research/hello-aot-nro.md 4.3):
     * __nx_applet_exit_mode = 1 makes libnx send the applet-exit IPC and then
     * call svcExitProcess, so hbmenu/OS closes the applet cleanly. A bare
     * svcExitProcess() shows "The software was closed because an error
     * occurred" on hardware.
     * NeXium 0.1.0 acknowledges the applet exit but never terminates the guest
     * (it sleeps in _appletInfiniteSleepLoop); the PASS line is already printed
     * and flushed before this point, so kill the emulator process after PASS. */
    __nx_applet_exit_mode = 1;
    exit(0);
    return 0; /* not reached */
}
