namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Converts scanner results or patch application reports into the offline Harmony
/// patch plan shape consumed by SMAPI no-JIT <c>HarmonyPlanRegistry</c>.
/// </summary>
/// <remarks>
/// Entries and dynamic calls are emitted in a deterministic order (owner, patch method,
/// kind, target) independent of report grouping, so a scan-only plan and an apply-derived
/// plan of the same mods differ only in the fields the applier resolves.
/// </remarks>
public static class HarmonyPlanBuilder
{
    /// <summary>
    /// Builds a plan from scan results (no target assemblies are resolved or patched).
    /// Attribute patches which cannot be supported offline are marked
    /// <see cref="HarmonyPlanPatchStatus.Unsupported"/>; the remaining patches are
    /// marked <see cref="HarmonyPlanPatchStatus.Skipped"/> because scan-only output
    /// cannot claim they were applied. Dynamic Harmony calls are listed separately.
    /// </summary>
    /// <param name="scan">Scan results produced by <see cref="HarmonyScanner"/>.</param>
    /// <param name="modIdResolver">
    /// Optional mapping from source assembly simple name to mod manifest UniqueID
    /// (Harmony owner ID); when omitted (or returning null/blank) the assembly name is used.
    /// </param>
    public static HarmonyPatchPlan FromScan(PatchScanResult scan, Func<string, string>? modIdResolver = null)
    {
        ArgumentNullException.ThrowIfNull(scan);

        var entries = new List<HarmonyPatchPlanEntry>();
        var dynamicCalls = new List<HarmonyPlanDynamicCall>();
        foreach (var assembly in scan.Assemblies)
        {
            foreach (var patch in assembly.Patches)
            {
                var (status, reason) = ClassifyScanOnly(patch);
                entries.Add(BuildEntry(patch, status, reason, resolvedTarget: null, modIdResolver));
            }

            foreach (var call in assembly.DynamicCalls)
            {
                if (call.Resolved)
                {
                    // Resolved dynamic calls are materialized as normal entries above; only unresolved sites are
                    // reported as unsupported dynamic calls in the plan.
                    continue;
                }

                dynamicCalls.Add(ToDynamicCall(call, modIdResolver));
            }
        }

        SortEntries(entries);
        SortDynamicCalls(dynamicCalls);
        return new HarmonyPatchPlan
        {
            Entries = entries,
            DynamicCalls = dynamicCalls,
        };
    }

    /// <summary>
    /// Builds a plan from an application report, so each attribute patch carries the
    /// derived <see cref="HarmonyPlanPatchStatus"/> (applied, skipped or unsupported),
    /// resolved target signature and reason.
    /// </summary>
    /// <param name="report">Report produced by <see cref="PatchApplier.Apply"/>.</param>
    /// <param name="modIdResolver">
    /// Optional mapping from source assembly simple name to mod manifest UniqueID
    /// (Harmony owner ID); when omitted (or returning null/blank) the assembly name is used.
    /// </param>
    public static HarmonyPatchPlan FromReport(PatchApplicationReport report, Func<string, string>? modIdResolver = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var entries = new List<HarmonyPatchPlanEntry>(report.Applied.Count + report.Skipped.Count + report.Unsupported.Count);
        foreach (var entry in report.Applied)
        {
            entries.Add(BuildEntry(entry.Patch, HarmonyPlanPatchStatus.Applied, reason: null, entry.ResolvedTargetMethod, modIdResolver));
        }

        foreach (var entry in report.Skipped)
        {
            entries.Add(BuildEntry(entry.Patch, HarmonyPlanPatchStatus.Skipped, entry.Reason, entry.ResolvedTargetMethod, modIdResolver));
        }

        foreach (var entry in report.Unsupported)
        {
            entries.Add(BuildEntry(entry.Patch, HarmonyPlanPatchStatus.Unsupported, entry.Reason, entry.ResolvedTargetMethod, modIdResolver));
        }

        var dynamicCalls = report.DynamicCalls
            .Where(call => !call.Resolved)
            .Select(call => ToDynamicCall(call, modIdResolver))
            .ToList();

        SortEntries(entries);
        SortDynamicCalls(dynamicCalls);
        return new HarmonyPatchPlan
        {
            Entries = entries,
            DynamicCalls = dynamicCalls,
        };
    }

    private static (HarmonyPlanPatchStatus Status, string? Reason) ClassifyScanOnly(HarmonyPatchInfo info)
    {
        if (string.Equals(info.TargetTypeName, "StardewValley.SaveSerialization.SaveSerializer", StringComparison.Ordinal)
            && string.Equals(info.TargetMethodName, "GetSerializer", StringComparison.Ordinal))
        {
            return (HarmonyPlanPatchStatus.Skipped, "target SaveSerializer.GetSerializer runs during Game1 static initialization before mods are loaded; offline pre-application would execute the patch with uninitialized mod state (e.g. SpaceCore.SaveGamePatcher.SerializerManager is null)");
        }

        if (info.PatchKind == PatchKind.Transpiler)
        {
            return (HarmonyPlanPatchStatus.Unsupported, "transpiler patches are not supported by the offline patcher");
        }

        if (!info.PatchMethodIsStatic)
        {
            return (HarmonyPlanPatchStatus.Unsupported, "instance patch methods are not supported (patch method must be static)");
        }

        if (info.PatchMethodIsGeneric || info.SourceTypeIsGeneric)
        {
            return (HarmonyPlanPatchStatus.Unsupported, "generic patch methods/types are not supported by the offline patcher prototype");
        }

        if (!HarmonyPatchRules.IsSupportedReturnType(info, out string returnReason))
        {
            return (HarmonyPlanPatchStatus.Unsupported, returnReason);
        }

        if (!HarmonyPatchRules.SupportedMethodTypes.Contains(info.TargetMethodType))
        {
            return (HarmonyPlanPatchStatus.Unsupported, $"Harmony MethodType '{info.TargetMethodType}' is not supported by the offline patcher prototype");
        }

        if (!HarmonyPatchRules.TryValidateScanOnlyParameters(info, out string parameterReason))
        {
            return (HarmonyPlanPatchStatus.Unsupported, parameterReason);
        }

        return (HarmonyPlanPatchStatus.Skipped, "not applied: plan built from scan results only; build the plan from a patch application report to record applied patches");
    }

