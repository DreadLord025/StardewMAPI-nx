using Xunit;

namespace StardewMAPI.Nx.NativeStubs.Tests;

public sealed class ClassificationTests
{
    private static PInvokeScanReport ScanPolicy(PInvokePolicy policy, out TestWorkspace workspace)
    {
        workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        return PInvokeScanner.ScanDirectory(gameDirectory, new PInvokeScanOptions { Policy = policy });
    }

    private static PInvokeLibraryGroup Library(PInvokeScanReport report, string library) =>
        Assert.Single(report.Libraries, group => group.Library == library);

    private static PInvokeSymbolGroup Symbol(PInvokeScanReport report, string library, string entryPoint) =>
        Assert.Single(Library(report, library).Symbols, symbol => symbol.EntryPoint == entryPoint);

    [Fact]
    public void DefaultPolicy_ClassifiesVendoredLibrariesAsStubbed_AndRealAllowlistAsReal()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        PInvokeScanReport report = PInvokeScanner.ScanDirectory(gameDirectory);

        Assert.Equal(PInvokePolicy.Default, report.Policy);
        Assert.Equal(
            ["__Internal", "nx", "SDL2", "EGL", "GLESv2", "vulkan", "m", "c"],
            report.Policy.RealLibraries);

        string[] expectedStubbed = ["/System/Library/Frameworks/AppKit.framework/AppKit", "/usr/lib/libSystem.dylib", "Kernel32.dll", "kernel32", "libSkiaSharp", "libdl.so.2", "liblwjgl_lz4", "steam_api64", "user32.dll"];
        string[] expectedReal = ["SDL2.dll", "__Internal", "c", "libEGL.dll", "libc", "nx"];
        Assert.Equal(
            expectedStubbed.OrderBy(name => name, StringComparer.Ordinal),
            report.Libraries.Where(group => group.Classification == PInvokeLibraryClassification.Stubbed).Select(group => group.Library).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(
            expectedReal.OrderBy(name => name, StringComparer.Ordinal),
            report.Libraries.Where(group => group.Classification == PInvokeLibraryClassification.RealLibrary).Select(group => group.Library).OrderBy(name => name, StringComparer.Ordinal));

        // Canonical normalization: case, extension, path and leading "lib" are removed.
        Assert.Equal("skiasharp", Library(report, "libSkiaSharp").CanonicalLibrary);
        Assert.Equal("kernel32", Library(report, "Kernel32.dll").CanonicalLibrary);
        Assert.Equal("user32", Library(report, "user32.dll").CanonicalLibrary);
        Assert.Equal("dl", Library(report, "libdl.so.2").CanonicalLibrary);
        Assert.Equal("system", Library(report, "/usr/lib/libSystem.dylib").CanonicalLibrary);
        Assert.Equal("egl", Library(report, "libEGL.dll").CanonicalLibrary);
        Assert.Equal("c", Library(report, "c").CanonicalLibrary);
        Assert.Equal("c", Library(report, "libc").CanonicalLibrary);
        Assert.Equal("__internal", Library(report, "__Internal").CanonicalLibrary);
        Assert.Equal("appkit", Library(report, "/System/Library/Frameworks/AppKit.framework/AppKit").CanonicalLibrary);

        Assert.Equal(PInvokeSymbolDisposition.Stub, Symbol(report, "steam_api64", "SteamAPI_Init").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.Stub, Symbol(report, "libSkiaSharp", "sk_test_surface_new").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.Stub, Symbol(report, "libdl.so.2", "dlopen").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.Stub, Symbol(report, "/System/Library/Frameworks/AppKit.framework/AppKit", "objc_getClass").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.RealLibrary, Symbol(report, "__Internal", "mono_internal_thing").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.RealLibrary, Symbol(report, "nx", "nx_thing").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.RealLibrary, Symbol(report, "SDL2.dll", "SDL_GetClipboardText").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.RealLibrary, Symbol(report, "SDL2.dll", "SDL_SetClipboardText").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.RealLibrary, Symbol(report, "c", "gnu_get_libc_version").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.RealLibrary, Symbol(report, "libc", "uname").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.RealLibrary, Symbol(report, "libEGL.dll", "eglGetProcAddress").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.InvalidSymbolName, Symbol(report, "libSkiaSharp", "?Foo@Bar@@").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.ReservedSymbol, Symbol(report, "libSkiaSharp", "main").Disposition);

        Assert.Equal(FixtureFacts.StubbedSymbols, report.Counts.StubbedSymbols);
        Assert.Equal(FixtureFacts.RealLibrarySymbols, report.Counts.RealLibrarySymbols);
        Assert.Equal(1, report.Counts.InvalidSymbolNames);
        Assert.Equal(1, report.Counts.ReservedSymbols);
        Assert.Equal(FixtureFacts.StubLibraries, report.Counts.StubLibraries);
        Assert.Equal(FixtureFacts.RealLibraries, report.Counts.RealLibraries);
    }

