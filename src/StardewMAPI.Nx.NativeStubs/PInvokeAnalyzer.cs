namespace StardewMAPI.Nx.NativeStubs;

/// <summary>One declaring site (library + importer count) of a stub symbol.</summary>
/// <param name="Library">Raw library module name.</param>
/// <param name="ImporterCount">Number of <c>DllImport</c> declaration sites in that library.</param>
internal sealed record PInvokeStubSite(string Library, int ImporterCount);

/// <summary>A unique stubbed native symbol ready for C rendering.</summary>
/// <param name="Symbol">Original ELF symbol name / native entry point.</param>
/// <param name="CIdentifier">C function identifier emitted (equal to <paramref name="Symbol"/> unless <paramref name="RequiresAsmAlias"/>).</param>
/// <param name="RequiresAsmAlias">Whether the definition needs a GCC <c>__asm__("symbol")</c> label.</param>
/// <param name="AliasReason">Why the alias is required.</param>
/// <param name="Sites">All declaring library sites sorted ordinally by library; the first is the primary library.</param>
internal sealed record PInvokeStubTarget(
    string Symbol,
    string CIdentifier,
    bool RequiresAsmAlias,
    string? AliasReason,
    IReadOnlyList<PInvokeStubSite> Sites)
{
    /// <summary>Gets the primary (ordinally first) declaring library used for output ordering.</summary>
    public string PrimaryLibrary => Sites[0].Library;
}

/// <summary>Complete classification/generation analysis of a set of imports.</summary>
internal sealed record PInvokeAnalysis(
    IReadOnlyList<PInvokeLibraryGroup> Libraries,
    IReadOnlyList<PInvokeSymbolCollision> Collisions,
    IReadOnlyList<PInvokeWarning> Warnings,
    IReadOnlyList<SpecialSymbol> SpecialSymbols,
    IReadOnlyList<PInvokeStubTarget> StubTargets,
    int ImportSites,
    int UniqueSymbols,
    int StubLibraries,
    int RealLibraries,
    int ExcludedLibraries,
    int UnmatchedLibraries,
    int StubbedSymbols,
    int RealLibrarySymbols,
    int RealLibraryCollisionSymbols,
    int ExcludedSymbols,
    int ExcludedLibrarySymbols,
    int UnmatchedSymbols,
    int ReservedSymbols,
    int InvalidSymbolNames,
    int StubLibraryCount);

