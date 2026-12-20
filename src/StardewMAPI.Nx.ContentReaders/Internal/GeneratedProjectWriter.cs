using System.Text;

namespace StardewMAPI.Nx.ContentReaders.Internal;

/// <summary>Renders the deterministic <c>ContentReaders.csproj</c> project that compiles the generated source into <c>ContentReaders.dll</c>.</summary>
internal static class GeneratedProjectWriter
{
    /// <summary>Writes the project XML for <paramref name="options"/>.</summary>
    /// <param name="options">The generation options; <see cref="ContentReaderGenerationOptions.MonoGameAssemblyPath"/> and the existing reference paths become project references.</param>
    /// <param name="referencePaths">The reference assembly paths that exist and will be referenced (MonoGame first).</param>
    /// <returns>The project XML text with <c>\n</c> line endings.</returns>
    public static string Write(ContentReaderGenerationOptions options, IReadOnlyList<string> referencePaths)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(referencePaths);
        string outputDirectory = Path.GetFullPath(options.OutputDirectory);

        var builder = new StringBuilder(4096);
        builder.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\n\n");
        builder.Append("  <PropertyGroup>\n");
        builder.Append("    <OutputType>Library</OutputType>\n");
        builder.Append("    <TargetFramework>").Append(EscapeXml(options.TargetFramework.Trim())).Append("</TargetFramework>\n");
        builder.Append("    <LangVersion>latest</LangVersion>\n");
        builder.Append("    <Nullable>enable</Nullable>\n");
        builder.Append("    <ImplicitUsings>disable</ImplicitUsings>\n");
        builder.Append("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>\n");
        builder.Append("    <GenerateDocumentationFile>false</GenerateDocumentationFile>\n");
        builder.Append("    <Deterministic>true</Deterministic>\n");
        builder.Append("    <DebugType>none</DebugType>\n");
        builder.Append("    <DebugSymbols>false</DebugSymbols>\n");
        builder.Append("    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n");
        builder.Append("    <AssemblyName>").Append(EscapeXml(options.AssemblyName.Trim())).Append("</AssemblyName>\n");
        builder.Append("    <RootNamespace>").Append(EscapeXml(options.Namespace.Trim())).Append("</RootNamespace>\n");
        builder.Append("    <Version>0.1.0</Version>\n");
        builder.Append("    <Product>StardewMAPI-nx</Product>\n");
        builder.Append("    <Company>StardewMAPI-nx contributors</Company>\n");
        builder.Append("  </PropertyGroup>\n\n");
        builder.Append("  <ItemGroup>\n");
        builder.Append("    <Compile Include=\"").Append(GeneratedContentReadersFiles.SourceFileName).Append("\" />\n");
        builder.Append("  </ItemGroup>\n\n");

        var seenIncludes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var references = new List<(string Include, string HintPath)>();
        foreach (string path in referencePaths)
        {
            string fullPath = Path.GetFullPath(path);
            if (!seenPaths.Add(fullPath))
            {
                continue;
            }

            string include = Path.GetFileNameWithoutExtension(fullPath);
            if (!seenIncludes.Add(include))
            {
                continue;
            }

            references.Add((include, MakeHintPath(outputDirectory, fullPath)));
        }

        if (references.Count > 0)
        {
            builder.Append("  <ItemGroup>\n");
            foreach ((string include, string hintPath) in references)
            {
                builder.Append("    <Reference Include=\"").Append(EscapeXml(include)).Append("\">\n");
                builder.Append("      <HintPath>").Append(EscapeXml(hintPath)).Append("</HintPath>\n");
                builder.Append("      <Private>false</Private>\n");
                builder.Append("    </Reference>\n");
            }

            builder.Append("  </ItemGroup>\n\n");
        }

        builder.Append("</Project>\n");
        return builder.ToString();
    }

    /// <summary>Returns the assembly names (file stems) of <paramref name="referencePaths"/> in order, without duplicates.</summary>
    /// <param name="referencePaths">The reference assembly paths.</param>
    /// <returns>The unique assembly include names.</returns>
    public static IReadOnlyList<string> GetReferenceNames(IReadOnlyList<string> referencePaths)
    {
        ArgumentNullException.ThrowIfNull(referencePaths);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (string path in referencePaths)
        {
            string include = Path.GetFileNameWithoutExtension(path);
            if (seen.Add(include))
            {
                names.Add(include);
            }
        }

        return names;
    }

    private static string MakeHintPath(string outputDirectory, string assemblyPath)
    {
        string relative = Path.GetRelativePath(outputDirectory, assemblyPath).Replace('\\', '/');
        return relative;
    }

    /// <summary>Escapes XML element text and attribute values.</summary>
    /// <param name="value">The raw text.</param>
    /// <returns>The XML-escaped text.</returns>
    public static string EscapeXml(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            builder.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&apos;",
                _ => c.ToString(),
            });
        }

        return builder.ToString();
    }
}
