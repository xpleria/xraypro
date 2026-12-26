using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Unicode;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

// Reads the OpenStreetMap PBF format: https://wiki.openstreetmap.org/wiki/PBF_Format
// A file is a row of blocks, each a 4-byte length, a BlobHeader and a Blob. Nothing states how many blocks there
// are, so a file that is cut exactly between two blocks cannot be told from a complete one.
internal sealed class PbfReader
{
    // Both limits are exclusive.
    internal const int MaxHeaderSize = 64 * 1024;
    internal const int MaxBlockSize = 32 * 1024 * 1024;

    internal const string LocationsOnWaysMessage =
        "LocationsOnWays is not supported: use an extract with its nodes, without locations on ways.";

    // A packed block is at most a little larger than the block itself.
    private const int MaxBlobSize = MaxBlockSize + MaxHeaderSize;

    // Deflate cannot unpack to more than 1032 times its size.
    private const int MaxExpansion = 1032;

    private readonly Stream _stream;
    private readonly long _firstAfterHeader;

    // What each block of objects holds, as far as it has been seen, so that a later pass need not unpack it.
    private readonly List<OsmKinds> _blockKinds = [];

    public PbfReader(Stream stream)
    {
        _stream = stream;
        var buffers = new Buffers();
        long position = 0;
        while (true)
        {
            if (!TryReadBlockHeader(ref position, buffers, out BlockType type, out int size))
            {
                throw PbfError.Damaged("it has no header block");
            }

            if (type == BlockType.Data)
            {
                throw PbfError.Damaged("a block of objects comes before the header block");
            }

            if (type == BlockType.Header)
            {
                (byte[] data, int length) = ReadBlock(position, size, buffers);
                Bounds = CheckHeader(data, length);
                _firstAfterHeader = position + size;
                return;
            }

            position += size;
        }
    }

    private enum BlockType
    {
        Unknown,
        Header,
        Data,
    }

    public GeoBounds? Bounds { get; }

    public IEnumerable<OsmObject> Read(bool nodes, bool ways, bool relations)
    {
        OsmKinds wanted = (nodes ? OsmKinds.Nodes : 0) | (ways ? OsmKinds.Ways : 0) | (relations ? OsmKinds.Relations : 0);
        var buffers = new Buffers();
        long position = _firstAfterHeader;
        int index = 0;
        while (TryReadBlockHeader(ref position, buffers, out BlockType type, out int size))
        {
            long blob = position;
            position += size;
            if (type == BlockType.Header)
            {
                // Files that were joined have more headers; their features count as well.
                (byte[] header, int headerLength) = ReadBlock(blob, size, buffers);
                CheckHeader(header, headerLength);
            }
            else if (type == BlockType.Data)
            {
                int at = index++;
                if (at < _blockKinds.Count && (_blockKinds[at] & wanted) == 0)
                {
                    continue;
                }

                (byte[] data, int length) = ReadBlock(blob, size, buffers);
                var block = new PbfBlock(data, length);
                if (at == _blockKinds.Count)
                {
                    _blockKinds.Add(block.Kinds);
                }

                if ((block.Kinds & wanted) != 0)
                {
                    foreach (OsmObject item in block.Read(wanted))
                    {
                        yield return item;
                    }
                }
            }
        }
    }

    public static OsmObject[] ReadAll(byte[] file)
    {
        using var stream = new MemoryStream(file, false);
        return [.. new PbfReader(stream).Read(true, true, true)];
    }

    private void ReadAt(long position, Span<byte> into)
    {
        _stream.Position = position;
        if (_stream.ReadAtLeast(into, into.Length, false) < into.Length)
        {
            throw PbfError.Damaged("the file ends too early");
        }
    }

    // False at the end of the file. Otherwise the position moves on to the Blob, whose size is known to be there.
    private bool TryReadBlockHeader(ref long position, Buffers buffers, out BlockType type, out int size)
    {
        type = BlockType.Unknown;
        size = 0;
        long fileLength = _stream.Length;
        if (position == fileLength)
        {
            return false;
        }

        Span<byte> prefix = stackalloc byte[4];
        ReadAt(position, prefix);
        uint headerSize = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (headerSize >= MaxHeaderSize)
        {
            throw PbfError.Damaged("a block header is larger than 64 KiB");
        }

        byte[] header = Buffers.Reserve(ref buffers.Header, (int)headerSize);
        ReadAt(position + 4, header.AsSpan(0, (int)headerSize));
        position += 4 + headerSize;

        bool hasType = false;
        ulong? dataSize = null;
        var fields = new ProtoReader(header, 0, (int)headerSize);
        while (fields.Next(out ProtoField field))
        {
            if (field.Number == 1)
            {
                ReadOnlySpan<byte> name = field.Bytes(header);
                type = name.SequenceEqual("OSMData"u8) ? BlockType.Data
                    : name.SequenceEqual("OSMHeader"u8) ? BlockType.Header
                    : BlockType.Unknown;
                // The type is a string: a damaged one must not pass for an unknown type, whose block is skipped.
                if (type == BlockType.Unknown && !Utf8.IsValid(name))
                {
                    throw PbfError.Damaged("the type of a block is not valid UTF-8");
                }

                hasType = true;
            }
            else if (field.Number == 3)
            {
                dataSize = field.Varint();
            }
        }

        if (!hasType || dataSize is null)
        {
            throw PbfError.Damaged("a block header lacks the type or the size of its block");
        }

        // A block of an unknown type is only passed over, so it needs no limit but the end of the file.
        ulong limit = type == BlockType.Unknown ? (ulong)int.MaxValue : MaxBlobSize;
        if (dataSize > limit || (long)dataSize > fileLength - position)
        {
            throw PbfError.Damaged("a block is larger than the format allows or than what is left of the file");
        }

        size = (int)dataSize;
        return true;
    }