/// <summary>Applies <see cref="PInvokePolicy"/> to scanned imports and builds report/group/symbol models.</summary>
internal static class PInvokeAnalyzer
{
    public static PInvokeAnalysis Analyze(IReadOnlyList<PInvokeImport> imports, PInvokePolicy policy, bool includeRealLibrarySymbols)
    {
        ArgumentNullException.ThrowIfNull(imports);
        ArgumentNullException.ThrowIfNull(policy);

        HashSet<string> realLibraries = PInvokePolicy.NormalizeLibraryList(policy.RealLibraries);
        HashSet<string> excludedLibraries = PInvokePolicy.NormalizeLibraryList(policy.ExcludeLibraries);
        var excludedSymbols = new HashSet<string>(policy.ExcludeSymbols, StringComparer.Ordinal);

        // 1. Group imports by raw library name, then by entry point.
        var importsByLibrary = new Dictionary<string, List<PInvokeImport>>(StringComparer.Ordinal);
        foreach (PInvokeImport import in imports)
        {
            if (!importsByLibrary.TryGetValue(import.Library, out List<PInvokeImport>? list))
            {
                list = [];
                importsByLibrary.Add(import.Library, list);
            }

            list.Add(import);
        }

        string[] libraryNames = [.. importsByLibrary.Keys.OrderBy(name => name, StringComparer.Ordinal)];
        var libraries = new Dictionary<string, LibraryState>(StringComparer.Ordinal);
        foreach (string library in libraryNames)
        {
            string canonical = PInvokePolicy.NormalizeLibraryName(library);
            PInvokeLibraryClassification classification =
                excludedLibraries.Contains(canonical) ? PInvokeLibraryClassification.ExcludedLibrary
                : realLibraries.Contains(canonical) ? PInvokeLibraryClassification.RealLibrary
                : PInvokePolicy.MatchesStubPatterns(library, policy.StubLibraryPatterns) ? PInvokeLibraryClassification.Stubbed
                : PInvokeLibraryClassification.Unmatched;

            var bySymbol = new Dictionary<string, List<PInvokeImport>>(StringComparer.Ordinal);
            foreach (PInvokeImport import in importsByLibrary[library])
            {
                if (!bySymbol.TryGetValue(import.EntryPoint, out List<PInvokeImport>? list))
                {
                    list = [];
                    bySymbol.Add(import.EntryPoint, list);
                }

                list.Add(import);
            }

            libraries.Add(library, new LibraryState(library, canonical, classification, bySymbol));
        }

        // 2. Build global per-symbol views (sites in ordinal library order).
        var symbolStates = new SortedDictionary<string, SymbolState>(StringComparer.Ordinal);
        foreach (string library in libraryNames)
        {
            LibraryState state = libraries[library];
            foreach (string entryPoint in state.ImportsBySymbol.Keys.OrderBy(name => name, StringComparer.Ordinal))
            {
                if (!symbolStates.TryGetValue(entryPoint, out SymbolState? symbol))
                {
                    symbol = new SymbolState(entryPoint);
                    symbolStates.Add(entryPoint, symbol);
                }

                symbol.Sites.Add((state, state.ImportsBySymbol[entryPoint]));
            }
        }

        // 3. Decide the disposition of every unique symbol.
        foreach (SymbolState symbol in symbolStates.Values)
        {
            bool hasStubTarget = symbol.Sites.Exists(site => site.Library.Classification == PInvokeLibraryClassification.Stubbed);
            bool hasReal = symbol.Sites.Exists(site => site.Library.Classification == PInvokeLibraryClassification.RealLibrary);
            bool hasExcluded = symbol.Sites.Exists(site => site.Library.Classification == PInvokeLibraryClassification.ExcludedLibrary);
            bool stubCandidate = hasStubTarget || (includeRealLibrarySymbols && hasReal);

            symbol.Disposition = excludedSymbols.Contains(symbol.Symbol) ? PInvokeSymbolDisposition.ExcludedSymbol
                : hasReal && !includeRealLibrarySymbols ? (hasStubTarget ? PInvokeSymbolDisposition.RealLibraryCollision : PInvokeSymbolDisposition.RealLibrary)
                : stubCandidate ? (CStubNames.GetInvalidElfNameReason(symbol.Symbol) is not null ? PInvokeSymbolDisposition.InvalidSymbolName
                    : CStubNames.IsReservedRuntimeSymbol(symbol.Symbol) ? PInvokeSymbolDisposition.ReservedSymbol
                    : PInvokeSymbolDisposition.Stub)
                : hasExcluded ? PInvokeSymbolDisposition.ExcludedLibrary
                : PInvokeSymbolDisposition.Unmatched;
        }

        // 4. Allocate C identifiers for stubbed symbols (direct identifiers first, then deterministic mangling).
        var usedIdentifiers = new HashSet<string>(StringComparer.Ordinal);
        var stubSymbols = new Dictionary<string, StubSymbolInfo>(StringComparer.Ordinal);
        foreach (SymbolState symbol in symbolStates.Values)
        {
            if (symbol.Disposition != PInvokeSymbolDisposition.Stub)
            {
                continue;
            }

            bool needsAlias = CStubNames.NeedsAsmAlias(symbol.Symbol, out string aliasReason);
            var info = new StubSymbolInfo(symbol.Symbol, needsAlias ? string.Empty : symbol.Symbol, needsAlias, needsAlias ? aliasReason : null);
            stubSymbols.Add(symbol.Symbol, info);
            if (!needsAlias)
            {
                usedIdentifiers.Add(symbol.Symbol);
            }
        }

        foreach (SymbolState symbol in symbolStates.Values)
        {
            if (symbol.Disposition == PInvokeSymbolDisposition.Stub && stubSymbols[symbol.Symbol].RequiresAsmAlias)
            {
                StubSymbolInfo info = stubSymbols[symbol.Symbol];
                info.CIdentifier = CStubNames.CreateMangledIdentifier(symbol.Symbol, usedIdentifiers);
            }
        }

        // 5. Build library groups and stub targets.
        var libraryGroups = new List<PInvokeLibraryGroup>(libraryNames.Length);
        foreach (string library in libraryNames)
        {
            LibraryState state = libraries[library];
            var symbolGroups = new List<PInvokeSymbolGroup>(state.ImportsBySymbol.Count);
            int stubbedCount = 0;
            foreach (string entryPoint in state.ImportsBySymbol.Keys.OrderBy(name => name, StringComparer.Ordinal))
            {
                List<PInvokeImport> list = state.ImportsBySymbol[entryPoint];
                PInvokeSymbolDisposition disposition = symbolStates[entryPoint].Disposition;
                if (disposition == PInvokeSymbolDisposition.Stub)
                {
                    stubbedCount++;
                }

                PInvokeImport first = list[0];
                symbolGroups.Add(new PInvokeSymbolGroup(library, entryPoint, first.ReturnType, first.ParameterTypes, disposition, list.Count, [.. list]));
            }

            libraryGroups.Add(new PInvokeLibraryGroup(
                library,
                state.CanonicalLibrary,
                state.Classification,
                state.ImportsBySymbol.Values.Sum(list => list.Count),
                symbolGroups.Count,
                stubbedCount,
                symbolGroups));
        }

        var stubTargets = new List<PInvokeStubTarget>();
        var stubSiteLibraries = new HashSet<string>(StringComparer.Ordinal);
        foreach (SymbolState symbol in symbolStates.Values)
        {
            if (symbol.Disposition != PInvokeSymbolDisposition.Stub)
            {
                continue;
            }

            StubSymbolInfo info = stubSymbols[symbol.Symbol];
            var sites = new PInvokeStubSite[symbol.Sites.Count];
            for (int i = 0; i < symbol.Sites.Count; i++)
            {
                var (library, list) = symbol.Sites[i];
                sites[i] = new PInvokeStubSite(library.Library, list.Count);
                if (library.Classification == PInvokeLibraryClassification.Stubbed
                    || (includeRealLibrarySymbols && library.Classification == PInvokeLibraryClassification.RealLibrary))
                {
                    stubSiteLibraries.Add(library.Library);
                }
            }

            stubTargets.Add(new PInvokeStubTarget(symbol.Symbol, info.CIdentifier, info.RequiresAsmAlias, info.AliasReason, sites));
        }

        stubTargets.Sort(static (left, right) =>
        {
            int byLibrary = string.CompareOrdinal(left.PrimaryLibrary, right.PrimaryLibrary);
            return byLibrary != 0 ? byLibrary : string.CompareOrdinal(left.Symbol, right.Symbol);
        });

        // 6. Cross-library collisions.
        var collisions = new List<PInvokeSymbolCollision>();
        foreach (SymbolState symbol in symbolStates.Values)
        {
            if (symbol.Sites.Count <= 1)
            {
                continue;
            }

            var collisionLibraries = new string[symbol.Sites.Count];
            var importers = new List<string>();
            var seenImporters = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < symbol.Sites.Count; i++)
            {
                collisionLibraries[i] = symbol.Sites[i].Library.Library;
                foreach (PInvokeImport import in symbol.Sites[i].Imports)
                {
                    if (seenImporters.Add(import.Importer))
                    {
                        importers.Add(import.Importer);
                    }
                }
            }

            collisions.Add(new PInvokeSymbolCollision(symbol.Symbol, collisionLibraries, importers, symbol.Disposition));
        }

