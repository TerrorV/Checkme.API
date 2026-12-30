namespace Checkme.Gateway.Accounts.Exports;

/// <summary>
/// The folder with the files of exports, which only the gateway's user can read: <c>{export}.zip</c>, while it is being made
/// <c>{export}.part</c>, and what is needed for that in <c>*.tmp</c>.
/// </summary>
internal sealed class ExportFiles(AccountsSettings settings)
{
    private const string Finished = ".zip";
    private const string Unfinished = ".part";
    private const string Temporary = ".tmp";
    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _folder = settings.ExportFolder;

    /// <summary>
    /// Makes the folder and takes hold of it until the result is disposed of or the process ends: two gateways on one database would
    /// delete each other's files. Null when another one has it.
    /// </summary>
    public IDisposable? TryLock()
    {
        MakeFolder();
        try
        {
            return Open(Path.Combine(_folder, "lock"), FileMode.OpenOrCreate, FileOptions.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>What a gateway that stopped has left behind. Only for the one that holds the lock, before it makes anything.</summary>
    public void DeleteUnfinished()
    {
        foreach (var path in Directory.EnumerateFiles(_folder).Where(path => Path.GetExtension(path) is Unfinished or Temporary).ToList())
        {
            File.Delete(path);
        }
    }

    public FileStream Create(Guid exportId) => Open(PathOf(exportId, Unfinished), FileMode.Create, FileOptions.Asynchronous);

    /// <summary>A file that is gone when it is closed.</summary>
    public FileStream CreateTemporary()
    {
        MakeFolder();
        return Open(Path.Combine(_folder, Guid.NewGuid() + Temporary), FileMode.CreateNew, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
    }

    /// <summary>What <see cref="Create"/> made is complete and closed.</summary>
    public void Finish(Guid exportId) => File.Move(PathOf(exportId, Unfinished), PathOf(exportId, Finished), overwrite: true);

    public bool HasFinished(Guid exportId) => File.Exists(PathOf(exportId, Finished));

    /// <summary>Null when it is not there. It can be deleted while somebody reads it.</summary>
    public FileStream? OpenFinished(Guid exportId)
    {
        try
        {
            return new FileStream(
                PathOf(exportId, Finished), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The exports that have a file, finished or not.</summary>
    public IReadOnlyList<Guid> List() =>
    [
        .. Directory.EnumerateFiles(_folder)
            .Where(path => Path.GetExtension(path) is Finished or Unfinished)
            .Select(path => Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var id) ? id : (Guid?)null)
            .OfType<Guid>()
            .Distinct(),
    ];

    /// <summary>No file is fine too.</summary>
    public void Delete(Guid exportId)
    {
        File.Delete(PathOf(exportId, Unfinished));
        File.Delete(PathOf(exportId, Finished));
    }

    /// <summary>The disk is shared with the databases, which must never run out of space because of a copy of them.</summary>
    /// <exception cref="IOException">Not enough would stay free.</exception>
    public void EnsureSpace()
    {
        if (new DriveInfo(_folder).AvailableFreeSpace < settings.ExportKeepFreeBytes)
        {
            throw new IOException("The disk with Accounts:Exports:Folder has less free space than Accounts:Exports:KeepFreeBytes.");
        }
    }

    private void MakeFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_folder);
        }
        else
        {
            Directory.CreateDirectory(_folder, OwnerFile | UnixFileMode.UserExecute);
        }
    }

    private string PathOf(Guid exportId, string extension) => Path.Combine(_folder, exportId + extension);

    private static FileStream Open(string path, FileMode mode, FileOptions options)
    {
        var how = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None, Options = options };
        if (!OperatingSystem.IsWindows())
        {
            how.UnixCreateMode = OwnerFile;
        }

        return new FileStream(path, how);
    }
}
