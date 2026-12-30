namespace Checkme.DAL.Abstract;

/// <summary>
/// Deletes lists and stores for good (api-v2.md, "Internal calls"): items, change log, applied ops and pictures, so that
/// nothing of them can be read from the database file or the picture folder either.
/// </summary>
public interface IDocumentEraser
{
    /// <summary>
    /// Unknown ids are fine: they have nothing to delete. False when something is still there; call again then. What was
    /// deleted before stays deleted.
    /// </summary>
    Task<bool> EraseAsync(IReadOnlyCollection<Guid> lists, IReadOnlyCollection<Guid> stores, CancellationToken cancellationToken = default);
}
