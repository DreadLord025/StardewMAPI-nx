using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Proxies;

/// <summary>The kind of interface member captured in a proxy plan.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ApiMemberKind>))]
public enum ApiMemberKind
{
    /// <summary>An ordinary interface method.</summary>
    Method = 0,

    /// <summary>An interface property or indexer.</summary>
    Property = 1,

    /// <summary>An interface event.</summary>
    Event = 2,
}

/// <summary>The passing convention of a proxied parameter.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ApiParameterModifier>))]
public enum ApiParameterModifier
{
    /// <summary>A by-value parameter.</summary>
    None = 0,

    /// <summary>A <c>ref</c> parameter.</summary>
    Ref = 1,

    /// <summary>An <c>out</c> parameter.</summary>
    Out = 2,

    /// <summary>An <c>in</c> parameter.</summary>
    In = 3,
}

/// <summary>How a proxied member's interface-typed value is adapted to the consumer's interface copy.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ApiValueConversion>))]
public enum ApiValueConversion
{
    /// <summary>No adaptation; the value is cast directly to the declared type.</summary>
    None = 0,

    /// <summary>The value is adapted to the consumer interface itself.</summary>
    Interface = 1,

    /// <summary>Each array element is adapted to the consumer interface.</summary>
    Array = 2,

    /// <summary>Each element of the enumerable is adapted and returned as a list of the consumer interface.</summary>
    List = 3,
}

/// <summary>One parameter of a proxied interface member.</summary>
public sealed record ApiParameterPlan
{
    /// <summary>The raw metadata parameter name (escaped when rendered).</summary>
    public required string Name { get; init; }

    /// <summary>The C# type expression (without a <c>ref</c>/<c>out</c>/<c>in</c> modifier and without nullable annotations).</summary>
    public required string Type { get; init; }

    /// <summary>The passing convention.</summary>
    public ApiParameterModifier Modifier { get; init; } = ApiParameterModifier.None;

    /// <summary>Whether the parameter is optional in the interface declaration.</summary>
    public bool IsOptional { get; init; }

    /// <summary>How an <c>out</c>/<c>ref</c> value is adapted back to the consumer's interface copy.</summary>
    public ApiValueConversion Conversion { get; init; } = ApiValueConversion.None;

    /// <summary>The consumer interface type expression to adapt the value (or its elements) to, or <c>null</c>.</summary>
    public string? AdapterType { get; init; }
}

/// <summary>One generic type parameter of a proxied generic method.</summary>
public sealed record ApiTypeParameterPlan
{
    /// <summary>The raw metadata type parameter name (escaped when rendered).</summary>
    public required string Name { get; init; }

    /// <summary>The rendered constraint fragments in C# order (for example <c>class</c>, <c>global::System.IDisposable</c>, <c>new()</c>).</summary>
    public IReadOnlyList<string> Constraints { get; init; } = [];
}

/// <summary>A single interface member that the generated proxy implements explicitly.</summary>
public sealed record ApiMemberPlan
{
    /// <summary>The member kind.</summary>
    public required ApiMemberKind Kind { get; init; }

    /// <summary>The raw metadata member name (escaped when rendered). For indexers this is usually <c>Item</c>.</summary>
    public required string Name { get; init; }

    /// <summary>The declaring interface as a global-qualified closed C# type expression (for example <c>global::Ns.IFoo</c>).</summary>
    public required string DeclaringInterface { get; init; }

    /// <summary>The rendered C# return type (methods), property type (properties/indexers) or delegate type (events), or <c>void</c>.</summary>
    public required string ReturnType { get; init; }

    /// <summary>The parameters of a method, indexer or (for events and non-indexer properties) empty.</summary>
    public IReadOnlyList<ApiParameterPlan> Parameters { get; init; } = [];

    /// <summary>The generic type parameters of a generic method.</summary>
    public IReadOnlyList<ApiTypeParameterPlan> TypeParameters { get; init; } = [];

    /// <summary>Whether a property/indexer exposes a getter.</summary>
    public bool HasGetter { get; init; }

    /// <summary>Whether a property/indexer exposes a setter.</summary>
    public bool HasSetter { get; init; }

    /// <summary>Whether the property is an indexer (its <see cref="Parameters"/> are the index arguments).</summary>
    public bool IsIndexer { get; init; }

