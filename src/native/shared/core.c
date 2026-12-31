#include "core.h"
#include "log_path.h"
#include "dl_shim.h"
#include "overlay.h"
#include "io_util.h"
#include <ctype.h>
#include <errno.h>
#include <unistd.h>
#include <pthread.h>

#include <mono/metadata/mono-debug.h>
#include <mono/utils/mono-error.h>

static PadState pad;
static bool using_console = false;
static bool is_applet = false;

static pthread_mutex_t sockets_mutex = PTHREAD_MUTEX_INITIALIZER;
static volatile bool using_sockets = false;

void socket_esnure_init_thread_safe()
{    
    pthread_mutex_lock(&sockets_mutex);
    if (using_sockets) {
        pthread_mutex_unlock(&sockets_mutex);
        return;
    }

    using_sockets = true;

    io_debugf("Initializing sockets");
    Result rc = socketInitializeDefault();
    if (R_FAILED(rc))
    {
        using_sockets = false;
        pthread_mutex_unlock(&sockets_mutex);
        io_debugf("Failed to init socketing: %08X", rc);
        fatal_error("failed to init socketing");
        return;
    }

    pthread_mutex_unlock(&sockets_mutex);
}

void socket_terminate()
{
    if (using_sockets)
    {
        io_debugf("Closing sockets");
        socketExit();
        using_sockets = false;
    }
}

struct AppConfiguration g_config;

void input_ensure_init()
{
    static bool initialized = false;

    if (initialized)
        return;

    initialized = true;
    padConfigureInput(1, HidNpadStyleSet_NpadStandard);
    padInitializeDefault(&pad);
}

void console_ensure_init()
{
    if (io_has_stdio_redirection())
        return;

    if (using_console)
        return;

    using_console = true;
    consoleInit(NULL);
}

void console_dispose()
{
    if (using_console)
        consoleExit(NULL);

    using_console = false;
}

void console_update()
{
    if (using_console)
        consoleUpdate(NULL);
}

static bool try_show_error_applet(const char* title, const char* message)
{
    ErrorApplicationConfig arg = {0};    
    Result rc = errorApplicationCreate(&arg, title, message);
    if (R_FAILED(rc))
    {
        io_debugf("Failed to create error applet config: %08X", rc);
        return false;
    }

    rc = errorApplicationShow(&arg);
    if (R_FAILED(rc))
    {
        io_debugf("Failed to show error applet: %08X", rc);
        return false;
    }
    
    return true;
}

/* Copy at most cap-1 bytes, never splitting a UTF-8 sequence, with an ellipsis on truncation. */
static void fatal_limited_copy(char *dst, size_t cap, const char *src)
{
    if (cap == 0)
        return;
    if (src == NULL)
        src = "Unknown fatal error";
    size_t len = strlen(src);
    if (len >= cap)
    {
        len = cap - 4;
        while (len > 0 && ((unsigned char)src[len] & 0xC0) == 0x80)
            len--;
        memcpy(dst, src, len);
        memcpy(dst + len, "...", 4);
        return;
    }
    memcpy(dst, src, len + 1);
}

