using Checkme.BL.Domain;

namespace Checkme.DAL.Abstract;

/// <summary>
/// Stores the pictures of a list's items (api-v2.md, Pictures). A picture is uploaded first and given to an item by
/// <see cref="OpType.SetPicture"/>; <see cref="IListRepository.ApplyAsync"/> deletes it when no item uses it any more.
/// </summary>
public interface IPictureRepository
{
    /// <summary>Stores a picture for a list. Repeatable with the same content.</summary>
    Task<StorePictureResult> StoreAsync(
        Guid listId, Guid pictureId, PictureType type, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default);

    /// <summary>Null when the list or the picture is unknown.</summary>
    Task<Picture?> GetAsync(Guid listId, Guid pictureId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Bytes that the pictures of these lists take together, without those whose time is up and without the one picture
    /// <paramref name="exceptId"/> of the list <paramref name="exceptList"/>.
    /// </summary>
    Task<long> GetSizeAsync(
        IReadOnlyCollection<Guid> lists, Guid? exceptList, Guid? exceptId, CancellationToken cancellationToken = default);

    /// <summary>Deletes, in every list, the pictures whose time is up (rule 12). For the start of the app.</summary>
    Task DeleteExpiredAsync(CancellationToken cancellationToken = default);
}

/// <summary>A stored picture.</summary>
public sealed record Picture(PictureType Type, byte[] Content);

/// <summary>Outcome of <see cref="IPictureRepository.StoreAsync"/>.</summary>
public enum StorePictureResult
{
    Stored,

    /// <summary>The list has this very picture under this id already.</summary>
    AlreadyStored,

    /// <summary>The list has another picture under this id.</summary>
    IdTaken,

    /// <summary>The list's pictures would take more than they may together (rule 13).</summary>
    Full,

    UnknownList,
}
