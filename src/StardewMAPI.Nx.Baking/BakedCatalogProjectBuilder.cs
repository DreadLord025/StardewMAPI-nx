using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using StardewMAPI.Nx.Baking.Internal;
using StardewMAPI.Nx.Proxies;

namespace StardewMAPI.Nx.Baking;

/// <summary>Emits the <c>BakedMods.csproj</c> project file and invokes <c>dotnet build</c> on it.</summary>
public static class BakedCatalogProjectBuilder
{
    private static readonly string[] AutoResolvedSiblingReferences =
    [
        "SMAPI.Toolkit.dll",
        "SMAPI.Toolkit.CoreInterfaces.dll",
        "Newtonsoft.Json.dll",
    ];

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Get the emitted project file name for the given options (<c>&lt;ProjectName&gt;.csproj</c>).</summary>
    /// <param name="options">The baking options.</param>
    /// <returns>The project file name without a directory.</returns>
    /// <exception cref="ArgumentException">The project name is empty.</exception>
    public static string GetProjectFileName(BakingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ProjectName))
            throw new ArgumentException("ProjectName must be a non-empty valid project name.", nameof(options));

        return options.ProjectName.Trim() + ".csproj";
    }

    /// <summary>Render the emitted project file referencing SMAPI, each mod entry DLL and any extra references.</summary>
    /// <param name="options">The baking options.</param>
    /// <param name="generation">A successful generation result.</param>
    /// <returns>The project XML text.</returns>
    /// <exception cref="InvalidOperationException">The generation result is not successful.</exception>
    public static string RenderProject(BakingOptions options, BakedCatalogGenerationResult generation)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(generation);
        if (!generation.Success || generation.Manifest is null)
            throw new InvalidOperationException("Cannot render a project from an unsuccessful generation result.");

        var references = new List<(string Include, string HintPath, string? Alias)>();
        var seenPaths = new HashSet<string>(PathComparer);
        var seenIncludes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assemblyAliases = new Dictionary<string, string>(StringComparer.Ordinal);
        if (generation.ApiProxyGeneration is { } proxyGeneration)
        {
            foreach (ApiAssemblyAliasPlan aliasPlan in proxyGeneration.Plan.AssemblyAliases)
                assemblyAliases[aliasPlan.Assembly] = aliasPlan.Alias;
        }

        string? FindAlias(string include, string path)
        {
            if (assemblyAliases.Count == 0)
                return null;
            if (assemblyAliases.TryGetValue(include, out string? alias))
                return alias;
            try
            {
                string? simpleName = AssemblyName.GetAssemblyName(path).Name;
                if (simpleName is not null && assemblyAliases.TryGetValue(simpleName, out alias))
                    return alias;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or FileLoadException)
            {
                // Not a readable managed assembly; fall back to the include name only.
            }

            return null;
        }

        void AddReference(string include, string path)
        {
            if (string.IsNullOrWhiteSpace(include) || seenPaths.Contains(path) || seenIncludes.Contains(include))
                return;

            seenPaths.Add(path);
            seenIncludes.Add(include);
            references.Add((include, path, FindAlias(include, path)));
        }

        if (!string.IsNullOrWhiteSpace(options.SmapiAssemblyPath))
        {
            string smapiPath = Path.GetFullPath(options.SmapiAssemblyPath.Trim());
            AddReference(Path.GetFileNameWithoutExtension(smapiPath), smapiPath);
            string? smapiDirectory = Path.GetDirectoryName(smapiPath);
            if (!string.IsNullOrEmpty(smapiDirectory))
            {
                foreach (string siblingName in AutoResolvedSiblingReferences)
                {
                    string siblingPath = Path.Combine(smapiDirectory, siblingName);
                    if (File.Exists(siblingPath))
                        AddReference(Path.GetFileNameWithoutExtension(siblingPath), siblingPath);
                }
            }
        }

        foreach (string reference in options.AdditionalReferences)
        {
            if (string.IsNullOrWhiteSpace(reference))
                continue;

            string fullPath = Path.GetFullPath(reference.Trim());
            if (File.Exists(fullPath))
                AddReference(Path.GetFileNameWithoutExtension(fullPath), fullPath);
        }

        foreach (BakedResolvedMod mod in generation.ResolvedMods)
        {
            if (mod.IsContentPack || string.IsNullOrWhiteSpace(mod.EntryDllPath))
                continue;

            string fullPath = Path.GetFullPath(mod.EntryDllPath);
            string include = string.IsNullOrWhiteSpace(mod.AssemblyName)
                ? Path.GetFileNameWithoutExtension(fullPath)
                : mod.AssemblyName;
            AddReference(include, fullPath);
        }

        foreach (string reference in generation.ApiProxyReferences)
        {
            if (string.IsNullOrWhiteSpace(reference))
                continue;

            string fullPath = Path.GetFullPath(reference);
            if (File.Exists(fullPath))
                AddReference(Path.GetFileNameWithoutExtension(fullPath), fullPath);
        }

        var builder = new StringBuilder();
        bool emitBootstrap = generation.BootstrapSources.Count > 0;
        builder.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\n\n");
        builder.Append("  <PropertyGroup>\n");
        builder.Append("    <OutputType>").Append(emitBootstrap ? "Exe" : "Library").Append("</OutputType>\n");
        builder.Append("    <TargetFramework>").Append(CSharpText.EscapeXml(options.TargetFramework.Trim())).Append("</TargetFramework>\n");
        builder.Append("    <LangVersion>latest</LangVersion>\n");
        builder.Append("    <Nullable>enable</Nullable>\n");
        builder.Append("    <ImplicitUsings>disable</ImplicitUsings>\n");
        builder.Append("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>\n");
        builder.Append("    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>\n");
        builder.Append("    <GenerateDocumentationFile>false</GenerateDocumentationFile>\n");
        builder.Append("    <Deterministic>true</Deterministic>\n");
        builder.Append("    <AssemblyName>").Append(CSharpText.EscapeXml(options.ProjectName.Trim())).Append("</AssemblyName>\n");
        builder.Append("    <RootNamespace>").Append(CSharpText.EscapeXml(options.Namespace.Trim())).Append("</RootNamespace>\n");
        builder.Append("    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n");
        builder.Append("  </PropertyGroup>\n\n");
        builder.Append("  <ItemGroup>\n");
        builder.Append("    <Compile Include=\"").Append(BakedCatalogFiles.CatalogSourceFileName).Append("\" />\n");
        if (generation.ApiProxySource is not null)
            builder.Append("    <Compile Include=\"").Append(BakedCatalogFiles.ApiProxySourceFileName).Append("\" />\n");
        foreach (BakedGeneratedSource bootstrapSource in generation.BootstrapSources)
            builder.Append("    <Compile Include=\"").Append(CSharpText.EscapeXml(bootstrapSource.FileName)).Append("\" />\n");
        builder.Append("  </ItemGroup>\n");

        if (references.Count > 0)
        {
            builder.Append("\n  <ItemGroup>\n");
            foreach ((string include, string hintPath, string? alias) in references)
            {
                builder.Append("    <Reference Include=\"").Append(CSharpText.EscapeXml(include)).Append("\">\n");
                builder.Append("      <HintPath>").Append(CSharpText.EscapeXml(hintPath)).Append("</HintPath>\n");
                if (alias is not null)
                    builder.Append("      <Aliases>global,").Append(CSharpText.EscapeXml(alias)).Append("</Aliases>\n");
                builder.Append("      <Private>false</Private>\n");
                builder.Append("    </Reference>\n");
            }
            builder.Append("  </ItemGroup>\n");
        }

        builder.Append("\n</Project>\n");
        return builder.ToString();
    }

    /// <summary>Get the expected path of the compiled catalog assembly after <c>dotnet build</c>.</summary>
    /// <param name="projectPath">The emitted project path.</param>
    /// <param name="targetFramework">The project target framework.</param>
    /// <param name="assemblyName">The project assembly name.</param>
    /// <param name="configuration">The build configuration.</param>
    /// <returns>The expected assembly path.</returns>
    public static string GetExpectedAssemblyPath(string projectPath, string targetFramework, string assemblyName, string configuration = "Release")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFramework);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);

        string fullProjectPath = Path.GetFullPath(projectPath);
        string projectDirectory = Path.GetDirectoryName(fullProjectPath) ?? Environment.CurrentDirectory;
        return Path.Combine(projectDirectory, "bin", configuration.Trim(), targetFramework.Trim(), assemblyName.Trim() + ".dll");
    }

    /// <summary>Invoke <c>dotnet build</c> on the emitted project and capture its output.</summary>
    /// <param name="projectPath">The emitted project path.</param>
    /// <param name="targetFramework">The project target framework.</param>
    /// <param name="assemblyName">The project assembly name.</param>
    /// <param name="configuration">The build configuration.</param>
    /// <param name="cancellationToken">A token to cancel the build process.</param>
    /// <returns>The compilation result.</returns>
    public static async Task<BakedCatalogCompileResult> CompileAsync(
        string projectPath,
        string targetFramework,
        string assemblyName,
        string configuration = "Release",
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFramework);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);

        string fullProjectPath = Path.GetFullPath(projectPath);
        string expectedAssembly = GetExpectedAssemblyPath(fullProjectPath, targetFramework, assemblyName, configuration);

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(fullProjectPath) ?? Environment.CurrentDirectory,
        };
        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add(fullProjectPath);
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(configuration.Trim());
        startInfo.ArgumentList.Add("-nologo");
        startInfo.ArgumentList.Add("-v:minimal");

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new BakedCatalogCompileResult
                {
                    Success = false,
                    ExitCode = -1,
                    Output = "Failed to start the 'dotnet' process.",
                };
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return new BakedCatalogCompileResult
            {
                Success = false,
                ExitCode = -1,
                Output = $"Failed to start 'dotnet build': {ex.Message}",
            };
        }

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
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Best-effort cleanup after cancellation.
            }

            throw;
        }

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        string output = CombineOutput(stdout, stderr);
        int exitCode = process.ExitCode;
        bool success = exitCode == 0 && File.Exists(expectedAssembly);

        return new BakedCatalogCompileResult
        {
            Success = success,
            ExitCode = exitCode,
            Output = output,
            AssemblyPath = success ? expectedAssembly : null,
        };
    }

    private static string CombineOutput(string stdout, string stderr)
    {
        string combined = stdout;
        if (!string.IsNullOrWhiteSpace(stderr))
            combined = string.IsNullOrWhiteSpace(combined) ? stderr : combined.TrimEnd() + "\n" + stderr;

        return combined.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
    }
}
