using Microsoft.Data.Sqlite;

namespace Checkme.DAL.Sqlite;

/// <summary>
/// The bytes of the pictures, one file each, in a folder beside the database: <c>checkme-pictures/</c> for
/// <c>checkme.db</c>. The table <c>pictures</c> says which file is which picture. A file name is made up here and says
/// nothing about the list, whose id is a secret, so neither a path in a log nor a look into the folder gives one away.
/// </summary>
public sealed class PictureFiles(string folder)
{
    public string Folder { get; } = folder;

    public static PictureFiles Beside(string connectionString)
    {
        // Relative to the working directory, as SQLite reads it.
        var database = Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource);
        return new PictureFiles(Path.Combine(
            Path.GetDirectoryName(database)!, Path.GetFileNameWithoutExtension(database) + "-pictures"));
    }

    /// <summary>
    /// Writes the whole file to the disk, over what may be left of an earlier attempt. Not locked: whoever reads it
    /// meanwhile finds it too short, that is not there yet.
    /// </summary>
    public async Task WriteAsync(Guid file, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Folder);
        await using var stream = new FileStream(PathOf(file), FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await stream.WriteAsync(content, cancellationToken);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Null when the file is not there, or not as long as it has to be because writing it was cut off.</summary>
    public async Task<byte[]?> ReadAsync(Guid file, long size, CancellationToken cancellationToken)
    {
        try
        {
            var content = await File.ReadAllBytesAsync(PathOf(file), cancellationToken);
            return content.Length == size ? content : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>True when the file is gone, also when it was not there.</summary>
    public bool TryDelete(Guid file)
    {
        try
        {
            File.Delete(PathOf(file));
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string PathOf(Guid file) => Path.Combine(Folder, file.ToString("N"));
}