    [Fact]
    public void DefaultPolicy_SpecialSymbols_RecordAliasedRealReservedAndInvalidSymbols()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        PInvokeScanReport report = PInvokeScanner.ScanDirectory(gameDirectory);

        Assert.Equal(FixtureFacts.SpecialSymbols, report.SpecialSymbols.Count);
        Assert.Equal(3, report.SpecialSymbols.Count(symbol => symbol.Kind == SpecialSymbolKind.Aliased));
        Assert.Equal(7, report.SpecialSymbols.Count(symbol => symbol.Kind == SpecialSymbolKind.RealLibrary));
        Assert.Equal(1, report.SpecialSymbols.Count(symbol => symbol.Kind == SpecialSymbolKind.InvalidElfName));
        Assert.Equal(1, report.SpecialSymbols.Count(symbol => symbol.Kind == SpecialSymbolKind.ReservedSymbol));

        var aliased = report.SpecialSymbols.Where(symbol => symbol.Kind == SpecialSymbolKind.Aliased).ToDictionary(symbol => symbol.Symbol);
        Assert.Equal(["_sk_private_entry", "foo.bar", "int"], aliased.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.StartsWith("pinvoke_stub__sk_private_entry_", aliased["_sk_private_entry"].StubIdentifier, StringComparison.Ordinal);
        Assert.StartsWith("pinvoke_stub_foo_bar_", aliased["foo.bar"].StubIdentifier, StringComparison.Ordinal);
        Assert.StartsWith("pinvoke_stub_int_", aliased["int"].StubIdentifier, StringComparison.Ordinal);
        Assert.Equal(3, aliased.Values.Select(symbol => symbol.StubIdentifier).Distinct(StringComparer.Ordinal).Count());
        Assert.All(aliased.Values, symbol =>
        {
            Assert.Equal(["libSkiaSharp"], symbol.Libraries);
            Assert.Contains("__asm__", symbol.Reason, StringComparison.Ordinal);
            Assert.Matches("^pinvoke_stub_[A-Za-z0-9_]+$", symbol.StubIdentifier ?? string.Empty);
        });

        SpecialSymbol reserved = Assert.Single(report.SpecialSymbols, symbol => symbol.Kind == SpecialSymbolKind.ReservedSymbol);
        Assert.Equal("main", reserved.Symbol);
        Assert.Null(reserved.StubIdentifier);

        SpecialSymbol invalid = Assert.Single(report.SpecialSymbols, symbol => symbol.Kind == SpecialSymbolKind.InvalidElfName);
        Assert.Equal("?Foo@Bar@@", invalid.Symbol);
        Assert.Null(invalid.StubIdentifier);
        Assert.Contains("U+003F", invalid.Reason, StringComparison.Ordinal);

        string[] realSymbols =
        [
            .. report.SpecialSymbols.Where(symbol => symbol.Kind == SpecialSymbolKind.RealLibrary)
                .Select(symbol => symbol.Symbol)
                .OrderBy(name => name, StringComparer.Ordinal),
        ];
        Assert.Equal(
            ["SDL_GetClipboardText", "SDL_SetClipboardText", "eglGetProcAddress", "gnu_get_libc_version", "mono_internal_thing", "nx_thing", "uname"],
            realSymbols);
    }

