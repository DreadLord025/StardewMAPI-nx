/*
 * StardewMAPI-nx: SD-card managed.env parser (KEY=VALUE lines).
 * See managed_env.h for the contract.
 */
#include "managed_env.h"

#include <stdio.h>
#include <string.h>

#define MANAGED_ENV_LINE_MAX 1024

static int managed_env_is_space(char c)
{
    return c == ' ' || c == '\t';
}

static int managed_env_valid_key(const char *key)
{
    if (key == NULL || *key == '\0')
        return 0;

    char c = *key;
    if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_'))
        return 0;

    for (const char *p = key + 1; *p != '\0'; p++)
    {
        c = *p;
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'))
            return 0;
    }

    return 1;
}

int managed_env_parse_line(char *line, char **key_out, char **value_out)
{
    if (key_out != NULL)
        *key_out = NULL;
    if (value_out != NULL)
        *value_out = NULL;
    if (line == NULL)
        return 0;

    char *p = line;

    /* UTF-8 BOM (common for files edited on Windows). */
    if ((unsigned char)p[0] == 0xEF && (unsigned char)p[1] == 0xBB && (unsigned char)p[2] == 0xBF)
        p += 3;

    /* Strip trailing CR/LF and whitespace (CRLF files). */
    size_t len = strlen(p);
    while (len > 0 && (p[len - 1] == '\n' || p[len - 1] == '\r' || managed_env_is_space(p[len - 1])))
        p[--len] = '\0';

    /* Leading whitespace. */
    while (managed_env_is_space(*p))
        p++;

    if (*p == '\0' || *p == '#')
        return 0;

    char *eq = strchr(p, '=');
    if (eq == NULL || eq == p)
        return -1;

    /* Trim whitespace between the key and '='. */
    char *key_end = eq - 1;
    while (key_end >= p && managed_env_is_space(*key_end))
        *key_end-- = '\0';

    *eq = '\0';
    char *key = p;
    char *value = eq + 1;
    while (managed_env_is_space(*value))
        value++;

    if (!managed_env_valid_key(key))
        return -1;

    if (key_out != NULL)
        *key_out = key;
    if (value_out != NULL)
        *value_out = value;
    return 1;
}

static void managed_env_apply_line(char *line, managed_env_set_fn set_fn, void *ctx, managed_env_result *out)
{
    char *key = NULL;
    char *value = NULL;
    int rc = managed_env_parse_line(line, &key, &value);
    if (rc == 0)
        return;

    if (rc < 0 || key == NULL || value == NULL || set_fn == NULL || set_fn(key, value, ctx) != 0)
    {
        if (out != NULL)
            out->invalid++;
        return;
    }

    if (out != NULL)
        out->applied++;
}

void managed_env_apply_buffer(char *text, managed_env_set_fn set_fn, void *ctx, managed_env_result *out)
{
    if (out != NULL)
    {
        out->applied = 0;
        out->invalid = 0;
    }
    if (text == NULL)
        return;

    char *line = text;
    for (;;)
    {
        char *nl = strchr(line, '\n');
        if (nl != NULL)
            *nl = '\0';

        /* managed_env_parse_line skips a leading UTF-8 BOM on any line. */
        managed_env_apply_line(line, set_fn, ctx, out);

        if (nl == NULL)
            break;
        line = nl + 1;
    }
}

int managed_env_apply_file(const char *path, managed_env_set_fn set_fn, void *ctx, managed_env_result *out)
{
    if (out != NULL)
    {
        out->applied = 0;
        out->invalid = 0;
    }
    if (path == NULL)
        return -1;

    FILE *f = fopen(path, "rb");
    if (f == NULL)
        return -1;

    char line[MANAGED_ENV_LINE_MAX];
    while (fgets(line, (int)sizeof(line), f) != NULL)
    {
        size_t len = strlen(line);
        if (len == sizeof(line) - 1 && line[len - 1] != '\n')
        {
            /* Overlong line: consume the rest of it and count it invalid. */
            int c;
            do
            {
                c = fgetc(f);
            } while (c != '\n' && c != EOF);
            if (out != NULL)
                out->invalid++;
            continue;
        }

        managed_env_apply_line(line, set_fn, ctx, out);
    }

    (void)fclose(f);
    return 0;
}