        // 7. Warnings and special symbols.
        var warnings = new List<PInvokeWarning>();
        foreach (IGrouping<string, PInvokeLibraryGroup> alias in libraryGroups
            .GroupBy(group => group.CanonicalLibrary, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            string rawNames = string.Join(", ", alias.Select(group => group.Library));
            warnings.Add(new PInvokeWarning(
                PInvokeWarningKind.LibraryAlias,
                alias.Key,
                null,
                $"library names {rawNames} normalize to the same canonical library '{alias.Key}'"));
        }

        var specialSymbols = new List<SpecialSymbol>();
        foreach (SymbolState symbol in symbolStates.Values)
        {
            string[] declaringLibraries = [.. symbol.Sites.Select(site => site.Library.Library)];
            string primaryLibrary = declaringLibraries[0];
            switch (symbol.Disposition)
            {
                case PInvokeSymbolDisposition.Stub:
                    StubSymbolInfo info = stubSymbols[symbol.Symbol];
                    if (info.RequiresAsmAlias)
                    {
                        specialSymbols.Add(new SpecialSymbol(
                            symbol.Symbol,
                            info.CIdentifier,
                            SpecialSymbolKind.Aliased,
                            declaringLibraries,
                            $"C identifier mangled to '{info.CIdentifier}' with __asm__(\"{symbol.Symbol}\"): {info.AliasReason}."));
                    }

                    AddStubRiskWarnings(warnings, symbol, primaryLibrary);
                    break;

                case PInvokeSymbolDisposition.RealLibrary:
                    specialSymbols.Add(new SpecialSymbol(
                        symbol.Symbol,
                        null,
                        SpecialSymbolKind.RealLibrary,
                        declaringLibraries,
                        $"Resolved by real-linked library ({DescribeSites(symbol.Sites)}); not stubbed."));
                    break;

                case PInvokeSymbolDisposition.RealLibraryCollision:
                    string collisionReason = $"Declared by real-linked and stub-target libraries ({DescribeSites(symbol.Sites)}); stub suppressed to avoid a duplicate definition with the real library.";
                    specialSymbols.Add(new SpecialSymbol(symbol.Symbol, null, SpecialSymbolKind.RealLibraryCollision, declaringLibraries, collisionReason));
                    warnings.Add(new PInvokeWarning(PInvokeWarningKind.RealLibraryCollision, symbol.Symbol, primaryLibrary, collisionReason));
                    break;

                case PInvokeSymbolDisposition.ExcludedSymbol:
                    specialSymbols.Add(new SpecialSymbol(
                        symbol.Symbol,
                        null,
                        SpecialSymbolKind.ExcludedSymbol,
                        declaringLibraries,
                        $"Matched policy ExcludeSymbols ({DescribeSites(symbol.Sites)}); not stubbed."));
                    break;

                case PInvokeSymbolDisposition.ExcludedLibrary:
                    specialSymbols.Add(new SpecialSymbol(
                        symbol.Symbol,
                        null,
                        SpecialSymbolKind.ExcludedLibrary,
                        declaringLibraries,
                        $"Declared only by excluded libraries ({DescribeSites(symbol.Sites)}); not stubbed."));
                    break;

                case PInvokeSymbolDisposition.Unmatched:
                    specialSymbols.Add(new SpecialSymbol(
                        symbol.Symbol,
                        null,
                        SpecialSymbolKind.UnmatchedLibrary,
                        declaringLibraries,
                        $"Declared only by libraries that did not match StubLibraryPatterns ({DescribeSites(symbol.Sites)}); not stubbed."));
                    break;

                case PInvokeSymbolDisposition.ReservedSymbol:
                    string reservedReason = $"Refusing to stub launcher/CRT-critical symbol '{symbol.Symbol}' ({DescribeSites(symbol.Sites)}).";
                    specialSymbols.Add(new SpecialSymbol(symbol.Symbol, null, SpecialSymbolKind.ReservedSymbol, declaringLibraries, reservedReason));
                    warnings.Add(new PInvokeWarning(PInvokeWarningKind.ReservedSymbol, symbol.Symbol, primaryLibrary, reservedReason));
                    break;

                case PInvokeSymbolDisposition.InvalidSymbolName:
                    string invalidReason = CStubNames.GetInvalidElfNameReason(symbol.Symbol) ?? "invalid ELF symbol name";
                    string invalidMessage = $"Cannot emit a stub for '{symbol.Symbol}': {invalidReason}.";
                    specialSymbols.Add(new SpecialSymbol(symbol.Symbol, null, SpecialSymbolKind.InvalidElfName, declaringLibraries, invalidMessage));
                    warnings.Add(new PInvokeWarning(PInvokeWarningKind.InvalidElfName, symbol.Symbol, primaryLibrary, invalidMessage));
                    break;
            }
        }

        specialSymbols.Sort(static (left, right) =>
        {
            int bySymbol = string.CompareOrdinal(left.Symbol, right.Symbol);
            return bySymbol != 0 ? bySymbol : left.Kind.CompareTo(right.Kind);
        });

        IReadOnlyList<PInvokeWarning> sortedWarnings = SortWarnings(warnings);

        int CountDisposition(PInvokeSymbolDisposition disposition) => symbolStates.Values.Count(symbol => symbol.Disposition == disposition);
        int CountClassification(PInvokeLibraryClassification classification) => libraryGroups.Count(group => group.Classification == classification);

        return new PInvokeAnalysis(
            libraryGroups,
            collisions,
            sortedWarnings,
            specialSymbols,
            stubTargets,
            imports.Count,
            symbolStates.Count,
            CountClassification(PInvokeLibraryClassification.Stubbed),
            CountClassification(PInvokeLibraryClassification.RealLibrary),
            CountClassification(PInvokeLibraryClassification.ExcludedLibrary),
            CountClassification(PInvokeLibraryClassification.Unmatched),
            CountDisposition(PInvokeSymbolDisposition.Stub),
            CountDisposition(PInvokeSymbolDisposition.RealLibrary),
            CountDisposition(PInvokeSymbolDisposition.RealLibraryCollision),
            CountDisposition(PInvokeSymbolDisposition.ExcludedSymbol),
            CountDisposition(PInvokeSymbolDisposition.ExcludedLibrary),
            CountDisposition(PInvokeSymbolDisposition.Unmatched),
            CountDisposition(PInvokeSymbolDisposition.ReservedSymbol),
            CountDisposition(PInvokeSymbolDisposition.InvalidSymbolName),
            stubSiteLibraries.Count);
    }