    // Reads a Blob and unpacks it.
    private (byte[] Data, int Length) ReadBlock(long position, int size, Buffers buffers)
    {
        byte[] blob = Buffers.Reserve(ref buffers.Blob, size);
        ReadAt(position, blob.AsSpan(0, size));

        ulong? rawSize = null;
        ProtoField content = default;
        var fields = new ProtoReader(blob, 0, size);
        while (fields.Next(out ProtoField field))
        {
            if (field.Number == 2)
            {
                rawSize = field.Varint();
            }
            else if (field.Number is 1 or >= 3 and <= 7)
            {
                content = field.Wire == ProtoField.BytesWire ? field : throw field.WrongWire();
            }
        }

        if (rawSize >= MaxBlockSize || (content.Number == 1 && content.Length >= MaxBlockSize))
        {
            throw PbfError.Damaged("a block is larger than 32 MiB");
        }

        switch (content.Number)
        {
            case 1:
                if (rawSize is not null && rawSize != (ulong)content.Length)
                {
                    throw PbfError.Damaged("a block has not the size that it states");
                }

                byte[] raw = Buffers.Reserve(ref buffers.Data, content.Length);
                content.Bytes(blob).CopyTo(raw);
                return (raw, content.Length);
            case 3:
                if (rawSize is null)
                {
                    throw PbfError.Damaged("a compressed block does not state its size");
                }

                if (rawSize > (ulong)content.Length * MaxExpansion)
                {
                    throw PbfError.Damaged("a block states a size that its compressed data cannot hold");
                }

                byte[] data = Buffers.Reserve(ref buffers.Data, (int)rawSize);
                Inflate(blob, content, data.AsSpan(0, (int)rawSize));
                return (data, (int)rawSize);
            case 4:
                throw Unsupported("lzma");
            case 5:
                throw Unsupported("bzip2");
            case 6:
                throw Unsupported("lz4");
            case 7:
                throw Unsupported("zstd");
            default:
                throw PbfError.Damaged("a block has no data");
        }
    }

    private static NotSupportedException Unsupported(string compression) =>
        new($"Blocks compressed with {compression} are not supported, only raw and zlib.");

    private static void Inflate(byte[] blob, ProtoField packed, Span<byte> into)
    {
        try
        {
            using var zlib = new ZLibStream(
                new MemoryStream(blob, packed.Start, packed.Length, false), CompressionMode.Decompress);
            // The extra read finds data beyond the stated size and lets zlib see its checksum.
            if (zlib.ReadAtLeast(into, into.Length, false) < into.Length || zlib.ReadByte() >= 0)
            {
                throw PbfError.Damaged("a compressed block does not unpack to its stated size");
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            // The source is memory, so every failure here comes from the compressed data.
            throw PbfError.Damaged("a compressed block cannot be unpacked to its stated size");
        }

        // The runtime may take a stream whose end is missing for a whole one, so the checksum that closes it
        // (RFC 1950) is compared here as well.
        if (packed.Length < 4 || BinaryPrimitives.ReadUInt32BigEndian(packed.Bytes(blob)[^4..]) != Adler32.Of(into))
        {
            throw PbfError.Damaged("a compressed block does not end with the checksum of its content");
        }
    }

    // Refuses what is not supported and gives the box.
    private static GeoBounds? CheckHeader(byte[] data, int length)
    {
        Span<long> box = stackalloc long[4];
        int sides = 0;
        bool hasBox = false;
        string? unsupported = null;
        var fields = new ProtoReader(data, 0, length);
        while (fields.Next(out ProtoField field))
        {
            if (field.Number == 1)
            {
                hasBox = true;
                ProtoReader corners = field.Message(data);
                while (corners.Next(out ProtoField side))
                {
                    if (side.Number is >= 1 and <= 4)
                    {
                        box[side.Number - 1] = side.Signed();
                        sides |= 1 << (side.Number - 1);
                    }
                }
            }
            else if (field.Number is 4 or 5)
            {
                string feature = Encoding.UTF8.GetString(field.Bytes(data));
                if (feature == "LocationsOnWays")
                {
                    throw new NotSupportedException(LocationsOnWaysMessage);
                }

                if (field.Number == 4 && feature is not ("OsmSchema-V0.6" or "DenseNodes"))
                {
                    unsupported ??= feature;
                }
            }
        }

        if (unsupported is not null)
        {
            throw new NotSupportedException($"The PBF file requires the feature '{unsupported}', which is not supported.");
        }

        if (!hasBox)
        {
            return null;
        }

        if (sides != 0b1111)
        {
            throw PbfError.Damaged("the box of the header lacks a side");
        }

        // In the order of the message: left, right, top, bottom.
        return new GeoBounds(
            Degrees(box[3], 90), Degrees(box[0], 180), Degrees(box[2], 90), Degrees(box[1], 180));
    }

    private static double Degrees(long nanodegrees, long limit) =>
        nanodegrees >= -limit * 1_000_000_000 && nanodegrees <= limit * 1_000_000_000
            ? 0.000000001 * nanodegrees
            : throw PbfError.Damaged("the box of the header is out of range");

    // The buffers of one pass, used again from block to block.
    private sealed class Buffers
    {
        public byte[] Header = [];
        public byte[] Blob = [];
        public byte[] Data = [];

        public static byte[] Reserve(ref byte[] buffer, int size)
        {
            if (buffer.Length < size)
            {
                buffer = new byte[size];
            }

            return buffer;
        }
    }
}
