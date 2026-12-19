using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace StardewMAPI.Nx.NativeStubs.Tests;

public sealed class GeneratorTests
{
    private static PInvokeScanReport ScanFixture(out TestWorkspace workspace, PInvokePolicy? policy = null)
    {
        workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        return PInvokeScanner.ScanDirectory(gameDirectory, new PInvokeScanOptions { Policy = policy ?? PInvokePolicy.Default });
    }

    [Fact]
    public void Render_DefaultPolicy_EmitsExpectedStubsCommentsAndExcludesRealAndInvalidSymbols()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;

        StubRenderResult rendered = StubGenerator.Render(report);

        Assert.Equal(FixtureFacts.StubbedSymbols, rendered.StubCount);
        Assert.Equal(FixtureFacts.StubLibraryCount, rendered.StubLibraryCount);
        Assert.Equal(FixtureFacts.SpecialSymbols, rendered.SpecialSymbols.Count);

        Assert.Contains("#include \"pinvoke_stubs.h\"\n", rendered.SourceText, StringComparison.Ordinal);
        Assert.Contains("/* steam_api64!SteamAPI_Init (1 importer) */\nuintptr_t SteamAPI_Init(void) { return 0; }\n", rendered.SourceText, StringComparison.Ordinal);
        Assert.Contains("/* steam_api64!SteamAPI_RunCallbacks (1 importer) */\nuintptr_t SteamAPI_RunCallbacks(void) { return 0; }\n", rendered.SourceText, StringComparison.Ordinal);
        Assert.Contains("/* Kernel32.dll!GetProcAddress (1 importer); kernel32!GetProcAddress (1 importer) */\nuintptr_t GetProcAddress(void) { return 0; }\n", rendered.SourceText, StringComparison.Ordinal);
        Assert.Contains("/* kernel32!LoadLibraryW (2 importers) */\nuintptr_t LoadLibraryW(void) { return 0; }\n", rendered.SourceText, StringComparison.Ordinal);
        Assert.Contains("/* libSkiaSharp!sk_test_surface_new (1 importer) */\nuintptr_t sk_test_surface_new(void) { return 0; }\n", rendered.SourceText, StringComparison.Ordinal);
        Assert.Contains("/* user32.dll!GetClipboardData (2 importers) */\nuintptr_t GetClipboardData(void) { return 0; }\n", rendered.SourceText, StringComparison.Ordinal);

        MatchCollection definitions = Regex.Matches(rendered.SourceText, @"^uintptr_t \w+\(void\) \{ return 0; \}$", RegexOptions.Multiline);
        Assert.Equal(FixtureFacts.StubbedSymbols, definitions.Count);
        Assert.Single(Regex.Matches(rendered.SourceText, @"uintptr_t GetProcAddress\(void\)").Cast<Match>());
        Assert.Single(Regex.Matches(rendered.HeaderText, @"uintptr_t GetProcAddress\(void\);").Cast<Match>());