    /// <summary>Sorts warnings deterministically by kind, symbol and library.</summary>
    public static IReadOnlyList<PInvokeWarning> SortWarnings(IEnumerable<PInvokeWarning> warnings)
    {
        var sorted = new List<PInvokeWarning>(warnings);
        sorted.Sort(static (left, right) =>
        {
            int result = left.Kind.CompareTo(right.Kind);
            if (result != 0)
            {
                return result;
            }

            result = string.CompareOrdinal(left.Symbol, right.Symbol);
            if (result != 0)
            {
                return result;
            }

            return string.CompareOrdinal(left.Library ?? string.Empty, right.Library ?? string.Empty);
        });
        return sorted;
    }

    private static void AddStubRiskWarnings(List<PInvokeWarning> warnings, SymbolState symbol, string primaryLibrary)
    {
        string? pointerReturn = null;
        string? steamGetterReturn = null;
        string? floatReturn = null;

        foreach (var (library, list) in symbol.Sites)
        {
            foreach (PInvokeImport import in list)
            {
                if (IsPointerLikeReturn(import.ReturnType))
                {
                    if (IsSteamHandleGetter(library.CanonicalLibrary, symbol.Symbol, import.ReturnType))
                    {
                        steamGetterReturn ??= import.ReturnType;
                    }
                    else
                    {
                        pointerReturn ??= import.ReturnType;
                    }
                }
                else if (import.ReturnType is "System.Single" or "System.Double")
                {
                    floatReturn ??= import.ReturnType;
                }
            }
        }

        if (steamGetterReturn is not null)
        {
            warnings.Add(new PInvokeWarning(
                PInvokeWarningKind.SteamHandleGetter,
                symbol.Symbol,
                primaryLibrary,
                $"Steamworks interface/handle getter returns {steamGetterReturn}; the zero stub yields NULL, which Steamworks.NET dereferences when the value is used."));
        }

        if (pointerReturn is not null)
        {
            warnings.Add(new PInvokeWarning(
                PInvokeWarningKind.PointerReturn,
                symbol.Symbol,
                primaryLibrary,
                $"Stub returns 0 for {pointerReturn}; callers that dereference or propagate the returned pointer may fault."));
        }

        if (floatReturn is not null)
        {
            warnings.Add(new PInvokeWarning(
                PInvokeWarningKind.FloatingPointReturn,
                symbol.Symbol,
                primaryLibrary,
                $"Stub sets x0 = 0 but {floatReturn} is returned in v0 on AArch64; the floating-point result is left undefined."));
        }
    }

