using Xunit;

namespace StardewMAPI.Nx.Proxies.Tests;

public sealed class ScannerTests
{
    [Fact]
    public void Scan_ConsumerMod_FindsAllRequestsWithInterfaceAndUniqueId()
    {
        ApiScanResult result = ProxyTestData.ScanConsumer();
        ApiScanReport report = result.Report;

        Assert.True(report.Success, string.Join("\n", report.Diagnostics));
        Assert.Equal(ApiScanReport.CurrentSchema, report.Schema);
        Assert.Empty(report.Diagnostics);
        Assert.Equal(5, report.Requests.Count);

        ApiRequestInfo gmcm = Assert.Single(report.Requests, request => request.InterfaceFullName == "FixtureConsumerMod.IGenericModConfigMenuApi");
        Assert.Equal("ConsumerMod", gmcm.ConsumerAssembly);
        Assert.Equal("spacechase0.GenericModConfigMenu", gmcm.RequestedUniqueId);
        Assert.Equal("FixtureConsumerMod.ModEntry::Entry", gmcm.CallSite);
        Assert.True(gmcm.InterfaceResolved);
        Assert.Equal("ConsumerMod", gmcm.InterfaceAssembly);
        Assert.Null(gmcm.ConsumerModUniqueId);

        ApiRequestInfo complex = Assert.Single(report.Requests, request => request.InterfaceFullName == "FixtureConsumerMod.IComplexApi");
        Assert.Equal("fixture.complex", complex.RequestedUniqueId);

        ApiRequestInfo generic = Assert.Single(report.Requests, request => request.InterfaceFullName == "FixtureConsumerMod.IGenericApi<string>");
        Assert.Equal("fixture.generic", generic.RequestedUniqueId);
        Assert.Equal("FixtureConsumerMod.IGenericApi`1<System.String>", generic.InterfaceMetadataName);

        ApiRequestInfo defaults = Assert.Single(report.Requests, request => request.InterfaceFullName == "FixtureConsumerMod.IDefaultMemberApi");
        Assert.Equal("fixture.defaults", defaults.RequestedUniqueId);

        ApiRequestInfo shared = Assert.Single(report.Requests, request => request.InterfaceFullName == "FixtureContracts.ISharedContractApi");
        Assert.Equal("fixture.shared", shared.RequestedUniqueId);
        Assert.Equal("FixtureContracts", shared.InterfaceAssembly);
    }