void fatal_error(const char *message)
{
    char shown[384];
    fatal_limited_copy(shown, sizeof(shown), message);

    io_debugf("--- Fatal error ---");
    if (message)
        io_debugf("%s", message);

    // fatal_error exits via svcExitProcess()/application_force_exit(), which bypass
    // atexit(): flush the buffered launcher log first so the fatal message is not lost.
    io_log_flush();

    // Full-application mode: system error applet (survives a dead SDL/Vulkan/console state).
    if (!is_applet)
    {
        if (try_show_error_applet("StardewMAPI-nx: fatal error", shown))
        {
            io_debugf("Fatal error applet shown");
            application_force_exit();
            svcExitProcess(); // For good measure but likely to be optimized out
        }
    }

    // Applet mode / error applet unavailable: draw the message on the framebuffer overlay.
    // overlay_error saves/restores the stdio devoptabs, so it works with redirected stdio.
    if (overlay_error("Fatal error", shown, "Press + to exit (details in the launcher log)"))
    {
        input_ensure_init();
        while (appletMainLoop())
        {
            padUpdate(&pad);
            u64 kDown = padGetButtonsDown(&pad);
            if (kDown & (HidNpadButton_Plus | HidNpadButton_Minus))
                break;
            svcSleepThread(16000000ULL);
        }
        overlay_end();
        application_force_exit();
        svcExitProcess();
    }

    // Last resort: print to the console when stdio is not redirected, and wait a bounded
    // time for + / - so a failed overlay never leaves the user on an endless black screen.
    if (!io_has_stdio_redirection())
        console_ensure_init();
    io_debugf("Press + to exit");
    input_ensure_init();

    u64 start = svcGetSystemTick();
    const u64 timeout_ticks = 19200ULL * 15000ULL; // 15 s
    while (appletMainLoop() && svcGetSystemTick() - start < timeout_ticks)
    {
        padUpdate(&pad);
        u64 kDown = padGetButtonsDown(&pad);
        if (kDown & (HidNpadButton_Plus | HidNpadButton_Minus))
            break;
        if (using_console)
            consoleUpdate(NULL);
        else
            svcSleepThread(1000000);
    }

    application_force_exit();
    svcExitProcess();
}

void on_mono_log(const char *log_domain, const char *log_level, const char *message, mono_bool fatal, void *user_data)
{
    (void)user_data;
    const char *domain = log_domain != NULL ? log_domain : "mono";
    const char *level = log_level != NULL ? log_level : "";
    const char *msg = message != NULL ? message : "(no message)";

    if (g_config.mono_runtime_logging)
        io_debugf("%s %s %s", domain, level, msg);

    if (fatal)
    {
        io_debugf("Fatal error in Mono (%s %s)", domain, level);
        fatal_error(msg);
    }
}

/* Best-effort description of an exception class without invoking any managed
 * code (ToString/getters/allocation): used when formatting itself failed. */
static void mono_exception_class_name(MonoObject *obj, char *out, size_t cap)
{
    if (cap == 0)
        return;
    out[0] = '\0';
    if (obj == NULL)
        return;
    MonoClass *klass = mono_object_get_class(obj);
    if (klass == NULL)
        return;
    const char *ns = mono_class_get_namespace(klass);
    const char *name = mono_class_get_name(klass);
    if (name == NULL)
        name = "?";
    if (ns != NULL && ns[0] != '\0')
        (void)snprintf(out, cap, "%s.%s", ns, name);
    else
        (void)snprintf(out, cap, "%s", name);
}

