/*
 * Host self-check for src/native/managed_env.c (SD-card managed.env parser
 * called from launcher_set_managed_env in main.c). No framework; exits
 * non-zero on failure.
 *
 * Manual example:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I src/native \
 *      tests/native/managed_env_test.c src/native/managed_env.c -o managed_env_test
 *   ./managed_env_test
 */
#include "managed_env.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

static int failures;

#define CHECK(cond) do { \
    if (!(cond)) { \
        (void)fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        failures++; \
    } \
} while (0)

typedef struct capture
{
    int calls;
    int fail_on_call; /* 1-based call number to fail, 0 = never */
    char keys[32][64];
    char values[32][128];
} capture;

static int capture_set(const char *key, const char *value, void *ctx)
{
    capture *c = (capture *)ctx;
    int index = c->calls;
    c->calls++;
    if (index < (int)(sizeof(c->keys) / sizeof(c->keys[0])))
    {
        (void)snprintf(c->keys[index], sizeof(c->keys[index]), "%s", key);
        (void)snprintf(c->values[index], sizeof(c->values[index]), "%s", value);
    }
    if (c->fail_on_call != 0 && c->calls == c->fail_on_call)
        return -1;
    return 0;
}

static int env_set(const char *key, const char *value, void *ctx)
{
    int *calls = (int *)ctx;
    (*calls)++;
    return setenv(key, value, 1) == 0 ? 0 : -1;
}

/* managed_env_parse_line modifies its buffer in place: always pass a mutable copy. */
static int parse_copy(const char *text, char **key, char **value)
{
    static char buffer[256];
    (void)snprintf(buffer, sizeof(buffer), "%s", text);
    return managed_env_parse_line(buffer, key, value);
}

static void test_parse_line(void)
{
    char *key = NULL;
    char *value = NULL;

    CHECK(parse_copy("FOO=bar", &key, &value) == 1);
    CHECK(strcmp(key, "FOO") == 0 && strcmp(value, "bar") == 0);

    CHECK(parse_copy("  STARDEWMAPI_NPC_LOD = 0  \r\n", &key, &value) == 1);
    CHECK(strcmp(key, "STARDEWMAPI_NPC_LOD") == 0 && strcmp(value, "0") == 0);

    CHECK(parse_copy("KEY=a=b=c", &key, &value) == 1);
    CHECK(strcmp(key, "KEY") == 0 && strcmp(value, "a=b=c") == 0);

    CHECK(parse_copy("EMPTY=", &key, &value) == 1);
    CHECK(strcmp(key, "EMPTY") == 0 && strcmp(value, "") == 0);

    CHECK(parse_copy("LIST=one;two=2,three", &key, &value) == 1);
    CHECK(strcmp(key, "LIST") == 0 && strcmp(value, "one;two=2,three") == 0);

    /* Inline comments (after whitespace or at the start of the value) are stripped. */
    CHECK(parse_copy("STARDEWMAPI_CONTENT_CACHE=0 # disable", &key, &value) == 1);
    CHECK(strcmp(key, "STARDEWMAPI_CONTENT_CACHE") == 0 && strcmp(value, "0") == 0);
    CHECK(parse_copy("STARDEWMAPI_NPC_LOD=3 ; 20 Hz", &key, &value) == 1);
    CHECK(strcmp(value, "3") == 0);
    CHECK(parse_copy("MGRUNTIME_PROFILE=0 # off  ", &key, &value) == 1);
    CHECK(strcmp(value, "0") == 0);
    CHECK(parse_copy("HASH=# just a comment", &key, &value) == 1);
    CHECK(strcmp(value, "") == 0);

    /* Quoted values keep '#'/';' and spaces; a trailing comment after the quote is ignored. */
    CHECK(parse_copy("QUOTED=\"a # not comment; x\" # trailing", &key, &value) == 1);
    CHECK(strcmp(key, "QUOTED") == 0 && strcmp(value, "a # not comment; x") == 0);
    CHECK(parse_copy("SINGLE=' spaced ' # c", &key, &value) == 1);
    CHECK(strcmp(value, " spaced ") == 0);
    CHECK(parse_copy("UNCLOSED=\"abc", &key, &value) == -1);
    CHECK(parse_copy("TRAILING=\"a\" junk", &key, &value) == -1);

    /* Leading UTF-8 BOM (first line of a Windows-edited file). */
    CHECK(parse_copy("\xEF\xBB\xBF" "FOO=bar", &key, &value) == 1);
    CHECK(strcmp(key, "FOO") == 0 && strcmp(value, "bar") == 0);

    /* Blank lines and '#' comments are skipped (not invalid). */
    CHECK(parse_copy("", &key, &value) == 0);
    CHECK(parse_copy("   \t ", &key, &value) == 0);
    CHECK(parse_copy("# comment", &key, &value) == 0);
    CHECK(parse_copy("  # indented comment = ignored", &key, &value) == 0);

    /* Malformed lines. */
    CHECK(parse_copy("NOEQUALS", &key, &value) == -1);
    CHECK(parse_copy("=value", &key, &value) == -1);
    CHECK(parse_copy("BAD KEY=1", &key, &value) == -1);
    CHECK(parse_copy("1KEY=1", &key, &value) == -1);
    CHECK(parse_copy("KEY-NAME=1", &key, &value) == -1);
    CHECK(managed_env_parse_line(NULL, &key, &value) == 0);
}

