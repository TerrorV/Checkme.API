namespace Checkme.BL.Domain;

/// <summary>
/// A store in memory: its version, name, map, sections in walking order, the ids of removed sections, placements, and
/// the results of previously applied ops. Changed only through <see cref="StoreOps.Apply"/>.
/// </summary>
public sealed class Store
{
    private readonly List<Section> _sections = [];
    private readonly HashSet<Guid> _removedSectionIds = [];

    // Rule 2: placement names ignore case, for every script.
    private readonly Dictionary<string, Placement> _placements = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, StoreOpResult> _appliedOps = [];

    /// <summary>Creates a store without sections at version 0.</summary>
    public Store(Guid id, string name)
        : this(id, 0, name, [], [], [], [])
    {
    }

    /// <summary>Rehydrates a stored store.</summary>
    /// <param name="id">Store id.</param>
    /// <param name="version">Current version.</param>
    /// <param name="name">Store name.</param>
    /// <param name="sections">The sections in walking order, removed ones left out.</param>
    /// <param name="removedSectionIds">Ids of removed sections (rule 3: removal is final).</param>
    /// <param name="placements">All placements.</param>
    /// <param name="appliedOps">
    /// Stored op results. Must contain at least the results for every opId of the batch about to be applied; older
    /// entries may be left out.
    /// </param>
    /// <param name="map">The map, if one was drawn.</param>
    public Store(
        Guid id,
        int version,
        string name,
        IEnumerable<Section> sections,
        IEnumerable<Guid> removedSectionIds,
        IEnumerable<Placement> placements,
        IEnumerable<StoreOpResult> appliedOps,
        StoreMap? map = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        Id = id;
        Version = version;
        Name = name;
        Map = map;
        _sections.AddRange(sections);
        _removedSectionIds.UnionWith(removedSectionIds);
        foreach (var placement in placements)
        {
            _placements.Add(placement.Name, placement);
        }

        foreach (var result in appliedOps)
        {
            _appliedOps[result.OpId] = result;
        }
    }

    public Guid Id { get; }

    /// <summary>Raised by one for every op that changes something (rule 1).</summary>
    public int Version { get; internal set; }

    public string Name { get; internal set; }

    /// <summary>The grid the section boxes are on; null when the store has no map, and then no section has a box.</summary>
    public StoreMap? Map { get; private set; }

    /// <summary>The sections in walking order.</summary>
    public IReadOnlyList<Section> Sections => _sections;

    /// <summary>Ids that were sections once and can never be again (rule 3).</summary>
    public IReadOnlySet<Guid> RemovedSectionIds => _removedSectionIds;

    /// <summary>The placements; their order has no meaning.</summary>
    public IReadOnlyCollection<Placement> Placements => _placements.Values;

    public IReadOnlyDictionary<Guid, StoreOpResult> AppliedOps => _appliedOps;

    public Placement? FindPlacement(string name) => _placements.GetValueOrDefault(name.Trim());

    /// <summary>Position of a section in walking order; -1 when it is unknown or removed.</summary>
    internal int IndexOfSection(Guid sectionId) => _sections.FindIndex(s => s.Id == sectionId);

    /// <summary>Rule 2: whether a section other than <paramref name="except"/> has this name, ignoring case.</summary>
    internal bool IsSectionNameTaken(string name, Guid except) =>
        _sections.Exists(s => s.Id != except && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    internal void InsertSection(int index, Section section) => _sections.Insert(index, section);

    internal void ReplaceSection(int index, Section section) => _sections[index] = section;

    internal void MoveSection(int from, int to)
    {
        var section = _sections[from];
        _sections.RemoveAt(from);
        _sections.Insert(to, section);
    }

    /// <summary>Replaces the map. The boxes stay, except when the map goes: then they all go with it (rule 7).</summary>
    internal void SetMap(StoreMap? map)
    {
        Map = map;
        if (map is null)
        {
            for (var i = 0; i < _sections.Count; i++)
            {
                _sections[i] = _sections[i] with { Box = null };
            }
        }
    }

    /// <summary>Removes the section, its box, its aisle and its placements, and remembers its id.</summary>
    internal void RemoveSection(int index)
    {
        var id = _sections[index].Id;
        _sections.RemoveAt(index);
        _removedSectionIds.Add(id);
        foreach (var placement in _placements.Values.Where(p => p.SectionId == id).ToList())
        {
            _placements.Remove(placement.Name);
        }
    }

    /// <summary>
    /// Stores the placement under its name, in place of the one that has it. Rule 4: a barcode belongs to one
    /// placement at most, so another placement that carries it loses it.
    /// </summary>
    internal void Place(Placement placement)
    {
        if (placement.Barcode is { } barcode
            && _placements.Values.FirstOrDefault(p => p.Barcode == barcode) is { } holder)
        {
            _placements[holder.Name] = holder with { Barcode = null };
        }

        _placements[placement.Name] = placement;
    }

    internal bool Unplace(string name) => _placements.Remove(name);

    internal void RecordOp(StoreOpResult result) => _appliedOps.Add(result.OpId, result);
}
