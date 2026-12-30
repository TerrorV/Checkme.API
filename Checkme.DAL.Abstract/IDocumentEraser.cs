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
    /// <param name="more">
    /// Another call follows at once. Traces of the names may then stay in the files until a call without it, which removes
    /// those of all calls before: that takes longer the larger the database is, and once is enough.
    /// </param>
    Task<bool> EraseAsync(
        IReadOnlyCollection<Guid> lists, IReadOnlyCollection<Guid> stores, bool more = false, CancellationToken cancellationToken = default);
}
