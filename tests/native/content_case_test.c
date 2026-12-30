/*
 * Host self-check for src/native/content_case.c (romfs Content case-insensitive /
 * backslash-tolerant path resolver backed by ContentHashes.json).
 * No framework; exits non-zero on failure.
 *
 * Manual example:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I src/native \
 *      tests/native/content_case_test.c src/native/content_case.c \
 *      -o content_case_test
 *   ./content_case_test
 */
#include "content_case.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

static void expect_resolve(const content_case_index_t *index, const char *input, const char *expected)
{
    char out[1024];
    int resolved = content_case_resolve_path(index, input, out, sizeof(out));
    if (expected == NULL)
    {
        if (resolved != 0)
        {
            (void)fprintf(stderr, "FAIL resolve(%s): expected no change, got (%d) %s\n", input, resolved, out);
            failures++;
        }
        return;
    }

    if (resolved != 1 || strcmp(out, expected) != 0)
    {
        (void)fprintf(stderr, "FAIL resolve(%s): expected %s, got resolved=%d out=%s\n", input, expected, resolved, resolved ? out : "(unchanged)");
        failures++;
    }
}

int main(void)
{
    static const char json[] =
        "{"
        "\"LooseSprites/map.xnb\":\"AA\","
        "\"LooseSprites/Map_Summer.xnb\":\"BB\","
        "\"TileSheets/Objects_2.xnb\":\"CC\","
        "\"TileSheets/critters.xnb\":\"DD\","
        "\"Data/Events/FarmHouse.xnb\":\"EE\","
        "\"Animals/BabyBlue Chicken.xnb\":\"FF\""
        "}";

    content_case_index_t *index = content_case_index_parse(json, strlen(json));
    CHECK(index != NULL);
    CHECK(content_case_index_count(index) == 6);

    expect_resolve(index, "/Content/LooseSprites/Map.xnb", "/Content/LooseSprites/map.xnb");
    expect_resolve(index, "romfs:/Content/LooseSprites/Map.xnb", "romfs:/Content/LooseSprites/map.xnb");
    expect_resolve(index, "Content/Tilesheets/Objects_2.xnb", "Content/TileSheets/Objects_2.xnb");
    expect_resolve(index, "romfs:/Content/Tilesheets/objects_2.XNB", "romfs:/Content/TileSheets/Objects_2.xnb");
    expect_resolve(index, "romfs:/Content/Data/Events/farmhouse.xnb", "romfs:/Content/Data/Events/FarmHouse.xnb");
    expect_resolve(index, "romfs:/Content/Animals/BabyBlue Chicken.xnb", NULL);
    expect_resolve(index, "romfs:/Content/Unknown/Thing.xnb", NULL);

    /* Backslash separators (CP packs / CC companions write Windows-style asset names) are normalized. */
    expect_resolve(index, "romfs:/Content/Loosesprites\\Map.xnb", "romfs:/Content/LooseSprites/map.xnb");
    expect_resolve(index, "LooseSprites\\Map.xnb", "LooseSprites/map.xnb");
    expect_resolve(index, "romfs:/Content/Unknown\\Thing.xnb", "romfs:/Content/Unknown/Thing.xnb");
    expect_resolve(index, ".\\LooseSprites\\Map.xnb", "LooseSprites/map.xnb");
    expect_resolve(index, "romfs:/./Content/LooseSprites/Map.xnb", "romfs:/Content/LooseSprites/map.xnb");
    expect_resolve(index, "romfs:/content/LooseSprites/Map.xnb", "romfs:/Content/LooseSprites/map.xnb");
    expect_resolve(index, "romfs:/content/LooseSprites/map.xnb", "romfs:/Content/LooseSprites/map.xnb");
    expect_resolve(index, "romfs://Content//LooseSprites//Map.xnb", "romfs:/Content/LooseSprites/map.xnb");

    /* Without an index, separators are still normalized. */
    expect_resolve(NULL, "Content\\Data\\mail.xnb", "Content/Data/mail.xnb");
    expect_resolve(NULL, "romfs:/Content/LooseSprites/map.xnb", NULL);

    /* Small output buffer is rejected without writing. */
    {
        char tiny[8] = "keep";
        CHECK(content_case_resolve_path(index, "romfs:/Content/LooseSprites/Map.xnb", tiny, sizeof(tiny)) == 0);
        CHECK(strcmp(tiny, "keep") == 0);
    }

    /* Empty / malformed JSON. */
    content_case_index_t *empty = content_case_index_parse("{}", 2);
    CHECK(empty != NULL);
    CHECK(content_case_index_count(empty) == 0);
    content_case_index_free(empty);

    /* Truncated / malformed JSON is rejected (no silent partial fallback). */
    CHECK(content_case_index_parse("{\"unterminated", 14) == NULL);
    {
        static const char truncated[] = "{\"A.xnb\":\"X\"";
        static const char missing_colon[] = "{\"A.xnb\" \"X\"}";
        static const char bad_escape[] = "{\"A\\uZZZZ.xnb\":\"X\"}";
        CHECK(content_case_index_parse(truncated, strlen(truncated)) == NULL);
        CHECK(content_case_index_parse(missing_colon, strlen(missing_colon)) == NULL);
        CHECK(content_case_index_parse(bad_escape, strlen(bad_escape)) == NULL);
    }

    /* \uXXXX escapes (e.g. Python ensure_ascii=True manifests) decode to real UTF-8 keys. */
    {
        static const char unicode_json[] = "{\"Data/Caf\\u00e9.xnb\":\"AA\",\"Maps/\\uD83D\\uDE00.xnb\":\"BB\"}";
        content_case_index_t *unicode = content_case_index_parse(unicode_json, strlen(unicode_json));
        CHECK(unicode != NULL);
        CHECK(content_case_index_count(unicode) == 2);
        expect_resolve(unicode, "romfs:/Content/data/caf\xC3\xA9.xnb", "romfs:/Content/Data/Caf\xC3\xA9.xnb");
        expect_resolve(unicode, "romfs:/Content/maps/\xF0\x9F\x98\x80.XNB", "romfs:/Content/Maps/\xF0\x9F\x98\x80.xnb");
        content_case_index_free(unicode);
    }

    content_case_index_free(index);

    /* Load from a file path (mirrors romfs:/Content/ContentHashes.json). */
    const char *tmp_path = "content_case_test_hashes.json";
    FILE *file = fopen(tmp_path, "wb");
    CHECK(file != NULL);
    if (file != NULL)
    {
        (void)fwrite(json, 1, strlen(json), file);
        (void)fclose(file);
        content_case_index_t *loaded = content_case_index_load_file(tmp_path);
        CHECK(loaded != NULL);
        CHECK(content_case_index_count(loaded) == 6);
        expect_resolve(loaded, "/Content/Data/Events/Farmhouse.xnb", "/Content/Data/Events/FarmHouse.xnb");
        content_case_index_free(loaded);
        (void)remove(tmp_path);
    }

    CHECK(content_case_index_load_file("content_case_missing_hashes.json") == NULL);

    if (failures != 0)
    {
        (void)fprintf(stderr, "content_case_test: %d failure(s)\n", failures);
        return 1;
    }
    (void)fprintf(stderr, "content_case_test: all checks passed\n");
    return 0;
}
