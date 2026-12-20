using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace StardewMAPI.Nx.ContentReaders;

/// <summary>Result of compiling the emitted <c>ContentReaders.csproj</c> into <c>ContentReaders.dll</c>.</summary>
public sealed record ContentReadersCompileResult
{
    /// <summary>Gets a value indicating whether the build exited with code 0 and produced the expected assembly.</summary>
    public bool Success { get; init; }

    /// <summary>Gets the process exit code, or <c>-1</c> when the build could not be started.</summary>
    public int ExitCode { get; init; }

    /// <summary>Gets the captured build output (stdout and stderr, <c>\n</c> line endings).</summary>
    public string Output { get; init; } = string.Empty;

    /// <summary>Gets the absolute path of the assembly copied next to the project, when the build succeeded; otherwise <see langword="null"/>.</summary>
    public string? AssemblyPath { get; init; }

    /// <summary>Gets the assembly size in bytes, when the build succeeded.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Gets the lowercase SHA-256 hash of the assembly bytes, when the build succeeded.</summary>
    public string? Sha256 { get; init; }
}

/// <summary>Invokes <c>dotnet build</c> on the emitted <c>ContentReaders.csproj</c> and copies the assembly to the output directory.</summary>
public static class ContentReadersProjectBuilder
{
    /// <summary>Returns the path of the built assembly inside the emitted project's <c>bin</c> folder.</summary>
    /// <param name="projectPath">The absolute path of <c>ContentReaders.csproj</c>.</param>
    /// <param name="targetFramework">The project target framework.</param>
    /// <param name="assemblyName">The project assembly name.</param>
    /// <param name="configuration">The build configuration (default <c>Release</c>).</param>
    /// <returns>The expected built assembly path.</returns>
    public static string GetExpectedAssemblyPath(string projectPath, string targetFramework, string assemblyName, string configuration = "Release")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFramework);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);
        string projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? Environment.CurrentDirectory;
        return Path.Combine(projectDirectory, "bin", configuration.Trim(), targetFramework.Trim(), assemblyName.Trim() + ".dll");
    }

    /// <summary>
    /// Runs <c>dotnet build</c> on <paramref name="projectPath"/> (Release by default) and, on success, copies the built
    /// assembly next to the project as <c>&lt;assemblyName&gt;.dll</c>.
    /// </summary>
    /// <param name="projectPath">The absolute path of <c>ContentReaders.csproj</c>.</param>
    /// <param name="targetFramework">The project target framework.</param>
    /// <param name="assemblyName">The project assembly name.</param>
    /// <param name="configuration">The build configuration (default <c>Release</c>).</param>
    /// <returns>The compile result including the copied assembly path, size and SHA-256.</returns>
    public static ContentReadersCompileResult Compile(string projectPath, string targetFramework, string assemblyName, string configuration = "Release")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFramework);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);

        string fullProjectPath = Path.GetFullPath(projectPath);
        if (!File.Exists(fullProjectPath))
        {
            return new ContentReadersCompileResult { Success = false, ExitCode = -1, Output = $"Project file not found: {fullProjectPath}" };
        }

        string projectDirectory = Path.GetDirectoryName(fullProjectPath) ?? Environment.CurrentDirectory;
        string expectedAssembly = GetExpectedAssemblyPath(fullProjectPath, targetFramework, assemblyName, configuration);

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = projectDirectory,
        };
        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add(fullProjectPath);
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(configuration.Trim());
        startInfo.ArgumentList.Add("--nologo");
        startInfo.ArgumentList.Add("-v:minimal");

        string output;
        int exitCode;
        try
        {
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                return new ContentReadersCompileResult { Success = false, ExitCode = -1, Output = "Failed to start the 'dotnet' process." };
            }

            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            exitCode = process.ExitCode;
            output = Normalize(stdout.GetAwaiter().GetResult()) + Normalize(stderr.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new ContentReadersCompileResult { Success = false, ExitCode = -1, Output = $"Failed to run 'dotnet build': {ex.Message}" };
        }

        if (exitCode != 0 || !File.Exists(expectedAssembly))
        {
            return new ContentReadersCompileResult
            {
                Success = false,
                ExitCode = exitCode,
                Output = output,
            };
        }

        try
        {
            string destination = Path.Combine(projectDirectory, Path.GetFileName(expectedAssembly));
            File.Copy(expectedAssembly, destination, overwrite: true);
            byte[] bytes = File.ReadAllBytes(destination);
            return new ContentReadersCompileResult
            {
                Success = true,
                ExitCode = exitCode,
                Output = output,
                AssemblyPath = destination,
                SizeBytes = bytes.LongLength,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new ContentReadersCompileResult
            {
                Success = false,
                ExitCode = exitCode,
                Output = output + $"\nFailed to copy the built assembly: {ex.Message}\n",
            };
        }
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
