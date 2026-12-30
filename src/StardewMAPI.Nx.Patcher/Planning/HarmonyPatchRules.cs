namespace StardewMAPI.Nx.Patcher;

/// <summary>Harmony patch-method signature rules shared by the scanner plan classifier and the applier.</summary>
internal static class HarmonyPatchRules
{
    internal static readonly HashSet<string> SupportedMethodTypes = new(StringComparer.Ordinal)
    {
        "Normal",
        "Getter",
        "Setter",
        "Constructor",
        "StaticConstructor",
    };

    /// <summary>
    /// Scan-only feasibility check of Harmony special arguments, mirroring
    /// <see cref="MethodInjector.TryCreatePlan"/> for the target-independent rules (unsupported names,
    /// duplicate <c>__state</c>/<c>__exception</c>, <c>__exception</c> outside finalizers, __state types).
    /// </summary>
    public static bool TryValidateScanOnlyParameters(HarmonyPatchInfo info, out string reason)
    {
        reason = "";
        bool passThrough = info.PatchKind == PatchKind.Postfix && info.PatchReturnType != "System.Void";
        int start = passThrough ? 1 : 0;
        bool usesState = false;
        bool usesException = false;
        for (int index = start; index < info.ParameterNames.Count; index++)
        {
            string name = info.ParameterNames[index] ?? "";
            string type = index < info.PatchParameterTypes.Count ? TypeCompat.Normalize(info.PatchParameterTypes[index] ?? "") : "";
            switch (name)
            {
                case "__instance":
                case "__result":
                    continue;
                case "__args":
                    if (type != "System.Object[]")
                    {
                        reason = $"patch parameter '__args' of type '{type}' is not supported (expected System.Object[])";
                        return false;
                    }

                    continue;
                case "__runOriginal":
                    if (type != "System.Boolean")
                    {
                        reason = $"patch parameter '__runOriginal' of type '{type}' is not supported (expected System.Boolean by value)";
                        return false;
                    }

                    continue;
                case "__originalMethod":
                    if (type is not ("System.Reflection.MethodBase" or "System.Reflection.MemberInfo" or "System.Object"))
                    {
                        reason = $"patch parameter '__originalMethod' of type '{type}' is not supported (expected System.Reflection.MethodBase)";
                        return false;
                    }

                    continue;
                case "__state":
                    if (usesState)
                    {
                        reason = "patch declares more than one '__state' parameter";
                        return false;
                    }

                    string elementType = type.EndsWith("&", StringComparison.Ordinal) ? type[..^1] : type;
                    if (elementType.EndsWith("&", StringComparison.Ordinal)
                        || elementType.Contains('*', StringComparison.Ordinal)
                        || elementType == "System.Void"
                        || elementType.StartsWith("!!", StringComparison.Ordinal)
                        || elementType.StartsWith("!", StringComparison.Ordinal))
                    {
                        reason = $"__state type '{type}' is not supported (must be a concrete non-pointer, non-generic, non-void type)";
                        return false;
                    }

                    usesState = true;
                    continue;
                case "__exception":
                    if (info.PatchKind != PatchKind.Finalizer)
                    {
                        reason = "__exception is only available to finalizer patches";
                        return false;
                    }

                    if (usesException)
                    {
                        reason = "patch declares more than one '__exception' parameter";
                        return false;
                    }

                    if (type is not ("System.Exception" or "System.Object" or "System.Exception&"))
                    {
                        reason = $"finalizer parameter '__exception' of type '{type}' is not compatible with System.Exception (use Exception, object or ref Exception)";
                        return false;
                    }

                    usesException = true;
                    continue;
            }

            if (name.StartsWith("___", StringComparison.Ordinal) && name.Length > 3)
            {
                continue;
            }

            if (name.StartsWith("__", StringComparison.Ordinal))
            {
                if (name.Length > 2 && name.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0)
                {
                    continue; // positional __0..__N
                }

                reason = $"unsupported Harmony argument '{name}' (supported: __instance, __result, __state, __args, __runOriginal, __originalMethod, __exception (finalizers), ___field/___N, __0.. positionals, original parameters by name)";
                return false;
            }
        }

        return true;
    }
    /// <summary>
    /// Mirrors Harmony's return conventions (<c>MethodPatcher.AddPrefixes/AddPostfixes/AddFinalizers</c>):
    /// prefix void/bool; postfix void, or a pass-through return whose type equals the postfix's first
    /// parameter type; finalizer void/System.Exception.
    /// </summary>
    public static bool IsSupportedReturnType(HarmonyPatchInfo info, out string reason)
    {
        reason = "";
        string returnType = info.PatchReturnType;
        switch (info.PatchKind)
        {
            case PatchKind.Prefix:
                if (returnType is not ("System.Void" or "System.Boolean"))
                {
                    reason = $"prefix return type '{returnType}' is not supported (expected void or bool)";
                    return false;
                }

                return true;

            case PatchKind.Postfix:
                if (returnType == "System.Void")
                {
                    return true;
                }

                if (info.PatchParameterTypes.Count > 0 &&
                    string.Equals(
                        TypeCompat.Normalize(info.PatchParameterTypes[0]),
                        TypeCompat.Normalize(returnType),
                        StringComparison.Ordinal))
                {
                    return true;
                }

                reason = info.PatchParameterTypes.Count == 0
                    ? $"postfix return type '{returnType}' is not supported (a pass-through postfix must declare a first parameter of type '{returnType}' or return void)"
                    : $"postfix return type '{returnType}' is not supported (expected void, or a pass-through first parameter of type '{returnType}'); first parameter is '{info.PatchParameterTypes[0]}'";
                return false;

            case PatchKind.Finalizer:
                if (returnType is not ("System.Void" or "System.Exception"))
                {
                    reason = $"finalizer return type '{returnType}' is not supported (expected void or System.Exception)";
                    return false;
                }

                return true;

            default:
                return true;
        }
    }
}
