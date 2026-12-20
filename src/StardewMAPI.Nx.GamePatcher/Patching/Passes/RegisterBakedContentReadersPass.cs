using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Registers the baked XNB content type readers before any content loads: inserts a call to
/// <c>[ContentReaders]StardewMAPI.Nx.ContentReaders.ContentReaderRegistration::Register()</c> after the base
/// constructor call in <c>StardewValley.Game1..ctor()</c> and adds the <c>ContentReaders</c> assembly reference.
/// </summary>
internal sealed class RegisterBakedContentReadersPass : IContentReadersPatchPass
{
    private const string Game1Type = "StardewValley.Game1";
    private const string ConstructorName = ".ctor";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.RegisterBakedContentReadersId,
        "Register baked XNB content readers before content loads",
        "Inserts a call to [ContentReaders]StardewMAPI.Nx.ContentReaders.ContentReaderRegistration.Register() after the base constructor call in StardewValley.Game1..ctor() and adds the ContentReaders assembly reference, so every baked XNB reader creator is registered with MonoGame's ContentTypeReaderManager before any ContentManager loads an asset.",
        "StardewValley.Game1..ctor()",
        GamePatchRisk.Medium,
        "Enabled only when --content-readers <ContentReaders.dll> points at the compiled baked reader assembly; without it the pass is not selected. The patched game must ship ContentReaders.dll (compiled for the game's MonoGame.Framework) next to Stardew Valley.dll; calls ContentTypeReaderManager.AddTypeCreator once per distinct XNB reader string.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ContentReadersReference? reference = execution.ContentReaders;
        if (reference is null)
        {
            return execution.Skipped("No ContentReaders reference assembly was supplied (--content-readers <ContentReaders.dll>); the pass is disabled.");
        }

        ModuleDefinition module = execution.Module;
        TypeDefinition? game1 = module.GetType(Game1Type);
        if (game1 is null)
        {
            return execution.Skipped($"Target type '{Game1Type}' was not found in this assembly.");
        }

        MethodDefinition? constructor = CecilMatch.FindMethod(game1, ConstructorName, static method => !method.IsStatic && method.Parameters.Count == 0);
        if (constructor is null)
        {
            return execution.Skipped($"Target method '{Game1Type}..ctor()' was not found in this assembly.");
        }

        if (!constructor.HasBody)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(constructor)}' has no IL body.");
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = constructor.Body.Instructions;
        foreach (Instruction instruction in instructions)
        {
            if (instruction.OpCode.Code == Code.Call
                && instruction.Operand is MethodReference existingCall
                && existingCall.DeclaringType.FullName == reference.RegistrationTypeName
                && existingCall.Name == reference.RegisterMethodName
                && existingCall.Parameters.Count == 0)
            {
                return execution.Skipped($"Already patched: {IlFormatting.MethodDisplayName(constructor)} already calls {reference.RegistrationTypeName}.{reference.RegisterMethodName}().");
            }
        }

        string? baseTypeName = game1.BaseType?.FullName;
        Instruction? baseConstructorCall = null;
        if (baseTypeName is not null)
        {
            foreach (Instruction instruction in instructions)
            {
                if (instruction.OpCode.Code == Code.Call
                    && instruction.Operand is MethodReference method
                    && method.Name == ConstructorName
                    && method.HasThis
                    && method.DeclaringType.FullName == baseTypeName)
                {
                    baseConstructorCall = instruction;
                    break;
                }
            }
        }

        if (baseConstructorCall is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(constructor)} does not call its base constructor '{baseTypeName ?? "?"}..ctor()' as expected; refusing to patch.");
        }

        int namespaceSeparator = reference.RegistrationTypeName.LastIndexOf('.');
        if (namespaceSeparator <= 0 || namespaceSeparator == reference.RegistrationTypeName.Length - 1)
        {
            return execution.Unsupported($"ContentReaders registration type name '{reference.RegistrationTypeName}' is not namespace-qualified.");
        }

        string registrationNamespace = reference.RegistrationTypeName[..namespaceSeparator];
        string registrationName = reference.RegistrationTypeName[(namespaceSeparator + 1)..];
        string baseTypeDisplay = baseTypeName ?? "?";
        string editDescription = $"Insert call to [{reference.AssemblyName}]{reference.RegistrationTypeName}::{reference.RegisterMethodName}() after the base constructor call in {Game1Type}..ctor() so baked XNB content readers are registered before content loads.";

        execution.CommitEdit(constructor, editDescription, editor =>
        {
            AssemblyNameReference? assemblyReference = null;
            foreach (AssemblyNameReference candidate in module.AssemblyReferences)
            {
                if (string.Equals(candidate.Name, reference.AssemblyName, StringComparison.Ordinal))
                {
                    assemblyReference = candidate;
                    break;
                }
            }

            if (assemblyReference is null)
            {
                assemblyReference = new AssemblyNameReference(reference.AssemblyName, reference.AssemblyVersion);
                module.AssemblyReferences.Add(assemblyReference);
            }

            var registrationTypeReference = new TypeReference(registrationNamespace, registrationName, module, assemblyReference);
            var registerMethodReference = new MethodReference(reference.RegisterMethodName, module.TypeSystem.Void, registrationTypeReference)
            {
                HasThis = false,
                ExplicitThis = false,
            };

            int baseIndex = -1;
            for (int i = 0; i < editor.Instructions.Count; i++)
            {
                if (ReferenceEquals(editor.Instructions[i], baseConstructorCall))
                {
                    baseIndex = i;
                    break;
                }
            }

            if (baseIndex < 0)
            {
                throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(constructor)} no longer contains the located base constructor call.");
            }

            editor.Instructions.Insert(baseIndex + 1, Instruction.Create(OpCodes.Call, registerMethodReference));
        });

        execution.AddDetail(
            $"Inserted [{reference.AssemblyName}]{reference.RegistrationTypeName}::{reference.RegisterMethodName}() into {IlFormatting.MethodDisplayName(constructor)} right after the base constructor call "
            + $"(base type '{baseTypeDisplay}') and ensured the '{reference.AssemblyName}' {reference.AssemblyVersion} assembly reference (ContentReaders SHA-256 {reference.Sha256}).");
        return execution.Applied(
            $"StardewValley.Game1..ctor() now calls ContentReaderRegistration.Register() after its base constructor call, before any content is loaded; assembly reference '{reference.AssemblyName}' {reference.AssemblyVersion} is present.");
    }
}