    [Fact]
    public void ExcludeSymbols_PreventsStubAndMarksSymbolExcluded()
    {
        PInvokePolicy policy = PInvokePolicy.Default with { ExcludeSymbols = ["OpenClipboard"] };
        PInvokeScanReport report = ScanPolicy(policy, out TestWorkspace workspace);
        using var _ = workspace;

        Assert.Equal(PInvokeSymbolDisposition.ExcludedSymbol, Symbol(report, "user32.dll", "OpenClipboard").Disposition);
        Assert.Equal(FixtureFacts.StubbedSymbols - 1, report.Counts.StubbedSymbols);
        Assert.Equal(1, report.Counts.ExcludedSymbols);
        SpecialSymbol special = Assert.Single(report.SpecialSymbols, symbol => symbol.Kind == SpecialSymbolKind.ExcludedSymbol);
        Assert.Equal("OpenClipboard", special.Symbol);
        Assert.Null(special.StubIdentifier);

        StubRenderResult rendered = StubGenerator.Render(report, new StubGenerationOptions { Policy = policy });
        Assert.Equal(FixtureFacts.StubbedSymbols - 1, rendered.StubCount);
        Assert.DoesNotContain("OpenClipboard", rendered.SourceText, StringComparison.Ordinal);
        Assert.Equal(1, rendered.Report.Counts.ExcludedSymbols);
    }

