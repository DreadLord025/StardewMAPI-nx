using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Cli;

internal static class Program
{
    public static int Main(string[] args) => AnalyzerCli.Run(args, Console.Out, Console.Error);
}
