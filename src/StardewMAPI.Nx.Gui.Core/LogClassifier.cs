using System.Globalization;
using System.Text.RegularExpressions;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>Visual category of one log line.</summary>
public enum LogLineKind
{
    None,
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// Heuristic classifier for CLI/GUI log lines. Precedence is Error &gt; Warning &gt; Success &gt; Info
/// (None is only for blank lines). ANSI escape sequences are stripped before matching.
/// <para>Rules (case-insensitive unless noted):</para>
/// <list type="bullet">
/// <item>Error: words <c>error</c>, <c>fail</c>/<c>failed</c>/<c>failure</c>, <c>fatal</c>, <c>panic</c>,
/// <c>abort</c>/<c>aborted</c>/<c>aborting</c>, <c>traceback</c>, <c>success=false</c>, ✗/✘/✖; CamelCase
/// <c>*Exception</c>/<c>*Error</c> type names (case-sensitive suffix); a non-zero exit/return code
/// (<c>exit code N</c>, <c>exited with code N</c>); .NET/Java/Python-style stack frames
/// (<c>   at Foo.Bar(...)</c>, <c>at Foo.Bar in file:line N</c>); and — while inside an error block —
/// indented continuation frames (<c>   at Foo.Bar</c>, <c>File "x", line N</c>, <c>---></c>,
/// <c>Caused by:</c>, <c>--- End of ... stack trace ---</c>).</item>
/// <item>Warning: <c>warn</c>/<c>warns</c>/<c>warning</c>/<c>warnings</c>, <c>skip</c>/<c>skipped</c>/<c>skipping</c>,
/// <c>unsupported</c>, <c>deprecated</c>/<c>deprecation</c>, <c>retry</c>/<c>retrying</c>/<c>retried</c>,
/// <c>missing optional</c>, <c>not found</c>, <c>not applied/built/copied/passed/verified/complete(d)/ok</c>,
/// <c>verified=false</c>.</item>
/// <item>Success: <c>ok</c>, <c>success</c>/<c>successful</c>/<c>successfully</c>, <c>succeed</c>/<c>succeeded</c>,
/// <c>complete</c>/<c>completed</c>, <c>done</c>, <c>finished</c>, <c>passed</c>, <c>verified</c>,
/// <c>applied</c>, <c>built</c>, <c>copied</c>, ✓/✔, exit code 0, <c>success=true</c>.</item>
/// <item>Zero-count phrases such as <c>0 errors</c>, <c>0 warnings</c>, <c>0 failed</c>, <c>no failures</c>,
/// <c>errors=0</c> are neutralized first so summaries like "0 errors, 0 warnings" stay neutral, and
/// "87 passed, 0 failed" is a success rather than an error.</item>
/// </list>
/// <para>Known limits: the heuristic matches words anywhere in a line, so an ordinary message that
/// literally contains "error" or "failed" is colored accordingly; CamelCase identifiers such as
/// <c>ErrorHandler</c> are not matched by the word rules.</para>
/// </summary>
public sealed class LogClassifier
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex AnsiRegex = new(@"\x1B\[[0-9;?]*[A-Za-z]", Options);

    private static readonly Regex ZeroCountRegex = new(
        @"(?i)\b(?:0|no)\s+(?:errors?|warnings?|fails?|failed|failures?|exceptions?)\b|\b(?:errors?|warnings?|failures?|exceptions?)\s*[:=]\s*0\b",
        Options);

    private static readonly Regex ErrorWordRegex = new(
        @"(?i)(?:\berror\b|\bexception\b|\bfail(?:ed|ure)?\b|\bfatal\b|\bpanic\b|\babort(?:ed|ing)?\b|\btraceback\b|\bsuccess\s*[:=]\s*false\b|✗|✘|✖)",
        Options);

    // Case-sensitive on purpose: matches CamelCase type names like NullReferenceException / ValueError
    // without matching lowercase text such as "error" (covered by ErrorWordRegex) or "ErrorHandler".
    private static readonly Regex ExceptionTypeRegex = new(@"(?:Exception|Error)\b", Options);

