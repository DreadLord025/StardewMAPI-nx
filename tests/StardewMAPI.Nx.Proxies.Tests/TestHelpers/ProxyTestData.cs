namespace StardewMAPI.Nx.Proxies.Tests;

/// <summary>Well-known fixture paths and helper factories shared by the test classes.</summary>
internal static class ProxyTestData
{
    public static string TestBinDirectory => AppContext.BaseDirectory;

    public static string StubSmapiPath => Path.Combine(TestBinDirectory, "StardewModdingAPI.dll");

    public static string ConsumerModPath => Path.Combine(TestBinDirectory, "ConsumerMod.dll");

    public static string ProviderModPath => Path.Combine(TestBinDirectory, "ProviderMod.dll");

    public static string ProviderModPerModPath => Path.Combine(TestBinDirectory, "ProviderModPerMod.dll");

    public static string FixtureContractsPath => Path.Combine(TestBinDirectory, "FixtureContracts.dll");

    public static string GenericHelperModPath => Path.Combine(TestBinDirectory, "GenericHelperMod.dll");

    public static string DuplicateConsumerAPath => Path.Combine(TestBinDirectory, "DuplicateConsumerA.dll");

    public static string DuplicateConsumerBPath => Path.Combine(TestBinDirectory, "DuplicateConsumerB.dll");

    public static string NestedConsumerPath => Path.Combine(TestBinDirectory, "NestedConsumer.dll");

    /// <summary>The generated proxy class names expected for the fixture interfaces.</summary>
    public const string ComplexProxyClassName = "GeneratedApiProxy_ConsumerMod_FixtureConsumerMod_IComplexApi";
    public const string GmcmProxyClassName = "GeneratedApiProxy_ConsumerMod_FixtureConsumerMod_IGenericModConfigMenuApi";
    public const string GenericStringProxyClassName = "GeneratedApiProxy_ConsumerMod_FixtureConsumerMod_IGenericApi_string";
    public const string DefaultMemberProxyClassName = "GeneratedApiProxy_ConsumerMod_FixtureConsumerMod_IDefaultMemberApi";
    public const string SharedContractProxyClassName = "GeneratedApiProxy_FixtureContracts_ISharedContractApi";

    public static ApiScanResult ScanConsumer(ApiScanOptions? options = null)
    {
        options ??= new ApiScanOptions { SearchDirectories = [TestBinDirectory] };
        return ApiProxyScanner.Scan([ConsumerModPath], options);
    }

    public static ApiProxyGenerationResult GenerateConsumer(ApiScanOptions? options = null)
        => ApiProxyGenerator.Generate(ScanConsumer(options));

    public static ApiScanResult ScanDuplicateConsumers()
        => ApiProxyScanner.Scan(
            [DuplicateConsumerAPath, DuplicateConsumerBPath],
            new ApiScanOptions { SearchDirectories = [TestBinDirectory] });

    public static ApiScanResult ScanNestedConsumer()
        => ApiProxyScanner.Scan(
            [NestedConsumerPath],
            new ApiScanOptions { SearchDirectories = [TestBinDirectory] });

    public static IReadOnlyList<string> ConsumerCompileReferences()
        => [StubSmapiPath, ConsumerModPath, FixtureContractsPath];

    /// <summary>Locate the real no-JIT StardewModdingAPI.dll built from the fork, or <c>null</c> when absent.</summary>
    public static string? TryFindRealNoJitSmapiPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, "external", "Switch-Smapi", "upstream", "SMAPI", "src", "SMAPI", "bin", "Release", "StardewModdingAPI.dll");
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        return null;
    }
}
