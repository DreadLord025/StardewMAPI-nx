using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 5: redirects Program.get_sdk to construct the game's own NullSDKHelper instead of SteamHelper so
/// startup never touches Steamworks.NET or GalaxyCSharp.
/// </summary>
internal sealed class StubSdkPass : IGamePatchPass
{
    private const string ProgramType = "StardewValley.Program";
    private const string SteamHelperType = "StardewValley.SDKs.Steam.SteamHelper";
    private const string NullSdkHelperType = "StardewValley.SDKs.NullSDKHelper";
    private const string SdkHelperType = "StardewValley.SDKs.SDKHelper";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.StubSdkId,
        "Stub the game SDK backend with NullSDKHelper",
        "Replaces the newobj SteamHelper..ctor() in StardewValley.Program.get_sdk with newobj NullSDKHelper..ctor() (the game's built-in no-op SDK helper, already present as the fallback) so Program.sdk never initializes Steamworks.NET or GalaxyCSharp.",
        "StardewValley.Program.get_sdk()",
        GamePatchRisk.Medium,
        "NullSDKHelper reports ConnectionFinished=true with no networking and no-op achievement/update/shutdown. Single-player only: Steam/Galaxy features and multiplayer are unavailable. Steamworks.NET/GalaxyCSharp remain referenced in metadata by other SDK methods that are no longer reached.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? program = module.GetType(ProgramType);
        if (program is null)
        {
            return execution.Skipped($"Target type '{ProgramType}' was not found in this assembly.");
        }

        MethodDefinition? getSdk = CecilMatch.FindMethod(
            program,
            "get_sdk",
            static method => method.IsStatic && method.Parameters.Count == 0);
        if (getSdk is null)
        {
            return execution.Unsupported($"Target type '{ProgramType}' exists but method '{ProgramType}.get_sdk()' was not found; the game version shape changed and SteamHelper cannot be redirected.");
        }

        if (!getSdk.HasBody)
        {
            return execution.Unsupported("Program.get_sdk() has no IL body.");
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = getSdk.Body.Instructions;
        var steamConstructors = new List<Instruction>();
        bool createsNullSdkHelper = false;
        foreach (Instruction instruction in instructions)
        {
            if (instruction.OpCode.Code != Code.Newobj || instruction.Operand is not MethodReference constructor)
            {
                continue;
            }

            if (constructor.DeclaringType.FullName == SteamHelperType && constructor.Name == ".ctor" && constructor.Parameters.Count == 0)
            {
                steamConstructors.Add(instruction);
            }
            else if (constructor.DeclaringType.FullName == NullSdkHelperType && constructor.Name == ".ctor")
            {
                createsNullSdkHelper = true;
            }
        }

        if (steamConstructors.Count == 0)
        {
            if (createsNullSdkHelper)
            {
                return execution.Skipped("Already patched: Program.get_sdk already constructs NullSDKHelper instead of SteamHelper.");
            }

            return execution.Unsupported("Program.get_sdk does not construct SteamHelper in the expected shape; refusing to patch.");
        }

        TypeDefinition? nullSdkHelper = module.GetType(NullSdkHelperType);
        if (nullSdkHelper is null)
        {
            return execution.Unsupported($"Helper type '{NullSdkHelperType}' was not found; cannot redirect Program.get_sdk away from SteamHelper.");
        }

        if (nullSdkHelper.BaseType?.FullName != SdkHelperType
            && !nullSdkHelper.Interfaces.Any(implementation => implementation.InterfaceType.FullName == SdkHelperType))
        {
            return execution.Unsupported($"Helper type '{NullSdkHelperType}' does not implement '{SdkHelperType}'; refusing to patch.");
        }

        MethodDefinition? nullSdkConstructor = CecilMatch.FindMethod(
            nullSdkHelper,
            ".ctor",
            static method => !method.IsStatic && method.Parameters.Count == 0);
        if (nullSdkConstructor is null)
        {
            return execution.Unsupported($"Helper type '{NullSdkHelperType}' has no parameterless constructor; refusing to patch.");
        }

        execution.CommitEdit(
            getSdk,
            "Replace newobj SteamHelper::.ctor() with newobj NullSDKHelper::.ctor() so Program.sdk never initializes Steamworks or Galaxy.",
            editor =>
            {
                foreach (Instruction constructorCall in steamConstructors)
                {
                    editor.SetOperand(constructorCall, nullSdkConstructor);
                }
            });
        execution.AddDetail("NullSDKHelper has ConnectionFinished=true, Networking=null and no-op EarlyInitialize/Initialize/Update/Shutdown; the SteamHelper constructor is never invoked.");
        return execution.Applied($"{steamConstructors.Count} newobj SteamHelper::.ctor() call(s) in Program.get_sdk redirected to NullSDKHelper::.ctor(); startup no longer touches Steamworks/Galaxy. Single-player only.");
    }
}