    private static readonly Regex ExitCodeRegex = new(
        @"(?i)\bexit(?:ed)?(?:\s+with)?\s+(?:exit\s+)?code\s+(-?\d+)\b",
        Options);

    private static readonly Regex StackFrameRegex = new(
        @"^\s+at\s+(?:[^\s(]+\s*\(|[^\s(]+\s+in\s+\S+:\s*line\s+\d+)",
        Options);

    private static readonly Regex ErrorContextLineRegex = new(
        @"^\s*(?:at\s+\S+|File "".*"", line \d+|--->|Caused by:|During handling of the above exception|The above exception was the direct cause|---+\s*End of .*stack trace)",
        Options);

    private static readonly Regex WarningRegex = new(
        @"(?i)(?:\bwarn(?:ing)?s?\b|\bskip(?:ped|ping)?\b|\bunsupported\b|\bdeprecat(?:ed|ion)\b|\bretr(?:y|ies|ied|ying)\b|\bmissing\s+optional\b|\bnot\s+found\b|\bnot\s+(?:applied|built|copied|passed|verified|complete|completed|ok)\b|\bverified\s*[:=]\s*false\b)",
        Options);

    private static readonly Regex SuccessRegex = new(
        @"(?i)(?:\bok\b|\bsuccess(?:ful|fully)?\b|\bsucceed(?:ed|s)?\b|\bcompleted?\b|\bdone\b|\bfinished\b|\bpassed\b|\bverified\b|\bapplied\b|\bbuilt\b|\bcopied\b|✓|✔)",
        Options);

    private bool _inErrorBlock;

    /// <summary>Stateless classification (no stack-frame continuation context).</summary>
    public static LogLineKind Classify(string? line) => ClassifyCore(StripAnsi(line), inErrorBlock: false);

    /// <summary>
    /// Stateful classification: while the previous line classified as Error, indented stack-frame
    /// continuation lines (<c>   at ...</c>, Python <c>File "...", line N</c>, <c>---></c>, ...) are
    /// also Error even without parentheses.
    /// </summary>
    public LogLineKind ClassifyStateful(string? line)
    {
        var stripped = StripAnsi(line);
        if (string.IsNullOrWhiteSpace(stripped))
        {
            _inErrorBlock = false;
            return LogLineKind.None;
        }

        var kind = ClassifyCore(stripped, _inErrorBlock);
        _inErrorBlock = kind == LogLineKind.Error;
        return kind;
    }

    /// <summary>Clears the error-block continuation state (e.g. when the log is cleared).</summary>
    public void Reset() => _inErrorBlock = false;

    public static string StripAnsi(string? line) =>
        string.IsNullOrEmpty(line) ? string.Empty : AnsiRegex.Replace(line, string.Empty);

    private static LogLineKind ClassifyCore(string stripped, bool inErrorBlock)
    {
        var trimmed = stripped.Trim();
        if (trimmed.Length == 0)
        {
            return LogLineKind.None;
        }

        var normalized = ZeroCountRegex.Replace(trimmed, " ");
        var exitMatch = ExitCodeRegex.Match(normalized);
        long exitCode = 0;
        var hasExitCode = exitMatch.Success
            && long.TryParse(exitMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out exitCode);

        if (ErrorWordRegex.IsMatch(normalized)
            || ExceptionTypeRegex.IsMatch(normalized)
            || (hasExitCode && exitCode != 0)
            || StackFrameRegex.IsMatch(stripped)
            || (inErrorBlock && ErrorContextLineRegex.IsMatch(stripped)))
        {
            return LogLineKind.Error;
        }

        if (WarningRegex.IsMatch(normalized))
        {
            return LogLineKind.Warning;
        }

        if (hasExitCode || SuccessRegex.IsMatch(normalized))
        {
            return LogLineKind.Success;
        }

        return LogLineKind.Info;
    }
}