static void test_buffer(void)
{
    capture c;
    managed_env_result result;
    char text[512];

    memset(&c, 0, sizeof(c));
    (void)snprintf(text, sizeof(text),
        "# managed.env for bp43\r\n"
        "\r\n"
        "STARDEWMAPI_NPC_LOD=3\n"
        "STARDEWMAPI_NPC_LOD_MOVING=0\r\n"
        "  STARDEWMAPI_NPC_LOD_DIAG = 1\n"
        "STARDEWMAPI_NPC_LOD=0\n"
        "garbage line\n"
        "BAD KEY=1\n"
        "=oops\n"
        "MGRUNTIME_PROFILE=1");

    managed_env_apply_buffer(text, capture_set, &c, &result);
    CHECK(result.applied == 5);
    CHECK(result.invalid == 3);
    CHECK(c.calls == 5);
    CHECK(strcmp(c.keys[0], "STARDEWMAPI_NPC_LOD") == 0 && strcmp(c.values[0], "3") == 0);
    CHECK(strcmp(c.keys[1], "STARDEWMAPI_NPC_LOD_MOVING") == 0 && strcmp(c.values[1], "0") == 0);
    CHECK(strcmp(c.keys[2], "STARDEWMAPI_NPC_LOD_DIAG") == 0 && strcmp(c.values[2], "1") == 0);
    CHECK(strcmp(c.keys[3], "STARDEWMAPI_NPC_LOD") == 0 && strcmp(c.values[3], "0") == 0);
    CHECK(strcmp(c.keys[4], "MGRUNTIME_PROFILE") == 0 && strcmp(c.values[4], "1") == 0);

    /* A failing set callback counts as invalid, later lines continue. */
    memset(&c, 0, sizeof(c));
    c.fail_on_call = 2;
    (void)snprintf(text, sizeof(text), "A=1\nB=2\nC=3\n");
    managed_env_apply_buffer(text, capture_set, &c, &result);
    CHECK(result.applied == 2);
    CHECK(result.invalid == 1);
    CHECK(c.calls == 3);

    /* Empty buffer / only comments. */
    (void)snprintf(text, sizeof(text), "# nothing\n\n");
    managed_env_apply_buffer(text, capture_set, &c, &result);
    CHECK(result.applied == 0 && result.invalid == 0);
}

