using OsmSharp;
using OsmSharp.Streams;

namespace Xpleria.Xraypro.Geo.Map;

// Reads one stored tile after the other with the same OsmSharp source. A new source prepares its protobuf types
// anew, which takes about 25 ms of processor time, far more than reading a usual tile. For one thread at a time,
// and not to be used again after a tile that could not be read.
internal sealed class PbfTileReader : IDisposable
{
    private readonly TileStream _stream = new();
    private readonly PBFOsmStreamSource _source;

    public PbfTileReader() => _source = new PBFOsmStreamSource(_stream);

    public List<OsmGeo> Read(byte[] tile)
    {
        _stream.Tile = new MemoryStream(tile, writable: false);
        var objects = new List<OsmGeo>();
        while (_source.MoveNext())
        {
            objects.Add(_source.Current());
        }

        _stream.Tile = Stream.Null;
        return objects;
    }

    public void Dispose()
    {
        _source.Dispose();
        _stream.Dispose();
    }

    // Ends after each tile and goes on with the next. It cannot seek, so that the source keeps no places in it.
    private sealed class TileStream : Stream
    {
        public Stream Tile { get; set; } = Null;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Tile.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => Tile.Read(buffer);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
