using System.Reflection;
using System.Text;

namespace StardewMAPI.Nx.Baking.Internal;

/// <summary>The outcome of the bootstrap emission step of catalog generation.</summary>
internal sealed record BootstrapStepResult
{
    /// <summary>Whether the step failed with at least one error diagnostic.</summary>
    public bool Failed { get; init; }

    /// <summary>The rendered bootstrap class name when the bootstrap was emitted; otherwise <c>null</c>.</summary>
    public string? BootstrapClassName { get; init; }

    /// <summary>The generated bootstrap sources in write order (<c>BakedModBootstrap.g.cs</c> first, then the embedded host sources); empty when disabled.</summary>
    public IReadOnlyList<BakedGeneratedSource> Sources { get; init; } = [];
}

/// <summary>
/// Emits the Switch/AOT bootstrap entry point (<c>BakedModBootstrap.g.cs</c>) and the embedded
/// <c>StardewMAPI.Nx.Host</c> sources that make the generated assembly runnable as the <c>mono_jit_exec</c> entry assembly.
/// </summary>
/// <remarks>
/// The host sources are embedded into this assembly as manifest resources from <c>src/StardewMAPI.Nx.Host/</c>, so the
/// generated output directory is self-contained and always matches the <c>StardewMAPI.Nx.Host</c> project sources.
/// </remarks>
internal static class BootstrapIntegration
{
    /// <summary>The file name of the generated bootstrap entry point source.</summary>
    public const string EntrySourceFileName = "BakedModBootstrap.g.cs";

    /// <summary>The namespace of the embedded <c>StardewMAPI.Nx.Host</c> sources.</summary>
    public const string HostNamespace = "StardewMAPI.Nx.Host";

    /// <summary>The type in <see cref="HostNamespace"/> which implements the bootstrap.</summary>
    public const string HostBootstrapTypeName = "SwitchHostBootstrap";

    /// <summary>The method name of the generated entry point.</summary>
    public const string EntryPointName = "Main";

    /// <summary>The generator version recorded in <c>GeneratedCodeAttribute</c>.</summary>
    private const string GeneratedCodeVersion = "0.1.0";

    /// <summary>The embedded host source files in emission order (file name, manifest resource name).</summary>
    private static readonly (string FileName, string ResourceName)[] HostSourceFiles =
    [
        ("SwitchHostPaths.cs", "StardewMAPI.Nx.Baking.Host.SwitchHostPaths.cs"),
        ("SwitchPlatformHost.cs", "StardewMAPI.Nx.Baking.Host.SwitchPlatformHost.cs"),
        ("SwitchHostBootstrap.cs", "StardewMAPI.Nx.Baking.Host.SwitchHostBootstrap.cs"),
    ];

    /// <summary>The file names of the emitted host sources in emission order.</summary>
    public static IReadOnlyList<string> HostSourceFileNames { get; } = HostSourceFiles.Select(item => item.FileName).ToArray();

    /// <summary>Run the bootstrap emission step (no-op when <see cref="BakingOptions.EnableBootstrap"/> is <c>false</c>).</summary>
    /// <param name="options">The baking options.</param>
    /// <param name="renderedNamespace">The rendered C# namespace of the generated catalog.</param>
    /// <param name="renderedCatalogClassName">The rendered C# class name of the generated catalog.</param>
    /// <param name="diagnostics">The diagnostic sink receiving <c>INVALID_BOOTSTRAP_CLASS</c> / <c>BOOTSTRAP_CLASS_CONFLICT</c> / <c>BOOTSTRAP_HOST_SOURCE_MISSING</c> errors.</param>
    /// <returns>The bootstrap step result.</returns>
    public static BootstrapStepResult Run(
        BakingOptions options,
        string renderedNamespace,
        string renderedCatalogClassName,
        List<BakingDiagnostic> diagnostics)
    {
        if (!options.EnableBootstrap)
            return new BootstrapStepResult();

        string? renderedBootstrapClassName = CSharpText.RenderIdentifier(options.BootstrapClassName);
        if (renderedBootstrapClassName is null)
        {
            diagnostics.Add(Error(
                "INVALID_BOOTSTRAP_CLASS",
                $"Bootstrap class name '{options.BootstrapClassName}' is not a valid C# identifier."));
            return new BootstrapStepResult { Failed = true };
        }

        if (string.Equals(
                CSharpText.CanonicalIdentifier(renderedBootstrapClassName),
                CSharpText.CanonicalIdentifier(renderedCatalogClassName),
                StringComparison.Ordinal))
        {
            diagnostics.Add(Error(
                "BOOTSTRAP_CLASS_CONFLICT",
                $"Bootstrap class name '{options.BootstrapClassName}' conflicts with the catalog class name '{options.CatalogClassName}'."));
            return new BootstrapStepResult { Failed = true };
        }

        var sources = new List<BakedGeneratedSource>(1 + HostSourceFiles.Length)
        {
            new(EntrySourceFileName, WriteEntrySource(renderedNamespace, renderedBootstrapClassName, renderedCatalogClassName)),
        };

        foreach ((string fileName, string resourceName) in HostSourceFiles)
        {
            string? content = ReadHostSource(resourceName);
            if (content is null)
            {
                diagnostics.Add(Error(
                    "BOOTSTRAP_HOST_SOURCE_MISSING",
                    $"Embedded host source resource '{resourceName}' was not found in the baking assembly."));
                return new BootstrapStepResult { Failed = true };
            }

            sources.Add(new BakedGeneratedSource(fileName, content));
        }

        return new BootstrapStepResult
        {
            BootstrapClassName = renderedBootstrapClassName,
            Sources = sources,
        };
    }

