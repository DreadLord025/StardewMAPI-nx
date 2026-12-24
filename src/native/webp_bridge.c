/*
 * StardewMAPI-nx: WebP decode bridge for StardewMAPI.Nx.ModContent.
 *
 * SMAPI's ModContentManager.LoadRawImageData decodes mod images through
 * SkiaSharp on desktop, which accepts PNG and WebP. Our managed replacement
 * decodes PNG itself; some content packs also ship WebP data (including WebP
 * files named .png), so expose libwebp (devkitPro portlibs, linked with
 * -lwebp) through two small functions that managed code P/Invokes
 * (DllImport("mgruntime", EntryPoint = "stmapi_webp_decode" / "..._free")).
 */
#include <stdint.h>
#include <stdlib.h>

#include <webp/decode.h>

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
    uint8_t *rgba = WebPDecodeRGBA(data, length, &width, &height);
    if (rgba == NULL || width <= 0 || height <= 0)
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
