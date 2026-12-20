namespace StardewMAPI.Nx.ContentReaders;

/// <summary>Stub of the generated ContentReaders registration class used as the --content-readers fixture.</summary>
public static class ContentReaderRegistration
{
    /// <summary>Counts how many times <see cref="Register"/> was invoked in this process.</summary>
    public static int RegisterCalls;

    /// <summary>Increments <see cref="RegisterCalls"/>; stands in for the generated AddTypeCreator registrations.</summary>
    public static void Register()
    {
        RegisterCalls++;
    }
}
