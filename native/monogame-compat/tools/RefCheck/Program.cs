// RefCheck: resolves every MonoGame.Framework type/member reference made by the
// Stardew Valley managed assemblies against a candidate MonoGame.Framework.dll.
//
// Usage:
//   RefCheck --target <MonoGame.Framework.dll> --search-dir <game dir>
//            --refs <a.dll> [<b.dll> ...] [--verbose]
//
// Exit codes: 0 = every MonoGame reference resolved, 1 = missing references,
// 2 = usage / IO error.

using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.RefCheck;

internal static class Program
{
    private static int Main(string[] args)
    {
        Options? options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"RefCheck: {ex.Message}");
            Console.Error.WriteLine("usage: RefCheck --target <MonoGame.Framework.dll> --search-dir <dir> --refs <dll>... [--verbose]");
            return 2;
        }

        if (options is null)
        {
            Console.Error.WriteLine("usage: RefCheck --target <MonoGame.Framework.dll> --search-dir <dir> --refs <dll>... [--verbose]");
            return 2;
        }

        AssemblyDefinition target;
        try
        {
            target = AssemblyDefinition.ReadAssembly(options.TargetPath, new ReaderParameters { InMemory = true });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"RefCheck: cannot read target '{options.TargetPath}': {ex.Message}");
            return 2;
        }

        using var resolver = new CompatResolver(target, options.SearchDirectory);
        var checker = new ReferenceChecker(target, resolver);
        var reports = new List<AssemblyReport>();

        foreach (var refPath in options.Refs)
        {
            AssemblyDefinition source;
            try
            {
                source = AssemblyDefinition.ReadAssembly(refPath, new ReaderParameters
                {
                    AssemblyResolver = resolver,
                    InMemory = true,
                });
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"RefCheck: cannot read '{refPath}': {ex.Message}");
                return 2;
            }

            reports.Add(checker.Check(source, Path.GetFileName(refPath), options.Verbose));
        }

        Console.WriteLine($"RefCheck target: {target.Name.Name} {target.Name.Version} ({Path.GetFileName(options.TargetPath)})");
        Console.WriteLine($"RefCheck target MVID: {target.MainModule.Mvid}");
        Console.WriteLine();

        foreach (var report in reports)
        {
            Console.WriteLine($"== {report.AssemblyName}");
            Console.WriteLine($"   distinct MonoGame type refs resolved/used:    {report.Types.Count}");
            Console.WriteLine($"   distinct MonoGame member refs resolved/used:  {report.Members.Count}");
            Console.WriteLine($"   missing types:   {report.MissingTypes.Count}");
            foreach (var missing in report.MissingTypes)
                Console.WriteLine($"     MISSING TYPE   {missing}");
            Console.WriteLine($"   type kind mismatches (class vs valuetype): {report.KindMismatches.Count}");
            foreach (var mismatch in report.KindMismatches)
                Console.WriteLine($"     KIND MISMATCH  {mismatch}");
            Console.WriteLine($"   missing members: {report.MissingMembers.Count}");
            foreach (var missing in report.MissingMembers)
                Console.WriteLine($"     MISSING MEMBER {missing}");
            if (options.Verbose)
            {
                Console.WriteLine("   MonoGame types:");
                foreach (var name in report.Types.Order(StringComparer.Ordinal))
                    Console.WriteLine($"     {name}");
                Console.WriteLine("   MonoGame members:");
                foreach (var name in report.Members.Order(StringComparer.Ordinal))
                    Console.WriteLine($"     {name}");
            }

            Console.WriteLine();
        }

        int missingTypes = reports.Sum(r => r.MissingTypes.Count);
        int kindMismatches = reports.Sum(r => r.KindMismatches.Count);
        int missingMembers = reports.Sum(r => r.MissingMembers.Count);
        Console.WriteLine($"RefCheck result: {reports.Sum(r => r.Types.Count)} MonoGame type refs and " +
                          $"{reports.Sum(r => r.Members.Count)} MonoGame member refs across {reports.Count} assemblies; " +
                          $"missing: {missingTypes} types, {kindMismatches} kind mismatches, {missingMembers} members.");

        return missingTypes + kindMismatches + missingMembers == 0 ? 0 : 1;
    }
}

internal sealed class Options
{
    public required string TargetPath { get; init; }
    public required string SearchDirectory { get; init; }
    public required IReadOnlyList<string> Refs { get; init; }
    public bool Verbose { get; init; }

    public static Options? Parse(string[] args)
    {
        string? target = null;
        string? searchDir = null;
        var refs = new List<string>();
        bool verbose = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--target":
                    target = Next(args, ref i);
                    break;
                case "--search-dir":
                    searchDir = Next(args, ref i);
                    break;
                case "--refs":
                    while (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        refs.Add(args[++i]);
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                case "--help":
                case "-h":
                    return null;
                default:
                    throw new ArgumentException($"unknown argument '{args[i]}'");
            }
        }

