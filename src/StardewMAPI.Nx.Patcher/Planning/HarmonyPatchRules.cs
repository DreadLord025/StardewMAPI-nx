namespace StardewMAPI.Nx.Patcher;

/// <summary>Harmony patch-method signature rules shared by the scanner plan classifier and the applier.</summary>
internal static class HarmonyPatchRules
{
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
