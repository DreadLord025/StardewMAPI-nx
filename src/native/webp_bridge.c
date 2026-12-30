/*
 * StardewMAPI-nx: WebP decode bridge for StardewMAPI.Nx.ModContent.
 *
 * SMAPI's ModContentManager.LoadRawImageData decodes mod images through
 * SkiaSharp on desktop, which accepts PNG and WebP. Some content packs also
 * ship WebP data (including WebP files named .png), so expose libwebp
 * (devkitPro portlibs, linked with -lwebp) through small functions that managed
 * code P/Invokes (DllImport("mgruntime", EntryPoint = "stmapi_webp_...")):
 *   stmapi_webp_info        - validate and return image dimensions
 *   stmapi_webp_decode_into - decode straight into a pinned Color[] buffer and
 *                             premultiply in place (shared C helper in png_bridge.c)
 */
#include <stdint.h>
#include <stdlib.h>

#include <webp/decode.h>

#define STMAPI_WEBP_MAX_PIXELS (64u * 1024u * 1024u)

/* src/native/png_bridge.c: in-place SkiaSharp-compatible premultiply. */
void stmapi_premultiply_rgba(uint8_t *pixels, size_t pixel_count);

int stmapi_webp_info(const uint8_t *data, size_t length, int *out_width, int *out_height)
{
    if (out_width == NULL || out_height == NULL)
        return 0;
    *out_width = 0;
    *out_height = 0;
    if (data == NULL || length == 0)
        return 0;

    int width = 0;
    int height = 0;
    if (!WebPGetInfo(data, length, &width, &height) || width <= 0 || height <= 0)
        return 0;
    if ((uint64_t)width * (uint64_t)height > STMAPI_WEBP_MAX_PIXELS)
        return 0;

    *out_width = width;
    *out_height = height;
    return 1;
}

int stmapi_webp_decode_into(const uint8_t *data, size_t length, uint8_t *out_rgba, size_t capacity_pixels,
                            int *out_width, int *out_height)
{
    if (out_width == NULL || out_height == NULL)
        return 0;
    *out_width = 0;
    *out_height = 0;

    int width = 0;
    int height = 0;
    if (!stmapi_webp_info(data, length, &width, &height))
        return 0;
    if (out_rgba == NULL || (size_t)width * (size_t)height > capacity_pixels)
        return 0;

    size_t pixel_count = (size_t)width * (size_t)height;
    if (WebPDecodeRGBAInto(data, length, out_rgba, pixel_count * 4u, width * 4) == NULL)
        return 0;
    stmapi_premultiply_rgba(out_rgba, pixel_count);
    *out_width = width;
    *out_height = height;
    return 1;
}

/*
 * Legacy entry points kept for AOT objects built from older ModContentImages.dll
 * (they decode into a malloc'ed straight-RGBA buffer and let managed code copy/premultiply).
 * New managed code uses stmapi_webp_info + stmapi_webp_decode_into above.
 */
int stmapi_webp_decode(const uint8_t *data, size_t length, uint8_t **out_pixels, int *out_width, int *out_height)
{
    if (out_pixels == NULL || out_width == NULL || out_height == NULL)
        return 0;
    *out_pixels = NULL;
    *out_width = 0;
    *out_height = 0;
    if (data == NULL || length == 0)
        return 0;

    int width = 0;
    int height = 0;
    /* Validate dimensions and enforce the same pixel cap as the current API
     * BEFORE libwebp allocates the RGBA output buffer (~1 GiB for 16383^2). */
    if (!stmapi_webp_info(data, length, &width, &height))
        return 0;

    uint8_t *rgba = WebPDecodeRGBA(data, length, &width, &height);
    if (rgba == NULL || width <= 0 || height <= 0
        || (uint64_t)width * (uint64_t)height > STMAPI_WEBP_MAX_PIXELS)
    {
        if (rgba != NULL)
            WebPFree(rgba);
        return 0;
    }

    *out_pixels = rgba;
    *out_width = width;
    *out_height = height;
    return 1;
}

void stmapi_webp_free(void *pixels)
{
    if (pixels != NULL)
        WebPFree(pixels);
}