    /// <summary>Whether the method returns by reference (unsupported by reflection forwarding; the proxy throws).</summary>
    public bool ReturnsByRef { get; init; }

    /// <summary>How the member's return/property value is adapted to the consumer's interface copy.</summary>
    public ApiValueConversion Conversion { get; init; } = ApiValueConversion.None;

    /// <summary>The consumer interface type expression to adapt the return value (or its elements) to, or <c>null</c>.</summary>
    public string? AdapterType { get; init; }

    /// <summary>A human-readable display signature for reports.</summary>
    public required string Signature { get; init; }
}

/// <summary>The proxy generation plan for one requested interface.</summary>
public sealed record ApiProxyPlanEntry
{
    /// <summary>The interface in C# display form (for example <c>Ns.IFoo&lt;string&gt;</c>).</summary>
    public required string InterfaceFullName { get; init; }

    /// <summary>The interface in metadata full-name form (for example <c>Ns.IFoo`1&lt;System.String&gt;</c>).</summary>
    public required string MetadataName { get; init; }

    /// <summary>The interface as a global-qualified closed C# type expression.</summary>
    public required string InterfaceType { get; init; }

    /// <summary>The simple name of the assembly that declares the interface definition.</summary>
    public required string DeclaringAssembly { get; init; }

    /// <summary>The <c>extern alias</c> used to reference <see cref="DeclaringAssembly"/> in generated source, or <c>null</c> when <c>global::</c> is unambiguous.</summary>
    public string? DeclaringAssemblyAlias { get; init; }

    /// <summary>Whether this proxy adapts a nested interface returned/out by another proxied member rather than answering a top-level <c>GetApi&lt;T&gt;</c> call.</summary>
    public bool IsAdapter { get; init; }

    /// <summary>The namespace of the generated proxy class.</summary>
    public required string ProxyNamespace { get; init; }

    /// <summary>The simple name of the generated proxy class.</summary>
    public required string ProxyClassName { get; init; }

    /// <summary>The full name of the generated proxy class.</summary>
    public required string ProxyFullName { get; init; }

    /// <summary>The consumer assemblies that request this interface (sorted ordinal).</summary>
    public IReadOnlyList<string> RequestedBy { get; init; } = [];

    /// <summary>The requested mod unique IDs associated with this interface (sorted ordinal).</summary>
    public IReadOnlyList<string> RequestedUniqueIds { get; init; } = [];

    /// <summary>The members the generated proxy implements explicitly.</summary>
    public IReadOnlyList<ApiMemberPlan> Members { get; init; } = [];

    /// <summary>The interface members skipped because the default implementation is inherited or the member is static with a body.</summary>
    public IReadOnlyList<string> SkippedMembers { get; init; } = [];
}

/// <summary>One assembly referenced through a C# <c>extern alias</c> to disambiguate duplicate type full names.</summary>
public sealed record ApiAssemblyAliasPlan
{
    /// <summary>The simple name of the referenced assembly.</summary>
    public required string Assembly { get; init; }

    /// <summary>The C# alias identifier (for example <c>modasm_ContentPatcher</c>).</summary>
    public required string Alias { get; init; }
}

/// <summary>The proxy plan: one entry per distinct requested interface that resolved to a proxyable public interface.</summary>
public sealed record ApiProxyPlan
{
    /// <summary>The current schema identifier.</summary>
    public const string CurrentSchema = "stardewmapi-nx.api-proxies-plan/2";

    /// <summary>The schema identifier.</summary>
    public required string Schema { get; init; }

    /// <summary>The namespace of the generated C# code.</summary>
    public required string Namespace { get; init; }

    /// <summary>The name of the generated <c>IBakedProxyProvider</c> registration class.</summary>
    public required string RegistryClassName { get; init; }

    /// <summary>The assembly aliases emitted as <c>extern alias</c> directives in the generated source (sorted ordinal by assembly).</summary>
    public IReadOnlyList<ApiAssemblyAliasPlan> AssemblyAliases { get; init; } = [];

    /// <summary>The proxy entries, sorted ordinal by <see cref="ApiProxyPlanEntry.InterfaceFullName"/>.</summary>
    public IReadOnlyList<ApiProxyPlanEntry> Interfaces { get; init; } = [];
}
