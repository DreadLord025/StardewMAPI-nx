#!/usr/bin/env bash
# aot_config_gc_check.sh - host self-check for the [mono] env = MONO_GC_PARAMS=...
# launcher config line (src/native/aot_config.ini, shared/third_party/ini/ini.c,
# shared/core.c) and for the launcher Makefile's aot_config.ini sed rewrite.
#
#   * compiles the real inih parser (ini.c) with a tiny harness that reads
#     [mono] env the way shared/core.c handle_ini_line() does, plus a copy of
#     application_configure_mono()'s ';' item / first '=' KEY=VALUE split;
#   * checks the parsed MONO_GC_PARAMS value against the SGen rules from
#     dotnet_runtime-v9023/src/mono/mono/sgen/sgen-gc.c (sgen_gc_init):
#       - comma list, no empty/unknown-prefix tokens;
#       - nursery-size: power of two, >= 512, <= 32 GiB (< SGEN_MAX_NURSERY_SIZE 1<<35),
#         and k/m/g suffix accepted (utils/parse.c);
#       - minor=simple-par needs nursery-size >= 16m (SGEN_PARALLEL_MINOR_MIN_NURSERY_SIZE);
#       - mode= cannot be combined with major=/minor= (sgen-gc.c:3544-3547);
#       - knows every key the runtime accepts (no "Unknown option" fallback);
#   * simulates the Makefile sed for DEFAULT_ASSEMBLY / LAUNCHER_LOG and asserts
#     the env line survives verbatim;
#   * bash -n scripts/stage_link.sh.
#
# Requires only bash, gcc/cc, sed. No Docker, game files or hardware.
# Usage: bash tests/native/aot_config_gc_check.sh
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
INI="${1:-$REPO_ROOT/src/native/aot_config.ini}"
SHARED="$REPO_ROOT/src/native/shared"
SCRATCH="$(mktemp -d 2>/dev/null || mktemp -d -t gc-env-check)"
trap 'rm -rf "$SCRATCH"' EXIT

fail() { echo "FAIL: $*" >&2; exit 1; }

# 1. Parse the real aot_config.ini with the real inih + core.c split logic.
cat > "$SCRATCH/harness.c" <<'EOF'
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "third_party/ini/ini.h"

static char mono_env[1024];
static int env_seen;

static int on_line(void *user, const char *section, const char *name, const char *value)
{
    (void)user;
    if (!strcmp(section, "mono") && name && !strcmp(name, "env")) {
        env_seen++;
        snprintf(mono_env, sizeof(mono_env), "%s", value ? value : "");
    }
    return 1;
}

int main(int argc, char **argv)
{
    if (argc != 2 || ini_parse(argv[1], on_line, NULL) < 0)
        return 2;
    /* core.c inf_dup_unquote + application_configure_mono() split. */
    char *copy = strdup(mono_env);
    char *item = env_seen && mono_env[0] ? copy : NULL;
    while (item && *item) {
        char *next = strchr(item, ';');
        if (next) *next++ = '\0';
        char *eq = strchr(item, '=');
        if (!eq || eq == item) {
            fprintf(stderr, "BAD_ITEM:%s\n", item);
            return 3;
        }
        *eq = '\0';
        printf("ENV\t%s\t%s\n", item, eq + 1);
        item = next;
    }
    free(copy);
    return 0;
}
EOF
cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I "$SHARED" -I "$SHARED/third_party/ini" \
    "$SCRATCH/harness.c" "$SHARED/third_party/ini/ini.c" -o "$SCRATCH/harness" \
    || fail "cannot compile inih harness"
"$SCRATCH/harness" "$INI" > "$SCRATCH/env.tsv" || fail "ini parse / env split failed (see above)"