        if (string.IsNullOrEmpty(target))
            throw new ArgumentException("--target is required");
        if (string.IsNullOrEmpty(searchDir))
            throw new ArgumentException("--search-dir is required");
        if (refs.Count == 0)
            throw new ArgumentException("--refs requires at least one assembly");
        if (!Directory.Exists(searchDir))
            throw new ArgumentException($"--search-dir does not exist: {searchDir}");

        return new Options { TargetPath = target, SearchDirectory = searchDir, Refs = refs, Verbose = verbose };
    }

    private static string Next(string[] args, ref int index)
    {
        if (index + 1 >= args.Length)
            throw new ArgumentException($"missing value for '{args[index]}'");
        return args[++index];
    }
}

/// <summary>Maps every MonoGame.Framework assembly reference to the candidate DLL.</summary>
internal sealed class CompatResolver : IAssemblyResolver
{
    private readonly AssemblyDefinition _target;
    private readonly DefaultAssemblyResolver _inner = new();

    public CompatResolver(AssemblyDefinition target, string searchDirectory)
    {
        _target = target;
        _inner.AddSearchDirectory(searchDirectory);
    }

    public AssemblyDefinition Resolve(AssemblyNameReference name)
        => Resolve(name, new ReaderParameters { AssemblyResolver = this });

    public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        if (string.Equals(name.Name, "MonoGame.Framework", StringComparison.Ordinal))
            return _target;

        parameters.AssemblyResolver ??= this;
        return _inner.Resolve(name, parameters);
    }

    public void Dispose() => _inner.Dispose();
}

internal sealed class AssemblyReport
{
    public required string AssemblyName { get; init; }
    public HashSet<string> Types { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Members { get; } = new(StringComparer.Ordinal);
    public List<string> MissingTypes { get; } = [];
    public List<string> KindMismatches { get; } = [];
    public List<string> MissingMembers { get; } = [];
}

internal sealed class ReferenceChecker
{
    private readonly AssemblyDefinition _target;
    private readonly IAssemblyResolver _resolver;

    public ReferenceChecker(AssemblyDefinition target, IAssemblyResolver resolver)
    {
        _target = target;
        _resolver = resolver;
    }

    public AssemblyReport Check(AssemblyDefinition source, string displayName, bool verbose)
    {
        var report = new AssemblyReport { AssemblyName = displayName };
        var module = source.MainModule;

        // 1. Every TypeRef in the TypeRef table (names used anywhere).
        var seenTypes = new HashSet<string>(StringComparer.Ordinal);
        var missingTypeKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var typeRef in module.GetTypeReferences())
        {
            if (!IsMonoGameType(typeRef))
                continue;

            var key = FormatTypeRef(typeRef);
            if (!seenTypes.Add(key))
                continue;

            string? error;
            try
            {
                error = typeRef.Resolve() is null ? "not found in target" : null;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
            }

            if (error is null)
            {
                report.Types.Add(key);
            }
            else
            {
                missingTypeKeys.Add(key);
                report.MissingTypes.Add($"{key} ({error})");
                if (verbose)
                    report.Types.Add(key);
            }
        }

        // 1b. Every MonoGame type used in a signature / base type / interface /
        //     local / IL operand, checking class-vs-valuetype encoding too
        //     (a struct-to-class change breaks precompiled callers even though
        //     the type and its members resolve).
        WalkTypeUsages(module, report, missingTypeKeys);

        // 2. Every MemberRef (calls, field accesses, property/event accessors,
        //    constructors in bodies, attributes and signatures).
        foreach (var memberRef in module.GetMemberReferences())
        {
            if (!IsMonoGameType(memberRef.DeclaringType))
                continue;

            var key = FormatMemberRef(memberRef);
            if (!report.Members.Add(key))
                continue;

            var (ok, error) = ResolveMember(memberRef);
            if (!ok)
                report.MissingMembers.Add($"{key} ({error})");
        }

        // 3. Explicit method overrides (MethodImpl) must match the target slot.
        foreach (var type in module.Types)
            CheckOverrides(type, report);

        return report;
    }

