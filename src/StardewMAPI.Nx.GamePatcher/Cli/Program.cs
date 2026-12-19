namespace StardewMAPI.Nx.GamePatcher.Cli;

/// <summary>Entry point of the game patcher command line tool.</summary>
public static class Program
{
    /// <summary>Runs the CLI with <paramref name="args"/> and returns the process exit code.</summary>
    public static int Main(string[] args) => CliApplication.Execute(args, Console.Out, Console.Error);
}