void Mono_unhandledExceptionHook(MonoObject *exc, void *user_data)
{
    (void)user_data;
    io_debugf("--- Unhandled exception ---");

    if (exc == NULL)
    {
        fatal_error("Unhandled exception (null exception object)");
        return;
    }

    char original_name[192];
    mono_exception_class_name(exc, original_name, sizeof(original_name));

    /* StackOverflowException: calling ToString() would push more frames onto
     * the exhausted managed stack; format a fixed message from the class name. */
    if (strstr(original_name, "StackOverflowException") != NULL)
    {
        fatal_error("System.StackOverflowException: The requested operation caused a stack overflow.");
        return;
    }
    /* OutOfMemoryException: ToString()/mono_string_to_utf8 may allocate and
     * re-enter the OOM path; report the class without managed code. */
    if (strstr(original_name, "OutOfMemoryException") != NULL)
    {
        fatal_error("System.OutOfMemoryException: Insufficient memory to continue execution.");
        return;
    }

    /* mono_object_to_string(exc, NULL) raises a managed exception (fatally) when
     * ToString() throws. Passing an out slot makes it a non-throwing try:
     * it returns NULL and sets nested_exc instead of unwinding into an unhandled
     * exception handler that may itself fail under OOM/stack pressure. */
    MonoObject *nested_exc = NULL;
    MonoString *exc_str = mono_object_to_string(exc, &nested_exc);
    char *exc_cstr = NULL;
    if (exc_str != NULL && nested_exc == NULL)
    {
        MonoError error;
        mono_error_init(&error);
        char *utf8 = mono_string_to_utf8_checked(exc_str, &error);
        if (mono_error_ok(&error) && utf8 != NULL)
        {
            exc_cstr = utf8; /* freed with mono_free() */
        }
        else
        {
            const char *err_msg = !mono_error_ok(&error) ? mono_error_get_message(&error) : NULL;
            io_debugf("Mono_unhandledExceptionHook: ToString() text conversion failed (%s)",
                      err_msg != NULL ? err_msg : "unknown error");
            if (utf8 != NULL)
                mono_free(utf8);
            mono_error_cleanup(&error);
        }
    }

    if (exc_cstr != NULL)
    {
        fatal_error(exc_cstr);
        mono_free(exc_cstr);
        return;
    }

    {
        char msg[512];
        if (nested_exc != NULL)
        {
            char nested_name[128];
            mono_exception_class_name(nested_exc, nested_name, sizeof(nested_name));
            (void)snprintf(msg, sizeof(msg),
                "Unhandled exception %s; formatting it threw %s.",
                original_name[0] != '\0' ? original_name : "(unknown type)",
                nested_name[0] != '\0' ? nested_name : "(unknown exception)");
        }
        else
        {
            (void)snprintf(msg, sizeof(msg),
                "Unhandled exception %s (ToString() returned no usable text).",
                original_name[0] != '\0' ? original_name : "(unknown type)");
        }
        fatal_error(msg);
    }
}

static char *inf_dup_unquote(const char *input)
{
    char* duplicate = io_strdup(input);    
    if (!duplicate)
    return NULL;
    
    char *s = duplicate;
    int l = strlen(s);
    if (l && s[0] == s[l - 1] && (s[0] == '\'' || s[0] == '"'))
    {
        s[l - 1] = '\0';
        s++;
    }

    // Return a string that is safe to free
    char* res = io_strdup(s);
    free(duplicate);

    return res;
}

static const char *ini_skip_ws(const char *s)
{
    while (s != NULL && isspace((unsigned char)*s))
        s++;
    return s;
}

/* Parse the common boolean spellings: true/1/yes/on vs false/0/no/off/empty,
 * case-insensitive, whitespace and surrounding quotes ignored. */
static bool ini_bool(const char *value)
{
    if (value == NULL)
        return false;
    const char *start = ini_skip_ws(value);
    size_t len = strlen(start);
    while (len > 0 && isspace((unsigned char)start[len - 1]))
        len--;
    if (len >= 2 && (start[0] == '"' || start[0] == '\'') && start[len - 1] == start[0])
    {
        start++;
        len -= 2;
        while (len > 0 && isspace((unsigned char)start[len - 1]))
            len--;
    }
    char tmp[16];
    if (len >= sizeof(tmp))
        return false;
    for (size_t i = 0; i < len; i++)
        tmp[i] = (char)tolower((unsigned char)start[i]);
    tmp[len] = '\0';
    return strcmp(tmp, "true") == 0 || strcmp(tmp, "1") == 0
        || strcmp(tmp, "yes") == 0 || strcmp(tmp, "on") == 0;
}

static bool ini_names_equal(const char *a, const char *b)
{
    if (a == NULL || b == NULL)
        return false;
    while (*a != '\0' && *b != '\0')
    {
        if (tolower((unsigned char)*a++) != tolower((unsigned char)*b++))
            return false;
    }
    return *a == '\0' && *b == '\0';
}

/* Replace *dst with a fresh copy of value (freeing a previous duplicate key's value). */
static int ini_set_string(char **dst, const char *value)
{
    char *copy = inf_dup_unquote(value);
    if (copy == NULL)
        return 0;
    free(*dst);
    *dst = copy;
    return 1;
}

