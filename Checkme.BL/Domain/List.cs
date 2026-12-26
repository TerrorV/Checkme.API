namespace Checkme.BL.Domain;

/// <summary>
/// A checklist in memory: its version, every item including removed ones, and the results of
/// previously applied ops. Changed only through <see cref="ListOps.Apply"/>.
/// </summary>
public sealed class List
{
    private readonly System.Collections.Generic.List<Item> _items = [];
    private readonly Dictionary<Guid, int> _indexById = [];
    private readonly Dictionary<Guid, OpResult> _appliedOps = [];

    /// <summary>Creates an empty list at version 0.</summary>
    public List(Guid id)
    {
        Id = id;
    }

    /// <summary>Rehydrates a stored list.</summary>
    /// <param name="id">List id.</param>
    /// <param name="version">Current version.</param>
    /// <param name="items">All items, removed ones included, in display order.</param>
    /// <param name="appliedOps">
    /// Stored op results. Must contain at least the results for every opId of the batch about to be
    /// applied; older entries may be left out.
    /// </param>
    /// <param name="pictures">Ids of the pictures stored for the list; only ops that set a picture need them.</param>
    public List(
        Guid id, int version, IEnumerable<Item> items, IEnumerable<OpResult> appliedOps, IEnumerable<Guid>? pictures = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        Id = id;
        Version = version;
        Pictures = pictures?.ToHashSet() ?? [];
        foreach (var item in items)
        {
            if (!_indexById.TryAdd(item.Id, _items.Count))
            {
                throw new ArgumentException($"Duplicate item id {item.Id}.", nameof(items));
            }

            _items.Add(item);
            if (!item.Removed)
            {
                LiveCount++;
            }
        }

        foreach (var result in appliedOps)
        {
            _appliedOps[result.OpId] = result;
        }
    }

    public Guid Id { get; }

    /// <summary>Raised by one for every op that changes something (rule 1).</summary>
    public int Version { get; internal set; }

    /// <summary>All items, removed ones included.</summary>
    public IReadOnlyList<Item> AllItems => _items;

    /// <summary>The items a client sees: removed items left out.</summary>
    public IEnumerable<Item> LiveItems => _items.Where(i => !i.Removed);

    /// <summary>Number of <see cref="LiveItems"/>, kept up to date by every change.</summary>
    public int LiveCount { get; private set; }

    public IReadOnlyDictionary<Guid, OpResult> AppliedOps => _appliedOps;

    /// <summary>The pictures an item can be given (rule 11).</summary>
    public IReadOnlySet<Guid> Pictures { get; } = new HashSet<Guid>();

    public Item? Find(Guid itemId) => _indexById.TryGetValue(itemId, out var index) ? _items[index] : null;

    internal void Add(Item item)
    {
        _indexById.Add(item.Id, _items.Count);
        _items.Add(item);
        if (!item.Removed)
        {
            LiveCount++;
        }
    }

    internal void Replace(Item item)
    {
        var index = _indexById[item.Id];
        LiveCount += (_items[index].Removed ? 0 : -1) + (item.Removed ? 0 : 1);
        _items[index] = item;
    }

    internal void RecordOp(OpResult result) => _appliedOps.Add(result.OpId, result);

    /// <summary>Rule 4/5: the live item whose trimmed name matches, ignoring case.</summary>
    internal Item? FindLiveByName(string name, Guid? except = null)
    {
        var key = name.Trim();
        return _items.FirstOrDefault(i =>
            !i.Removed
            && i.Id != except
            && string.Equals(i.Name.Trim(), key, StringComparison.OrdinalIgnoreCase));
    }
}