    /// <summary>Render the deterministic <c>BakedModBootstrap.g.cs</c> entry point source.</summary>
    /// <param name="renderedNamespace">The rendered C# namespace of the generated catalog.</param>
    /// <param name="renderedBootstrapClassName">The rendered C# class name of the bootstrap.</param>
    /// <param name="renderedCatalogClassName">The rendered C# class name of the generated catalog.</param>
    /// <returns>The generated source text with <c>\n</c> line endings.</returns>
    public static string WriteEntrySource(string renderedNamespace, string renderedBootstrapClassName, string renderedCatalogClassName)
    {
        var builder = new StringBuilder(1024);
        builder.Append("// <auto-generated/>\n");
        builder.Append("// Generated by StardewMAPI.Nx.Baking (stardewmapi-nx-baking). Do not edit this file manually.\n");
        builder.Append("#nullable enable\n");
        builder.Append('\n');
        builder.Append("namespace ").Append(renderedNamespace).Append(";\n");
        builder.Append('\n');
        builder.Append("/// <summary>The managed entry point of the baked host image.</summary>\n");
        builder.Append("/// <remarks>\n");
        builder.Append("/// The native launcher passes this assembly as <c>default_assembly</c> to <c>mono_jit_exec</c>, so <c>Main</c> runs instead of\n");
        builder.Append("/// <c>StardewValley.Program.Main</c>. It runs the no-JIT SMAPI engine embedded with the generated catalog; SMAPI's\n");
        builder.Append("/// <c>SGameRunner</c> replaces the game's <c>GameRunner</c> and starts the game loop.\n");
        builder.Append("/// </remarks>\n");
        builder.Append("[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"StardewMAPI.Nx.Baking\", \"").Append(GeneratedCodeVersion).Append("\")]\n");
        builder.Append("public static class ").Append(renderedBootstrapClassName).Append('\n');
        builder.Append("{\n");
        builder.Append("    /// <summary>Run the no-JIT SMAPI engine embedded with the generated baked mod catalog.</summary>\n");
        builder.Append("    /// <param name=\"args\">The command-line arguments passed by the launcher (unused).</param>\n");
        builder.Append("    /// <returns>The process exit code reported by SMAPI (<c>0</c> on a normal exit).</returns>\n");
        builder.Append("    public static int ").Append(EntryPointName).Append("(string[] args)\n");
        builder.Append("    {\n");
        builder.Append("        try\n");
        builder.Append("        {\n");
        builder.Append("            return global::").Append(HostNamespace).Append('.').Append(HostBootstrapTypeName)
            .Append(".Run(new global::").Append(renderedNamespace).Append('.').Append(renderedCatalogClassName).Append("(), args);\n");
        builder.Append("        }\n");
        builder.Append("        catch (global::System.Exception ex)\n");
        builder.Append("        {\n");
        builder.Append("            // A missing AOT-compiled mod assembly or catalog type load failure must be visible on the console\n");
        builder.Append("            // instead of escaping Main (which the launcher reports only as an unexplained exit).\n");
        builder.Append("            try { global::System.Console.Error.WriteLine(\"BakedModBootstrap: fatal startup error: \" + ex); } catch { }\n");
        builder.Append("            return 1;\n");
        builder.Append("        }\n");
        builder.Append("    }\n");
        builder.Append("}\n");
        return builder.ToString();
    }

    /// <summary>Read an embedded host source resource, normalized to <c>\n</c> line endings with a trailing newline.</summary>
    /// <param name="resourceName">The manifest resource name.</param>
    /// <returns>The source text, or <c>null</c> when the resource is missing.</returns>
    private static string? ReadHostSource(string resourceName)
    {
        Assembly assembly = typeof(BootstrapIntegration).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
            return null;

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string content = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (!content.EndsWith('\n'))
            content += "\n";
        return content;
    }

    /// <summary>Create an error diagnostic for this step.</summary>
    /// <param name="code">The stable diagnostic code.</param>
    /// <param name="message">The human-readable message.</param>
    /// <returns>The diagnostic.</returns>
    private static BakingDiagnostic Error(string code, string message) => new()
    {
        Severity = BakingSeverity.Error,
        Code = code,
        Message = message,
    };
}
