using Xunit;

namespace StardewMAPI.Nx.NativeStubs.Tests;

public sealed class ScanTests
{
    private const string DepsJson = """
        {
          "runtimeTarget": { "name": ".NETCoreApp,Version=v11.0" },
          "targets": {
            ".NETCoreApp,Version=v11.0": {
              "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/11.0.0": {
                "runtime": {
                  "FixtureRuntime.dll": {}
                }
              },
              "FixtureNativeGame/1.0.0": {
                "runtime": {
                  "FixtureNativeGame.dll": {}
                }
              }
            }
          }
        }
        """;

    private static PInvokeScanReport ScanFixture(out TestWorkspace workspace, PInvokeScanOptions? options = null)
    {
        workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        return PInvokeScanner.ScanDirectory(gameDirectory, options);
    }

    [Fact]
    public void ScanDirectory_Fixture_CollectsExpectedCounts_AndSkipsNonManagedFiles()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        workspace.CreateBytes("game/native.dll", SyntheticPe.Create(withCliMetadata: false));
        workspace.CreateFile("game/garbage.dll", "this is definitely not a PE image");
        workspace.CreateFile("game/notes.txt", "ignored because it is not a DLL");

        PInvokeScanReport report = PInvokeScanner.ScanDirectory(gameDirectory);

        Assert.Equal(gameDirectory, report.GameDirectory);
        Assert.Equal(3, report.Counts.DllFiles);
        Assert.Equal(1, report.Counts.ScannedAssemblies);
        Assert.Equal(2, report.Counts.SkippedFiles);
        Assert.Equal(2, report.Counts.SkippedNotManaged);
        Assert.Equal(0, report.Counts.SkippedRuntimeAssemblies);
        Assert.Equal(FixtureFacts.ImportSites, report.Counts.ImportSites);
        Assert.Equal(FixtureFacts.UniqueSymbols, report.Counts.UniqueSymbols);
        Assert.Equal(FixtureFacts.Libraries, report.Counts.Libraries);
        Assert.Equal(FixtureFacts.StubLibraries, report.Counts.StubLibraries);
        Assert.Equal(FixtureFacts.RealLibraries, report.Counts.RealLibraries);
        Assert.Equal(0, report.Counts.ExcludedLibraries);
        Assert.Equal(0, report.Counts.UnmatchedLibraries);
        Assert.Equal(FixtureFacts.StubbedSymbols, report.Counts.StubbedSymbols);
        Assert.Equal(FixtureFacts.RealLibrarySymbols, report.Counts.RealLibrarySymbols);
        Assert.Equal(FixtureFacts.ReservedSymbols, report.Counts.ReservedSymbols);
        Assert.Equal(FixtureFacts.InvalidSymbolNames, report.Counts.InvalidSymbolNames);
        Assert.Equal(FixtureFacts.Collisions, report.Collisions.Count);
        Assert.Equal(FixtureFacts.Warnings, report.Counts.Warnings);
        Assert.True(report.ScanDurationMs >= 0);

        Assert.Equal(
            [("garbage.dll", "not-managed"), ("native.dll", "not-managed")],
            report.SkippedFiles.Select(file => (file.FileName, file.Reason)).ToArray());

