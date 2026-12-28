/*
 * StardewMAPI-nx: native PNG decode bridge for StardewMAPI.Nx.ModContent.
 *
 * SMAPI's ModContentImage.LoadRawImageData path on Switch uses ModContentImages, which
 * now decodes PNG through libpng (devkitPro portlibs, linked with -lpng16) straight into
 * a pinned managed Color[] buffer. libpng handles the chunk parser, zlib inflate, scanline
 * filters and Adam7 passes in native code; the only work left here is converting every
 * row to RGBA8 (libpng transforms) and applying SkiaSharp's premultiply formula in place.
 * The managed PngDecoder stays as the desktop/fallback implementation (and for detailed
 * error reporting on malformed files), so both paths produce byte-identical pixels.
 *
 * Managed callers P/Invoke stmapi_png_info / stmapi_png_decode_into via
 * [DllImport("mgruntime")], resolved at link time to these launcher symbols (same
 * pattern as webp_bridge.c).
 */
#include <png.h>
#include <setjmp.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#define STMAPI_PNG_MAX_DIMENSION 65535u
#define STMAPI_PNG_MAX_PIXELS (64u * 1024u * 1024u)

static uint32_t stmapi_read_be32(const uint8_t *p)
{
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | (uint32_t)p[3];
}

int stmapi_png_info(const uint8_t *data, size_t length, int *out_width, int *out_height)
{
    static const uint8_t signature[8] = {0x89, 'P', 'N', 'G', 0x0D, 0x0A, 0x1A, 0x0A};

    if (out_width == NULL || out_height == NULL)
        return 0;
    *out_width = 0;
    *out_height = 0;
    /* Signature (8) + first chunk length/type (8) + IHDR data width/height (8). */
    if (data == NULL || length < 24)
        return 0;
    if (memcmp(data, signature, sizeof(signature)) != 0)
        return 0;
    if (stmapi_read_be32(data + 8) != 13u || memcmp(data + 12, "IHDR", 4) != 0)
        return 0;

    uint32_t width = stmapi_read_be32(data + 16);
    uint32_t height = stmapi_read_be32(data + 20);
    if (width == 0 || height == 0 || width > STMAPI_PNG_MAX_DIMENSION || height > STMAPI_PNG_MAX_DIMENSION)
        return 0;
    if ((uint64_t)width * (uint64_t)height > STMAPI_PNG_MAX_PIXELS)
        return 0;

    *out_width = (int)width;
    *out_height = (int)height;
    return 1;
}

static uint8_t stmapi_premultiply_channel(uint8_t value, uint8_t alpha)
{
    unsigned product = ((unsigned)value * (unsigned)alpha) + 128u;
    return (uint8_t)((product + (product >> 8)) >> 8);
}

/* SkiaSharp SKPMColor.PreMultiply / SkMulDiv255Round, byte-identical to ModContentImages.Premultiply. */
void stmapi_premultiply_rgba(uint8_t *pixels, size_t pixel_count)
{
    if (pixels == NULL)
        return;
    size_t end = pixel_count * 4u;
    for (size_t i = 0; i < end; i += 4)
    {
        uint8_t alpha = pixels[i + 3];
        if (alpha == 255)
            continue;
        pixels[i] = stmapi_premultiply_channel(pixels[i], alpha);
        pixels[i + 1] = stmapi_premultiply_channel(pixels[i + 1], alpha);
        pixels[i + 2] = stmapi_premultiply_channel(pixels[i + 2], alpha);
    }
}

typedef struct
{
    const uint8_t *data;
    size_t length;
    size_t offset;
} stmapi_png_reader;

static void stmapi_png_read(png_structp png, png_bytep dst, size_t count)
{
    stmapi_png_reader *reader = (stmapi_png_reader *)png_get_io_ptr(png);
    if (reader == NULL || count > reader->length - reader->offset)
        png_error(png, "unexpected end of PNG data");
    memcpy(dst, reader->data + reader->offset, count);
    reader->offset += count;
}

