using Xunit;

// Several tests exercise the static BakedApiProxyRegistry / generated diagnostics sink from
// compiled fixture assemblies, so run tests sequentially to keep that state isolated.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
