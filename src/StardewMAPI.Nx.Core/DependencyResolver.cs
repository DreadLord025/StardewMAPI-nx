namespace StardewMAPI.Nx.Core;

/// <summary>A mod that was not loaded, with the reason(s) why.</summary>
public sealed record SkippedMod
{
    public string Directory { get; init; } = string.Empty;

    public string? UniqueID { get; init; }

    public string? Name { get; init; }

    public string? Version { get; init; }

    public ModKind Kind { get; init; } = ModKind.Unknown;

    /// <summary>All reasons joined with "; ".</summary>
    public string Reason { get; init; } = string.Empty;

    public IReadOnlyList<string> Reasons { get; init; } = [];
}

/// <summary>Result of resolving mod dependencies and computing a deterministic load order.</summary>
public sealed record DependencyResolutionResult
{
    /// <summary>Mods in dependency-first load order; independent mods are ordered alphabetically.</summary>
    public IReadOnlyList<ModCandidate> LoadOrder { get; init; } = [];

    public IReadOnlyList<SkippedMod> SkippedMods { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<string> Errors { get; init; } = [];

    public bool Ok => Errors.Count == 0;
}

/// <summary>
/// Resolves mod dependencies: validates required/optional dependencies and version minimums,
/// propagates required failures to dependents, detects dependency cycles, skips duplicates and
/// invalid candidates, and produces a deterministic topological load order (dependency first,
/// alphabetical UniqueID order among available mods).
/// </summary>
public static class DependencyResolver
{
    private static readonly IComparer<string> IdComparer = Comparer<string>.Create(static (left, right) =>
    {
        var result = string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        return result != 0 ? result : string.CompareOrdinal(left, right);
    });

    public static DependencyResolutionResult Resolve(IEnumerable<ModCandidate> candidates, bool failOnUnsatisfiedOptionalVersion = false)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var warnings = new List<string>();
        var skipped = new List<SkippedMod>();
        var errors = new List<string>();

        var sortedCandidates = PrepareCandidates(candidates);

        // Phase 1: reject invalid candidates and duplicate UniqueIDs.
        var validById = new Dictionary<string, ModCandidate>(StringComparer.OrdinalIgnoreCase);
        var validOrder = new List<string>();
        var invalidIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in sortedCandidates)
        {
            var displayName = GetDisplayName(candidate);
            foreach (var warning in candidate.Warnings)
            {
                warnings.Add($"Mod '{displayName}': {warning}");
            }

            if (candidate.Manifest is null || candidate.Errors.Count > 0)
            {
                var details = candidate.Errors.Count > 0
                    ? string.Join("; ", candidate.Errors)
                    : "The manifest could not be loaded.";
                var reason = $"Invalid mod: {details}";
                skipped.Add(ToSkipped(candidate, reason));
                errors.Add($"Mod '{displayName}' in '{candidate.Directory}' was skipped: {reason}");

                if (!string.IsNullOrWhiteSpace(candidate.Manifest?.UniqueID))
                {
                    invalidIds.Add(candidate.Manifest.UniqueID);
                }

                continue;
            }

            var uniqueId = candidate.Manifest.UniqueID;
            if (validById.TryGetValue(uniqueId, out var existing))
            {
                var reason =
                    $"Duplicate UniqueID '{uniqueId}' in '{candidate.Directory}' (already provided by '{existing.Directory}').";
                skipped.Add(ToSkipped(candidate, reason));
                errors.Add($"Mod '{displayName}' in '{candidate.Directory}' was skipped: {reason}");
                continue;
            }

            validById[uniqueId] = candidate;
            validOrder.Add(uniqueId);
        }

        // Phase 2: validate declared dependencies and build dependency edges.
        var states = new Dictionary<string, NodeState>(StringComparer.OrdinalIgnoreCase);
        foreach (var uniqueId in validOrder)
        {
            states[uniqueId] = new NodeState(validById[uniqueId]);
        }