static void test_file(void)
{
    char path[256];
    (void)snprintf(path, sizeof(path), "managed_env_test_%ld.tmp", (long)getpid());

    /* Missing file: returns -1, counts stay zero. */
    managed_env_result result;
    result.applied = 99;
    result.invalid = 99;
    CHECK(managed_env_apply_file(path, capture_set, NULL, &result) == -1);
    CHECK(result.applied == 0 && result.invalid == 0);
    CHECK(managed_env_apply_file(NULL, capture_set, NULL, &result) == -1);

    /* Write a real file with CRLF, comments, BOM, duplicate keys, an overlong
       line and a last line without a trailing newline. */
    FILE *f = fopen(path, "wb");
    CHECK(f != NULL);
    if (f != NULL)
    {
        (void)fputs("\xEF\xBB\xBF" "# file comment\r\n", f);
        (void)fputs("\r\n", f);
        (void)fputs("STARDEWMAPI_NPC_LOD=2\r\n", f);
        (void)fputs("STARDEWMAPI_NPC_LOD_MOVING=1\n", f);
        (void)fputs("  # indented comment\n", f);
        (void)fputs("bad line\n", f);
        (void)fputs("A=", f);
        for (int i = 0; i < 2000; i++)
            (void)fputc('x', f);
        (void)fputs("\n", f);
        (void)fputs("MGRUNTIME_PROFILE=1", f);
        (void)fclose(f);

        capture c;
        memset(&c, 0, sizeof(c));
        CHECK(managed_env_apply_file(path, capture_set, &c, &result) == 0);
        CHECK(result.applied == 3);
        CHECK(result.invalid == 2); /* "bad line" + overlong line */
        CHECK(c.calls == 3);
        CHECK(strcmp(c.keys[0], "STARDEWMAPI_NPC_LOD") == 0 && strcmp(c.values[0], "2") == 0);
        CHECK(strcmp(c.keys[1], "STARDEWMAPI_NPC_LOD_MOVING") == 0 && strcmp(c.values[1], "1") == 0);
        CHECK(strcmp(c.keys[2], "MGRUNTIME_PROFILE") == 0 && strcmp(c.values[2], "1") == 0);
        (void)remove(path);
    }

    /* setenv callback (as main.c uses it): override wins, unset vs overwrite=1. */
    (void)snprintf(path, sizeof(path), "managed_env_test_%ld.tmp", (long)getpid());
    f = fopen(path, "wb");
    CHECK(f != NULL);
    if (f != NULL)
    {
        (void)fputs("STARDEWMAPI_TEST_KNOB=first\nSTARDEWMAPI_TEST_KNOB=second\n", f);
        (void)fclose(f);
        (void)setenv("STARDEWMAPI_TEST_KNOB", "old", 1);
        int calls = 0;
        CHECK(managed_env_apply_file(path, env_set, &calls, &result) == 0);
        CHECK(calls == 2 && result.applied == 2 && result.invalid == 0);
        const char *v = getenv("STARDEWMAPI_TEST_KNOB");
        CHECK(v != NULL && strcmp(v, "second") == 0);
        (void)remove(path);
    }
}

typedef struct
{
    int calls;
    size_t last_len;
    int next_seen;
} len_capture;

static int len_set(const char *key, const char *value, void *ctx)
{
    len_capture *c = (len_capture *)ctx;
    c->calls++;
    c->last_len = strlen(value);
    if (strcmp(key, "NEXT") == 0 && strcmp(value, "1") == 0)
        c->next_seen = 1;
    return 0;
}

static void test_line_lengths(void)
{
    char path[256];
    (void)snprintf(path, sizeof(path), "managed_env_len_%ld.tmp", (long)getpid());

    /* Exactly 1024 bytes (without or with a trailing newline) is a valid line;
       only lines with more bytes after 1024 characters are overlong. */
    for (int with_newline = 0; with_newline <= 1; with_newline++)
    {
        FILE *f = fopen(path, "wb");
        CHECK(f != NULL);
        if (f == NULL)
            continue;
        (void)fputs("K=", f);
        for (int i = 0; i < 1022; i++)
            (void)fputc('x', f);
        if (with_newline)
            (void)fputc('\n', f);
        (void)fclose(f);
        len_capture c;
        managed_env_result result;
        memset(&c, 0, sizeof(c));
        CHECK(managed_env_apply_file(path, len_set, &c, &result) == 0);
        CHECK(result.applied == 1 && result.invalid == 0);
        CHECK(c.calls == 1 && c.last_len == 1022);
        (void)remove(path);
    }

    /* 1025-byte line: overlong, counted invalid, following line still applies. */
    {
        FILE *f = fopen(path, "wb");
        CHECK(f != NULL);
        if (f != NULL)
        {
            (void)fputs("K=", f);
            for (int i = 0; i < 1023; i++)
                (void)fputc('x', f);
            (void)fputs("\nNEXT=1\n", f);
            (void)fclose(f);
            len_capture c;
            managed_env_result result;
            memset(&c, 0, sizeof(c));
            CHECK(managed_env_apply_file(path, len_set, &c, &result) == 0);
            CHECK(result.applied == 1 && result.invalid == 1);
            CHECK(c.calls == 1 && c.next_seen == 1);
            (void)remove(path);
        }
    }
}

int main(void)
{
    test_parse_line();
    test_buffer();
    test_file();
    test_line_lengths();

    if (failures != 0)
    {
        (void)fprintf(stderr, "FAILED: %d check(s)\n", failures);
        return 1;
    }
    (void)printf("PASS managed_env_test\n");
    return 0;
}
