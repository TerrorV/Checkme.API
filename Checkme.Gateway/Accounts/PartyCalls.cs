namespace Checkme.Gateway.Accounts;

/// <summary>
/// The calls being forwarded that create a list or store, per document. One that was let in just before the party was deleted
/// must not arrive after its documents were deleted; no other call can bring one back.
/// </summary>
internal sealed class CreatingCalls : RunningCalls;

/// <summary>
/// Counts the calls being forwarded to InventoryService per party. InventoryService makes a party's database at its
/// first call, so one that was let in just before the party was deleted must not arrive after the deletion.
/// </summary>
internal sealed class PartyCalls : RunningCalls;

/// <summary>Counts running calls per id.</summary>
internal abstract class RunningCalls
{
    private readonly Dictionary<Guid, int> _running = [];

    /// <summary>Call before checking that the call is allowed, and <see cref="End"/> when it is over.</summary>
    public void Begin(Guid id)
    {
        lock (_running)
        {
            _running[id] = _running.GetValueOrDefault(id) + 1;
        }
    }

    public void End(Guid id)
    {
        lock (_running)
        {
            if (--_running[id] == 0)
            {
                _running.Remove(id);
            }
        }
    }

    public bool Any(Guid id)
    {
        lock (_running)
        {
            return _running.ContainsKey(id);
        }
    }
}
