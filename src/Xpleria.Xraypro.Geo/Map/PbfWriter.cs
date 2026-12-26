using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

/// <summary>Writes PBF files with dense nodes and zlib blocks, in the standard grid of 100 nanodegrees.</summary>
internal static class PbfWriter
{
    private const int MaxObjectsPerBlock = 8000;

    // The size the description recommends to stay under. Only an object that is larger by itself goes beyond it.
    private const int TargetBlockSize = 16 * 1024 * 1024;

    public static byte[] Write(IEnumerable<OsmObject> objects)
    {
        using var stream = new MemoryStream();
        Write(stream, objects);
        return stream.ToArray();
    }

    public static void Write(Stream stream, IEnumerable<OsmObject> objects, GeoBounds? bounds = null)
    {
        WriteBlock(stream, "OSMHeader"u8, Header(bounds), false);

        var block = new Block();
        foreach (OsmObject item in objects)
        {
            if (item is null)
            {
                throw new InvalidDataException("An object to write is null.");
            }

            long bound = SizeBound(item);
            if (bound >= 16L * PbfReader.MaxBlockSize)
            {
                // Far too large, so it is not even encoded.
                throw TooLarge(item);
            }

            if (block.Count == MaxObjectsPerBlock || (block.Count > 0 && block.Size + bound > TargetBlockSize))
            {
                WriteBlock(stream, "OSMData"u8, block.Finish(), true);
                block = new Block();
            }

            block.Add(item);
            if (block.Count == 1 && bound > TargetBlockSize)
            {
                ProtoWriter alone = block.Finish();
                if (alone.Length >= PbfReader.MaxBlockSize)
                {
                    throw TooLarge(item);
                }

                WriteBlock(stream, "OSMData"u8, alone, true);
                block = new Block();
            }
        }

        if (block.Count > 0)
        {
            WriteBlock(stream, "OSMData"u8, block.Finish(), true);
        }
    }

    private static InvalidDataException TooLarge(OsmObject item) =>
        new($"The {item.Kind} {item.Id} does not fit into a block of 32 MiB.");

    // No less than what the object adds to a block, counted without encoding it.
    private static long SizeBound(OsmObject item)
    {
        long size = 64;
        for (int i = 0; i < item.Tags.Count; i++)
        {
            OsmTag tag = item.Tags[i];
            size += 16 + StringBound(tag.Key) + StringBound(tag.Value);
        }

        switch (item)
        {
            case OsmWay way:
                size += 10L * way.Nodes.Length;
                break;
            case OsmRelation relation:
                foreach (OsmMember member in relation.Members)
                {
                    size += 20 + StringBound(member.Role);
                }

                break;
        }

        return size;
    }

    private static long StringBound(string? text) => 8 + (3L * (text?.Length ?? 0));

    private static ProtoWriter Header(GeoBounds? bounds)
    {
        var header = new ProtoWriter();
        if (bounds is { } box)
        {
            var corners = new ProtoWriter();
            corners.SignedNumber(1, Nanodegrees(box.WestDegrees, 180));
            corners.SignedNumber(2, Nanodegrees(box.EastDegrees, 180));
            corners.SignedNumber(3, Nanodegrees(box.NorthDegrees, 90));
            corners.SignedNumber(4, Nanodegrees(box.SouthDegrees, 90));
            header.Nested(1, corners);
        }

        header.Bytes(4, "OsmSchema-V0.6"u8);
        header.Bytes(4, "DenseNodes"u8);
        return header;
    }

    private static long Nanodegrees(double degrees, double limit) =>
        (long)Math.Round(Checked(degrees, limit) * 1e9);

    // The comparison is false for NaN as well.
    private static double Checked(double degrees, double limit) =>
        Math.Abs(degrees) <= limit ? degrees : throw new InvalidDataException("A coordinate to write is out of range.");

    private static void WriteBlock(Stream stream, ReadOnlySpan<byte> type, ProtoWriter content, bool compress)
    {
        var blob = new ProtoWriter();
        if (compress)
        {
            using var packed = new MemoryStream();
            using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, true))
            {
                zlib.Write(content.Written);
            }

            blob.Number(2, (ulong)content.Length);
            blob.Bytes(3, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        }
        else
        {
            blob.Bytes(1, content.Written);
        }

