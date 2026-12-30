namespace Checkme.Gateway.Accounts.Exports;

/// <summary>Takes a ZIP file and keeps only its size, to say how large an export gets before it is made.</summary>
internal sealed class ExportMeasure : Stream
{
    /// <summary>What a ZIP file has around an entry, twice its name included.</summary>
    private const int AroundEntry = 250;

    /// <summary>Pictures whose size is asked for; the others are taken to be as large as these on average.</summary>
    private const int PicturesAsked = 20;

    private double _bytes;
    private double _pictures;
    private long _askedBytes;
    private int _asked;

    public long Bytes => (long)Math.Round(_bytes);

    public int Pictures => (int)Math.Round(_pictures);

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>A picture that is not written.</summary>
    /// <param name="ask">Its size; null when it is gone.</param>
    public async Task AddPictureAsync(Func<Task<long?>> ask)
    {
        if (_asked < PicturesAsked)
        {
            if (await ask() is not { } size)
            {
                return;
            }

            _asked++;
            _askedBytes += size;
            _bytes += size;
        }
        else
        {
            _bytes += (double)_askedBytes / _asked;
        }

        _pictures++;
        _bytes += AroundEntry;
    }

    /// <summary>
    /// Runs <paramref name="write"/>, which writes <paramref name="taken"/> things of <paramref name="all"/>, and counts as if it had
    /// written all of them.
    /// </summary>
    public async Task ExtrapolateAsync(int taken, int all, Func<Task> write)
    {
        var (bytes, pictures) = (_bytes, _pictures);
        await write();
        var rest = (double)(all - taken) / taken;
        _bytes += (_bytes - bytes) * rest;
        _pictures += (_pictures - pictures) * rest;
    }

    public override void Write(byte[] buffer, int offset, int count) => _bytes += count;

    public override void Write(ReadOnlySpan<byte> buffer) => _bytes += buffer.Length;

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        _bytes += count;
        return Task.CompletedTask;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _bytes += buffer.Length;
        return ValueTask.CompletedTask;
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