static void stmapi_png_error(png_structp png, png_const_charp message)
{
    (void)message;
    png_longjmp(png, 1);
}

static void stmapi_png_warning(png_structp png, png_const_charp message)
{
    (void)png;
    (void)message;
}

int stmapi_png_decode_into(const uint8_t *data, size_t length, uint8_t *out_rgba_premul, size_t capacity_pixels,
                           int *out_width, int *out_height)
{
    int width = 0;
    int height = 0;
    if (out_width == NULL || out_height == NULL)
        return 0;
    *out_width = 0;
    *out_height = 0;
    if (!stmapi_png_info(data, length, &width, &height))
        return 0;
    if (out_rgba_premul == NULL || (size_t)width * (size_t)height > capacity_pixels)
        return 0;

    stmapi_png_reader reader;
    reader.data = data;
    reader.length = length;
    reader.offset = 0;

    png_structp png = png_create_read_struct(PNG_LIBPNG_VER_STRING, NULL, NULL, NULL);
    if (png == NULL)
        return 0;
    png_infop info = png_create_info_struct(png);
    if (info == NULL)
    {
        png_destroy_read_struct(&png, NULL, NULL);
        return 0;
    }

    png_bytep * volatile rows = NULL;
    if (setjmp(png_jmpbuf(png)))
    {
        free((void *)rows);
        png_destroy_read_struct(&png, &info, NULL);
        return 0;
    }

    png_set_error_fn(png, NULL, stmapi_png_error, stmapi_png_warning);
    png_set_read_fn(png, &reader, stmapi_png_read);
    png_read_info(png, info);

    png_uint_32 header_width = png_get_image_width(png, info);
    png_uint_32 header_height = png_get_image_height(png, info);
    int color_type = png_get_color_type(png, info);
    int bit_depth = png_get_bit_depth(png, info);
    int interlace = png_get_interlace_type(png, info);
    int has_trns = png_get_valid(png, info, PNG_INFO_tRNS) != 0;
    if (header_width != (png_uint_32)width || header_height != (png_uint_32)height)
        png_error(png, "PNG dimensions changed between header and decode");
    if (interlace != PNG_INTERLACE_NONE && interlace != PNG_INTERLACE_ADAM7)
        png_error(png, "unsupported PNG interlace method");

    if (bit_depth == 16)
        png_set_strip_16(png);
    if (color_type == PNG_COLOR_TYPE_PALETTE)
        png_set_palette_to_rgb(png);
    if (color_type == PNG_COLOR_TYPE_GRAY && bit_depth < 8)
        png_set_expand_gray_1_2_4_to_8(png);
    if (has_trns)
        png_set_tRNS_to_alpha(png);
    if (color_type == PNG_COLOR_TYPE_GRAY || color_type == PNG_COLOR_TYPE_GRAY_ALPHA)
        png_set_gray_to_rgb(png);
    if ((color_type & PNG_COLOR_MASK_ALPHA) == 0 && !has_trns)
        png_set_add_alpha(png, 0xFF, PNG_FILLER_AFTER);
    if (interlace == PNG_INTERLACE_ADAM7)
        png_set_interlace_handling(png);

    png_read_update_info(png, info);
    if (png_get_rowbytes(png, info) != (png_size_t)width * 4u ||
        png_get_channels(png, info) != 4 ||
        png_get_bit_depth(png, info) != 8)
    {
        png_error(png, "unexpected PNG output format");
    }

    rows = (png_bytep *)malloc(sizeof(png_bytep) * (size_t)height);
    if (rows == NULL)
        png_error(png, "out of memory");
    size_t stride = (size_t)width * 4u;
    for (int y = 0; y < height; y++)
        rows[y] = out_rgba_premul + ((size_t)y * stride);

    png_read_image(png, (png_bytepp)rows);
    png_read_end(png, NULL);

    free((void *)rows);
    rows = NULL;
    png_destroy_read_struct(&png, &info, NULL);
    stmapi_premultiply_rgba(out_rgba_premul, (size_t)width * (size_t)height);
    *out_width = width;
    *out_height = height;
    return 1;
}
