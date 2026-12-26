using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

// The extract as the sort reads it: a failure here is named as one of the extract, and is not taken for
// one of the cache folder.
internal sealed class ExtractStream : Stream
{
    private readonly FileStream _file;
    private readonly string _sourceId;

    private ExtractStream(FileStream file, string sourceId)
    {
        _file = file;
        _sourceId = sourceId;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _file.Length;

    public override long Position
    {
        get => _file.Position;
        set => _file.Position = value;
    }

    public static ExtractStream Open(string path, string sourceId)
    {
        try
        {
            return new ExtractStream(File.OpenRead(path), sourceId);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Unreadable(sourceId, error);
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        try
        {
            return _file.Read(buffer, offset, count);
        }
        catch (IOException error)
        {
            throw Unreadable(_sourceId, error);
        }
    }

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return _file.Read(buffer);
        }
        catch (IOException error)
        {
            throw Unreadable(_sourceId, error);
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => _file.Seek(offset, origin);

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _file.Dispose();
        }

        base.Dispose(disposing);
    }

    private static DataUnavailableException Unreadable(string sourceId, Exception error) =>
        new(sourceId, $"the map extract could not be read. {error.Message}", true, error);
}
