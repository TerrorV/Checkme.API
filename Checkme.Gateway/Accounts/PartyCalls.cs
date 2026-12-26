namespace Checkme.Gateway.Accounts;

/// <summary>
/// Counts the calls being forwarded to InventoryService per party. InventoryService makes a party's database at its
/// first call, so one that was let in just before the party was deleted must not arrive after the deletion.
/// </summary>
internal sealed class PartyCalls
{
    private readonly Dictionary<Guid, int> _running = [];

    /// <summary>Call before checking that the party exists, and <see cref="End"/> when the call is over.</summary>
    public void Begin(Guid partyId)
    {
        lock (_running)
        {
            _running[partyId] = _running.GetValueOrDefault(partyId) + 1;
        }
    }

    public void End(Guid partyId)
    {
        lock (_running)
        {
            if (--_running[partyId] == 0)
            {
                _running.Remove(partyId);
            }
        }
    }

    public bool Any(Guid partyId)
    {
        lock (_running)
        {
            return _running.ContainsKey(partyId);
        }
    }
}