static int handle_ini_line(void *user, const char *section, const char *name, const char *value)
{
    struct AppConfiguration *pconfig = (struct AppConfiguration *)user;

#define MATCH(s, n) (ini_names_equal(section, s) && ini_names_equal(name, n))

    if (MATCH("mono", "runtime_logging"))
        pconfig->mono_runtime_logging = ini_bool(value);
    else if (MATCH("mono", "logging"))
        pconfig->mononx_logging = ini_bool(value);
    else if (MATCH("mono", "icu"))
        return ini_set_string(&pconfig->icudata_path, value);
    else if (MATCH("mono", "assembly_dir"))
        return ini_set_string(&pconfig->assembly_dir, value);
    else if (MATCH("mono", "config_dir"))
        return ini_set_string(&pconfig->config_dir, value);
    else if (MATCH("mono", "default_assembly"))
        return ini_set_string(&pconfig->default_assembly, value);
    else if (MATCH("mono", "enable_debug_server"))
        pconfig->enable_debug_server = ini_bool(value);
    else if (MATCH("mono", "env"))
        return ini_set_string(&pconfig->mono_env, value);
    else if (MATCH("nx", "svc_io_redirect"))
        pconfig->svc_io_redirect = ini_bool(value);
    else if (MATCH("nx", "udp_io_redirect"))
        return ini_set_string(&pconfig->udp_io_redirect, value);
    else if (MATCH("nx", "file_io_redirect"))
        return ini_set_string(&pconfig->file_io_redirect, value);
    else if (MATCH("nx", "force_console_init"))
        pconfig->force_console_init = ini_bool(value);
    else if (MATCH("nx", "exit_process_on_end"))
        pconfig->exit_process_on_end = ini_bool(value);
    else if (MATCH("nx", "force_full_application"))
        pconfig->force_full_application = ini_bool(value);
    else
    {
        return 0; /* unknown section/name, error (logged by application_initialize) */
    }

#undef MATCH

    return 1;
}

static char *env_trim(char *s)
{
    while (*s != '\0' && isspace((unsigned char)*s))
        s++;
    size_t len = strlen(s);
    while (len > 0 && isspace((unsigned char)s[len - 1]))
        s[--len] = '\0';
    return s;
}

static bool env_key_valid(const char *key)
{
    if (key == NULL || key[0] == '\0')
        return false;
    unsigned char c = (unsigned char)key[0];
    if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_'))
        return false;
    for (const char *p = key + 1; *p != '\0'; p++)
    {
        c = (unsigned char)*p;
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'))
            return false;
    }
    return true;
}

/* Export [mono] env = KEY=VALUE;KEY2=VALUE2 before any native consumer (ICU, content case
 * index, managed host) reads the environment. Whitespace around items/key/value is ignored,
 * keys are validated, and values are never written to the SD launcher log. */
static void application_apply_mono_env(void)
{
    if (g_config.mono_env == NULL || g_config.mono_env[0] == '\0')
        return;
    char *copy = io_strdup(g_config.mono_env);
    if (copy == NULL)
    {
        io_debugf("stardewmapi-nx: env: out of memory parsing [mono] env");
        return;
    }
    char *item = copy;
    while (item != NULL && *item != '\0')
    {
        char *next = strchr(item, ';');
        if (next != NULL)
            *next++ = '\0';
        char *entry = env_trim(item);
        if (*entry != '\0')
        {
            char *eq = strchr(entry, '=');
            if (eq == NULL || eq == entry)
            {
                io_debugf("stardewmapi-nx: env: ignored item without KEY=VALUE");
            }
            else
            {
                *eq = '\0';
                char *key = env_trim(entry);
                char *val = env_trim(eq + 1);
                if (!env_key_valid(key))
                    io_debugf("stardewmapi-nx: env: ignored invalid variable name '%s'", key);
                else if (setenv(key, val, 1) != 0)
                    io_debugf("stardewmapi-nx: env %s: setenv failed (errno=%d)", key, errno);
                else
                    io_debugf("stardewmapi-nx: env %s=<set>", key);
            }
        }
        item = next;
    }
    free(copy);
}