        PInvokeScannedAssembly assembly = Assert.Single(report.Assemblies);
        Assert.Equal("FixtureNativeGame.dll", assembly.FileName);
        Assert.Equal("FixtureNativeGame", assembly.AssemblyName);
        Assert.Equal("1.0.0.0", assembly.Version);
        Assert.NotNull(assembly.TargetFramework);
        Assert.Contains(".NETCoreApp", assembly.TargetFramework, StringComparison.Ordinal);
        Assert.True(Guid.TryParse(assembly.ModuleVersionId, out _));
        Assert.Equal(new FileInfo(TestWorkspace.FixtureAssemblyPath).Length, assembly.FileSizeBytes);
        Assert.Equal(FixtureFacts.ImportSites, assembly.ImportSites);
        Assert.Equal(FixtureFacts.UniqueSymbols, assembly.UniqueSymbols);
        Assert.Equal(FixtureFacts.Libraries, assembly.Libraries.Count);
    }

    [Fact]
    public void ScanDirectory_RecordsImportDetails_FlagsEntryPointsAndImporters()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;

        PInvokeLibraryGroup steam = Assert.Single(report.Libraries, group => group.Library == "steam_api64");
        PInvokeSymbolGroup init = Assert.Single(steam.Symbols, symbol => symbol.EntryPoint == "SteamAPI_Init");
        PInvokeImport initImport = Assert.Single(init.Imports);
        Assert.Equal("SteamAPI_Init", initImport.MethodName);
        Assert.Equal("FixtureNativeGame", initImport.AssemblyName);
        Assert.Equal("FixtureNativeGame.SteamNative", initImport.TypeName);
        Assert.Equal("System.Boolean", initImport.ReturnType);
        Assert.Empty(initImport.ParameterTypes);
        Assert.Equal("Cdecl", initImport.CallingConvention);
        Assert.True(initImport.ExactSpelling);
        Assert.False(initImport.SetLastError);
        Assert.Equal("FixtureNativeGame!FixtureNativeGame.SteamNative::SteamAPI_Init", initImport.Importer);

        PInvokeSymbolGroup runCallbacks = Assert.Single(steam.Symbols, symbol => symbol.EntryPoint == "SteamAPI_RunCallbacks");
        PInvokeImport runImport = Assert.Single(runCallbacks.Imports);
        Assert.Equal("RunCallbacks", runImport.MethodName);
        Assert.Equal("SteamAPI_RunCallbacks", runImport.EntryPoint);
        Assert.Equal("System.Void", runImport.ReturnType);
        Assert.Equal("Cdecl", runImport.CallingConvention);
        Assert.False(runImport.ExactSpelling);

        PInvokeLibraryGroup user32 = Assert.Single(report.Libraries, group => group.Library == "user32.dll");
        Assert.Equal(3, user32.ImportCount);
        Assert.Equal(2, user32.SymbolCount);
        PInvokeSymbolGroup clipboardData = Assert.Single(user32.Symbols, symbol => symbol.EntryPoint == "GetClipboardData");
        Assert.Equal(2, clipboardData.ImporterCount);
        Assert.Equal("System.IntPtr", clipboardData.ReturnType);
        Assert.Equal(["System.UInt32"], clipboardData.ParameterTypes);
        Assert.Contains(clipboardData.Imports, import => import.TypeName == "FixtureNativeGame.Win32Native" && import.ExactSpelling && import.SetLastError && import.MethodName == "GetClipboardData");
        Assert.Contains(clipboardData.Imports, import => import.TypeName == "FixtureNativeGame.MoreWin32Native" && !import.ExactSpelling && import.SetLastError);
        Assert.All(clipboardData.Imports, import => Assert.Equal("Winapi", import.CallingConvention));

        PInvokeSymbolGroup loadLibrary = Assert.Single(Assert.Single(report.Libraries, group => group.Library == "kernel32").Symbols, symbol => symbol.EntryPoint == "LoadLibraryW");
        Assert.Equal(2, loadLibrary.ImporterCount);
        Assert.Equal(["System.String"], loadLibrary.ParameterTypes);
        Assert.All(loadLibrary.Imports, import => Assert.Equal("Winapi", import.CallingConvention));
        Assert.All(loadLibrary.Imports, import => Assert.True(import.SetLastError));
        Assert.All(loadLibrary.Imports, import => Assert.False(import.ExactSpelling));

        PInvokeSymbolGroup surfaceNew = Assert.Single(
            Assert.Single(report.Libraries, group => group.Library == "libSkiaSharp").Symbols,
            symbol => symbol.EntryPoint == "sk_test_surface_new");
        Assert.Equal("System.IntPtr", surfaceNew.ReturnType);
        Assert.Equal(["System.Int32", "System.Int32"], surfaceNew.ParameterTypes);
        Assert.Equal("Cdecl", Assert.Single(surfaceNew.Imports).CallingConvention);
    }

    [Fact]
    public void ScanDirectory_SkipsDotNetRuntimeAssemblies_FromDepsJsonManifest()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        _ = workspace.CopyRuntimeFixtureTo(gameDirectory);
        _ = workspace.CreateFile("game/FixtureNativeGame.deps.json", DepsJson);

        PInvokeScanReport report = PInvokeScanner.ScanDirectory(gameDirectory);

        Assert.Equal(2, report.Counts.DllFiles);
        Assert.Equal(1, report.Counts.ScannedAssemblies);
        Assert.Equal(1, report.Counts.SkippedRuntimeAssemblies);
        Assert.Equal(FixtureFacts.ImportSites, report.Counts.ImportSites);
        PInvokeSkippedFile skipped = Assert.Single(report.SkippedFiles);
        Assert.Equal("FixtureRuntime.dll", skipped.FileName);
        Assert.Equal("dotnet-runtime-assembly", skipped.Reason);
        Assert.DoesNotContain(report.Libraries, group => group.Library == "api-ms-win-core-libraryloader-l1-2-0.dll");
        Assert.DoesNotContain(report.Warnings, warning => warning.Kind == PInvokeWarningKind.RuntimeManifest);

        PInvokeScanReport inclusive = PInvokeScanner.ScanDirectory(gameDirectory, new PInvokeScanOptions { IncludeRuntimeAssemblies = true });

        Assert.Equal(2, inclusive.Counts.ScannedAssemblies);
        Assert.Equal(0, inclusive.Counts.SkippedRuntimeAssemblies);
        Assert.Equal(FixtureFacts.ImportSites + 2, inclusive.Counts.ImportSites);
        Assert.Equal(FixtureFacts.UniqueSymbols + 1, inclusive.Counts.UniqueSymbols); // GetLastError is new; GetProcAddress already exists
        Assert.Equal(FixtureFacts.Libraries + 2, inclusive.Counts.Libraries);
        Assert.Contains(inclusive.Libraries, group => group.Library == "api-ms-win-core-libraryloader-l1-2-0.dll");
        PInvokeSymbolCollision collision = Assert.Single(inclusive.Collisions, item => item.Symbol == "GetProcAddress");
        Assert.Equal(3, collision.Libraries.Count);
    }

    [Fact]
    public void ScanDirectory_InvalidManagedImageHeader_IsSkippedWithWarning()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        workspace.CreateBytes("game/broken-managed.dll", SyntheticPe.Create(withCliMetadata: true));

        PInvokeScanReport report = PInvokeScanner.ScanDirectory(gameDirectory);

        Assert.Equal(1, report.Counts.ScannedAssemblies);
        Assert.Equal(1, report.Counts.SkippedFiles);
        PInvokeSkippedFile skipped = Assert.Single(report.SkippedFiles);
        Assert.Equal("broken-managed.dll", skipped.FileName);
        Assert.Equal("invalid-managed-image", skipped.Reason);
        PInvokeWarning warning = Assert.Single(report.Warnings, item => item.Kind == PInvokeWarningKind.InvalidManagedImage);
        Assert.Equal("broken-managed.dll", warning.Symbol);
        Assert.Null(warning.Library);
        Assert.Equal(FixtureFacts.Warnings + 1, report.Counts.Warnings);
    }

    [Fact]
    public void ScanAssemblies_ExplicitList_HandlesMissingAndNonManagedFiles()
    {
        using var workspace = new TestWorkspace();
        string nativePath = workspace.CreateBytes("native.dll", SyntheticPe.Create(withCliMetadata: false));

        PInvokeScanReport report = PInvokeScanner.ScanAssemblies([TestWorkspace.FixtureAssemblyPath, nativePath, workspace.PathOf("missing.dll")]);

        Assert.Null(report.GameDirectory);
        Assert.Equal(3, report.Counts.DllFiles);
        Assert.Equal(1, report.Counts.ScannedAssemblies);
        Assert.Equal(FixtureFacts.ImportSites, report.Counts.ImportSites);
        Assert.Equal(
            [("native.dll", "not-managed"), ("missing.dll", "missing")],
            report.SkippedFiles.Select(file => (file.FileName, file.Reason)).ToArray());

        // Explicit assembly lists are never filtered by a runtime manifest.
        PInvokeScanReport both = PInvokeScanner.ScanAssemblies([TestWorkspace.FixtureAssemblyPath, TestWorkspace.RuntimeFixtureAssemblyPath]);
        Assert.Equal(2, both.Counts.ScannedAssemblies);
        Assert.Equal(FixtureFacts.ImportSites + 2, both.Counts.ImportSites);
    }

    [Fact]
    public void ScanDirectory_GroupsByLibraryAndEntryPoint_AndReportsCrossLibraryCollisions()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;

        string[] libraryNames = [.. report.Libraries.Select(group => group.Library)];
        Assert.Equal(libraryNames.OrderBy(name => name, StringComparer.Ordinal), libraryNames);
        Assert.All(report.Libraries, group =>
        {
            Assert.Equal(group.Symbols.Count, group.SymbolCount);
            Assert.Equal(group.Symbols.Sum(symbol => symbol.ImporterCount), group.ImportCount);
            Assert.Equal(group.Symbols.Count(symbol => symbol.Disposition == PInvokeSymbolDisposition.Stub), group.StubbedSymbolCount);
            Assert.Equal(group.Symbols.Select(symbol => symbol.EntryPoint).OrderBy(name => name, StringComparer.Ordinal), group.Symbols.Select(symbol => symbol.EntryPoint));
            Assert.All(group.Symbols, symbol =>
            {
                Assert.Equal(group.Library, symbol.Library);
                Assert.Equal(symbol.Imports.Count, symbol.ImporterCount);
                Assert.All(symbol.Imports, import => Assert.Equal(symbol.EntryPoint, import.EntryPoint));
            });
        });
        Assert.Equal(report.Counts.ImportSites, report.Libraries.Sum(group => group.ImportCount));

        PInvokeLibraryGroup kernel32Upper = Assert.Single(report.Libraries, group => group.Library == "Kernel32.dll");
        PInvokeLibraryGroup kernel32Lower = Assert.Single(report.Libraries, group => group.Library == "kernel32");
        Assert.Equal("kernel32", kernel32Upper.CanonicalLibrary);
        Assert.Equal("kernel32", kernel32Lower.CanonicalLibrary);
        Assert.Equal(1, kernel32Upper.ImportCount);
        Assert.Equal(4, kernel32Lower.ImportCount);
        Assert.Equal(3, kernel32Lower.SymbolCount);
        Assert.Equal(2, Assert.Single(kernel32Lower.Symbols, symbol => symbol.EntryPoint == "LoadLibraryW").ImporterCount);

        PInvokeSymbolCollision getProcAddress = Assert.Single(report.Collisions, collision => collision.Symbol == "GetProcAddress");
        Assert.Equal(["Kernel32.dll", "kernel32"], getProcAddress.Libraries);
        Assert.Equal(2, getProcAddress.Importers.Count);
        Assert.Contains("FixtureNativeGame!FixtureNativeGame.Win32Native::GetProcAddress", getProcAddress.Importers);
        Assert.Contains("FixtureNativeGame!FixtureNativeGame.MoreWin32Native::GetProcAddress", getProcAddress.Importers);
        Assert.Equal(PInvokeSymbolDisposition.Stub, getProcAddress.Disposition);

        PInvokeSymbolCollision dlopen = Assert.Single(report.Collisions, collision => collision.Symbol == "dlopen");
        Assert.Equal(["/usr/lib/libSystem.dylib", "libdl.so.2"], dlopen.Libraries);
        Assert.Equal([.. report.Collisions.Select(collision => collision.Symbol).OrderBy(name => name, StringComparer.Ordinal)], report.Collisions.Select(collision => collision.Symbol));
    }

    [Fact]
    public void ScanDirectory_Warnings_ReportPointerReturns_SteamGetters_FloatsAndAliases()
    {
        PInvokeScanReport report = ScanFixture(out TestWorkspace workspace);
        using var _ = workspace;

        Assert.Equal(FixtureFacts.Warnings, report.Warnings.Count);
        Assert.Equal(FixtureFacts.Warnings, report.Counts.Warnings);
        Assert.Equal(8, report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.PointerReturn));
        Assert.Equal(1, report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.SteamHandleGetter));
        Assert.Equal(1, report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.FloatingPointReturn));
        Assert.Equal(2, report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.LibraryAlias));
        Assert.Equal(1, report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.ReservedSymbol));
        Assert.Equal(1, report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.InvalidElfName));
        Assert.Equal(0, report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.RealLibraryCollision));

        PInvokeWarning steamGetter = Assert.Single(report.Warnings, warning => warning.Kind == PInvokeWarningKind.SteamHandleGetter);
        Assert.Equal("SteamAPI_ISteamFriends_GetPersonaName", steamGetter.Symbol);
        Assert.Equal("steam_api64", steamGetter.Library);
        Assert.Contains("System.IntPtr", steamGetter.Message, StringComparison.Ordinal);

        PInvokeWarning floatWarning = Assert.Single(report.Warnings, warning => warning.Kind == PInvokeWarningKind.FloatingPointReturn);
        Assert.Equal("sk_test_surface_get_width", floatWarning.Symbol);
        Assert.Contains("System.Single", floatWarning.Message, StringComparison.Ordinal);

        string[] pointerSymbols =
        [
            .. report.Warnings.Where(warning => warning.Kind == PInvokeWarningKind.PointerReturn)
                .Select(warning => warning.Symbol)
                .OrderBy(name => name, StringComparer.Ordinal),
        ];
        Assert.Equal(
            ["GetClipboardData", "GetProcAddress", "GlobalLock", "LoadLibraryW", "dlopen", "dlsym", "objc_getClass", "sk_test_surface_new"],
            pointerSymbols);
        Assert.DoesNotContain(report.Warnings, warning => warning.Kind == PInvokeWarningKind.PointerReturn && warning.Symbol == "SteamAPI_ISteamFriends_GetPersonaName");

        string[] aliasNames =
        [
            .. report.Warnings.Where(warning => warning.Kind == PInvokeWarningKind.LibraryAlias)
                .Select(warning => warning.Symbol)
                .OrderBy(name => name, StringComparer.Ordinal),
        ];
        Assert.Equal(["c", "kernel32"], aliasNames);

        // Real-linked and excluded symbols never produce stub-risk warnings.
        Assert.DoesNotContain(report.Warnings, warning => warning.Symbol is "SDL_GetClipboardText" or "gnu_get_libc_version" or "eglGetProcAddress");
    }

    [Fact]
    public void ScanDirectory_IsDeterministic_AcrossRepeatedRuns()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();

        PInvokeScanReport first = PInvokeScanner.ScanDirectory(gameDirectory);
        PInvokeScanReport second = PInvokeScanner.ScanDirectory(gameDirectory);

        static string Normalize(PInvokeScanReport report) => NativeStubsJson.Serialize(report with { ScannedAtUtc = default, ScanDurationMs = 0 });

        Assert.Equal(Normalize(first), Normalize(second));
    }
}
