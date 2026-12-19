using Xunit;

namespace StardewMAPI.Nx.NativeStubs.Tests;

public sealed class PolicyTests
{
    [Theory]
    [InlineData("User32.dll", "user32")]
    [InlineData("libEGL.dll", "egl")]
    [InlineData("libc", "c")]
    [InlineData("libc.so.6", "c")]
    [InlineData("/usr/lib/libSystem.dylib", "system")]
    [InlineData("/usr/lib/libSystem.Native.so", "system.native")]
    [InlineData("libdl.so.2", "dl")]
    [InlineData("SDL2.dll", "sdl2")]
    [InlineData("__Internal", "__internal")]
    [InlineData("libSkiaSharp", "skiasharp")]
    [InlineData("  ", "")]
    [InlineData("", "")]
    public void NormalizeLibraryName_HandlesCaseExtensionPathAndLibPrefix(string library, string expected)
    {
        Assert.Equal(expected, PInvokePolicy.NormalizeLibraryName(library));
    }

    [Fact]
    public void LoadJson_PartialDocument_OverridesOnlySpecifiedFields()
    {
        PolicyLoadResult result = PInvokePolicyLoader.LoadJson("""{"excludeSymbols":["OpenClipboard"],"realLibraries":["SDL2","dl"]}""");

        Assert.True(result.IsSuccess);
        Assert.Null(result.Error);
        PInvokePolicy policy = Assert.IsType<PInvokePolicy>(result.Policy);
        Assert.Equal(["SDL2", "dl"], policy.RealLibraries);
        Assert.Equal(["OpenClipboard"], policy.ExcludeSymbols);
        Assert.Empty(policy.ExcludeLibraries);
        Assert.Equal(["*"], policy.StubLibraryPatterns);
    }

    [Fact]
    public void LoadJson_EmptyObject_ReturnsDefaultPolicy()
    {
        PolicyLoadResult result = PInvokePolicyLoader.LoadJson("{}");

        Assert.True(result.IsSuccess);
        PInvokePolicy policy = Assert.IsType<PInvokePolicy>(result.Policy);
        Assert.Equal(PInvokePolicy.Default.RealLibraries, policy.RealLibraries);
        Assert.Equal(PInvokePolicy.Default.ExcludeSymbols, policy.ExcludeSymbols);
        Assert.Equal(PInvokePolicy.Default.ExcludeLibraries, policy.ExcludeLibraries);
        Assert.Equal(PInvokePolicy.Default.StubLibraryPatterns, policy.StubLibraryPatterns);
    }

    [Fact]
    public void LoadJson_InvalidJsonOrSchema_ReturnsFailureWithoutThrowing()
    {
        PolicyLoadResult syntax = PInvokePolicyLoader.LoadJson("{not valid json");
        PolicyLoadResult schema = PInvokePolicyLoader.LoadJson("""{"realLibraries": 5}""");
        PolicyLoadResult nullDocument = PInvokePolicyLoader.LoadJson("null");

        Assert.False(syntax.IsSuccess);
        Assert.Null(syntax.Policy);
        Assert.Contains("Invalid policy JSON", syntax.Error, StringComparison.Ordinal);
        Assert.False(schema.IsSuccess);
        Assert.Null(schema.Policy);
        Assert.Contains("Invalid policy JSON", schema.Error, StringComparison.Ordinal);
        Assert.False(nullDocument.IsSuccess);
    }

    [Fact]
    public void LoadFile_MissingFile_ReturnsFailureWithoutThrowing()
    {
        using var workspace = new TestWorkspace();

        PolicyLoadResult result = PInvokePolicyLoader.LoadFile(workspace.PathOf("missing-policy.json"));

        Assert.False(result.IsSuccess);
        Assert.Null(result.Policy);
        Assert.Contains("Policy file not found", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void PolicyFile_RoundTripsThroughJson_AndLoadFile()
    {
        using var workspace = new TestWorkspace();
        PInvokePolicy policy = PInvokePolicy.Default with
        {
            RealLibraries = ["__Internal", "nx", "SDL2", "EGL", "GLESv2", "vulkan", "m", "c", "dl"],
            ExcludeSymbols = ["OpenClipboard", "GlobalLock"],
            ExcludeLibraries = ["user32"],
            StubLibraryPatterns = ["steam_*", "libSkia*", "*galaxy*"],
        };

        string json = NativeStubsJson.Serialize(PInvokePolicyFile.FromPolicy(policy));
        Assert.Contains("\"realLibraries\"", json, StringComparison.Ordinal);
        Assert.Contains("\"stubLibraryPatterns\"", json, StringComparison.Ordinal);
        Assert.Contains("\"dl\"", json, StringComparison.Ordinal);

        string path = workspace.CreateFile("policy.json", json);
        PolicyLoadResult loaded = PInvokePolicyLoader.LoadFile(path);

        Assert.True(loaded.IsSuccess);
        PInvokePolicy effective = Assert.IsType<PInvokePolicy>(loaded.Policy);
        Assert.Equal(policy.RealLibraries, effective.RealLibraries);
        Assert.Equal(policy.ExcludeSymbols, effective.ExcludeSymbols);
        Assert.Equal(policy.ExcludeLibraries, effective.ExcludeLibraries);
        Assert.Equal(policy.StubLibraryPatterns, effective.StubLibraryPatterns);
    }

    [Fact]
    public void DefaultPolicy_DoesNotRealLinkDynamicLoaderLibraries()
    {
        // Horizon has no dynamic linker; dlopen/dlsym must be stubbed unless a real dl-shim is linked via policy.
        Assert.DoesNotContain("dl", PInvokePolicy.Default.RealLibraries);
        Assert.Contains("__Internal", PInvokePolicy.Default.RealLibraries);
        Assert.Contains("nx", PInvokePolicy.Default.RealLibraries);
        Assert.Contains("SDL2", PInvokePolicy.Default.RealLibraries);
        Assert.Contains("EGL", PInvokePolicy.Default.RealLibraries);
        Assert.Contains("GLESv2", PInvokePolicy.Default.RealLibraries);
        Assert.Contains("vulkan", PInvokePolicy.Default.RealLibraries);
        Assert.Contains("m", PInvokePolicy.Default.RealLibraries);
        Assert.Contains("c", PInvokePolicy.Default.RealLibraries);
        Assert.Equal(["*"], PInvokePolicy.Default.StubLibraryPatterns);
    }
}