    [Fact]
    public void Scan_GetApiWithGenericParameterArgument_IsSkippedWithoutDiagnostic()
    {
        string dir = Path.Combine(Path.GetTempPath(), "proxies-generic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "GenericApiCaller.dll");
        try
        {
            using (var asm = Mono.Cecil.AssemblyDefinition.CreateAssembly(new Mono.Cecil.AssemblyNameDefinition("GenericApiCaller", new Version(1, 0, 0, 0)), "GenericApiCaller", Mono.Cecil.ModuleKind.Dll))
            {
                var module = asm.MainModule;
                var helperRef = new Mono.Cecil.TypeReference("StardewModdingAPI", "IModHelper", module, new Mono.Cecil.AssemblyNameReference("StardewModdingAPI", new Version(4, 0, 0, 0)));
                var getApiRef = new Mono.Cecil.MethodReference("GetApi", module.TypeSystem.Object, helperRef) { HasThis = true };
                getApiRef.GenericParameters.Add(new Mono.Cecil.GenericParameter("T", getApiRef));
                getApiRef.Parameters.Add(new Mono.Cecil.ParameterDefinition("uniqueID", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.String));
                var type = new Mono.Cecil.TypeDefinition("GenericCaller", "Entry", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
                var method = new Mono.Cecil.MethodDefinition("Entry", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
                var tApi = new Mono.Cecil.GenericParameter("TApi", method);
                method.GenericParameters.Add(tApi);
                method.Parameters.Add(new Mono.Cecil.ParameterDefinition("helper", Mono.Cecil.ParameterAttributes.None, helperRef));
                var genericCall = new Mono.Cecil.GenericInstanceMethod(getApiRef);
                genericCall.GenericArguments.Add(tApi);
                var il = method.Body.GetILProcessor();
                il.Emit(Mono.Cecil.Cil.OpCodes.Ldnull);
                il.Emit(Mono.Cecil.Cil.OpCodes.Callvirt, genericCall);
                il.Emit(Mono.Cecil.Cil.OpCodes.Pop);
                il.Emit(Mono.Cecil.Cil.OpCodes.Ret);
                type.Methods.Add(method);
                module.Types.Add(type);
                asm.Write(path);
            }

            ApiScanResult result = ApiProxyScanner.Scan([path], new ApiScanOptions(), CancellationToken.None);

            Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
            Assert.Empty(result.Report.Requests);
            Assert.Empty(result.Report.Diagnostics);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Scan_ConsumerMod_ReportsAssemblyAndSortedPlan()
    {
        ApiScanResult result = ProxyTestData.ScanConsumer();

        ApiScannedAssembly assembly = Assert.Single(result.Report.Assemblies);
        Assert.Equal("ConsumerMod", assembly.AssemblyName);
        Assert.True(assembly.HasModEntryType);
        Assert.Equal(5, assembly.RequestCount);
        Assert.Equal(0, assembly.ProviderCount);
        Assert.Null(assembly.ModUniqueId);

        ApiProxyPlan plan = result.Plan;
        Assert.Equal(ApiProxyPlan.CurrentSchema, plan.Schema);
        Assert.Equal("StardewMAPI.Nx.Baked", plan.Namespace);
        Assert.Equal("GeneratedApiProxyRegistry", plan.RegistryClassName);
        Assert.Equal(
            [
                "FixtureConsumerMod.IComplexApi",
                "FixtureConsumerMod.IDefaultMemberApi",
                "FixtureConsumerMod.IGenericApi<string>",
                "FixtureConsumerMod.IGenericModConfigMenuApi",
                "FixtureContracts.ISharedContractApi",
            ],
            plan.Interfaces.Select(entry => entry.InterfaceFullName).ToArray());

        ApiProxyPlanEntry complex = plan.Interfaces[0];
        Assert.Equal("ConsumerMod", complex.DeclaringAssembly);
        Assert.Equal("StardewMAPI.Nx.Baked", complex.ProxyNamespace);
        Assert.Equal(ProxyTestData.ComplexProxyClassName, complex.ProxyClassName);
        Assert.Equal("StardewMAPI.Nx.Baked.GeneratedApiProxy_ConsumerMod_FixtureConsumerMod_IComplexApi", complex.ProxyFullName);
        Assert.Equal(["ConsumerMod"], complex.RequestedBy);
        Assert.Equal(["fixture.complex"], complex.RequestedUniqueIds);
        Assert.Equal("global::FixtureConsumerMod.IComplexApi", complex.InterfaceType);

        ApiProxyPlanEntry generic = plan.Interfaces[2];
        Assert.Equal(ProxyTestData.GenericStringProxyClassName, generic.ProxyClassName);
        Assert.Equal("global::FixtureConsumerMod.IGenericApi<string>", generic.InterfaceType);

        ApiProxyPlanEntry shared = plan.Interfaces[4];
        Assert.Equal(ProxyTestData.SharedContractProxyClassName, shared.ProxyClassName);
        Assert.Equal("FixtureContracts", shared.DeclaringAssembly);
        Assert.Equal("global::FixtureContracts.ISharedContractApi", shared.InterfaceType);
    }

    [Fact]
    public void Scan_GenericHelperMod_ExpandsGenericParameterToClosedInterface()
    {
        ApiScanResult result = ApiProxyScanner.Scan(
            [ProxyTestData.GenericHelperModPath],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        Assert.Empty(result.Report.Diagnostics);
        ApiRequestInfo request = Assert.Single(result.Report.Requests);
        Assert.Equal("FixtureContracts.ISharedContractApi", request.InterfaceFullName);
        Assert.Equal("fixture.shared", request.RequestedUniqueId);
        Assert.True(request.InterfaceResolved);
        Assert.Equal("FixtureContracts", request.InterfaceAssembly);
        Assert.Equal("FixtureGenericHelperMod.BaseIntegration`1::GetValidatedApi", request.CallSite);

        ApiProxyPlanEntry entry = Assert.Single(result.Plan.Interfaces);
        Assert.Equal("FixtureContracts.ISharedContractApi", entry.InterfaceFullName);
        Assert.Equal(["GenericHelperMod"], entry.RequestedBy);
        Assert.Equal(["fixture.shared"], entry.RequestedUniqueIds);
    }

    [Fact]
    public void Scan_CrossAssemblyGenericGetApiHelper_ExpandsClosedInterface()
    {
        string helperPath = Path.Combine(ProxyTestData.TestBinDirectory, "GenericHelperLib.dll");
        string consumerPath = Path.Combine(ProxyTestData.TestBinDirectory, "HelperConsumerMod.dll");

        ApiScanResult result = ApiProxyScanner.Scan(
            [helperPath, consumerPath],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        Assert.Empty(result.Report.Diagnostics);
        ApiRequestInfo request = Assert.Single(result.Report.Requests);
        Assert.Equal("FixtureHelperConsumer.IConsumerApi", request.InterfaceFullName);
        Assert.Equal("consumer.target", request.RequestedUniqueId);
        Assert.Equal("FixtureHelperConsumer.ModEntry::Entry", request.CallSite);
        Assert.True(request.InterfaceResolved);
        ApiProxyPlanEntry entry = Assert.Single(result.Plan.Interfaces);
        Assert.Equal(["HelperConsumerMod"], entry.RequestedBy);
        Assert.Equal(["consumer.target"], entry.RequestedUniqueIds);
    }

    [Fact]
    public void Scan_CrossAssemblyGenericGetApiHelper_SelfCallDoesNotPoisonConsumerCache()
    {
        string helperPath = Path.Combine(ProxyTestData.TestBinDirectory, "GenericHelperLib.dll");
        string consumerPath = Path.Combine(ProxyTestData.TestBinDirectory, "HelperConsumerMod.dll");

        // Scan the helper (which calls its own GetApi<T> helper) before the external consumer.
        ApiScanResult result = ApiProxyScanner.Scan(
            [helperPath, consumerPath],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        ApiProxyPlanEntry entry = Assert.Single(result.Plan.Interfaces);
        Assert.Equal("FixtureHelperConsumer.IConsumerApi", entry.InterfaceFullName);
        Assert.Equal(["HelperConsumerMod"], entry.RequestedBy);
        Assert.Equal(["consumer.target"], entry.RequestedUniqueIds);
    }

    [Fact]
    public void Scan_GenericOverapprox_IgnoresNonInterfaceUsesAndSeparatesOverloads()
    {
        string path = Path.Combine(ProxyTestData.TestBinDirectory, "GenericOverapproxMod.dll");

        ApiScanResult result = ApiProxyScanner.Scan(
            [path],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        Assert.DoesNotContain(result.Report.Diagnostics, item => item.Code == "NOT_AN_INTERFACE");
        Assert.Equal(
            ["FixtureGenericOverapprox.IGoodApi", "FixtureGenericOverapprox.IOtherApi"],
            result.Plan.Interfaces.Select(entry => entry.InterfaceFullName).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(result.Plan.Interfaces, entry => entry.InterfaceFullName.Contains("Settings", StringComparison.Ordinal));
        Assert.Equal(2, result.Report.Requests.Count(request => request.InterfaceFullName == "FixtureGenericOverapprox.IGoodApi"));
        Assert.Single(result.Report.Requests, request => request.InterfaceFullName == "FixtureGenericOverapprox.IOtherApi");
        Assert.All(result.Report.Requests, request => Assert.True(request.InterfaceResolved));
    }

    [Fact]
    public void Scan_EscapedNamespace_IsAcceptedConsistentlyWithBaking()
    {
        ApiScanResult result = ApiProxyScanner.Scan(
            [ProxyTestData.ConsumerModPath],
            new ApiScanOptions
            {
                SearchDirectories = [ProxyTestData.TestBinDirectory],
                Namespace = "@Foo",
            });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        Assert.Equal("@Foo", result.Plan.Namespace);
        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(result);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        Assert.Contains("namespace @Foo;", generated.Source, StringComparison.Ordinal);

        ApiScanResult invalid = ApiProxyScanner.Scan(
            [ProxyTestData.ConsumerModPath],
            new ApiScanOptions
            {
                SearchDirectories = [ProxyTestData.TestBinDirectory],
                Namespace = "@@Foo",
            });
        Assert.False(invalid.Report.Success);
        Assert.Contains(invalid.Report.Diagnostics, item => item.Code == "INVALID_NAMESPACE");
    }

    [Fact]
    public void Scan_ProviderMod_FindsGetApiProviderAndInterface()
    {
        ApiScanResult result = ApiProxyScanner.Scan(
            [ProxyTestData.ProviderModPath],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        Assert.Empty(result.Report.Requests);
        Assert.Empty(result.Plan.Interfaces);

        ApiProviderInfo provider = Assert.Single(result.Report.Providers);
        Assert.Equal("ProviderMod", provider.ProviderAssembly);
        Assert.Equal("FixtureProviderMod.ModEntry", provider.EntryType);
        Assert.Equal("GetApi()", provider.GetApiMethod);
        Assert.Equal(["FixtureProviderMod.ModApi"], provider.ApiImplementationTypes);
        Assert.Equal(["FixtureProviderMod.IProviderApi"], provider.ApiInterfaces);
        Assert.Null(provider.ProviderModUniqueId);

        ApiScannedAssembly assembly = Assert.Single(result.Report.Assemblies);
        Assert.True(assembly.HasModEntryType);
        Assert.Equal(0, assembly.RequestCount);
        Assert.Equal(1, assembly.ProviderCount);
    }

    [Fact]
    public void Scan_ProviderModPerMod_FindsPerModProvider()
    {
        ApiScanResult result = ApiProxyScanner.Scan(
            [ProxyTestData.ProviderModPerModPath],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        ApiProviderInfo provider = Assert.Single(result.Report.Providers);
        Assert.Equal("FixtureProviderModPerMod.ModEntry", provider.EntryType);
        Assert.Equal("GetApi(IModInfo)", provider.GetApiMethod);
        Assert.Equal(["FixtureProviderModPerMod.PerModApi"], provider.ApiImplementationTypes);
        Assert.Equal(["FixtureProviderModPerMod.IPerModApi"], provider.ApiInterfaces);
    }

    [Fact]
    public void Scan_WithSiblingManifest_AssociatesModUniqueId()
    {
        using var temp = new TempDirectory("manifest");
        string dllPath = temp.CopyFile("Consumer/ConsumerMod.dll", ProxyTestData.ConsumerModPath);
        temp.CreateFile(
            "Consumer/manifest.json",
            """
            {
              "Name": "Fixture Consumer",
              "Author": "Tests",
              "Version": "1.0.0",
              "UniqueID": "fixture.consumer",
              "EntryDll": "ConsumerMod.dll"
            }
            """);

        ApiScanResult result = ApiProxyScanner.Scan(
            [dllPath],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        ApiScannedAssembly assembly = Assert.Single(result.Report.Assemblies);
        Assert.Equal("fixture.consumer", assembly.ModUniqueId);
        Assert.All(result.Report.Requests, request => Assert.Equal("fixture.consumer", request.ConsumerModUniqueId));
    }

    [Fact]
    public void Scan_WithMismatchedManifestEntryDll_DoesNotAssociateModUniqueId()
    {
        using var temp = new TempDirectory("manifest-mismatch");
        string dllPath = temp.CopyFile("ConsumerMod.dll", ProxyTestData.ConsumerModPath);
        temp.CreateFile(
            "manifest.json",
            """
            {
              "UniqueID": "fixture.consumer",
              "EntryDll": "SomeOtherMod.dll"
            }
            """);

        ApiScanResult result = ApiProxyScanner.Scan(
            [dllPath],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        ApiScannedAssembly assembly = Assert.Single(result.Report.Assemblies);
        Assert.Null(assembly.ModUniqueId);
        Assert.All(result.Report.Requests, request => Assert.Null(request.ConsumerModUniqueId));
    }

    [Fact]
    public void Scan_WithoutContractAssembly_ReportsUnresolvedInterface()
    {
        using var temp = new TempDirectory("unresolved");
        string dllPath = temp.CopyFile("ConsumerMod.dll", ProxyTestData.ConsumerModPath);

        ApiScanResult result = ApiProxyScanner.Scan([dllPath]);

        Assert.False(result.Report.Success);
        ProxyDiagnostic diagnostic = Assert.Single(result.Report.Diagnostics, item => item.Code == "INTERFACE_NOT_RESOLVED");
        Assert.Equal(ProxySeverity.Error, diagnostic.Severity);
        Assert.Equal("FixtureContracts.ISharedContractApi", diagnostic.Interface);
        Assert.Equal("ConsumerMod", diagnostic.Assembly);

        ApiRequestInfo shared = Assert.Single(result.Report.Requests, request => request.InterfaceFullName == "FixtureContracts.ISharedContractApi");
        Assert.False(shared.InterfaceResolved);
        Assert.Null(shared.InterfaceAssembly);
        Assert.Equal(4, result.Report.Requests.Count(request => request.InterfaceResolved));
        Assert.Equal(4, result.Plan.Interfaces.Count);
        Assert.DoesNotContain(result.Plan.Interfaces, entry => entry.InterfaceFullName == "FixtureContracts.ISharedContractApi");
    }

    [Fact]
    public void Scan_MissingAndInvalidAssemblies_ReportDiagnostics()
    {
        using var temp = new TempDirectory("invalid");
        string missingPath = temp.PathOf("missing.dll");
        string invalidPath = temp.PathOf("broken.dll");
        File.WriteAllText(invalidPath, "this is not a managed assembly");

        ApiScanResult result = ApiProxyScanner.Scan([missingPath, invalidPath]);

        Assert.False(result.Report.Success);
        Assert.Empty(result.Report.Assemblies);
        Assert.Empty(result.Report.Requests);
        Assert.Contains(result.Report.Diagnostics, item => item.Code == "ASSEMBLY_NOT_FOUND" && item.Severity == ProxySeverity.Error);
        Assert.Contains(result.Report.Diagnostics, item => item.Code == "ASSEMBLY_INVALID" && item.Severity == ProxySeverity.Error);
        Assert.Empty(result.Plan.Interfaces);
    }

    [Fact]
    public void Scan_MultipleAssemblies_AggregatesProvidersAndRequests()
    {
        ApiScanResult result = ApiProxyScanner.Scan(
            [ProxyTestData.ConsumerModPath, ProxyTestData.ProviderModPath, ProxyTestData.ProviderModPerModPath],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        Assert.Equal(["ConsumerMod", "ProviderMod", "ProviderModPerMod"], result.Report.Assemblies.Select(assembly => assembly.AssemblyName).ToArray());
        Assert.Equal(5, result.Report.Requests.Count);
        Assert.Equal(2, result.Report.Providers.Count);
        Assert.Equal(5, result.Plan.Interfaces.Count);
    }

    [Fact]
    public void Scan_InvalidNamespaceAndRegistryClass_ReportErrors()
    {
        ApiScanResult result = ApiProxyScanner.Scan(
            [ProxyTestData.ConsumerModPath],
            new ApiScanOptions
            {
                SearchDirectories = [ProxyTestData.TestBinDirectory],
                Namespace = "Bad Namespace!",
                RegistryClassName = "class",
            });

        Assert.False(result.Report.Success);
        Assert.Contains(result.Report.Diagnostics, item => item.Code == "INVALID_NAMESPACE" && item.Severity == ProxySeverity.Error);
        Assert.Contains(result.Report.Diagnostics, item => item.Code == "INVALID_REGISTRY_CLASS" && item.Severity == ProxySeverity.Error);
        // Resolved proxies are still planned with the fallback namespace/registry so diagnostics stay actionable.
        Assert.Equal(5, result.Plan.Interfaces.Count);
    }

    [Fact]
    public void Scan_UnsupportedShapes_ReportsStaticAbstractErrorAndRefReturnWarning()
    {
        string path = Path.Combine(ProxyTestData.TestBinDirectory, "UnsupportedShapeMod.dll");
        ApiScanResult result = ApiProxyScanner.Scan(
            [path],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });

        Assert.False(result.Report.Success);
        ProxyDiagnostic error = Assert.Single(result.Report.Diagnostics, item => item.Code == "UNSUPPORTED_INTERFACE_SHAPE");
        Assert.Equal(ProxySeverity.Error, error.Severity);
        Assert.Equal("FixtureUnsupportedShapeMod.IUnsafePointerApi", error.Interface);
        Assert.DoesNotContain(result.Plan.Interfaces, entry => entry.InterfaceFullName == "FixtureUnsupportedShapeMod.IUnsafePointerApi");

        List<ProxyDiagnostic> warnings = result.Report.Diagnostics
            .Where(item => item.Code == "UNSUPPORTED_MEMBER" && item.Severity == ProxySeverity.Warning)
            .ToList();
        Assert.Equal(3, warnings.Count);
        Assert.All(warnings, warning => Assert.Equal("FixtureUnsupportedShapeMod.IRefReturnApi", warning.Interface));

        ApiProxyPlanEntry refEntry = Assert.Single(result.Plan.Interfaces);
        ApiMemberPlan getSlot = Assert.Single(refEntry.Members, member => member.Name == "GetSlot");
        Assert.Equal(ApiMemberKind.Method, getSlot.Kind);
        Assert.True(getSlot.ReturnsByRef);
        Assert.Equal("ref int", "ref " + getSlot.ReturnType);
        ApiMemberPlan counter = Assert.Single(refEntry.Members, member => member.Name == "Counter");
        Assert.Equal(ApiMemberKind.Property, counter.Kind);
        Assert.True(counter.ReturnsByRef);
        ApiMemberPlan indexer = Assert.Single(refEntry.Members, member => member.IsIndexer);
        Assert.True(indexer.ReturnsByRef);
        Assert.Equal("ref int", "ref " + indexer.ReturnType);
    }

    [Fact]
    public void Scan_RealSmapiDll_FindsGmcmGetApiRequest()
    {
        string? smapiPath = ProxyTestData.TryFindRealNoJitSmapiPath();
        if (smapiPath is null)
            return;

        ApiScanResult result = ApiProxyScanner.Scan([smapiPath]);

        Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
        ApiRequestInfo request = Assert.Single(result.Report.Requests);
        Assert.Equal("StardewModdingAPI", request.ConsumerAssembly);
        Assert.Equal("StardewModdingAPI.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi", request.InterfaceFullName);
        Assert.Equal("spacechase0.GenericModConfigMenu", request.RequestedUniqueId);
        Assert.True(request.InterfaceResolved);
        Assert.Equal("StardewModdingAPI", request.InterfaceAssembly);

        ApiProxyPlanEntry entry = Assert.Single(result.Plan.Interfaces);
        Assert.Equal(5, entry.Members.Count);
        Assert.Equal(
            ["AddBoolOption", "AddParagraph", "AddSectionTitle", "AddTextOption", "Register"],
            entry.Members.Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.Contains(entry.Members, member => member.Name == "Register" && member.Signature.Contains("titleScreenOnly = default", StringComparison.Ordinal));
    }

    [Fact]
    public void Scan_InterfaceWithDuplicateBaseInterfaceName_GeneratesAliasedProxyForEachCopy()
    {
        string dir = Path.Combine(Path.GetTempPath(), "proxies-dupbase-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string baseA = Path.Combine(dir, "DupBaseA.dll");
            string baseB = Path.Combine(dir, "DupBaseB.dll");
            string consumer = Path.Combine(dir, "DupConsumer.dll");

            using (var asm = Mono.Cecil.AssemblyDefinition.CreateAssembly(
                       new Mono.Cecil.AssemblyNameDefinition("DupBaseA", new Version(1, 0, 0, 0)), "DupBaseA", Mono.Cecil.ModuleKind.Dll))
            {
                var module = asm.MainModule;
                var iface = new Mono.Cecil.TypeDefinition("DupBase", "IBase", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Interface | Mono.Cecil.TypeAttributes.Abstract, module.TypeSystem.Object);
                iface.Methods.Add(new Mono.Cecil.MethodDefinition("Ping", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Abstract | Mono.Cecil.MethodAttributes.Virtual | Mono.Cecil.MethodAttributes.NewSlot | Mono.Cecil.MethodAttributes.HideBySig, module.TypeSystem.Void));
                module.Types.Add(iface);

                var derived = new Mono.Cecil.TypeDefinition("DupBase", "IDerived", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Interface | Mono.Cecil.TypeAttributes.Abstract, module.TypeSystem.Object);
                derived.Interfaces.Add(new Mono.Cecil.InterfaceImplementation(iface));
                derived.Methods.Add(new Mono.Cecil.MethodDefinition("Pong", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Abstract | Mono.Cecil.MethodAttributes.Virtual | Mono.Cecil.MethodAttributes.NewSlot | Mono.Cecil.MethodAttributes.HideBySig, module.TypeSystem.Void));
                module.Types.Add(derived);
                asm.Write(baseA);
            }

            using (var asm = Mono.Cecil.AssemblyDefinition.CreateAssembly(
                       new Mono.Cecil.AssemblyNameDefinition("DupBaseB", new Version(1, 0, 0, 0)), "DupBaseB", Mono.Cecil.ModuleKind.Dll))
            {
                var module = asm.MainModule;
                var iface = new Mono.Cecil.TypeDefinition("DupBase", "IBase", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Interface | Mono.Cecil.TypeAttributes.Abstract, module.TypeSystem.Object);
                iface.Methods.Add(new Mono.Cecil.MethodDefinition("Ping", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Abstract | Mono.Cecil.MethodAttributes.Virtual | Mono.Cecil.MethodAttributes.NewSlot | Mono.Cecil.MethodAttributes.HideBySig, module.TypeSystem.Void));
                module.Types.Add(iface);
                asm.Write(baseB);
            }

            using (var readA = Mono.Cecil.AssemblyDefinition.ReadAssembly(baseA))
            using (var asm = Mono.Cecil.AssemblyDefinition.CreateAssembly(new Mono.Cecil.AssemblyNameDefinition("DupConsumer", new Version(1, 0, 0, 0)), "DupConsumer", Mono.Cecil.ModuleKind.Dll))
            {
                var module = asm.MainModule;
                var derivedRef = module.ImportReference(readA.MainModule.GetType("DupBase.IDerived"));
                var helperRef = new Mono.Cecil.TypeReference("StardewModdingAPI", "IModHelper", module, new Mono.Cecil.AssemblyNameReference("StardewModdingAPI", new Version(4, 0, 0, 0)));
                var getApiRef = new Mono.Cecil.MethodReference("GetApi", module.TypeSystem.Object, helperRef) { HasThis = true };
                getApiRef.GenericParameters.Add(new Mono.Cecil.GenericParameter("T", getApiRef));
                getApiRef.Parameters.Add(new Mono.Cecil.ParameterDefinition("uniqueID", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.String));
                var getApi = new Mono.Cecil.GenericInstanceMethod(getApiRef);
                getApi.GenericArguments.Add(derivedRef);
                var type = new Mono.Cecil.TypeDefinition("DupConsumer", "ModEntry", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
                var method = new Mono.Cecil.MethodDefinition("Entry", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
                var il = method.Body.GetILProcessor();
                il.Emit(Mono.Cecil.Cil.OpCodes.Ldnull);
                il.Emit(Mono.Cecil.Cil.OpCodes.Ldstr, "dup.derived");
                il.Emit(Mono.Cecil.Cil.OpCodes.Callvirt, getApi);
                il.Emit(Mono.Cecil.Cil.OpCodes.Pop);
                il.Emit(Mono.Cecil.Cil.OpCodes.Ret);
                type.Methods.Add(method);
                module.Types.Add(type);
                asm.Write(consumer);
            }

            ApiScanResult result = ApiProxyScanner.Scan(
                [consumer, baseA, baseB],
                new ApiScanOptions { SearchDirectories = [dir, ProxyTestData.TestBinDirectory] });

            Assert.True(result.Report.Success, string.Join("\n", result.Report.Diagnostics));
            Assert.Empty(result.Report.Diagnostics);
            Assert.Equal(
                [("DupBaseA", "modasm_DupBaseA")],
                result.Plan.AssemblyAliases.Select(alias => (alias.Assembly, alias.Alias)).ToArray());
            ApiProxyPlanEntry entry = Assert.Single(result.Plan.Interfaces);
            Assert.Equal("DupBase.IDerived", entry.InterfaceFullName);
            Assert.Equal("DupBaseA", entry.DeclaringAssembly);
            Assert.Equal("modasm_DupBaseA", entry.DeclaringAssemblyAlias);
            Assert.Equal("modasm_DupBaseA::DupBase.IDerived", entry.InterfaceType);
            Assert.Contains(entry.Members, member => member.DeclaringInterface == "modasm_DupBaseA::DupBase.IDerived");
            Assert.Contains(entry.Members, member => member.DeclaringInterface == "modasm_DupBaseA::DupBase.IBase");
            Assert.Equal(["Ping", "Pong"], entry.Members.Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());

            ApiProxyGenerationResult generation = ApiProxyGenerator.Generate(result);
            Assert.True(generation.Success, string.Join("\n", generation.Diagnostics));
            Assert.Contains("extern alias modasm_DupBaseA;", generation.Source, StringComparison.Ordinal);
            Assert.Contains("typeof(modasm_DupBaseA::DupBase.IDerived)", generation.Source, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