// heap.c
extern void heap_debug();

bool application_initialize(const char* configFile)
{
    memset(&g_config, 0, sizeof(struct AppConfiguration));

    int parse_rc = ini_parse(configFile, handle_ini_line, &g_config);
    if (parse_rc < 0)
    {
        io_debugf("Can't load app config from %s", configFile);
        fatal_error("Can't load app config");
        return false;
    }
    
    AppletType at = appletGetAppletType();
    if (at != AppletType_Application && at != AppletType_SystemApplication)
        is_applet = true;

    // Do this early so IO redirection doesn't kick off and we're sure that we can show a console error message if needed.
    if (g_config.force_full_application)
    {
        if (is_applet)
        {
            fatal_error("This application can't run in applet mode. Relaunch with title takeover (Launch a game while pressing R).\n\n"
                "When this application is launched in applet mode via the album icon it can use less memory and this is not supported. Press R while launching a game from the home menu to start the homebrew menu in full application mode where all of the system memory is available.\n");

            return false;
        }
    }

    if (g_config.mono_runtime_logging)
        g_config.mononx_logging = true; // mononx_logging implies mono_runtime_logging

    if (g_config.force_console_init)
        console_ensure_init();
    
    // It's fine if this fails, the runtime has fallbacks for it.
    csrngInitialize();

    if (g_config.file_io_redirect)
    {
        // StardewMAPI-nx: file_io_redirect is a strftime template resolved once
        // per launch (e.g. .../logs/launcher/launcher-%Y%m%d-%H%M%S.log) so
        // every run writes a new dated log; a path without '%' is unchanged.
        char log_path[LOG_PATH_MAX];
        if (log_path_resolve(g_config.file_io_redirect, time(NULL), log_path, sizeof(log_path)) < 0)
        {
            io_debugf("Failed to expand file_io_redirect path: %s; logging to svc/debug output instead", g_config.file_io_redirect);
            (void)io_stdio_to_svc();
        }
        else if (io_stdio_to_file(log_path) < 0)
        {
            // Logging is diagnostic only: a full/read-only SD card must not block the game.
            io_debugf("Failed to redirect stdio to %s (errno=%d); logging to svc/debug output instead", log_path, errno);
            (void)io_stdio_to_svc();
        }
        else
        {
            io_debugf("stardewmapi-nx: log file %s", log_path);
        }
    }
    else if (g_config.udp_io_redirect)
    {
        socket_esnure_init_thread_safe();
        if (io_stdio_to_udp(g_config.udp_io_redirect, 9999) < 0)
        {
            io_debugf("Failed to redirect stdio to udp; continuing without redirection");
            (void)io_stdio_to_svc();
        }
    }
    else if (g_config.svc_io_redirect)
    {
        if (io_stdio_to_svc() < 0)
        {
            fatal_error("Failed to redirect stdio to svc");
            return false;
        }
    }

    if (parse_rc > 0)
        io_debugf("stardewmapi-nx: aot_config.ini: ignored or invalid line(s) (first at line %d); check key names and line length", parse_rc);

    heap_debug();

    if (!g_config.config_dir || !g_config.assembly_dir || !g_config.icudata_path)
    {
        fatal_error("Some paths are missing from the config file");
        return false;
    }

    // Export [mono] env before ICU init / content case index / mono_jit_init so native and
    // managed consumers all see the same values ([mono] env overrides managed.env and defaults).
    application_apply_mono_env();

    if (!io_init_libicu(g_config.icudata_path, g_config.mononx_logging))
    {
        fatal_error("Libicu init failed");
        return false;
    }

    mono_set_dirs(g_config.assembly_dir, g_config.config_dir);

    if (g_config.enable_debug_server)
    {
        char* options[] = {
            "--debugger-agent=transport=dt_socket,server=y,address=0.0.0.0:55555"
        };

        socket_esnure_init_thread_safe();

        io_debugf("Debug server enabled on 0.0.0.0:55555 connect to resmue execution.");
        
        mono_jit_parse_options (1, options);
		mono_debug_init (MONO_DEBUG_FORMAT_MONO);
    }

    return true;
}

