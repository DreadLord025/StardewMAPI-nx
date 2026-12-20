namespace StardewMAPI.Nx.ContentReaders.Cli;

/// <summary>Process entry point for the content-reader generator CLI.</summary>
public static class Program
{
    /// <summary>Runs the CLI with the process console writers.</summary>
    /// <param name="args">The command line arguments.</param>
    /// <returns>The process exit code.</returns>
    public static int Main(string[] args) => CliApplication.Execute(args, Console.Out, Console.Error);
}