    private static HarmonyPatchPlanEntry BuildEntry(
        HarmonyPatchInfo info,
        HarmonyPlanPatchStatus status,
        string? reason,
        string? resolvedTarget,
        Func<string, string>? modIdResolver)
    {
        var modId = ResolveModId(info.SourceAssembly, modIdResolver);
        var owner = string.IsNullOrWhiteSpace(info.HarmonyOwnerId) ? modId : info.HarmonyOwnerId;
        return new HarmonyPatchPlanEntry
        {
            ModId = modId,
            Owner = owner,
            Target = HarmonyTypeNames.NormalizeTarget(resolvedTarget ?? FormatScanTarget(info)),
            TargetAssembly = info.TargetAssembly,
            Kind = MapKind(info.PatchKind),
            PatchMethod = HarmonyTypeNames.NormalizePatchMethod($"{info.SourceType}:{info.SourceMethod}"),
            Priority = info.Priority,
            Before = [.. info.Before],
            After = [.. info.After],
            Category = info.Category,
            Discovery = !string.IsNullOrEmpty(info.Discovery) ? info.Discovery : info.HasRoleAttribute ? "attribute" : "convention",
            Status = status,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason,
            TargetType = info.TargetTypeName is null ? null : HarmonyTypeNames.NormalizeTypeName(info.TargetTypeName),
            TargetMethod = FormatTargetMethodName(info),
            TargetParameters = info.TargetParameterTypes.Select(HarmonyTypeNames.NormalizeTypeName).ToList(),
            Arguments = [.. info.ParameterNames],
        };
    }

    private static HarmonyPlanDynamicCall ToDynamicCall(HarmonyDynamicCallInfo call, Func<string, string>? modIdResolver) => new()
    {
        ModId = ResolveModId(call.SourceAssembly, modIdResolver),
        SourceType = HarmonyTypeNames.NormalizeTypeName(call.SourceType),
        SourceMethod = call.SourceMethod,
        Api = call.Api,
        TargetHint = call.TargetHint is null ? null : HarmonyTypeNames.NormalizeTypeName(call.TargetHint),
        Status = HarmonyPlanPatchStatus.Unsupported,
        Reason = call.Reason,
    };

    private static string ResolveModId(string sourceAssembly, Func<string, string>? resolver)
    {
        if (resolver is not null)
        {
            var resolved = resolver(sourceAssembly);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
        }

        return sourceAssembly;
    }

    private static void SortEntries(List<HarmonyPatchPlanEntry> entries)
    {
        entries.Sort(static (left, right) =>
        {
            int comparison = string.CompareOrdinal(left.ModId, right.ModId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Owner, right.Owner);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.PatchMethod, right.PatchMethod);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Kind.CompareTo(right.Kind);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Target, right.Target);
            if (comparison != 0)
            {
                return comparison;
            }

            return left.Status.CompareTo(right.Status);
        });
    }

    private static void SortDynamicCalls(List<HarmonyPlanDynamicCall> dynamicCalls)
    {
        dynamicCalls.Sort(static (left, right) =>
        {
            int comparison = string.CompareOrdinal(left.ModId, right.ModId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.SourceType, right.SourceType);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.SourceMethod, right.SourceMethod);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Api, right.Api);
            if (comparison != 0)
            {
                return comparison;
            }

            return string.CompareOrdinal(left.TargetHint, right.TargetHint);
        });
    }

    private static HarmonyPlanPatchKind MapKind(PatchKind kind) => kind switch
    {
        PatchKind.Prefix => HarmonyPlanPatchKind.Prefix,
        PatchKind.Postfix => HarmonyPlanPatchKind.Postfix,
        PatchKind.Transpiler => HarmonyPlanPatchKind.Transpiler,
        PatchKind.Finalizer => HarmonyPlanPatchKind.Finalizer,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown patch kind."),
    };

    private static string FormatTargetMethodName(HarmonyPatchInfo info) => info.TargetMethodType switch
    {
        "Getter" => "get_" + (info.TargetMethodName ?? info.SourceMethod),
        "Setter" => "set_" + (info.TargetMethodName ?? info.SourceMethod),
        "Constructor" => ".ctor",
        "StaticConstructor" => ".cctor",
        _ => info.TargetMethodName ?? info.SourceMethod,
    };

    private static string FormatScanTarget(HarmonyPatchInfo info)
    {
        var typeName = HarmonyTypeNames.NormalizeTypeName(info.TargetTypeName ?? "");
        var parameters = string.Join(",", info.TargetParameterTypes.Select(HarmonyTypeNames.NormalizeTypeName));
        return $"{typeName}::{FormatTargetMethodName(info)}({parameters})";
    }
}