        foreach (string notStubbed in new[] { "SDL_GetClipboardText", "SDL_SetClipboardText", "eglGetProcAddress", "gnu_get_libc_version", "uname", "mono_internal_thing", "nx_thing", "?Foo@Bar@@" })
        {
            Assert.DoesNotContain(notStubbed, rendered.SourceText, StringComparison.Ordinal);
            Assert.DoesNotContain(notStubbed, rendered.HeaderText, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("uintptr_t main(", rendered.SourceText, StringComparison.Ordinal);
        Assert.Contains("uintptr_t OpenClipboard(void) { return 0; }", rendered.SourceText, StringComparison.Ordinal);
        Assert.Equal(FixtureFacts.StubbedSymbols, rendered.Report.Counts.StubbedSymbols);
        Assert.Equal(FixtureFacts.Libraries, rendered.Report.Counts.Libraries);
    }

    [Fact]
    public void Render_NonIdentifierSymbols_UseMangledCIdentifierAndAsmAlias()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;

        StubRenderResult rendered = StubGenerator.Render(report);

        MatchCollection aliases = Regex.Matches(
            rendered.SourceText,
            @"uintptr_t (pinvoke_stub_[A-Za-z0-9_]+)\(void\) __asm__\(""([^""]+)""\);");
        Assert.Equal(3, aliases.Count);

        var bySymbol = aliases.Cast<Match>().ToDictionary(match => match.Groups[2].Value, match => match.Groups[1].Value, StringComparer.Ordinal);
        Assert.Equal(["_sk_private_entry", "foo.bar", "int"], bySymbol.Keys.OrderBy(name => name, StringComparer.Ordinal));
        Assert.StartsWith("pinvoke_stub__sk_private_entry_", bySymbol["_sk_private_entry"], StringComparison.Ordinal);
        Assert.StartsWith("pinvoke_stub_foo_bar_", bySymbol["foo.bar"], StringComparison.Ordinal);
        Assert.StartsWith("pinvoke_stub_int_", bySymbol["int"], StringComparison.Ordinal);
        Assert.Equal(3, bySymbol.Values.Distinct(StringComparer.Ordinal).Count());

        foreach ((string symbol, string identifier) in bySymbol)
        {
            Assert.Matches("^pinvoke_stub_[A-Za-z0-9_]+$", identifier);
            Assert.Contains(FormattableString.Invariant($"uintptr_t {identifier}(void) {{ return 0; }}"), rendered.SourceText, StringComparison.Ordinal);
            Assert.Contains(FormattableString.Invariant($"uintptr_t {identifier}(void) __asm__(\"{symbol}\");"), rendered.HeaderText, StringComparison.Ordinal);
            Assert.True(rendered.SourceText.IndexOf($"__asm__(\"{symbol}\")", StringComparison.Ordinal) < rendered.SourceText.IndexOf($"uintptr_t {identifier}(void) {{ return 0; }}", StringComparison.Ordinal));
        }

        Assert.DoesNotContain("uintptr_t foo.bar(", rendered.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("uintptr_t int(", rendered.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("uintptr_t _sk_private_entry(", rendered.SourceText, StringComparison.Ordinal);

        var specialById = rendered.SpecialSymbols.Where(symbol => symbol.Kind == SpecialSymbolKind.Aliased).ToDictionary(symbol => symbol.Symbol, symbol => symbol.StubIdentifier);
        Assert.Equal(3, specialById.Count);
        foreach ((string symbol, string identifier) in bySymbol)
        {
            Assert.Equal(identifier, specialById[symbol]);
        }

        Assert.Equal(FixtureFacts.StubbedSymbols, rendered.StubCount);
        Assert.Equal(FixtureFacts.StubbedSymbols, Regex.Matches(rendered.SourceText, @"^uintptr_t \w+\(void\) \{ return 0; \}$", RegexOptions.Multiline).Count);
    }

    [Fact]
    public void Render_IsDeterministic_SortedByLibraryThenSymbol_WithLfLineEndings()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;

        StubRenderResult first = StubGenerator.Render(report);
        StubRenderResult second = StubGenerator.Render(report);

        Assert.Equal(first.SourceText, second.SourceText);
        Assert.Equal(first.HeaderText, second.HeaderText);
        Assert.Equal(NativeStubsJson.Serialize(first.SpecialSymbols), NativeStubsJson.Serialize(second.SpecialSymbols));
        Assert.DoesNotContain("\r", first.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", first.HeaderText, StringComparison.Ordinal);

        string[] orderedMarkers =
        [
            "/* /System/Library/Frameworks/AppKit.framework/AppKit!objc_getClass",
            "/* /usr/lib/libSystem.dylib!dlopen (1 importer); libdl.so.2!dlopen (1 importer) */",
            "/* /usr/lib/libSystem.dylib!dlsym (1 importer); libdl.so.2!dlsym (1 importer) */",
            "/* Kernel32.dll!GetProcAddress",
            "/* libSkiaSharp!_sk_private_entry",
            "/* libSkiaSharp!foo.bar",
            "/* libSkiaSharp!int",
            "/* libSkiaSharp!sk_test_surface_delete",
            "/* libSkiaSharp!sk_test_surface_get_width",
            "/* libSkiaSharp!sk_test_surface_new",
            "/* liblwjgl_lz4!Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound",
            "/* steam_api64!SteamAPI_ISteamFriends_GetPersonaName",
            "/* steam_api64!SteamAPI_ISteamUser_GetSteamID",
            "/* steam_api64!SteamAPI_Init",
            "/* steam_api64!SteamAPI_RunCallbacks",
            "/* user32.dll!GetClipboardData",
            "/* user32.dll!OpenClipboard",
        ];
        int previous = -1;
        foreach (string marker in orderedMarkers)
        {
            int index = first.SourceText.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(index > previous, FormattableString.Invariant($"Expected '{marker}' after index {previous}, found at {index}."));
            previous = index;
        }
    }

    [Fact]
    public void Render_HeaderDeclaresEveryPrototype_WithIncludeGuardAndCustomComment()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;

        StubRenderResult rendered = StubGenerator.Render(report);

        Assert.StartsWith("/*\n * pinvoke_stubs.h - generated by stardewmapi-nx-native-stubs. Do not edit.\n", rendered.HeaderText, StringComparison.Ordinal);
        Assert.Contains("#ifndef PINVOKE_STUBS_H\n#define PINVOKE_STUBS_H\n", rendered.HeaderText, StringComparison.Ordinal);
        Assert.Contains("#include <stdint.h>\n", rendered.HeaderText, StringComparison.Ordinal);
        Assert.Contains("#ifdef __cplusplus\nextern \"C\" {\n#endif\n", rendered.HeaderText, StringComparison.Ordinal);
        Assert.EndsWith("#ifdef __cplusplus\n}\n#endif\n\n#endif /* PINVOKE_STUBS_H */\n", rendered.HeaderText, StringComparison.Ordinal);
        Assert.Contains("uintptr_t SteamAPI_Init(void);\n", rendered.HeaderText, StringComparison.Ordinal);
        Assert.Contains("uintptr_t pinvoke_stub_int_", rendered.HeaderText, StringComparison.Ordinal);

        MatchCollection prototypes = Regex.Matches(rendered.HeaderText, @"^uintptr_t \w+\(void\)(?: __asm__\(""[^""]+""\))?;$", RegexOptions.Multiline);
        Assert.Equal(FixtureFacts.StubbedSymbols, prototypes.Count);
        Assert.Contains(FormattableString.Invariant($" * Stubs: {FixtureFacts.StubbedSymbols} unique symbols from {FixtureFacts.StubLibraryCount} libraries; {FixtureFacts.UniqueSymbols - FixtureFacts.StubbedSymbols} symbols are not stubbed"), rendered.HeaderText, StringComparison.Ordinal);

        var custom = new StubGenerationOptions { HeaderComment = "Line one\nLine two */ end\r\n\r\nLast" };
        StubRenderResult customRender = StubGenerator.Render(report, custom);
        Assert.Contains(" * Line one\n * Line two * / end\n *\n * Last\n", customRender.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("Line two */ end", customRender.SourceText, StringComparison.Ordinal);
        Assert.Equal(rendered.SourceText[rendered.SourceText.IndexOf("#include", StringComparison.Ordinal)..], customRender.SourceText[customRender.SourceText.IndexOf("#include", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Render_IncludeRealLibrarySymbols_StubsRealLibrariesAndUpdatesCountsAndWarnings()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;

        var options = new StubGenerationOptions { IncludeRealLibrarySymbols = true };
        StubRenderResult rendered = StubGenerator.Render(report, options);

        const int expectedStubs = FixtureFacts.StubbedSymbols + FixtureFacts.RealLibrarySymbols;
        Assert.Equal(expectedStubs, rendered.StubCount);
        Assert.Equal(FixtureFacts.Libraries, rendered.StubLibraryCount);
        foreach (string symbol in new[] { "SDL_GetClipboardText", "SDL_SetClipboardText", "eglGetProcAddress", "gnu_get_libc_version", "uname", "mono_internal_thing", "nx_thing" })
        {
            Assert.Contains(FormattableString.Invariant($"uintptr_t {symbol}(void) {{ return 0; }}"), rendered.SourceText, StringComparison.Ordinal);
        }

        Assert.Equal(expectedStubs, rendered.Report.Counts.StubbedSymbols);
        Assert.Equal(0, rendered.Report.Counts.RealLibrarySymbols);
        Assert.Equal(0, rendered.Report.Counts.RealLibraryCollisionSymbols);
        Assert.Equal(5, rendered.SpecialSymbols.Count); // 3 aliased + reserved main + invalid ?Foo@Bar@@
        Assert.Equal(3, rendered.Report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.PointerReturn && warning.Symbol is "SDL_GetClipboardText" or "gnu_get_libc_version" or "eglGetProcAddress"));
        Assert.DoesNotContain(rendered.SpecialSymbols, symbol => symbol.Kind == SpecialSymbolKind.RealLibrary);
    }

    [Fact]
    public void Generate_WritesFiles_ReportRoundTrips_AndUsesRefreshedPolicy()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;
        string outputDirectory = workspace.PathOf("out");
        PInvokePolicy policy = PInvokePolicy.Default with { ExcludeSymbols = ["OpenClipboard"] };

        StubGenerationResult result = StubGenerator.Generate(report, outputDirectory, new StubGenerationOptions { Policy = policy });

        Assert.Equal(Path.GetFullPath(outputDirectory), result.OutputDirectory);
        Assert.Equal(Path.Combine(Path.GetFullPath(outputDirectory), "pinvoke_stubs.c"), result.SourceFilePath);
        Assert.Equal(Path.Combine(Path.GetFullPath(outputDirectory), "pinvoke_stubs.h"), result.HeaderFilePath);
        Assert.Equal(Path.Combine(Path.GetFullPath(outputDirectory), "pinvoke-report.json"), result.ReportFilePath);
        Assert.Equal(FixtureFacts.StubbedSymbols - 1, result.StubCount);
        Assert.Equal(FixtureFacts.StubLibraryCount, result.StubLibraryCount);
        Assert.True(File.Exists(result.SourceFilePath));
        Assert.True(File.Exists(result.HeaderFilePath));
        Assert.True(File.Exists(result.ReportFilePath));

        byte[] sourceBytes = File.ReadAllBytes(result.SourceFilePath);
        Assert.Equal((byte)'/', sourceBytes[0]); // no UTF-8 BOM
        string sourceText = Encoding.UTF8.GetString(sourceBytes);
        Assert.DoesNotContain("\r", sourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenClipboard", sourceText, StringComparison.Ordinal);
        Assert.Contains("uintptr_t GetClipboardData(void) { return 0; }", sourceText, StringComparison.Ordinal);

        string reportJson = File.ReadAllText(result.ReportFilePath);
        Assert.Contains("\"stubCount\": 18", reportJson, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"ExcludedSymbol\"", reportJson, StringComparison.Ordinal);
        Assert.Contains("\"realLibraries\"", reportJson, StringComparison.Ordinal);
        StubGenerationResult? roundTripped = NativeStubsJson.Deserialize<StubGenerationResult>(reportJson);
        Assert.NotNull(roundTripped);
        Assert.Equal(result.OutputDirectory, roundTripped!.OutputDirectory);
        Assert.Equal(result.SourceFilePath, roundTripped.SourceFilePath);
        Assert.Equal(result.StubCount, roundTripped.StubCount);
        Assert.Equal(result.StubLibraryCount, roundTripped.StubLibraryCount);
        Assert.Equal(NativeStubsJson.Serialize(result.SpecialSymbols), NativeStubsJson.Serialize(roundTripped.SpecialSymbols));
        Assert.Equal(18, roundTripped.Report.Counts.StubbedSymbols);
        Assert.Equal(1, roundTripped.Report.Counts.ExcludedSymbols);
        Assert.Equal(["OpenClipboard"], roundTripped.Report.Policy.ExcludeSymbols);
        Assert.Equal(FixtureFacts.ImportSites, roundTripped.Report.Counts.ImportSites);
        Assert.Equal(FixtureFacts.Libraries, roundTripped.Report.Libraries.Count);

        // Rendering is pure: the original scan report is not mutated by the refreshed policy.
        Assert.Empty(report.Policy.ExcludeSymbols);
        Assert.Equal(FixtureFacts.StubbedSymbols, report.Counts.StubbedSymbols);
    }
}
