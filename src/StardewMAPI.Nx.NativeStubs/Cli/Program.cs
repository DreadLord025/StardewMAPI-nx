namespace StardewMAPI.Nx.NativeStubs.Cli;

/// <summary>Entry point of the native P/Invoke stub command line tool.</summary>
public static class Program
{
    /// <summary>Runs the CLI with <paramref name="args"/> and returns the process exit code.</summary>
    /// <param name="args">Command line arguments.</param>
    /// <returns>Process exit code.</returns>
    public static int Main(string[] args) => CliApplication.Execute(args, Console.Out, Console.Error);
}
