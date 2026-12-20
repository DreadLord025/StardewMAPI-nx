using FixtureContracts;
using StardewModdingAPI;

namespace FixtureConsumerMod;

/// <summary>A GMCM-like API interface copy as a typical consumer mod declares it.</summary>
public interface IGenericModConfigMenuApi
{
    void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly = false);

    void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string>? tooltip = null, string? fieldId = null);
}

/// <summary>A base interface to exercise inherited member proxying.</summary>
public interface IBaseApi
{
    string BaseName { get; }

    void BaseCall();
}

/// <summary>An interface covering every common member shape.</summary>
public interface IComplexApi : IBaseApi
{
    int Add(int a, int b);

    string Concat(string left, string right = "!", string? suffix = null);

    bool TryParse(string text, out int value);

    void Increment(ref int value, int delta);

    void Reshape(int input, out string label, ref bool flag, in int seed);

    string Name { get; }

    int Count { get; set; }

    string this[int index] { get; set; }

    event EventHandler<string>? Changed;

    T Echo<T>(T value);

    TResult Map<TInput, TResult>(TInput input, Func<TInput, TResult> mapper);
}

/// <summary>A closed generic interface request.</summary>
public interface IGenericApi<T>
{
    T Echo(T value);

    T Value { get; set; }

    TOut Convert<TOut>(T value);
}

/// <summary>An interface with a default interface member that the proxy must not override.</summary>
public interface IDefaultMemberApi
{
    string Describe() => "default";

    void Ping();
}

public sealed class ModEntry : Mod
{
    private const string ComplexApiId = "fixture.complex";
    private static readonly string GenericApiId = "fixture.generic";

    public override void Entry(IModHelper helper)
    {
        IGenericModConfigMenuApi? gmcm = helper.ModRegistry.GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu");
        IComplexApi? complex = helper.ModRegistry.GetApi<IComplexApi>(ComplexApiId);
        IGenericApi<string>? generic = helper.ModRegistry.GetApi<IGenericApi<string>>(GenericApiId);
        IDefaultMemberApi? defaults = helper.ModRegistry.GetApi<IDefaultMemberApi>("fixture.defaults");
        ISharedContractApi? shared = helper.ModRegistry.GetApi<ISharedContractApi>("fixture.shared");
        _ = (gmcm, complex, generic, defaults, shared);
    }
}
