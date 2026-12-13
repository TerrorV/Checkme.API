using Checkme.BL.Domain;

namespace Checkme.DAL.Abstract;

/// <summary>
/// Stores lists, their items (removed ones included), the change log and applied op results.
/// Writes to one list are serialised and each batch is stored in one transaction (api-v2.md rules 1, 2, 8).
/// </summary>
public interface IListRepository
{
    /// <summary>Creates an empty list at version 0. Returns false when the id already exists.</summary>
    Task<bool> CreateAsync(Guid listId, CancellationToken cancellationToken = default);

    /// <summary>Loads a list with all its items, removed ones included. Null when the list is unknown.</summary>
    Task<List?> GetAsync(Guid listId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the list, applies <paramref name="ops"/> through <see cref="ListOps.Apply"/> and saves the list,
    /// its items, the new changes and the op results in one transaction. Null when the list is unknown.
    /// </summary>
    /// <exception cref="ArgumentException">The batch is malformed; nothing is stored.</exception>
    Task<ApplyResult?> ApplyAsync(Guid listId, IReadOnlyList<Op> ops, CancellationToken cancellationToken = default);

    /// <summary>
    /// The list's current version and its changes with a version greater than <paramref name="since"/>,
    /// ascending. Null when the list is unknown.
    /// </summary>
    Task<ChangesSince?> GetChangesAsync(Guid listId, int since, CancellationToken cancellationToken = default);
}

/// <summary>Result of <see cref="IListRepository.GetChangesAsync"/>.</summary>
public sealed record ChangesSince(int Version, IReadOnlyList<Change> Changes);
