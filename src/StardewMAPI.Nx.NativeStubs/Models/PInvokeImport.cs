using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>
/// A single <c>DllImport</c> (<c>PInvokeInfo</c>) declaration found in a scanned managed assembly.
/// </summary>
/// <param name="Library">Module reference name exactly as stored in metadata (for example <c>steam_api64</c> or <c>user32.dll</c>).</param>
/// <param name="EntryPoint">Native entry point the runtime calls: the explicit <c>EntryPoint</c> value, or the managed method name when no explicit name is given.</param>
/// <param name="MethodName">Name of the declaring managed method.</param>
/// <param name="AssemblyName">Simple name of the assembly that declares the import.</param>
/// <param name="TypeName">Full name of the declaring type.</param>
/// <param name="ReturnType">Managed return type (Cecil <c>FullName</c>, for example <c>System.IntPtr</c>).</param>
/// <param name="ParameterTypes">Managed parameter types (Cecil <c>FullName</c>), including by-reference (<c>&amp;</c>) markers.</param>
/// <param name="CallingConvention">Unmanaged calling convention: <c>Winapi</c>, <c>Cdecl</c>, <c>StdCall</c>, <c>ThisCall</c> or <c>FastCall</c>.</param>
/// <param name="ExactSpelling"><see langword="true"/> when <c>ExactSpelling</c> (<c>NoMangle</c>) is set on the import.</param>
/// <param name="SetLastError"><see langword="true"/> when <c>SetLastError</c> (<c>SupportsLastError</c>) is set on the import.</param>
public sealed record PInvokeImport(
    string Library,
    string EntryPoint,
    string MethodName,
    string AssemblyName,
    string TypeName,
    string ReturnType,
    IReadOnlyList<string> ParameterTypes,
    string CallingConvention,
    bool ExactSpelling,
    bool SetLastError)
{
    /// <summary>Gets the importer identity in <c>Assembly!Type::Method</c> form.</summary>
    [JsonIgnore]
    public string Importer => $"{AssemblyName}!{TypeName}::{MethodName}";
}
