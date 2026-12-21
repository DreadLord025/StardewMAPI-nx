using System.Text;

namespace StardewMAPI.Nx.Cli.Tests;

internal sealed record StageInvocation(string Name, IReadOnlyList<string> Arguments, string DefaultAssembly);

/// <summary>Writes fake <c>stage_*.sh</c> scripts that record their arguments and environment.</summary>
internal sealed class FakeStageScripts
{
    private readonly string _logPath;

    public FakeStageScripts(TemporaryDirectory temp, string relativeDirectory = "fake-scripts", string logName = "fake-scripts.log")
    {
        Directory = temp.CreateDirectory(relativeDirectory);
        _logPath = Path.Combine(temp.Path, logName);
    }

    public string Directory { get; }

    public string LogPath => _logPath;

    public FakeStageScripts WriteStage(string name, int exitCode = 0, string? body = null)
    {
        var log = ToBashPath(_logPath);
        var script = $$"""
            #!/usr/bin/env bash
            set -euo pipefail
            {
              printf 'stage={{name}}\n'
              printf 'args='
              for arg in "$@"; do printf '<%s>' "$arg"; done
              printf '\n'
              printf 'env.DEFAULT_ASSEMBLY=%s\n' "${DEFAULT_ASSEMBLY:-<unset>}"
            } >> '{{log}}'
            {{body ?? string.Empty}}
            exit {{exitCode}}
            """;
        File.WriteAllText(
            Path.Combine(Directory, $"stage_{name}.sh"),
            script.Replace("\r\n", "\n") + "\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return this;
    }

    public FakeStageScripts WriteAllStages(string? linkBody = null, string? packageBody = null, string? nspBody = null, params string[] skip)
    {
        foreach (var name in new[] { "prepare", "patch", "bake", "aot", "link", "package", "nsp" })
        {
            if (skip.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            var body = name switch
            {
                "link" => linkBody,
                "package" => packageBody,
                "nsp" => nspBody,
                _ => null,
            };
            WriteStage(name, body: body);
        }

        return this;
    }

    /// <summary>Bash body for a fake nsp stage that publishes a small NSP and nsp-manifest.json into <c>--out-dir</c>.</summary>
    public static string NspBody(string extra = "") =>
        $$"""
        nsp_args=("$@")
        out=""; ver="0.1.0"
        for ((i=0; i<${#nsp_args[@]}; i++)); do
          case "${nsp_args[$i]}" in
            --out-dir) out="${nsp_args[$((i+1))]}" ;;
            --version) ver="${nsp_args[$((i+1))]}" ;;
          esac
        done
        mkdir -p "$out"
        printf '0123456789abcdefNSP0fake' > "$out/StardewMAPI-nx-${ver}.nsp"
        printf '{"schema":"stardewmapi-nx.nsp/1","nsp":{"fileName":"StardewMAPI-nx-%s.nsp"} }\n' "$ver" > "$out/nsp-manifest.json"
        {{extra}}
        """;

    /// <summary>Bash body for a fake patch stage that records contentRoot in patch.json like stage_patch.sh.</summary>
    public static string PatchBody() =>
        $$"""
        patch_args=("$@")
        patch_workdir=""; patch_root=""
        for ((i=0; i<${#patch_args[@]}; i++)); do
          case "${patch_args[$i]}" in
            --workdir) patch_workdir="${patch_args[$((i+1))]}" ;;
            --content-root) patch_root="${patch_args[$((i+1))]}" ;;
          esac
        done
        mkdir -p "$patch_workdir/build/patch"
        patch_mode="skipped"; patch_root_json="null"
        if [[ -n "$patch_root" ]]; then
          patch_root_json="\"$patch_root\""
          case "$patch_root" in
            romfs:*) patch_mode="romfs" ;;
            *) patch_mode="custom" ;;
          esac
        fi
        printf '{"contentRoot":{"mode":"%s","root":%s} }\n' "$patch_mode" "$patch_root_json" > "$patch_workdir/build/patch/patch.json"
        """;

    public IReadOnlyList<StageInvocation> Invocations
    {
        get
        {
            var lines = ReadLog();
            var result = new List<StageInvocation>();
            for (var index = 0; index + 2 < lines.Count; index += 3)
            {
                if (!lines[index].StartsWith("stage=", StringComparison.Ordinal))
                {
                    continue;
                }

                var name = lines[index]["stage=".Length..];
                var arguments = ParseArguments(lines[index + 1]["args=".Length..]);
                var assembly = lines[index + 2]["env.DEFAULT_ASSEMBLY=".Length..];
                result.Add(new StageInvocation(name, arguments, assembly));
            }

            return result;
        }
    }

    public IReadOnlyList<string> RunOrder => Invocations.Select(static invocation => invocation.Name).ToArray();

    public StageInvocation? Find(string stage) => Invocations.FirstOrDefault(invocation => invocation.Name == stage);

    public void ResetLog()
    {
        if (File.Exists(_logPath))
        {
            File.Delete(_logPath);
        }
    }

    public IReadOnlyList<string> ReadLog() => File.Exists(_logPath) ? File.ReadAllLines(_logPath) : [];

    public static string ToBashPath(string path) => path.Replace('\\', '/');

    private static IReadOnlyList<string> ParseArguments(string raw)
    {
        var arguments = new List<string>();
        var start = 0;
        while (start < raw.Length)
        {
            var open = raw.IndexOf('<', start);
            if (open < 0)
            {
                break;
            }

            var close = raw.IndexOf('>', open + 1);
            if (close < 0)
            {
                break;
            }

            arguments.Add(raw[(open + 1)..close]);
            start = close + 1;
        }

        return arguments;
    }
}
