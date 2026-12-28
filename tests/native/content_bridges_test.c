/*
 * Host self-check for the native content-codec bridges in src/native:
 *   png_bridge.c  - libpng decode into premultiplied RGBA (stmapi_png_info / stmapi_png_decode_into)
 *   zlib_bridge.c - SJ01 save payload zlib compress/decompress (stmapi_zlib_*)
 * No framework; exits non-zero on failure.
 *
 * Manual example (needs host libpng + zlib development files):
 *   cc -std=gnu17 -O2 -Wall -Wextra -Wpedantic -Werror -I src/native \
 *      tests/native/content_bridges_test.c src/native/png_bridge.c src/native/zlib_bridge.c \
 *      -lpng16 -lz -o content_bridges_test
 *   ./content_bridges_test
 *
 * The cross-compiled versions are linked into the launcher NRO by src/native/Makefile.
 */
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

int stmapi_png_info(const uint8_t *data, size_t length, int *out_width, int *out_height);
int stmapi_png_decode_into(const uint8_t *data, size_t length, uint8_t *out_rgba_premul, size_t capacity_pixels,
                           int *out_width, int *out_height);
void stmapi_premultiply_rgba(uint8_t *pixels, size_t pixel_count);
int stmapi_zlib_compress(const uint8_t *src, size_t src_len, uint8_t **out_buf, size_t *out_len);
int stmapi_zlib_decompress(const uint8_t *src, size_t src_len, uint8_t **out_buf, size_t *out_len);
void stmapi_zlib_free(void *buffer);

static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

/* 3x2 RGBA8 PNG: opaque red, half-transparent warm color, zero alpha, (254,254,254,254), (1,2,3,1), (0,255,0,64). */
static const uint8_t kTestPng[] = {
    0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
    0x00, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0x02, 0x08, 0x06, 0x00, 0x00, 0x00, 0x9D, 0x74, 0x66,
    0x1A, 0x00, 0x00, 0x00, 0x21, 0x49, 0x44, 0x41, 0x54, 0x78, 0xDA, 0x63, 0xF8, 0xCF, 0xC0, 0xF0,
    0xFF, 0x44, 0x8A, 0x51, 0x03, 0x97, 0x88, 0x1C, 0x03, 0xC3, 0x3F, 0x20, 0x60, 0x64, 0x62, 0x66,
    0x64, 0xF8, 0xCF, 0xE0, 0x00, 0x00, 0x84, 0x9B, 0x09, 0x57, 0xB4, 0xA9, 0x60, 0x99, 0x00, 0x00,
    0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
};

static const uint8_t kExpectedPremultiplied[] = {
    0xFF, 0x00, 0x00, 0xFF, 0x64, 0x32, 0x19, 0x80, 0x00, 0x00, 0x00, 0x00, 0xFD, 0xFD, 0xFD, 0xFE,
    0x00, 0x00, 0x00, 0x01, 0x00, 0x40, 0x00, 0x40,
};

static void test_png(void)
{
    int width = 0;
    int height = 0;
    CHECK(stmapi_png_info(kTestPng, sizeof(kTestPng), &width, &height) == 1);
    CHECK(width == 3 && height == 2);

    uint8_t pixels[24];
    memset(pixels, 0xAA, sizeof(pixels));
    width = height = 0;
    CHECK(stmapi_png_decode_into(kTestPng, sizeof(kTestPng), pixels, 6, &width, &height) == 1);
    CHECK(width == 3 && height == 2);
    CHECK(memcmp(pixels, kExpectedPremultiplied, sizeof(pixels)) == 0);

    /* Too small a destination must fail without writing the first pixel. */
    uint8_t guard[24];
    memset(guard, 0x55, sizeof(guard));
    CHECK(stmapi_png_decode_into(kTestPng, sizeof(kTestPng), guard, 5, &width, &height) == 0);
    CHECK(guard[0] == 0x55);

    /* Corrupt CRC, truncation and bad signature are rejected by info or decode. */
    uint8_t corrupt[sizeof(kTestPng)];
    memcpy(corrupt, kTestPng, sizeof(corrupt));
    corrupt[35] ^= 0xFF; /* IDAT payload -> CRC mismatch */
    CHECK(stmapi_png_info(corrupt, sizeof(corrupt), &width, &height) == 1);
    CHECK(stmapi_png_decode_into(corrupt, sizeof(corrupt), pixels, 6, &width, &height) == 0);

    uint8_t bad[8] = {0};
    CHECK(stmapi_png_info(bad, sizeof(bad), &width, &height) == 0);
    CHECK(stmapi_png_info(kTestPng, sizeof(kTestPng) - 12, &width, &height) == 1); /* header-only info */
    CHECK(stmapi_png_decode_into(kTestPng, sizeof(kTestPng) - 12, pixels, 6, &width, &height) == 0);

    uint8_t pair[4] = {200, 100, 50, 128};
    stmapi_premultiply_rgba(pair, 1);
    CHECK(pair[0] == 100 && pair[1] == 50 && pair[2] == 25 && pair[3] == 128);
}

static void test_zlib(void)
{
    const size_t size = 200 * 1024 + 17;
    uint8_t *source = (uint8_t *)malloc(size);
    CHECK(source != NULL);
    if (source == NULL)
        return;
    static const char pattern[] = "{\"player\":\"DreadLord\",\"day\":12,\"location\":\"Farm\",\"items\":[";
    for (size_t i = 0; i < size; i++)
        source[i] = (uint8_t)pattern[i % (sizeof(pattern) - 1)];

    uint8_t *compressed = NULL;
    size_t compressed_len = 0;
    CHECK(stmapi_zlib_compress(source, size, &compressed, &compressed_len) == 1);
    CHECK(compressed != NULL && compressed_len > 0 && compressed_len < size);

    uint8_t *decoded = NULL;
    size_t decoded_len = 0;
    CHECK(stmapi_zlib_decompress(compressed, compressed_len, &decoded, &decoded_len) == 1);
    CHECK(decoded_len == size && memcmp(decoded, source, size) == 0);
    if (decoded != NULL)
        stmapi_zlib_free(decoded);
    if (compressed != NULL)
        stmapi_zlib_free(compressed);

    uint8_t *bad_out = NULL;
    size_t bad_len = 0;
    CHECK(stmapi_zlib_decompress((const uint8_t *)"not-zlib", 8, &bad_out, &bad_len) == 0);
    CHECK(bad_out == NULL && bad_len == 0);
    CHECK(stmapi_zlib_compress(NULL, 0, &bad_out, &bad_len) == 0);
    free(source);
}

int main(void)
{
    test_png();
    test_zlib();
    if (failures != 0)
    {
        (void)fprintf(stderr, "%d failure(s)\n", failures);
        return 1;
    }
    (void)printf("content bridges: PNG premultiply parity + zlib round-trip passed\n");
    return 0;
}