    private static bool IsPointerLikeReturn(string returnType) =>
        returnType is "System.IntPtr" or "System.UIntPtr" or "System.String" or "System.Object"
        || returnType.EndsWith('*')
        || returnType.EndsWith("[]", StringComparison.Ordinal);

    private static bool IsSteamHandleGetter(string canonicalLibrary, string symbol, string returnType)
    {
        if (!IsPointerLikeReturn(returnType))
        {
            return false;
        }

        if (canonicalLibrary is not ("steam_api64" or "sdkencryptedappticket64"))
        {
            return false;
        }

        return symbol switch
        {
            "SteamClient" => true,
            _ when symbol.StartsWith("SteamInternal_", StringComparison.Ordinal) => true,
            _ when symbol.StartsWith("SteamAPI_Get", StringComparison.Ordinal) => true,
            _ when symbol.StartsWith("SteamAPI_ISteam", StringComparison.Ordinal) && symbol.Contains("_Get", StringComparison.Ordinal) => true,
            _ => false,
        };
    }

    private static string DescribeSites(List<(LibraryState Library, List<PInvokeImport> Imports)> sites) =>
        string.Join(", ", sites.Select(site => $"{site.Library.Library} ({site.Imports.Count} {(site.Imports.Count == 1 ? "importer" : "importers")})"));

    private sealed class LibraryState(string library, string canonicalLibrary, PInvokeLibraryClassification classification, Dictionary<string, List<PInvokeImport>> importsBySymbol)
    {
        public string Library { get; } = library;

        public string CanonicalLibrary { get; } = canonicalLibrary;

        public PInvokeLibraryClassification Classification { get; } = classification;

        public Dictionary<string, List<PInvokeImport>> ImportsBySymbol { get; } = importsBySymbol;
    }

    private sealed class SymbolState(string symbol)
    {
        public string Symbol { get; } = symbol;

        public List<(LibraryState Library, List<PInvokeImport> Imports)> Sites { get; } = [];

        public PInvokeSymbolDisposition Disposition { get; set; }
    }

    private sealed class StubSymbolInfo(string symbol, string cIdentifier, bool requiresAsmAlias, string? aliasReason)
    {
        public string Symbol { get; } = symbol;

        public string CIdentifier { get; set; } = cIdentifier;

        public bool RequiresAsmAlias { get; } = requiresAsmAlias;

        public string? AliasReason { get; } = aliasReason;
    }
}
