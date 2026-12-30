namespace StardewMAPI.Nx.Gui.Core;

/// <summary>
/// Single-slot gate for long-running GUI operations (build / manual provisioning): the slot is
/// claimed synchronously before the first await (<see cref="TryEnter"/> uses an atomic
/// compare-exchange) so a double click or a second operation can never start concurrently.
/// </summary>
public sealed class OperationGate
{
    private int _active;

    public bool IsActive => Volatile.Read(ref _active) != 0;

    /// <summary>Returns true for exactly one caller while the slot is free; false while another operation holds it.</summary>
    public bool TryEnter() => Interlocked.CompareExchange(ref _active, 1, 0) == 0;

    /// <summary>Releases the slot (safe to call once per successful <see cref="TryEnter"/>).</summary>
    public void Exit() => Interlocked.Exchange(ref _active, 0);
}