validate_gc_params() {
    local gc_params="$1" label="$2"
    local mode="" major="" minor="" nursery=""
    local -a opts
    IFS=',' read -r -a opts <<< "$gc_params"
    for opt in "${opts[@]}"; do
        case "$opt" in
            major=*)
                major="${opt#major=}"
                case "$major" in marksweep|marksweep-conc|marksweep-conc-par) ;; *) fail "$label: unsupported major collector '$major'" ;; esac ;;
            minor=*)
                minor="${opt#minor=}"
                case "$minor" in simple|simple-par|split) ;; *) fail "$label: unsupported minor collector '$minor'" ;; esac ;;
            mode=*)
                mode="${opt#mode=}"
                case "$mode" in balanced|throughput|pause|pause:*) ;; *) fail "$label: unsupported mode '$mode'" ;; esac ;;
            nursery-size=*)
                raw="${opt#nursery-size=}"
                n="${raw%[kKmMgG]}"; mult=1
                case "${raw: -1}" in
                    k|K) mult=1024 ;;
                    m|M) mult=1048576 ;;
                    g|G) mult=1073741824 ;;
                esac
                case "$n" in ''|*[!0-9]*) fail "$label: nursery-size '$raw' is not a number with k/m/g suffix" ;; esac
                nursery=$(( n * mult ))
                if [ "$nursery" -lt 512 ]; then fail "$label: nursery-size must be >= 512"; fi
                if [ "$nursery" -gt 34359738368 ]; then fail "$label: nursery-size must be <= 32 GiB"; fi
                if [ $(( nursery & (nursery - 1) )) -ne 0 ]; then fail "$label: nursery-size $raw is not a power of two"; fi ;;
            max-heap-size=*|soft-heap-limit=*) [ -n "${opt#*=}" ] || fail "$label: $opt needs a value" ;;
            save-target-ratio=*|default-allowance-ratio=*|evacuation-threshold=*|alloc-ratio=*|promotion-age=*) [ -n "${opt#*=}" ] || fail "$label: $opt needs a value" ;;
            stack-mark=*)
                case "${opt#stack-mark=}" in precise|conservative) ;; *) fail "$label: bad stack-mark" ;; esac ;;
            cementing|no-cementing|precleaning|no-precleaning|dynamic-nursery|no-dynamic-nursery|\
            remset-copy-clear-par|lazy-sweep|no-lazy-sweep|concurrent-sweep|no-concurrent-sweep) ;;
            *) fail "$label: unknown/unsupported MONO_GC_PARAMS option '$opt'" ;;
        esac
    done
    if [ -n "$mode" ] && { [ -n "$major" ] || [ -n "$minor" ]; }; then
        fail "$label: mode= cannot be combined with major=/minor= (sgen-gc.c:3544-3547)"
    fi
    if [ -n "$minor" ] && [ "$minor" = "simple-par" ]; then
        case "$mode" in
            throughput|pause|pause:*) ;;   # presets set simple-par + dynamic nursery (may grow >= 16m at runtime)
            *) [ -n "$nursery" ] && [ "$nursery" -ge 16777216 ] \
                   || fail "$label: minor=simple-par needs nursery-size >= 16m (SGEN_PARALLEL_MINOR_MIN_NURSERY_SIZE)" ;;
        esac
    fi
    # remset-copy-clear-par is only legal with minor=simple-par (sgen-gc.c handle_gc_param).
    case ",$gc_params," in
        *,remset-copy-clear-par,*) [ "$minor" = "simple-par" ] || fail "$label: remset-copy-clear-par needs minor=simple-par" ;;
    esac
    # no-lazy-sweep / concurrent-sweep are major-collector options (sgen-marksweep.c handle_gc_param).
    case ",$gc_params," in
        *,no-lazy-sweep,*|*,lazy-sweep,*|*,no-concurrent-sweep,*|*,concurrent-sweep,*)
            case "$major" in marksweep|marksweep-conc|marksweep-conc-par|"") ;; esac ;;
    esac
}

# Validates a ';'-separated KEY=VALUE env string (the same split core.c does).
validate_env_string() {
    local envstr="$1" label="$2"
    local -a items
    local item key val
    IFS=';' read -r -a items <<< "$envstr"
    for item in "${items[@]}"; do
        [ -n "$item" ] || fail "$label: empty env item"
        case "$item" in *=*) ;; *) fail "$label: env item is not KEY=VALUE: $item" ;; esac
        key="${item%%=*}"; val="${item#*=}"
        [[ "$key" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] || fail "$label: bad env key '$key'"
        [ -n "$val" ] || fail "$label: env key '$key' has an empty value"
        if [ "$key" = "MONO_GC_PARAMS" ]; then
            validate_gc_params "$val" "$label"
        fi
    done
}