        foreach (var uniqueId in validOrder)
        {
            var node = states[uniqueId];
            var manifest = node.Candidate.Manifest!;
            var seenDependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dependency in GetEffectiveDependencies(manifest))
            {
                var declaredId = dependency.UniqueID;
                if (!seenDependencies.Add(declaredId))
                {
                    continue;
                }

                if (string.Equals(declaredId, uniqueId, StringComparison.OrdinalIgnoreCase))
                {
                    if (dependency.IsRequired)
                    {
                        node.AddFailure($"Mod depends on itself ('{declaredId}').");
                    }
                    else
                    {
                        warnings.Add($"Mod '{uniqueId}' has an optional dependency on itself, which was ignored.");
                    }

                    continue;
                }

                if (validById.TryGetValue(declaredId, out var target))
                {
                    var targetId = target.Manifest!.UniqueID;
                    var targetVersion = target.Manifest.ParsedVersion;

                    if (dependency.ParsedMinimumVersion is { } minimum &&
                        targetVersion.CompareTo(minimum) < 0)
                    {
                        if (dependency.IsRequired || failOnUnsatisfiedOptionalVersion)
                        {
                            node.AddFailure(
                                $"Requires dependency '{targetId}' >= {minimum}, but version {targetVersion} is installed.");
                        }
                        else
                        {
                            warnings.Add(
                                $"Mod '{uniqueId}' has optional dependency '{targetId}' version {targetVersion}, but >= {minimum} is required; continuing without it.");
                        }

                        continue;
                    }

                    if (dependency.IsRequired)
                    {
                        node.RequiredDependencies.Add(targetId);
                    }
                    else
                    {
                        node.OptionalDependencies.Add(targetId);
                    }

                    node.Dependencies.Add(new DependencyEdge(targetId, dependency.IsRequired));
                }
                else if (invalidIds.Contains(declaredId))
                {
                    if (dependency.IsRequired)
                    {
                        node.AddFailure($"Required dependency '{declaredId}' is invalid and was skipped.");
                    }
                    else
                    {
                        warnings.Add(
                            $"Mod '{uniqueId}' has optional dependency '{declaredId}' which is invalid and was skipped.");
                    }
                }
                else if (dependency.IsRequired)
                {
                    var minimumText = dependency.ParsedMinimumVersion is { } minimum
                        ? $" (minimum version {minimum})"
                        : string.Empty;
                    node.AddFailure($"Missing required dependency '{declaredId}'{minimumText}.");
                }
                else
                {
                    warnings.Add($"Mod '{uniqueId}' has optional dependency '{declaredId}' which is not installed.");
                }
            }
        }

        PropagateFailures();

        // Phase 3: dependency-first ordering with SMAPI ModResolver cycle semantics.
        // Every declared edge (required or optional) is walked in deterministic candidate order; a back-edge to a
        // mod already being visited closes a cycle and fails only the mod that closes it. A failed optional
        // dependency is ignored with a warning (SMAPI's ProcessDependencies behavior), while a failed required
        // dependency fails its dependent transitively.
        var visitState = new Dictionary<string, DfsState>(StringComparer.OrdinalIgnoreCase);
        foreach (var uniqueId in validOrder)
        {
            visitState[uniqueId] = states[uniqueId].IsFailed ? DfsState.Failed : DfsState.Unvisited;
        }

        foreach (var uniqueId in validOrder)
        {
            if (visitState[uniqueId] == DfsState.Unvisited)
            {
                Visit(uniqueId, new List<string>());
            }
        }

        // Phase 4: deterministic topological sort (Kahn's algorithm with alphabetical ready set) over the
        // remaining loadable mods; edges to failed mods are dropped (optional edges already warned above).
        List<ModCandidate> loadOrder = TopologicalSort();

        DfsState Visit(string uniqueId, List<string> chain)
        {
            NodeState node = states[uniqueId];
            visitState[uniqueId] = DfsState.Checking;
            chain.Add(uniqueId);
            try
            {
                foreach (DependencyEdge edge in node.Dependencies)
                {
                    if (!states.TryGetValue(edge.Id, out NodeState? target))
                    {
                        continue;
                    }

                    if (visitState[edge.Id] == DfsState.Checking)
                    {
                        int start = chain.FindIndex(item => string.Equals(item, edge.Id, StringComparison.OrdinalIgnoreCase));
                        var cyclePath = new List<string>();
                        for (int i = start < 0 ? 0 : start; i < chain.Count; i++)
                        {
                            cyclePath.Add(chain[i]);
                        }

                        cyclePath.Add(edge.Id);
                        node.AddFailure($"Dependency cycle detected: {string.Join(" -> ", cyclePath)}.");
                        visitState[uniqueId] = DfsState.Failed;
                        return DfsState.Failed;
                    }

                    DfsState targetState = visitState[edge.Id] == DfsState.Unvisited
                        ? Visit(edge.Id, chain)
                        : visitState[edge.Id];
                    if (targetState == DfsState.Failed)
                    {
                        if (edge.Required)
                        {
                            node.AddFailure(
                                $"Required dependency '{edge.Id}' was skipped: {target.FailureReasons[0]}");
                            visitState[uniqueId] = DfsState.Failed;
                            return DfsState.Failed;
                        }

                        warnings.Add(
                            $"Mod '{uniqueId}' has optional dependency '{edge.Id}' which was skipped; continuing without it.");
                    }
                }

                visitState[uniqueId] = DfsState.Sorted;
                return DfsState.Sorted;
            }
            finally
            {
                chain.RemoveAt(chain.Count - 1);
            }
        }

        List<ModCandidate> TopologicalSort()
        {
            var remainingIds = validOrder.Where(id => !states[id].IsFailed).ToList();
            var remainingSet = new HashSet<string>(remainingIds, StringComparer.OrdinalIgnoreCase);
            var indegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in remainingIds)
            {
                indegree[id] = 0;
                dependents[id] = [];
            }

            foreach (var id in remainingIds)
            {
                foreach (DependencyEdge edge in states[id].Dependencies)
                {
                    if (!remainingSet.Contains(edge.Id) || string.Equals(edge.Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    dependents[edge.Id].Add(id);
                    indegree[id]++;
                }
            }

            var ready = new SortedSet<string>(IdComparer);
            foreach (var id in remainingIds)
            {
                if (indegree[id] == 0)
                {
                    ready.Add(id);
                }
            }

            var order = new List<ModCandidate>(remainingIds.Count);
            while (ready.Count > 0)
            {
                var id = ready.Min!;
                ready.Remove(id);
                order.Add(states[id].Candidate);
                foreach (var dependent in dependents[id].OrderBy(dependentId => dependentId, IdComparer))
                {
                    indegree[dependent]--;
                    if (indegree[dependent] == 0)
                    {
                        ready.Add(dependent);
                    }
                }
            }

            return order;
        }

        // Phase 5: report skipped dependency failures in deterministic UniqueID order.
        foreach (var uniqueId in validOrder)
        {
            var node = states[uniqueId];
            if (!node.IsFailed)
            {
                continue;
            }

            var reason = string.Join("; ", node.FailureReasons);
            skipped.Add(ToSkipped(node.Candidate, node.FailureReasons));
            errors.Add($"Mod '{GetDisplayName(node.Candidate)}' ({uniqueId}) was skipped: {reason}");
        }

        return new DependencyResolutionResult
        {
            LoadOrder = loadOrder,
            SkippedMods = skipped,
            Warnings = warnings,
            Errors = errors,
        };

        void PropagateFailures()
        {
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var uniqueId in validOrder)
                {
                    var node = states[uniqueId];
                    if (node.IsFailed)
                    {
                        continue;
                    }

                    foreach (var dependencyId in node.RequiredDependencies.OrderBy(id => id, IdComparer))
                    {
                        var dependency = states[dependencyId];
                        if (!dependency.IsFailed)
                        {
                            continue;
                        }

                        node.AddFailure(
                            $"Required dependency '{dependencyId}' was skipped: {dependency.FailureReasons[0]}");
                        changed = true;
                    }
                }
            }
        }

    }

    private static List<ModCandidate> PrepareCandidates(IEnumerable<ModCandidate> candidates)
    {
        var list = new List<ModCandidate>();
        foreach (var candidate in candidates)
        {
            if (candidate is not null)
            {
                list.Add(candidate);
            }
        }

        list.Sort(static (left, right) =>
        {
            var leftKey = left.Manifest?.UniqueID ?? Path.GetFileName(left.Directory) ?? left.Directory;
            var rightKey = right.Manifest?.UniqueID ?? Path.GetFileName(right.Directory) ?? right.Directory;
            var result = string.Compare(leftKey, rightKey, StringComparison.OrdinalIgnoreCase);
            if (result != 0)
            {
                return result;
            }

            result = string.CompareOrdinal(leftKey, rightKey);
            if (result != 0)
            {
                return result;
            }

            result = string.Compare(left.Directory, right.Directory, StringComparison.OrdinalIgnoreCase);
            return result != 0 ? result : string.CompareOrdinal(left.Directory, right.Directory);
        });

        return list;
    }

    /// <summary>
    /// A content pack's ContentPackFor target is an implicit required dependency; merge it with any
    /// explicit dependency entry for the same UniqueID.
    /// </summary>
    private static List<ModDependency> GetEffectiveDependencies(ModManifest manifest)
    {
        var dependencies = new List<ModDependency>();
        foreach (var dependency in manifest.Dependencies)
        {
            var existingIndex = dependencies.FindIndex(
                existing => string.Equals(existing.UniqueID, dependency.UniqueID, StringComparison.OrdinalIgnoreCase));

            if (existingIndex < 0)
            {
                dependencies.Add(dependency);
                continue;
            }

            var existing = dependencies[existingIndex];
            var minimumVersion = existing.MinimumVersion;
            var parsedMinimumVersion = existing.ParsedMinimumVersion;

            if (dependency.ParsedMinimumVersion is { } dependencyMinimum &&
                (parsedMinimumVersion is null || dependencyMinimum > parsedMinimumVersion.Value))
            {
                minimumVersion = dependency.MinimumVersion;
                parsedMinimumVersion = dependencyMinimum;
            }

            dependencies[existingIndex] = existing with
            {
                IsRequired = existing.IsRequired || dependency.IsRequired,
                MinimumVersion = minimumVersion,
                ParsedMinimumVersion = parsedMinimumVersion,
            };
        }

        if (manifest.ContentPackFor is not { } contentPackFor)
        {
            return dependencies;
        }

        var contentPackIndex = dependencies.FindIndex(
            dependency => string.Equals(dependency.UniqueID, contentPackFor.UniqueID, StringComparison.OrdinalIgnoreCase));

        if (contentPackIndex < 0)
        {
            dependencies.Insert(0, new ModDependency
            {
                UniqueID = contentPackFor.UniqueID,
                MinimumVersion = contentPackFor.MinimumVersion,
                ParsedMinimumVersion = contentPackFor.ParsedMinimumVersion,
                IsRequired = true,
            });
            return dependencies;
        }

        var contentPackDependency = dependencies[contentPackIndex];
        var contentMinimumVersion = contentPackDependency.MinimumVersion;
        var contentParsedMinimum = contentPackDependency.ParsedMinimumVersion;

        if (contentPackFor.ParsedMinimumVersion is { } contentPackMinimum &&
            (contentParsedMinimum is null || contentPackMinimum > contentParsedMinimum.Value))
        {
            contentMinimumVersion = contentPackFor.MinimumVersion;
            contentParsedMinimum = contentPackMinimum;
        }

        dependencies[contentPackIndex] = contentPackDependency with
        {
            IsRequired = true,
            MinimumVersion = contentMinimumVersion,
            ParsedMinimumVersion = contentParsedMinimum,
        };

        return dependencies;
    }

    private static string[] GetSortedDependencyIds(NodeState node)
        => node.RequiredDependencies
            .Concat(node.OptionalDependencies)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, IdComparer)
            .ToArray();

    private static string GetDisplayName(ModCandidate candidate)
        => !string.IsNullOrWhiteSpace(candidate.Manifest?.Name)
            ? candidate.Manifest.Name
            : Path.GetFileName(candidate.Directory) ?? candidate.Directory;

    private static SkippedMod ToSkipped(ModCandidate candidate, string reason)
        => ToSkipped(candidate, [reason]);

    private static SkippedMod ToSkipped(ModCandidate candidate, IReadOnlyList<string> reasons)
    {
        var distinctReasons = reasons.Distinct(StringComparer.Ordinal).ToArray();
        return new SkippedMod
        {
            Directory = candidate.Directory,
            UniqueID = candidate.Manifest?.UniqueID,
            Name = candidate.Manifest?.Name,
            Version = candidate.Manifest?.Version,
            Kind = candidate.Kind,
            Reasons = distinctReasons,
            Reason = string.Join("; ", distinctReasons),
        };
    }

    private enum DfsState
    {
        Unvisited,
        Checking,
        Sorted,
        Failed,
    }

    private sealed record DependencyEdge(string Id, bool Required);

    private sealed class NodeState
    {
        public NodeState(ModCandidate candidate)
        {
            Candidate = candidate;
        }

        public ModCandidate Candidate { get; }

        public List<string> FailureReasons { get; } = [];

        public HashSet<string> RequiredDependencies { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> OptionalDependencies { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<DependencyEdge> Dependencies { get; } = [];

        public bool IsFailed => FailureReasons.Count > 0;

        public void AddFailure(string reason)
        {
            if (!FailureReasons.Contains(reason, StringComparer.Ordinal))
            {
                FailureReasons.Add(reason);
            }
        }
    }
}
