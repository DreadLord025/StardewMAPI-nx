namespace FixtureContracts;

/// <summary>A shared API interface declared in a separate contract assembly (no SMAPI dependency).</summary>
public interface ISharedContractApi
{
    string Describe(int value);

    int Value { get; set; }
}