    [Fact]
    public void ExcludeLibraries_RemovesLibraryAndItsSymbolsFromStubs()
    {
        PInvokePolicy policy = PInvokePolicy.Default with { ExcludeLibraries = ["user32"] };
        PInvokeScanReport report = ScanPolicy(policy, out TestWorkspace workspace);
        using var _ = workspace;

        PInvokeLibraryGroup user32 = Library(report, "user32.dll");
        Assert.Equal(PInvokeLibraryClassification.ExcludedLibrary, user32.Classification);
        Assert.Equal(0, user32.StubbedSymbolCount);
        Assert.All(user32.Symbols, symbol => Assert.Equal(PInvokeSymbolDisposition.ExcludedLibrary, symbol.Disposition));
        Assert.Equal(1, report.Counts.ExcludedLibraries);
        Assert.Equal(FixtureFacts.StubLibraries - 1, report.Counts.StubLibraries);
        Assert.Equal(2, report.Counts.ExcludedLibrarySymbols);
        Assert.Equal(FixtureFacts.StubbedSymbols - 2, report.Counts.StubbedSymbols);
        Assert.Equal(2, report.SpecialSymbols.Count(symbol => symbol.Kind == SpecialSymbolKind.ExcludedLibrary));

        StubRenderResult rendered = StubGenerator.Render(report, new StubGenerationOptions { Policy = policy });
        Assert.Equal(FixtureFacts.StubbedSymbols - 2, rendered.StubCount);
        Assert.DoesNotContain("uintptr_t GetClipboardData", rendered.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("uintptr_t OpenClipboard", rendered.SourceText, StringComparison.Ordinal);
    }

    [Fact]
    public void StubLibraryPatterns_RestrictStubsToMatchingLibraries()
    {
        PInvokePolicy policy = PInvokePolicy.Default with { StubLibraryPatterns = ["steam_*", "LibSkia*"] };
        PInvokeScanReport report = ScanPolicy(policy, out TestWorkspace workspace);
        using var _ = workspace;

        Assert.Equal(PInvokeLibraryClassification.Stubbed, Library(report, "steam_api64").Classification);
        Assert.Equal(PInvokeLibraryClassification.Stubbed, Library(report, "libSkiaSharp").Classification);
        Assert.Equal(PInvokeLibraryClassification.Unmatched, Library(report, "user32.dll").Classification);
        Assert.Equal(PInvokeLibraryClassification.Unmatched, Library(report, "libdl.so.2").Classification);
        Assert.Equal(PInvokeLibraryClassification.RealLibrary, Library(report, "SDL2.dll").Classification);
        Assert.Equal(2, report.Counts.StubLibraries);
        Assert.Equal(7, report.Counts.UnmatchedLibraries);
        Assert.Equal(0, report.Counts.ExcludedLibraries);
        Assert.Equal(10, report.Counts.StubbedSymbols);
        Assert.Equal(1, report.Counts.ReservedSymbols);
        Assert.Equal(1, report.Counts.InvalidSymbolNames);
        Assert.Equal(9, report.Counts.UnmatchedSymbols);
        Assert.Equal(FixtureFacts.RealLibrarySymbols, report.Counts.RealLibrarySymbols);
        Assert.Equal(PInvokeSymbolDisposition.Unmatched, Symbol(report, "user32.dll", "GetClipboardData").Disposition);
        Assert.All(report.Collisions, collision => Assert.Equal(PInvokeSymbolDisposition.Unmatched, collision.Disposition));

        StubRenderResult rendered = StubGenerator.Render(report, new StubGenerationOptions { Policy = policy });
        Assert.Equal(10, rendered.StubCount);
        Assert.Equal(2, rendered.StubLibraryCount);
        Assert.Contains("uintptr_t SteamAPI_Init(void) { return 0; }", rendered.SourceText, StringComparison.Ordinal);
        Assert.Contains("uintptr_t sk_test_surface_new(void) { return 0; }", rendered.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("uintptr_t GetClipboardData", rendered.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("uintptr_t dlopen", rendered.SourceText, StringComparison.Ordinal);
    }

    [Fact]
    public void RealLibraryCollision_SuppressesStub_WhenSymbolAlsoDeclaredByRealLibrary()
    {
        PInvokePolicy policy = PInvokePolicy.Default with { RealLibraries = [.. PInvokePolicy.DefaultRealLibraries, "dl"] };
        PInvokeScanReport report = ScanPolicy(policy, out TestWorkspace workspace);
        using var _ = workspace;

        Assert.Equal(PInvokeLibraryClassification.RealLibrary, Library(report, "libdl.so.2").Classification);
        Assert.Equal(PInvokeLibraryClassification.Stubbed, Library(report, "/usr/lib/libSystem.dylib").Classification);
        Assert.Equal(PInvokeSymbolDisposition.RealLibraryCollision, Symbol(report, "libdl.so.2", "dlopen").Disposition);
        Assert.Equal(PInvokeSymbolDisposition.RealLibraryCollision, Symbol(report, "/usr/lib/libSystem.dylib", "dlsym").Disposition);
        Assert.Equal(2, report.Counts.RealLibraryCollisionSymbols);
        Assert.Equal(FixtureFacts.StubbedSymbols - 2, report.Counts.StubbedSymbols);
        Assert.Equal(FixtureFacts.RealLibrarySymbols, report.Counts.RealLibrarySymbols);

        Assert.Equal(2, report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.RealLibraryCollision));
        Assert.Equal(2, report.SpecialSymbols.Count(symbol => symbol.Kind == SpecialSymbolKind.RealLibraryCollision));
        Assert.Equal(PInvokeSymbolDisposition.RealLibraryCollision, Assert.Single(report.Collisions, collision => collision.Symbol == "dlopen").Disposition);

        StubRenderResult rendered = StubGenerator.Render(report, new StubGenerationOptions { Policy = policy });
        Assert.Equal(FixtureFacts.StubbedSymbols - 2, rendered.StubCount);
        Assert.DoesNotContain("uintptr_t dlopen", rendered.SourceText, StringComparison.Ordinal);
        Assert.DoesNotContain("uintptr_t dlsym", rendered.SourceText, StringComparison.Ordinal);
    }
}
