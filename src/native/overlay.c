#include "overlay.h"

#include <switch.h>
#include <stdbool.h>
#include <stdio.h>
#include <string.h>
#include <sys/iosupport.h>

static bool g_overlay_active = false;
static PrintConsole *g_console = NULL;
static const devoptab_t *g_saved_stdout = NULL;
static const devoptab_t *g_saved_stderr = NULL;

bool overlay_active(void)
{
    return g_overlay_active;
}

static PrintConsole *ov_console(void)
{
    PrintConsole *con = g_console;
    if (con == NULL || !con->consoleInitialised || con->renderer == NULL)
        return NULL;
    return con;
}

static void ov_clear(PrintConsole *con)
{
    int w = con->consoleWidth;
    int h = con->consoleHeight;
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            con->renderer->drawChar(con, x, y, ' ');
}

static int ov_usable_width(PrintConsole *con)
{
    int w = con->consoleWidth - 2; /* keep a 1-column margin on both sides */
    return w > 8 ? w : con->consoleWidth;
}

static void ov_line(PrintConsole *con, int x, int y, const char *text)
{
    int limit = ov_usable_width(con);
    if (text == NULL || y < 0 || y >= con->consoleHeight)
        return;
    while (*text != '\0')
    {
        unsigned char c = (unsigned char)*text++;
        if (c == '\n')
        {
            y++;
            x = 1;
            if (y >= con->consoleHeight)
                return;
            continue;
        }
        if (x >= limit)
            break;
        if (x >= 0)
            con->renderer->drawChar(con, x, y, (int)c);
        x++;
    }
}

static void ov_centered(PrintConsole *con, int y, const char *text)
{
    int limit = ov_usable_width(con);
    int len = (int)strlen(text);
    int x = 1 + (limit - len) / 2;
    if (x < 1)
        x = 1;
    ov_line(con, x, y, text);
}

/* Centre text across up to max_lines rows, word-wrapping at the usable width. */
static void ov_wrapped(PrintConsole *con, int y, int max_lines, const char *text)
{
    if (text == NULL || max_lines <= 0)
        return;
    int limit = ov_usable_width(con);
    char line[128];
    const char *p = text;
    int lines = 0;
    while (*p != '\0' && lines < max_lines)
    {
        while (*p == '\n' || *p == '\r')
            p++;
        if (*p == '\0')
            break;
        int n = 0;
        int last_space = -1;
        while (*p != '\0' && *p != '\n' && *p != '\r' && n < limit - 1 && n < (int)sizeof(line) - 1)
        {
            line[n] = *p;
            if (*p == ' ')
                last_space = n;
            n++;
            p++;
        }
        if (*p != '\0' && *p != '\n' && *p != '\r' && n >= limit - 1 && last_space > 0)
        {
            /* Backtrack to the last space so words are not split. */
            p -= (n - last_space);
            n = last_space;
        }
        while (n > 0 && line[n - 1] == ' ')
            n--;
        line[n] = '\0';
        ov_centered(con, y + lines, line);
        lines++;
        while (*p == ' ')
            p++;
    }
}

static void ov_flush(PrintConsole *con)
{
    con->renderer->flushAndSwap(con);
}

static bool ov_ensure(void)
{
    if (!g_overlay_active)
    {
        /* The launcher log owns stdout/stderr via a devoptab redirect; keep it
         * intact while libnx console initialises its own framebuffer renderer. */
        g_saved_stdout = devoptab_list[STD_OUT];
        g_saved_stderr = devoptab_list[STD_ERR];
        g_console = consoleInit(NULL);
        devoptab_list[STD_OUT] = g_saved_stdout;
        devoptab_list[STD_ERR] = g_saved_stderr;
        g_overlay_active = true;
    }
    PrintConsole *con = ov_console();
    if (con == NULL)
    {
        /* Console/framebuffer could not be initialised: log-only fallback. */
        devoptab_list[STD_OUT] = g_saved_stdout;
        devoptab_list[STD_ERR] = g_saved_stderr;
        g_overlay_active = false;
        return false;
    }
    return true;
}

void overlay_begin(const char *title)
{
    PrintConsole *con;
    if (!ov_ensure())
        return;
    con = ov_console();
    ov_clear(con);
    if (title != NULL)
        ov_centered(con, 2, title);
    ov_flush(con);
}

void overlay_progress(const char *title, const char *status, unsigned percent, const char *detail, const char *note)
{
    PrintConsole *con;
    if (!g_overlay_active && !ov_ensure())
        return;
    con = ov_console();
    if (con == NULL)
        return;

    if (percent > 100)
        percent = 100;

    int limit = ov_usable_width(con);
    ov_clear(con);
    if (title != NULL)
        ov_centered(con, 2, title);
    if (status != NULL)
        ov_centered(con, 5, status);

    /* ASCII progress bar with a percent label, kept inside the usable width. */
    char bar[96];
    int width = limit - 8;
    if (width < 10)
        width = 10;
    if (width > (int)sizeof(bar) - 6)
        width = (int)sizeof(bar) - 6;
    int filled = (int)((percent * (unsigned)width) / 100u);
    int pos = 0;
    bar[pos++] = '[';
    for (int i = 0; i < width; i++)
        bar[pos++] = i < filled ? '#' : '-';
    bar[pos++] = ']';
    bar[pos] = '\0';
    char pct[16];
    snprintf(pct, sizeof(pct), "%3u%%", percent);
    int total_len = width + 2 + 1 + 4;
    int x = 1 + (limit - total_len) / 2;
    if (x < 1)
        x = 1;
    ov_line(con, x, 8, bar);
    ov_line(con, x + width + 3, 8, pct);

    if (detail != NULL)
        ov_wrapped(con, 11, 2, detail);
    if (note != NULL)
        ov_wrapped(con, 14, 3, note);
    ov_flush(con);
}

bool overlay_error(const char *title, const char *message, const char *hint)
{
    PrintConsole *con;
    if (!ov_ensure())
        return false;
    con = ov_console();
    if (con == NULL)
        return false;

    ov_clear(con);
    ov_centered(con, 4, "!!! ERROR !!!");
    if (title != NULL)
        ov_centered(con, 6, title);
    if (message != NULL)
        ov_wrapped(con, 9, 8, message);
    if (hint != NULL)
        ov_wrapped(con, 21, 2, hint);
    ov_flush(con);
    return true;
}

void overlay_end(void)
{
    if (!g_overlay_active)
        return;
    g_overlay_active = false;
    if (g_console != NULL)
        (void)consoleExit(g_console);
    g_console = NULL;
    if (g_saved_stdout != NULL)
        devoptab_list[STD_OUT] = g_saved_stdout;
    if (g_saved_stderr != NULL)
        devoptab_list[STD_ERR] = g_saved_stderr;
}