        var header = new ProtoWriter();
        header.Bytes(1, type);
        header.Number(3, (ulong)blob.Length);

        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, header.Length);
        stream.Write(length);
        stream.Write(header.Written);
        stream.Write(blob.Written);
    }

    // One PrimitiveBlock. Objects of one kind that follow each other form a group.
    private sealed class Block
    {
        private static readonly UTF8Encoding Utf8 = new(false, true);

        private readonly Dictionary<string, int> _indexes = [];
        private readonly ProtoWriter _strings = new();
        private readonly ProtoWriter _groups = new();

        // The group in the making: ways or relations, or else the columns of dense nodes.
        private readonly ProtoWriter _group = new();
        private readonly ProtoWriter _ids = new();
        private readonly ProtoWriter _latitudes = new();
        private readonly ProtoWriter _longitudes = new();
        private readonly ProtoWriter _keysAndValues = new();
        private bool _tagged;
        private long _id;
        private long _latitude;
        private long _longitude;
        private OsmKind _kind;

        // For one way or relation at a time.
        private readonly ProtoWriter _object = new();
        private readonly ProtoWriter _first = new();
        private readonly ProtoWriter _second = new();
        private readonly ProtoWriter _third = new();

        public Block() => _strings.Bytes(1, []);

        public int Count { get; private set; }

        public long Size => (long)_strings.Length + _groups.Length + _group.Length
            + _ids.Length + _latitudes.Length + _longitudes.Length + _keysAndValues.Length;

        public void Add(OsmObject item)
        {
            if (Count > 0 && item.Kind != _kind)
            {
                CloseGroup();
            }

            _kind = item.Kind;
            switch (item)
            {
                case OsmNode node:
                    AddNode(node);
                    break;
                case OsmWay way:
                    AddWay(way);
                    break;
                case OsmRelation relation:
                    AddRelation(relation);
                    break;
                default:
                    throw new InvalidDataException("An object to write is of an unknown kind.");
            }

            Count++;
        }

        public ProtoWriter Finish()
        {
            CloseGroup();
            var block = new ProtoWriter();
            block.Bytes(1, _strings.Written);
            // The groups already carry their field number. Field 17 and the offsets keep their defaults.
            block.Append(_groups);
            return block;
        }

        private void CloseGroup()
        {
            if (_ids.Length > 0)
            {
                var dense = new ProtoWriter();
                dense.Nested(1, _ids);
                dense.Nested(8, _latitudes);
                dense.Nested(9, _longitudes);
                if (_tagged)
                {
                    dense.Nested(10, _keysAndValues);
                }

                _group.Nested(2, dense);
                _ids.Clear();
                _latitudes.Clear();
                _longitudes.Clear();
                _keysAndValues.Clear();
                _tagged = false;
                _id = _latitude = _longitude = 0;
            }

            _groups.Nested(2, _group);
            _group.Clear();
        }

        private void AddNode(OsmNode node)
        {
            long latitude = (long)Math.Round(Checked(node.Latitude, 90) * 1e7);
            long longitude = (long)Math.Round(Checked(node.Longitude, 180) * 1e7);

            // Ids too far apart for a difference start a new group, which counts from 0 again.
            if (((node.Id ^ _id) & (node.Id ^ (node.Id - _id))) < 0)
            {
                CloseGroup();
            }

            _ids.Signed(node.Id - _id);
            _latitudes.Signed(latitude - _latitude);
            _longitudes.Signed(longitude - _longitude);
            _id = node.Id;
            _latitude = latitude;
            _longitude = longitude;

            for (int i = 0; i < node.Tags.Count; i++)
            {
                OsmTag tag = node.Tags[i];
                _keysAndValues.Varint(Index(tag.Key));
                _keysAndValues.Varint(Index(tag.Value));
                _tagged = true;
            }

            _keysAndValues.Varint(0);
        }

        private void AddWay(OsmWay way)
        {
            _object.Clear();
            _object.Number(1, (ulong)way.Id);
            AddTags(way.Tags);

            _first.Clear();
            long previous = 0;
            foreach (long node in way.Nodes)
            {
                _first.Signed(Difference(node, previous));
                previous = node;
            }

            _object.Nested(8, _first);
            _group.Bytes(3, _object.Written);
        }

        private void AddRelation(OsmRelation relation)
        {
            _object.Clear();
            _object.Number(1, (ulong)relation.Id);
            AddTags(relation.Tags);

            _first.Clear();
            _second.Clear();
            _third.Clear();
            long previous = 0;
            foreach (OsmMember member in relation.Members)
            {
                if (member.Kind > OsmKind.Relation)
                {
                    throw new InvalidDataException("A member to write is of an unknown kind.");
                }

                _first.Varint(Index(member.Role ?? ""));
                _second.Signed(Difference(member.Id, previous));
                _third.Varint((ulong)member.Kind);
                previous = member.Id;
            }

            _object.Nested(8, _first);
            _object.Nested(9, _second);
            _object.Nested(10, _third);
            _group.Bytes(4, _object.Written);
        }

        private void AddTags(OsmTags tags)
        {
            _first.Clear();
            _second.Clear();
            for (int i = 0; i < tags.Count; i++)
            {
                OsmTag tag = tags[i];
                _first.Varint(Index(tag.Key));
                _second.Varint(Index(tag.Value));
            }

            _object.Nested(2, _first);
            _object.Nested(3, _second);
        }

        private static long Difference(long value, long previous)
        {
            long difference = value - previous;
            return ((value ^ previous) & (value ^ difference)) < 0
                ? throw new InvalidDataException("Two ids in one object are too far apart to be written.")
                : difference;
        }

        // Index 0 is the blank entry that ends the tags of a dense node, so even an empty string gets another one.
        private ulong Index(string? text)
        {
            if (text is null)
            {
                throw new InvalidDataException("A tag to write has no key or no value.");
            }

            if (!_indexes.TryGetValue(text, out int index))
            {
                index = _indexes.Count + 1;
                _indexes.Add(text, index);
                try
                {
                    _strings.Bytes(1, Utf8.GetBytes(text));
                }
                catch (EncoderFallbackException)
                {
                    throw new InvalidDataException("A string to write is not valid UTF-16.");
                }
            }

            return (ulong)index;
        }
    }
}