    private void WalkTypeUsages(ModuleDefinition module, AssemblyReport report, HashSet<string> missingTypeKeys)
    {
        var kindKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in module.GetTypes())
        {
            VerifyTypeUsage(type.BaseType, report, missingTypeKeys, kindKeys);

            foreach (var iface in type.Interfaces)
                VerifyTypeUsage(iface.InterfaceType, report, missingTypeKeys, kindKeys);
            foreach (var gp in type.GenericParameters)
            {
                foreach (var constraint in gp.Constraints)
                    VerifyTypeUsage(constraint.ConstraintType, report, missingTypeKeys, kindKeys);
            }

            foreach (var field in type.Fields)
                VerifyTypeUsage(field.FieldType, report, missingTypeKeys, kindKeys);
            foreach (var property in type.Properties)
                VerifyTypeUsage(property.PropertyType, report, missingTypeKeys, kindKeys);
            foreach (var ev in type.Events)
                VerifyTypeUsage(ev.EventType, report, missingTypeKeys, kindKeys);

            foreach (var method in type.Methods)
            {
                VerifyTypeUsage(method.ReturnType, report, missingTypeKeys, kindKeys);
                foreach (var parameter in method.Parameters)
                    VerifyTypeUsage(parameter.ParameterType, report, missingTypeKeys, kindKeys);
                foreach (var gp in method.GenericParameters)
                {
                    foreach (var constraint in gp.Constraints)
                        VerifyTypeUsage(constraint.ConstraintType, report, missingTypeKeys, kindKeys);
                }

                if (!method.HasBody)
                    continue;

                MethodBody? body;
                try
                {
                    body = method.Body;
                }
                catch (Exception)
                {
                    continue;
                }

                if (body is null)
                    continue;

                foreach (var variable in body.Variables)
                    VerifyTypeUsage(variable.VariableType, report, missingTypeKeys, kindKeys);
                foreach (var handler in body.ExceptionHandlers)
                    VerifyTypeUsage(handler.CatchType, report, missingTypeKeys, kindKeys);

                foreach (var instruction in body.Instructions)
                {
                    switch (instruction.Operand)
                    {
                        case TypeReference tr:
                            VerifyTypeUsage(tr, report, missingTypeKeys, kindKeys);
                            break;
                        case MethodReference mr:
                            VerifyTypeUsage(mr.DeclaringType, report, missingTypeKeys, kindKeys);
                            VerifyTypeUsage(mr.ReturnType, report, missingTypeKeys, kindKeys);
                            foreach (var p in mr.Parameters)
                                VerifyTypeUsage(p.ParameterType, report, missingTypeKeys, kindKeys);
                            break;
                        case FieldReference fr:
                            VerifyTypeUsage(fr.DeclaringType, report, missingTypeKeys, kindKeys);
                            VerifyTypeUsage(fr.FieldType, report, missingTypeKeys, kindKeys);
                            break;
                        case CallSite cs:
                            VerifyTypeUsage(cs.ReturnType, report, missingTypeKeys, kindKeys);
                            foreach (var p in cs.Parameters)
                                VerifyTypeUsage(p.ParameterType, report, missingTypeKeys, kindKeys);
                            break;
                    }
                }
            }
        }
    }

    private static void VerifyTypeUsage(
        TypeReference? type,
        AssemblyReport report,
        HashSet<string> missingTypeKeys,
        HashSet<string> kindKeys)
    {
        if (type is null || type is GenericParameter)
            return;

        if (type is TypeSpecification spec)
        {
            switch (spec)
            {
                case GenericInstanceType git:
                    VerifyTypeUsage(git.ElementType, report, missingTypeKeys, kindKeys);
                    foreach (var arg in git.GenericArguments)
                        VerifyTypeUsage(arg, report, missingTypeKeys, kindKeys);
                    return;
                case RequiredModifierType req:
                    VerifyTypeUsage(req.ModifierType, report, missingTypeKeys, kindKeys);
                    VerifyTypeUsage(req.ElementType, report, missingTypeKeys, kindKeys);
                    return;
                case OptionalModifierType opt:
                    VerifyTypeUsage(opt.ModifierType, report, missingTypeKeys, kindKeys);
                    VerifyTypeUsage(opt.ElementType, report, missingTypeKeys, kindKeys);
                    return;
                case FunctionPointerType fp:
                    VerifyTypeUsage(fp.ReturnType, report, missingTypeKeys, kindKeys);
                    foreach (var p in fp.Parameters)
                        VerifyTypeUsage(p.ParameterType, report, missingTypeKeys, kindKeys);
                    return;
                default:
                    VerifyTypeUsage(spec.ElementType, report, missingTypeKeys, kindKeys);
                    return;
            }
        }

        if (!IsMonoGameType(type))
            return;

        TypeDefinition? resolved;
        try
        {
            resolved = type.Resolve();
        }
        catch (Exception)
        {
            resolved = null;
        }

        if (resolved is null)
        {
            if (missingTypeKeys.Add(type.FullName))
                report.MissingTypes.Add($"{type.FullName} (unresolved in signature)");
            return;
        }

        if (type.IsValueType != resolved.IsValueType)
        {
            var kindKey = $"{type.FullName}|{(type.IsValueType ? "valuetype" : "class")}";
            if (kindKeys.Add(kindKey))
                report.KindMismatches.Add(
                    $"{type.FullName}: referenced as {(type.IsValueType ? "valuetype" : "class")}, target is {(resolved.IsValueType ? "valuetype" : "class")}");
        }
    }

    private void CheckOverrides(TypeDefinition type, AssemblyReport report)
    {
        foreach (var method in type.Methods)
        {
            foreach (var ov in method.Overrides)
            {
                if (!IsMonoGameType(ov.DeclaringType))
                    continue;

                var key = FormatMemberRef(ov);
                if (!report.Members.Add(key))
                    continue;

                var (ok, error) = ResolveMember(ov);
                if (!ok)
                    report.MissingMembers.Add($"{key} ({error}) [explicit override in {method.FullName}]");
            }
        }

        foreach (var nested in type.NestedTypes)
            CheckOverrides(nested, report);
    }

    private (bool Ok, string? Error) ResolveMember(MemberReference memberRef)
    {
        TypeDefinition? declaring;
        try
        {
            declaring = memberRef.DeclaringType.Resolve();
        }
        catch (Exception ex)
        {
            return (false, $"declaring type did not resolve: {ex.Message}");
        }

        if (declaring is null)
            return (false, $"declaring type '{memberRef.DeclaringType.FullName}' not found");

        if (!string.Equals(declaring.Module.Assembly.Name.Name, _target.Name.Name, StringComparison.Ordinal))
            return (false, $"declaring type resolved outside target ({declaring.Module.Assembly.Name.Name})");

        try
        {
            var resolved = memberRef.Resolve();
            if (resolved is null)
                return (false, "no matching member in target");

            if (memberRef is MethodReference expected && resolved is MethodDefinition actual)
            {
                var expectedReturn = TypeKey(expected.ReturnType);
                var actualReturn = TypeKey(actual.ReturnType);
                if (!string.Equals(expectedReturn, actualReturn, StringComparison.Ordinal))
                    return (false, $"return type mismatch: expected {expectedReturn}, target has {actualReturn}");
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static bool IsMonoGameType(TypeReference type)
    {
        while (type is TypeSpecification spec)
            type = spec.ElementType;
        while (type.DeclaringType is not null)
            type = type.DeclaringType;

        return type.Scope switch
        {
            AssemblyNameReference anr => string.Equals(anr.Name, "MonoGame.Framework", StringComparison.Ordinal),
            ModuleDefinition md => string.Equals(md.Assembly?.Name.Name ?? md.Name, "MonoGame.Framework", StringComparison.Ordinal),
            ModuleReference mr => string.Equals(Path.GetFileNameWithoutExtension(mr.Name), "MonoGame.Framework", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static string FormatTypeRef(TypeReference type) => type.FullName;

    private static string FormatMemberRef(MemberReference memberRef)
    {
        return memberRef switch
        {
            MethodReference method => $"{method.DeclaringType.FullName}::{method.Name}({string.Join(", ", method.Parameters.Select(p => TypeKey(p.ParameterType)))}) -> {TypeKey(method.ReturnType)}",
            FieldReference field => $"{field.DeclaringType.FullName}::{field.Name} : {TypeKey(field.FieldType)}",
            _ => memberRef.FullName,
        };
    }

    /// <summary>Canonical type key independent of assembly version/scope.</summary>
    private static string TypeKey(TypeReference? type)
    {
        if (type is null)
            return "<null>";

        return type switch
        {
            GenericParameter gp => gp.Type == GenericParameterType.Method ? $"!!{gp.Position}" : $"!{gp.Position}",
            ByReferenceType byRef => $"ref {TypeKey(byRef.ElementType)}",
            PointerType ptr => $"{TypeKey(ptr.ElementType)}*",
            ArrayType array => $"{TypeKey(array.ElementType)}[{new string(',', array.Rank - 1)}]",
            GenericInstanceType git => $"{TypeKey(git.ElementType)}<{string.Join(", ", git.GenericArguments.Select(TypeKey))}>",
            RequiredModifierType req => TypeKey(req.ElementType),
            OptionalModifierType opt => TypeKey(opt.ElementType),
            PinnedType pinned => TypeKey(pinned.ElementType),
            SentinelType sentinel => TypeKey(sentinel.ElementType),
            _ => type.DeclaringType is not null
                ? $"{TypeKey(type.DeclaringType)}/{type.Name}"
                : type.Namespace.Length > 0 ? $"{type.Namespace}.{type.Name}" : type.Name,
        };
    }
}
