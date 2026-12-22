using Checkme.BL.Domain;

namespace Checkme.DAL.Abstract;

/// <summary>
/// Stores shops ("stores" in stores-v2.md), their sections (ids of removed ones included), placements and applied op
/// results. Writes to one store are serialised and each batch is stored in one transaction (stores-v2.md rule 1).
/// </summary>
public interface IStoreRepository
{
    /// <summary>Creates a store without sections at version 0. Returns false when the id already exists.</summary>
    Task<bool> CreateAsync(Guid storeId, string name, CancellationToken cancellationToken = default);

    /// <summary>The store's current version, without loading the store. Null when the store is unknown.</summary>
    Task<int?> GetVersionAsync(Guid storeId, CancellationToken cancellationToken = default);

    /// <summary>Loads a store as it was at one version. Null when the store is unknown.</summary>
    Task<Store?> GetAsync(Guid storeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the store, applies <paramref name="ops"/> through <see cref="StoreOps.Apply"/> and saves the store and the
    /// op results in one transaction. Null when the store is unknown.
    /// </summary>
    /// <exception cref="ArgumentException">The batch is malformed; nothing is stored.</exception>
    Task<StoreApplyResult?> ApplyAsync(Guid storeId, IReadOnlyList<StoreOp> ops, CancellationToken cancellationToken = default);
}