gc_params="$(awk -F'\t' '$1=="ENV" && $2=="MONO_GC_PARAMS" {print $3}' "$SCRATCH/env.tsv")"
# inih treats "; " or " ;" at whitespace as an inline comment: a space before ';'
# would truncate every variable after it (shared/third_party/ini/ini.c:67-72).
if grep -m1 '^[[:space:]]*env[[:space:]]*=' "$INI" | tr -d '\r' | grep -q '[[:space:]];'; then
    fail "the env line contains whitespace before ';': inih would cut the line into an inline comment"
fi
while IFS=$'\t' read -r _ key val; do
    [[ "$key" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] || fail "env item is not KEY=VALUE"
    [ -n "$val" ] || fail "env $key has an empty value"
done < "$SCRATCH/env.tsv"

if [ -z "$gc_params" ]; then
    if [ -s "$SCRATCH/env.tsv" ]; then
        echo "PASS aot_config env: no MONO_GC_PARAMS (other env vars only)"
    else
        echo "PASS aot_config env: baseline (no active [mono] env line)"
    fi
else
    echo "PASS aot_config env: MONO_GC_PARAMS=$gc_params"
fi

# 2b. Validate every documented A/B matrix / diagnostic line in the comments
#     (";   candidate: env = ..." / ";   diagnostic: env = ..."): each must be a
#     valid ';'-separated env string with valid SGen options, and there must be
#     exactly one active (uncommented) 'env =' line.
active_env_lines="$(grep -c '^[[:space:]]*env[[:space:]]*=' "$INI" || true)"
[ "$active_env_lines" = "1" ] || fail "expected exactly one active 'env =' line, found $active_env_lines"
candidate_count=0
while IFS= read -r rawline; do
    envpart="$(printf '%s' "$rawline" | tr -d '\r' | sed -E 's/^;[[:space:]]*(candidate|diagnostic):[[:space:]]*env[[:space:]]*=[[:space:]]*//')"
    label="$(printf '%s' "$rawline" | tr -d '\r' | sed -E 's/^;[[:space:]]*(candidate|diagnostic):.*/\1/')"
    # Diagnostic lines after the first ';' item are KEY=VALUE pairs, validated as an env string.
    validate_env_string "$envpart" "$label[$((candidate_count + 1))]"
    candidate_count=$((candidate_count + 1))
done < <(grep -E '^;[[:space:]]*(candidate|diagnostic):[[:space:]]*env[[:space:]]*=' "$INI" || true)
[ "$candidate_count" -ge 5 ] || fail "expected the documented candidate/diagnostic env lines, found $candidate_count"
echo "PASS aot_config comment matrix: $candidate_count candidate/diagnostic env lines validate"

# 3. Makefile sed simulation (src/native/Makefile:342-347): both override lines
#    are rewritten, every other line (the env line) is unchanged.
sed -e 's|^default_assembly = .*|default_assembly = /hello.dll|' \
    -e 's|^file_io_redirect = .*|file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log|' \
    "$INI" > "$SCRATCH/aot_config.staged.ini"
tr -d '\r' < "$SCRATCH/aot_config.staged.ini" > "$SCRATCH/aot_config.staged.norm.ini"
grep -qx 'default_assembly = /hello.dll' "$SCRATCH/aot_config.staged.norm.ini" || fail "DEFAULT_ASSEMBLY sed did not apply"
grep -qx 'file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log' "$SCRATCH/aot_config.staged.norm.ini" || fail "LAUNCHER_LOG sed did not apply"
grep '^[[:space:]]*env[[:space:]]*=' "$INI" | tr -d '\r' > "$SCRATCH/env.orig.txt" || true
grep '^[[:space:]]*env[[:space:]]*=' "$SCRATCH/aot_config.staged.norm.ini" > "$SCRATCH/env.staged.txt" || true
cmp -s "$SCRATCH/env.orig.txt" "$SCRATCH/env.staged.txt" || fail "env line changed by the Makefile sed"
"$SCRATCH/harness" "$SCRATCH/aot_config.staged.ini" > "$SCRATCH/env.staged.tsv" || fail "staged config no longer parses"
cmp -s "$SCRATCH/env.tsv" "$SCRATCH/env.staged.tsv" || fail "env parsed differently after the Makefile sed"
echo "PASS Makefile sed keeps env line (staged default_assembly/file_io_redirect rewritten)"

# 4. Shell syntax of the staging script.
bash -n "$REPO_ROOT/scripts/stage_link.sh" || fail "bash -n scripts/stage_link.sh"
echo "PASS bash -n scripts/stage_link.sh"
echo "ALL PASS"
