using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Mono.Cecil;
using StardewModdingAPI.Hosting;

namespace MatrixProbe;

/// <summary>
/// Host-side runtime probes for the mod test matrix (tools/mod-test-matrix/run-matrix.sh):
///   refs <dll...>                                        list assembly references
///   patched-target <patched MatrixTarget.dll> [--search-dir D]...
///                                                        execute the Patcher-patched synthetic target
///   plan <plan.json> <owner> <forbiddenOwner> [--expect-applied N]
///                                                        load a plan into the real HarmonyPlanRegistry
///   catalog <BakedMods.dll> <smapiDir> --search-dir D... [--expect-mods N] [--expect-proxies N]
///           [--expect-plan-applied N] [--proxy-interface <asm> <iface> <sourceId> <targetId>]
///                                                        load a baked catalog, register proxies, inspect plan
///   facade <0Harmony.dll> <mod.dll> --search-dir D... [--redirect] [--plan plan.json] [--expect-calls N]
///          [--owner ID]                                 run the AOT-safe facade PatchAll against a mod assembly
///   save-roundtrip <SaveSerialization.dll> <gameDir> --mod <mod.dll...>
///                                                        round-trip a SaveGame with a custom GameLocation subclass
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: MatrixProbe refs|patched-target|plan|catalog|facade|save-roundtrip ...");
            return 2;
        }

        try
        {
            return args[0] switch
            {
                "refs" => Refs(args.Skip(1).ToArray()),
                "patched-target" => PatchedTarget(args.Skip(1).ToArray()),
                "plan" => Plan(args.Skip(1).ToArray()),
                "catalog" => Catalog(args.Skip(1).ToArray()),
                "facade" => Facade(args.Skip(1).ToArray()),
                "save-roundtrip" => SaveRoundTrip(args.Skip(1).ToArray()),
                _ => Unknown(args[0]),
            };
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            Console.Error.WriteLine($"FAIL: {ex.InnerException.GetType().Name}: {ex.InnerException.Message}");
            return 1;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"FAIL: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"unknown probe command '{command}'");
        return 2;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"FAIL: {message}");
        return 1;
    }

    // ------------------------------------------------------------------ refs
    private static int Refs(string[] paths)
    {
        if (paths.Length == 0)
            return Fail("refs requires at least one assembly path");
        foreach (string path in paths)
        {
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(Path.GetFullPath(path));
            string refs = string.Join(", ", assembly.MainModule.AssemblyReferences.Select(r => $"{r.Name}@{r.Version}"));
            Console.WriteLine($"refs: {Path.GetFileName(path)} -> {refs}");
        }

        return 0;
    }

    // -------------------------------------------------------- patched-target
    private static int PatchedTarget(string[] args)
    {
        if (args.Length == 0)
            return Fail("patched-target requires <patched.dll> [--search-dir D]...");
        string path = Path.GetFullPath(args[0]);
        var searchDirs = new List<string> { Path.GetDirectoryName(path)! };
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--search-dir" && i + 1 < args.Length)
                searchDirs.Add(Path.GetFullPath(args[++i]));
            else
                return Fail($"unknown patched-target option '{args[i]}'");
        }

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (string dir in searchDirs)
            {
                string candidate = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(candidate))
                    return context.LoadFromAssemblyPath(candidate);
            }

            return null;
        };

        Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        Type probeType = assembly.GetType("MatrixGame.FarmProbe") ?? throw new InvalidOperationException("MatrixGame.FarmProbe not found");
        object probe = Activator.CreateInstance(probeType) ?? throw new InvalidOperationException("FarmProbe ctor failed");
        var failures = new List<string>();
        var lines = new List<string>();

        void Check(string name, object? actual, object? expected)
        {
            bool ok = Equals(actual, expected);
            lines.Add($"{name}={(ok ? "OK" : "MISMATCH")} actual={actual} expected={expected}");
            if (!ok)
                failures.Add($"{name}: actual={actual} expected={expected}");
        }

        object? Call(string method, params object?[] callArgs) =>
            probeType.GetMethod(method, BindingFlags.Public | BindingFlags.Instance)!.Invoke(probe, callArgs);

        object? GetProperty(string name) => probeType.GetProperty(name)!.GetValue(probe);

        // Score: prefix writes __state + ___bonus += 1; postfix adds __state + __0; Score(3): (3+6) + 30 + 3 = 42.
        Check("Score(3)", Call("Score", 3), 42);
        Check("Calls after Score", GetProperty("Calls"), 1);
        Check("Bonus after Score", GetProperty("Bonus"), 6);

        // Skipped: bool prefix returns false (original not called); postfix sets __result = state + 7 = 104 + 7 = 111.
        Check("Skipped(4)", Call("Skipped", 4), 111);
        Check("Calls after Skipped", GetProperty("Calls"), 1);

        // RefTarget: prefix sets value += 10 (-> 15) and doubled = -1; original doubles 15 -> 30 and returns 15 + 6 (bonus was
        // incremented to 6 by Score's prefix); postfix adds value + doubled = 45; caller sees doubled = 30.
        object?[] refArgs = { 5, 0 };
        object? refResult = probeType.GetMethod("RefTarget")!.Invoke(probe, refArgs);
        Check("RefTarget(5) result", refResult, 66);
        Check("RefTarget(5) out doubled", refArgs[1], 30);
        Check("Calls after RefTarget", GetProperty("Calls"), 2);

        // Throwing(7): prefix state = 1007; original throws; finalizer suppresses and returns 1007 + 100 = 1107.
        Check("Throwing(7)", Call("Throwing", 7), 1107);
        Check("Calls after Throwing(7)", GetProperty("Calls"), 3);

        // Throwing(-3): normal return -3, postfix + 5 = 2, finalizer passes the normal path through.
        Check("Throwing(-3)", Call("Throwing", -3), 2);
        Check("Calls after Throwing(-3)", GetProperty("Calls"), 4);

        // Branch: postfix +1 on every ret; finalizer passes through. Branch(-2) = -1 + 1 = 0; Branch(1) = (1 + 6) + 1 = 8.
        Check("Branch(-2)", Call("Branch", -2), 0);
        Check("Branch(1)", Call("Branch", 1), 8);
        Check("Calls after Branch", GetProperty("Calls"), 6);

        // Nested target MatrixGame.Outer+Inner::Sum(int): postfix adds __instance.X + add.
        Type innerType = assembly.GetType("MatrixGame.Outer+Inner") ?? throw new InvalidOperationException("MatrixGame.Outer+Inner not found");
        object inner = Activator.CreateInstance(innerType)!;
        innerType.GetField("X")!.SetValue(inner, 10);
        object? sum = innerType.GetMethod("Sum")!.Invoke(inner, new object[] { 4 });
        Check("Outer+Inner.Sum(4)", sum, 28);

        foreach (string line in lines)
            Console.WriteLine($"patched-target: {line}");

        return failures.Count == 0 ? 0 : Fail("patched target mismatches: " + string.Join("; ", failures));
    }

    // ------------------------------------------------------------------ plan
    private static int Plan(string[] args)
    {
        if (args.Length < 3)
            return Fail("plan requires <plan.json> <owner> <forbiddenOwner> [--expect-applied N]");
        string planPath = args[0];
        string owner = args[1];
        string forbiddenOwner = args[2];
        int? expectApplied = null;
        for (int i = 3; i < args.Length; i++)
        {
            if (args[i] == "--expect-applied" && i + 1 < args.Length)
                expectApplied = int.Parse(args[++i]);
            else
                return Fail($"unknown plan option '{args[i]}'");
        }

        string json = File.ReadAllText(planPath);
        HarmonyPlanRegistry.LoadFromJson(json);
        IReadOnlyList<HarmonyPatchPlanEntry> entries = HarmonyPlanRegistry.Entries;
        int applied = entries.Count(e => e.Status == HarmonyPatchStatus.Applied);
        int bad = 0;
        foreach (HarmonyPatchPlanEntry entry in entries)
        {
            HarmonyRuntimePatchResult withOwner = HarmonyPlanRegistry.CheckRuntimePatch(entry.Owner, entry.Target, entry.Kind, entry.PatchMethod);
            HarmonyRuntimePatchResult withForbidden = HarmonyPlanRegistry.CheckRuntimePatch(forbiddenOwner, entry.Target, entry.Kind, entry.PatchMethod);
            bool ok = entry.Owner == owner
                && entry.Status == HarmonyPatchStatus.Applied
                && withOwner == HarmonyRuntimePatchResult.AlreadyApplied
                && withForbidden == HarmonyRuntimePatchResult.NotPlanned
                && !entry.Target.Contains('/');
            if (!ok)
                bad++;
            Console.WriteLine($"plan: {(ok ? "OK" : "BAD")} owner={entry.Owner} kind={entry.Kind} status={entry.Status} target={entry.Target} patch={entry.PatchMethod} check={withOwner} forbidden={withForbidden}");
        }

        Console.WriteLine($"plan: entries={entries.Count} applied={applied} bad={bad} summary=\"{HarmonyPlanRegistry.GetSummary()}\"");
        if (bad != 0)
            return Fail($"{bad} plan entries failed owner/target/status lookup");
        if (expectApplied is not null && applied != expectApplied)
            return Fail($"expected {expectApplied} applied entries, got {applied}");
        if (entries.Any(e => e.Owner != owner))
            return Fail($"plan entry owner is not '{owner}'");
        return 0;
    }

    // --------------------------------------------------------------- catalog
    private static int Catalog(string[] args)
    {
        if (args.Length < 2)
            return Fail("catalog requires <BakedMods.dll> <smapiDir> [--search-dir D]... [--expect-mods N] [--expect-proxies N] [--expect-plan-applied N] [--proxy-interface <assembly> <fullName> <sourceId> <targetId>]");
        string catalogDll = Path.GetFullPath(args[0]);
        string smapiDir = Path.GetFullPath(args[1]);
        var searchDirs = new List<string> { smapiDir, Path.GetDirectoryName(catalogDll)! };
        int? expectMods = null;
        int? expectProxies = null;
        int? expectPlanApplied = null;
        string? proxyAssembly = null;
        string? proxyInterface = null;
        string? proxySourceId = null;
        string? proxyTargetId = null;
        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--search-dir":
                    searchDirs.Add(Path.GetFullPath(args[++i]));
                    break;
                case "--expect-mods":
                    expectMods = int.Parse(args[++i]);
                    break;
                case "--expect-proxies":
                    expectProxies = int.Parse(args[++i]);
                    break;
                case "--expect-plan-applied":
                    expectPlanApplied = int.Parse(args[++i]);
                    break;
                case "--proxy-interface":
                    proxyAssembly = args[++i];
                    proxyInterface = args[++i];
                    proxySourceId = args[++i];
                    proxyTargetId = args[++i];
                    break;
                default:
                    return Fail($"unknown catalog option '{args[i]}'");
            }
        }

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (string dir in searchDirs)
            {
                string candidate = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(candidate))
                    return context.LoadFromAssemblyPath(candidate);
            }

            return null;
        };

        Assembly smapi = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(smapiDir, "StardewModdingAPI.dll"));
        Assembly catalogAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(catalogDll);
        Type catalogType = catalogAsm.GetType("StardewMAPI.Nx.Baked.GeneratedBakedModCatalog") ?? throw new InvalidOperationException("GeneratedBakedModCatalog not found");
        object catalog = Activator.CreateInstance(catalogType) ?? throw new InvalidOperationException("catalog ctor failed");
        var mods = ((IEnumerable)catalogType.GetProperty("Mods")!.GetValue(catalog)!).Cast<object>().ToList();
        int contentPacks = 0;
        var bad = new List<string>();
        foreach (object entry in mods)
        {
            Type entryType = entry.GetType();
            object manifest = entryType.GetProperty("Manifest")!.GetValue(entry)!;
            Type manifestType = manifest.GetType();
            string id = (string)manifestType.GetProperty("UniqueID")!.GetValue(manifest)!;
            string name = (string)manifestType.GetProperty("Name")!.GetValue(manifest)!;
            string version = manifestType.GetProperty("Version")!.GetValue(manifest)!.ToString()!;
            string? entryDll = (string?)manifestType.GetProperty("EntryDll")?.GetValue(manifest);
            object? contentPackFor = manifestType.GetProperty("ContentPackFor")?.GetValue(manifest);
            string? contentPackForId = contentPackFor is null ? null : (string?)contentPackFor.GetType().GetProperty("UniqueID")?.GetValue(contentPackFor);
            string dir = (string)entryType.GetProperty("DirectoryPath")!.GetValue(entry)!;
            Type? modType = (Type?)entryType.GetProperty("ModType")!.GetValue(entry);
            bool ok = !string.IsNullOrWhiteSpace(id)
                && dir.StartsWith("/switch/StardewMAPI-nx/Mods/", StringComparison.Ordinal)
                && ((contentPackForId is null) == (modType is not null));
            if (contentPackForId is not null)
                contentPacks++;
            if (!ok)
                bad.Add(id);
            Console.WriteLine($"catalog-mod: id={id} name=\"{name}\" version={version} dir={dir} type={(modType is null ? "<content pack>" : modType.FullName + " (" + modType.Assembly.GetName().Name + ")")} entryDll={entryDll ?? "<none>"} contentPackFor={contentPackForId ?? "<none>"} ok={ok}");
        }

        var proxyProvider = catalogType.GetInterface("StardewModdingAPI.Hosting.IBakedProxyProvider");
        Type registryType = smapi.GetType("StardewModdingAPI.Hosting.BakedApiProxyRegistry") ?? throw new InvalidOperationException("BakedApiProxyRegistry not found");
        registryType.GetMethod("Clear")!.Invoke(null, null);
        if (proxyProvider is not null)
            catalogType.GetMethod("RegisterInterfaceProxies")!.Invoke(catalog, null);
        int proxyCount = (int)registryType.GetProperty("Count")!.GetValue(null)!;
        Console.WriteLine($"catalog: mods={mods.Count} contentPacks={contentPacks} bad={bad.Count} proxies={proxyCount}");

        bool proxyCreated = false;
        if (proxyAssembly is not null)
        {
            Assembly modAsm = searchDirs.Select(d => Path.Combine(d, proxyAssembly + ".dll")).Where(File.Exists).Select(AssemblyLoadContext.Default.LoadFromAssemblyPath).FirstOrDefault()
                ?? throw new InvalidOperationException($"proxy interface assembly '{proxyAssembly}' not found in search dirs");
            Type ifaceType = modAsm.GetType(proxyInterface!) ?? throw new InvalidOperationException($"interface '{proxyInterface}' not found");
            MethodInfo tryCreate = registryType.GetMethod("TryCreate")!.MakeGenericMethod(ifaceType);
            object?[] createArgs = { new object(), proxySourceId, proxyTargetId, null };
            proxyCreated = (bool)tryCreate.Invoke(null, createArgs)!;
            object? proxy = createArgs[3];
            proxyCreated = proxyCreated && proxy is not null && ifaceType.IsInstanceOfType(proxy);
            Console.WriteLine($"catalog-proxy: interface={proxyInterface} target={proxyTargetId} created={proxyCreated} proxy={proxy?.GetType().FullName ?? "<null>"}");
        }

        string planJson = (string)catalogType.GetProperty("HarmonyPlanJson")!.GetValue(catalog)!;
        HarmonyPlanRegistry.LoadFromJson(planJson);
        int planEntries = HarmonyPlanRegistry.Entries.Count;
        int planApplied = HarmonyPlanRegistry.CountApplied;
        int slash = HarmonyPlanRegistry.Entries.Count(e => e.Target.Contains('/'));
        Console.WriteLine($"catalog-plan: entries={planEntries} applied={planApplied} slashTargets={slash} summary=\"{HarmonyPlanRegistry.GetSummary()}\"");

        if (bad.Count > 0)
            return Fail("catalog entries failed checks: " + string.Join(",", bad));
        if (expectMods is not null && mods.Count != expectMods)
            return Fail($"expected {expectMods} catalog mods, got {mods.Count}");
        if (expectProxies is not null && proxyCount != expectProxies)
            return Fail($"expected {expectProxies} registered proxies, got {proxyCount}");
        if (expectPlanApplied is not null && planApplied != expectPlanApplied)
            return Fail($"expected {expectPlanApplied} applied plan entries, got {planApplied}");
        if (slash != 0)
            return Fail("catalog plan contains '/' nested type names");
        if (proxyAssembly is not null && !proxyCreated)
            return Fail("generated API proxy could not be created for the requested interface");
        return 0;
    }

    // ---------------------------------------------------------------- facade
    private static int Facade(string[] args)
    {
        if (args.Length < 2)
            return Fail("facade requires <0Harmony.dll> <mod.dll> [--search-dir D] [--redirect] [--plan plan.json] [--expect-calls N] [--owner ID]");
        string facadePath = Path.GetFullPath(args[0]);
        string modPath = Path.GetFullPath(args[1]);
        var searchDirs = new List<string>();
        string? planPath = null;
        bool redirect = false;
        int? expectCalls = null;
        string owner = "Matrix.M3.Harmony";
        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--search-dir":
                    searchDirs.Add(Path.GetFullPath(args[++i]));
                    break;
                case "--redirect":
                    redirect = true;
                    break;
                case "--plan":
                    planPath = args[++i];
                    break;
                case "--expect-calls":
                    expectCalls = int.Parse(args[++i]);
                    break;
                case "--owner":
                    owner = args[++i];
                    break;
                default:
                    return Fail($"unknown facade option '{args[i]}'");
            }
        }

        searchDirs.Add(Path.GetDirectoryName(modPath)!);
        Assembly facadeAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(facadePath);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name == "0Harmony")
                return redirect ? facadeAssembly : null;
            foreach (string dir in searchDirs)
            {
                string candidate = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(candidate))
                    return context.LoadFromAssemblyPath(candidate);
            }

            return null;
        };

        if (planPath is not null)
            HarmonyPlanRegistry.LoadFromJson(File.ReadAllText(planPath));

        var calls = new List<string>();
        Type bridgeType = facadeAssembly.GetType("HarmonyLib.HarmonyRuntimeBridge") ?? throw new InvalidOperationException("HarmonyLib.HarmonyRuntimeBridge not found");
        var checkPatch = new Func<string, string, string, string?, int>((callOwner, target, kind, patchMethod) =>
        {
            calls.Add($"{callOwner}|{kind}|{target}|{patchMethod}");
            HarmonyPatchKind parsedKind = Enum.Parse<HarmonyPatchKind>(kind, ignoreCase: true);
            return (int)HarmonyPlanRegistry.CheckRuntimePatch(callOwner, target, parsedKind, patchMethod);
        });
        bridgeType.GetProperty("CheckPatch")!.SetValue(null, checkPatch);
        bridgeType.GetProperty("LogDiagnostic")!.SetValue(null, new Action<string>(line => Console.WriteLine($"facade-diag: {line}")));

        Assembly modAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(modPath);
        Type harmonyType = facadeAssembly.GetType("HarmonyLib.Harmony") ?? throw new InvalidOperationException("HarmonyLib.Harmony not found");
        object harmony = Activator.CreateInstance(harmonyType, new object[] { owner })!;
        MethodInfo patchAll = harmonyType.GetMethod("PatchAll", new[] { typeof(Assembly) })
            ?? throw new InvalidOperationException("Harmony.PatchAll(Assembly) not found in facade");
        patchAll.Invoke(harmony, new object[] { modAssembly });

        int appliedCalls = calls.Count(c => c.StartsWith(owner + "|", StringComparison.Ordinal));
        int nestedCalls = calls.Count(c => c.Contains("Outer+Inner::Sum(System.Int32)", StringComparison.Ordinal));
        int slashTargets = calls.Count(c => c.Split('|')[2].Contains('/'));
        foreach (string call in calls)
            Console.WriteLine($"facade-call: {call}");

        IReadOnlyList<string> diagnostics = (IReadOnlyList<string>)bridgeType.GetProperty("RecentDiagnostics")!.GetValue(null)!;
        Console.WriteLine($"facade: owner={owner} calls={calls.Count} ownerCalls={appliedCalls} nestedCalls={nestedCalls} slashTargets={slashTargets} diagnostics={diagnostics.Count}");
        if (expectCalls is not null && calls.Count != expectCalls)
            return Fail($"expected {expectCalls} bridge calls, got {calls.Count}");
        if (calls.Count > 0)
        {
            if (appliedCalls != calls.Count)
                return Fail("facade did not pass the Harmony owner ID to the bridge");
            if (nestedCalls == 0)
                return Fail("facade did not report the nested target as MatrixGame.Outer+Inner::Sum(System.Int32)");
            if (slashTargets != 0)
                return Fail("facade reported a '/' nested type name");
        }

        return 0;
    }

    // -------------------------------------------------------- save-roundtrip
    private static int SaveRoundTrip(string[] args)
    {
        if (args.Length < 2)
            return Fail("save-roundtrip requires <SaveSerialization.dll> <gameDir> --mod <mod.dll...>");
        string saveDll = Path.GetFullPath(args[0]);
        string gameDir = Path.GetFullPath(args[1]);
        var modPaths = new List<string>();
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--mod" && i + 1 < args.Length)
                modPaths.Add(Path.GetFullPath(args[++i]));
            else
                return Fail($"unknown save-roundtrip option '{args[i]}'");
        }

        var searchDirs = new List<string> { gameDir, Path.GetDirectoryName(saveDll)! };
        searchDirs.AddRange(modPaths.Select(p => Path.GetDirectoryName(p)!));
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (string dir in searchDirs)
            {
                string candidate = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(candidate))
                    return context.LoadFromAssemblyPath(candidate);
            }

            return null;
        };

        Assembly saveAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(saveDll);
        Assembly gameAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameDir, "Stardew Valley.dll"));
        var modAsms = modPaths.Select(p => AssemblyLoadContext.Default.LoadFromAssemblyPath(p)).ToArray();

        Type saveGameType = gameAsm.GetType("StardewValley.SaveGame") ?? throw new InvalidOperationException("StardewValley.SaveGame not found");
        Type customLocationType = modAsms.Select(a => a.GetType("Matrix.SaveCustom.MatrixCustomLocation")).FirstOrDefault(t => t is not null)
            ?? throw new InvalidOperationException("Matrix.SaveCustom.MatrixCustomLocation not found in mod assemblies");
        Type customDataType = modAsms.Select(a => a.GetType("Matrix.SaveCustom.MatrixLocationData")).FirstOrDefault(t => t is not null)
            ?? throw new InvalidOperationException("Matrix.SaveCustom.MatrixLocationData not found in mod assemblies");

        object save = Activator.CreateInstance(saveGameType) ?? throw new InvalidOperationException("SaveGame ctor failed");
        FieldInfo? locationsField = saveGameType.GetField("locations", BindingFlags.Public | BindingFlags.Instance);
        PropertyInfo? locationsProperty = locationsField is null ? saveGameType.GetProperty("locations", BindingFlags.Public | BindingFlags.Instance) : null;
        Type listType = locationsField?.FieldType ?? locationsProperty?.PropertyType ?? throw new InvalidOperationException("SaveGame.locations not found");
        var locations = (IList)Activator.CreateInstance(listType)!;

        object location = Activator.CreateInstance(customLocationType) ?? throw new InvalidOperationException("custom location ctor failed");
        customLocationType.GetProperty("Marker")!.SetValue(location, "matrix-roundtrip");
        customLocationType.GetField("Counter")!.SetValue(location, 77);
        object data = Activator.CreateInstance(customDataType) ?? throw new InvalidOperationException("custom data ctor failed");
        customDataType.GetField("Seed")!.SetValue(data, 12345);
        customDataType.GetProperty("Label")!.SetValue(data, "hello");
        var tags = (IList)customDataType.GetProperty("Tags")!.GetValue(data)!;
        tags.Add("alpha");
        tags.Add("beta");
        var counters = (IDictionary)customDataType.GetProperty("Counters")!.GetValue(data)!;
        counters["k"] = 9;
        customLocationType.GetProperty("Data")!.SetValue(location, data);
        locations.Add(location);
        if (locationsField is not null)
            locationsField.SetValue(save, locations);
        else
            locationsProperty!.SetValue(save, locations);

        Type codecType = saveAsm.GetType("StardewMAPI.Nx.SaveSerialization.SaveJsonCodec") ?? throw new InvalidOperationException("SaveJsonCodec not found");
        MethodInfo serialize = codecType.GetMethod("Serialize", BindingFlags.Public | BindingFlags.Static, new[] { saveGameType, typeof(bool) })
            ?? throw new InvalidOperationException("SaveJsonCodec.Serialize(SaveGame, bool) not found");
        MethodInfo deserialize = codecType.GetMethod("Deserialize", BindingFlags.Public | BindingFlags.Static, new[] { typeof(byte[]) })
            ?? throw new InvalidOperationException("SaveJsonCodec.Deserialize(byte[]) not found");

        int failures = 0;
        foreach (bool compress in new[] { false, true })
        {
            byte[] bytes = (byte[])serialize.Invoke(null, new object[] { save, compress })!;
            bool magicOk = bytes.Length > 5 && bytes[0] == (byte)'S' && bytes[1] == (byte)'J' && bytes[2] == (byte)'0' && bytes[3] == (byte)'1';
            int expectedFlag = compress ? 1 : 0;
            bool flagOk = bytes.Length > 5 && bytes[4] == expectedFlag;

            object? roundTripped = deserialize.Invoke(null, new object[] { bytes });
            IList? backLocations = (IList?)(locationsField?.GetValue(roundTripped) ?? locationsProperty?.GetValue(roundTripped));
            object? backLocation = backLocations is { Count: 1 } ? backLocations[0] : null;
            bool typeOk = backLocation is not null && backLocation.GetType() == customLocationType;
            bool markerOk = typeOk && Equals(customLocationType.GetProperty("Marker")!.GetValue(backLocation), "matrix-roundtrip");
            bool counterOk = typeOk && Equals(customLocationType.GetField("Counter")!.GetValue(backLocation), 77);
            object? backData = typeOk ? customLocationType.GetProperty("Data")!.GetValue(backLocation) : null;
            bool dataOk = backData is not null
                && Equals(customDataType.GetField("Seed")!.GetValue(backData), 12345)
                && Equals(customDataType.GetProperty("Label")!.GetValue(backData), "hello")
                && ((IList)customDataType.GetProperty("Tags")!.GetValue(backData)!).Cast<object>().SequenceEqual(new object[] { "alpha", "beta" })
                && ((IDictionary)customDataType.GetProperty("Counters")!.GetValue(backData)!).Count == 1
                && Equals(((IDictionary)customDataType.GetProperty("Counters")!.GetValue(backData)!)["k"], 9);
            bool ok = magicOk && flagOk && backLocations is { Count: 1 } && typeOk && markerOk && counterOk && dataOk;
            Console.WriteLine($"save-roundtrip: compress={compress} bytes={bytes.Length} magic={magicOk} flag={flagOk} location={(backLocation?.GetType().FullName ?? "<null>")} marker={markerOk} counter={counterOk} data={dataOk} ok={ok}");
            if (!ok)
                failures++;
        }

        return failures == 0 ? 0 : Fail($"{failures} save round-trip variant(s) failed");
    }
}
