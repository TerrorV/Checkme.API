namespace Checkme.DAL.Sqlite;

/// <summary>Configuration section <c>Pictures</c>.</summary>
public sealed class PictureOptions
{
    public const string Section = "Pictures";

    /// <summary>api-v2.md rule 13: bytes the pictures of one list may take together. 0 allows no picture at all.</summary>
    public long MaxBytesPerList { get; set; } = 50 * 1024 * 1024;
}
