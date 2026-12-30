/*
 * Host self-check for the launcher's inih configuration (A7-F09/F11, A16-F02/F11/F12):
 * long lines are parsed fully (heap buffer with realloc), lines above INI_MAX_LINE
 * are rejected (not truncated and parsed), and indented keys are real keys instead
 * of multi-line continuations that overwrite the previous value.
 *
 * Manual example:
 *   cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I src/native/shared \
 *      tests/native/ini_parse_test.c src/native/shared/third_party/ini/ini.c \
 *      -o ini_parse_test
 */
#include "third_party/ini/ini.h"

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

typedef struct
{
    int calls;
    char env[8192];
    char default_assembly[512];
    char logging[64];
    int truncated_handler_called;
} capture;

static int on_line(void *user, const char *section, const char *name, const char *value)
{
    capture *c = (capture *)user;
    c->calls++;
    if (strcmp(section, "mono") == 0 && strcmp(name, "env") == 0)
        (void)snprintf(c->env, sizeof(c->env), "%s", value != NULL ? value : "");
    if (strcmp(section, "mono") == 0 && strcmp(name, "default_assembly") == 0)
        (void)snprintf(c->default_assembly, sizeof(c->default_assembly), "%s", value != NULL ? value : "");
    if (strcmp(section, "mono") == 0 && strcmp(name, "logging") == 0)
        (void)snprintf(c->logging, sizeof(c->logging), "%s", value != NULL ? value : "");
    if (strcmp(name, "truncated") == 0)
        c->truncated_handler_called++;
    return 1;
}

static int parse_text(const char *text, capture *c)
{
    memset(c, 0, sizeof(*c));
    return ini_parse_string(text, on_line, c);
}

int main(void)
{
    capture c;

    /* Long env line (250 bytes) is parsed completely, not cut at 199 bytes. */
    {
        char text[1024];
        char value[512];
        size_t pos = 0;
        pos += (size_t)snprintf(value + pos, sizeof(value) - pos, "A=1");
        for (int i = 0; i < 40; i++)
            pos += (size_t)snprintf(value + pos, sizeof(value) - pos, ";VARIABLE_%02d=%d", i, i);
        CHECK(strlen(value) > 250);
        (void)snprintf(text, sizeof(text), "[mono]\nenv = %s\n", value);
        CHECK(parse_text(text, &c) == 0);
        CHECK(c.calls == 1);
        CHECK(strcmp(c.env, value) == 0);
    }

    /* Indented key after a key: a real key, NOT a continuation of default_assembly. */
    {
        const char *text = "[mono]\ndefault_assembly = /Stardew Valley.dll\n  logging = true\n";
        CHECK(parse_text(text, &c) == 0);
        CHECK(c.calls == 2);
        CHECK(strcmp(c.default_assembly, "/Stardew Valley.dll") == 0);
        CHECK(strcmp(c.logging, "true") == 0);
    }

    /* Indented env key after default_assembly must not overwrite default_assembly. */
    {
        const char *text = "[mono]\ndefault_assembly = /BakedMods.dll\n  env = MONO_GC_PARAMS=nursery-size=16m\n";
        CHECK(parse_text(text, &c) == 0);
        CHECK(c.calls == 2);
        CHECK(strcmp(c.default_assembly, "/BakedMods.dll") == 0);
        CHECK(strcmp(c.env, "MONO_GC_PARAMS=nursery-size=16m") == 0);
    }

    /* A line longer than INI_MAX_LINE is rejected (positive error) and never handed
       to the handler truncated. Following lines still parse. */
    {
        char *text = (char *)malloc(INI_MAX_LINE + 128);
        CHECK(text != NULL);
        if (text != NULL)
        {
            size_t pos = 0;
            pos += (size_t)snprintf(text + pos, INI_MAX_LINE + 128 - pos, "[mono]\ntruncated=");
            for (int i = 0; i < INI_MAX_LINE; i++)
                text[pos++] = 'x';
            pos += (size_t)snprintf(text + pos, INI_MAX_LINE + 128 - pos, "\nlogging = true\n");
            memset(&c, 0, sizeof(c));
            int rc = ini_parse_string(text, on_line, &c);
            CHECK(rc > 0);
            CHECK(c.truncated_handler_called == 0);
            CHECK(strcmp(c.logging, "true") == 0);
            free(text);
        }
    }

    if (failures != 0)
    {
        (void)fprintf(stderr, "ini_parse_test: %d failure(s)\n", failures);
        return 1;
    }
    (void)printf("ini_parse_test: all checks passed\n");
    return 0;
}
