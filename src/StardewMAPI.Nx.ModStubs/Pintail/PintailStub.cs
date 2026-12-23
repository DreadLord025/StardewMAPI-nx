// Minimal API-compatible stand-in for the Nanoray.Pintail proxy library
// (assembly identity Pintail 2.6.1.0). BetterCrafting's base class
// PintailModSubscriber has a field typed IProxyManager<string>, so Mono AOT
// cannot even set up the type hierarchy (and skips the baked catalog
// constructor) when Pintail.dll is missing. Real Pintail generates dynamic
// proxy assemblies with Reflection.Emit, which cannot run in this no-JIT AOT
// build anyway: these stubs let the type resolve and report "no proxy".
using System;
using System.Reflection.Emit;

namespace Nanoray.Pintail
{
    public sealed class Nothing
    {
    }

    public enum ProxyObjectInterfaceMarking
    {
        None = 0,
    }

    public sealed class TypeInfo<T>
    {
        public T Value { get; }
        public Type Type { get; }

        public TypeInfo(T value, Type type)
        {
            this.Value = value;
            this.Type = type;
        }
    }

    public sealed class ProxyInfo<T>
    {
        public TypeInfo<T> Input { get; }
        public TypeInfo<T> Output { get; }

        public ProxyInfo(TypeInfo<T> input, TypeInfo<T> output)
        {
            this.Input = input;
            this.Output = output;
        }
    }

    public sealed class ProxyManagerConfiguration<T>
    {
    }

    public interface IProxyFactory<T>
    {
        object ObtainProxy(IProxyManager<T> manager, object instance);
        bool TryUnproxy(IProxyManager<T> manager, object proxy, out object original);
    }

    public interface IProxyManager<T>
    {
        IProxyFactory<T> GetProxyFactory(ProxyInfo<T> info);
        IProxyFactory<T> ObtainProxyFactory(ProxyInfo<T> info);
    }

    public sealed class ProxyManager<T> : IProxyManager<T>, IProxyFactory<T>
    {
        public ProxyManager(ModuleBuilder module, ProxyManagerConfiguration<T> configuration)
        {
        }

        public IProxyFactory<T> GetProxyFactory(ProxyInfo<T> info) => this;
        public IProxyFactory<T> ObtainProxyFactory(ProxyInfo<T> info) => this;
        public object ObtainProxy(IProxyManager<T> manager, object instance) => instance;
        public bool TryUnproxy(IProxyManager<T> manager, object proxy, out object original)
        {
            original = proxy;
            return false;
        }
    }

    public static class NothingProxyManagerExtensions
    {
        public static T ObtainProxy<T>(this IProxyManager<Nothing> manager, object instance) => default;
        public static bool TryProxy<T>(this IProxyManager<Nothing> manager, object instance, out T proxy)
        {
            proxy = default;
            return false;
        }
    }
}