void application_configure_mono()
{
    // [mono] env was already exported by application_apply_mono_env() during
    // application_initialize() (before ICU / content index / managed host consumers).

    // Always install the Mono log handler so g_error/g_assert/fatal traces go
    // through on_mono_log -> fatal_error() (error applet / overlay + flushed
    // launcher log) even when runtime_logging=false. The default Mono logger
    // prints only to stdout and calls abort() on G_LOG_LEVEL_ERROR, which
    // bypasses fatal_error() and loses the buffered RAM log.
    mono_trace_set_log_handler(on_mono_log, NULL);
    if (g_config.mono_runtime_logging)
    {
        // Verbose diagnostic tracing (mono_trace_log) is opt-in; fatal messages
        // are delivered by the handler regardless of mask/level.
        mono_trace_set_mask_string("all");
        mono_trace_set_level_string("debug");
    }

#if !DLSHIM_DISABLE
    mono_dl_fallback_register(dlshim_loadLibrary, dlshim_getSymbol, dlshim_closeLibrary, NULL);
#else
    #pragma message("dlshim disabled, make sure to build mono with direct-pinvoke for static linking of all extern functions")
#endif

    mono_install_unhandled_exception_hook(Mono_unhandledExceptionHook, NULL);
}

void application_terminate()
{
    application_terminate_code(0);
}

void application_terminate_code(int code)
{
    io_debugf("Terminating application (exit code %d)", code);

    // These symbols are defined in mono and needed to clean up our hacks needed to get it to work on switch.
    extern void mono_nx_jit_force_dispose(void);
    mono_nx_jit_force_dispose();

    extern void mono_nx_fakemmap_release(void);
    mono_nx_fakemmap_release();
    
    csrngExit();
    
    io_stdio_finish();

    socket_terminate();

    console_dispose();

    io_dispose_libicu();

    if (g_config.icudata_path) free(g_config.icudata_path);
    if (g_config.assembly_dir) free(g_config.assembly_dir);
    if (g_config.config_dir) free(g_config.config_dir);
    if (g_config.default_assembly) free(g_config.default_assembly);
    if (g_config.udp_io_redirect) free(g_config.udp_io_redirect);
    if (g_config.file_io_redirect) free(g_config.file_io_redirect);
    if (g_config.mono_env) free(g_config.mono_env);

    if (g_config.exit_process_on_end) 
    {
        application_force_exit_code(code);
    }
}

// Internal libnx symbol
u32 __nx_applet_exit_mode = 0;

void application_force_exit()
{
    application_force_exit_code(0);
}

void application_force_exit_code(int code)
{
    // This forces libnx to always use applet exit + svcExitProcess
    // Just calling svcExitProcess() will show an application error message while this exits "cleanly"
    __nx_applet_exit_mode = 1;
    // Flush buffered launcher log lines: the libnx exit path does not run atexit()
    // and the background writer thread may not get another 100 ms tick.
    io_log_flush();
    // Terminate cleanly-enough, propagating a failure exit code to the caller
    exit(code);
}

// Required by our mono build and called by System.Environment.Exit() in C#
void mono_nx_exit(int code)
{
    io_debugf("mono_nx_exit(%d)", code);
    application_force_exit_code(code);
}

void application_chdir_to_assembly(const char* path)
{
    int dirlen = strlen(path);
    if (dirlen < 2)
        return;
    
    char* dir = io_strdup(path);

    bool found = false;
    for (int i = dirlen - 1; i >= 0; i--)
    {
        if (dir[i] == '/')
        {
            // Avoid doing "/test" -> ""
            if (i == 0)
                dir[1] = '\0';
            else 
                dir[i] = '\0';
            
            found = true;
            break;
        }
    }

    if (found)
    {    
        io_debugf("chdir(%s)", dir);
        chdir(dir);
    }

    free(dir);
}
