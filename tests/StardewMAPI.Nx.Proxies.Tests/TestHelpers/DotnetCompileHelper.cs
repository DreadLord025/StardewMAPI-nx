using System.Diagnostics;
using System.Security;

namespace StardewMAPI.Nx.Proxies.Tests;

/// <summary>Outcome of a fixture project compilation.</summary>
internal sealed record CompileOutcome(bool Success, int ExitCode, string Output, string? AssemblyPath);

/// <summary>Compiles a generated proxy source file against stub/fixture references with <c>dotnet build</c>.</summary>
internal static class DotnetCompileHelper
{
    public static async Task<CompileOutcome> CompileAsync(
        string workDirectory,
        string assemblyName,
        string source,
        IReadOnlyList<string> referencePaths,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? assemblyAliases = null)
    {
        Directory.CreateDirectory(workDirectory);
        string sourcePath = Path.Combine(workDirectory, "GeneratedApiProxies.g.cs");
        string projectPath = Path.Combine(workDirectory, assemblyName + ".csproj");
        File.WriteAllText(sourcePath, source, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(projectPath, RenderProject(assemblyName, referencePaths, assemblyAliases), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add(projectPath);
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("Release");
        startInfo.ArgumentList.Add("-nologo");
        startInfo.ArgumentList.Add("-v:minimal");

        using Process process = new() { StartInfo = startInfo };
        process.Start();
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }

            throw;
        }

        string output = (await stdoutTask.ConfigureAwait(false)) + (await stderrTask.ConfigureAwait(false));
        string expectedAssembly = Path.Combine(workDirectory, "bin", "Release", "net8.0", assemblyName + ".dll");
        bool success = process.ExitCode == 0 && File.Exists(expectedAssembly);
        return new CompileOutcome(success, process.ExitCode, output.Trim(), success ? expectedAssembly : null);
    }

    private static string RenderProject(string assemblyName, IReadOnlyList<string> referencePaths, IReadOnlyDictionary<string, string>? assemblyAliases)
    {
        var builder = new System.Text.StringBuilder();
        builder.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\n");
        builder.Append("  <PropertyGroup>\n");
        builder.Append("    <TargetFramework>net8.0</TargetFramework>\n");
        builder.Append("    <LangVersion>latest</LangVersion>\n");
        builder.Append("    <Nullable>enable</Nullable>\n");
        builder.Append("    <ImplicitUsings>disable</ImplicitUsings>\n");
        builder.Append("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>\n");
        builder.Append("    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>\n");
        builder.Append("    <GenerateDocumentationFile>false</GenerateDocumentationFile>\n");
        builder.Append("    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n");
        builder.Append("    <Deterministic>true</Deterministic>\n");
        builder.Append("    <AssemblyName>").Append(SecurityElement.Escape(assemblyName)).Append("</AssemblyName>\n");
        builder.Append("  </PropertyGroup>\n");
        builder.Append("  <ItemGroup>\n");
        builder.Append("    <Compile Include=\"GeneratedApiProxies.g.cs\" />\n");
        for (int i = 0; i < referencePaths.Count; i++)
        {
            string path = referencePaths[i];
            string name = Path.GetFileNameWithoutExtension(path);
            builder.Append("    <Reference Include=\"").Append(SecurityElement.Escape(name + i)).Append("\">\n");
            builder.Append("      <HintPath>").Append(SecurityElement.Escape(path)).Append("</HintPath>\n");
            if (assemblyAliases is not null && assemblyAliases.TryGetValue(name, out string? alias))
                builder.Append("      <Aliases>global,").Append(SecurityElement.Escape(alias)).Append("</Aliases>\n");
            builder.Append("      <Private>false</Private>\n");
            builder.Append("    </Reference>\n");
        }

        builder.Append("  </ItemGroup>\n");
        builder.Append("</Project>\n");
        return builder.ToString();
    }
}
