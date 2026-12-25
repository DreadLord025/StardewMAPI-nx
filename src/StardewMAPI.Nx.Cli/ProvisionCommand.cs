namespace StardewMAPI.Nx.Cli;

/// <summary>
/// <c>stardewmapi-nx provision</c> (alias <c>setup</c>) and the automatic provisioning hook used
/// before <c>doctor</c>/<c>build</c>: detects and auto-provisions the missing host tools into the
/// portable per-user data directory. Logs always go to the supplied diagnostics writer (stderr in
/// the CLI) so JSON output on stdout stays clean.
/// </summary>
internal static class ProvisionCommand
{
    public static async Task<ProvisionOutcome> ExecuteAsync(
        CommandOptions options,
        TextWriter diagnostics,
        CancellationToken ct,
        bool needContainer = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var dryRun = string.Equals(options.Command, "provision", StringComparison.Ordinal) && options.DryRun;
        return await ToolProvisioner.RunAsync(
            RepoLocator.FindRepositoryRoot(),
            dryRun,
            needContainer,
            diagnostics,
            ct).ConfigureAwait(false);
    }
}
