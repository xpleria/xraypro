using System.Text;

namespace Xpleria.Xraypro.Geo.Map;

[Flags]
internal enum OsmKinds : byte
{
    None = 0,
    Nodes = 1,
    Ways = 2,
    Relations = 4,
}

/// <summary>One unpacked block of objects (PrimitiveBlock). Objects are made only as they are asked for.</summary>
internal sealed class PbfBlock
{
    private const long MaxLatitude = 90_000_000_000;
    private const long MaxLongitude = 180_000_000_000;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly byte[] _data;
    private readonly int _length;
    private readonly (int Start, int Length)[] _spans;
    private readonly string?[] _strings;
    private readonly long _granularity = 100;
    private readonly long _latitudeOffset;
    private readonly long _longitudeOffset;

    public PbfBlock(byte[] data, int length)
    {
        _data = data;
        _length = length;

        // The settings may stand behind the objects that need them, so they are read first.
        bool hasTable = false;
        int count = 0;
        var block = new ProtoReader(data, 0, length);
        while (block.Next(out ProtoField field))
        {
            switch (field.Number)
            {
                case 1:
                    hasTable = true;
                    ProtoReader table = field.Message(data);
                    while (table.Next(out ProtoField entry))
                    {
                        count += entry.Number == 1 ? 1 : 0;
                    }

                    break;
                case 2:
                    Kinds |= KindsOf(field.Message(data));
                    break;
                case 17:
                    _granularity = (int)field.Varint();
                    break;
                case 19:
                    _latitudeOffset = (long)field.Varint();
                    break;
                case 20:
                    _longitudeOffset = (long)field.Varint();
                    break;
            }
        }

        if (!hasTable)
        {
            throw PbfError.Damaged("a block has no string table");
        }

        if (_granularity <= 0)
        {
            throw PbfError.Damaged("the granularity of a block is not positive");
        }

        _spans = new (int, int)[count];
        _strings = new string?[count];
        ReadStringTable();
    }

    /// <summary>The kinds of objects in the block.</summary>
    public OsmKinds Kinds { get; }

    public IEnumerable<OsmObject> Read(OsmKinds wanted)
    {
        var block = new ProtoReader(_data, 0, _length);
        while (block.Next(out ProtoField blockField))
        {
            if (blockField.Number != 2)
            {
                continue;
            }

            ProtoReader group = blockField.Message(_data);
            bool denseRead = false;
            while (group.Next(out ProtoField field))
            {
                switch (field.Number)
                {
                    case 1 when (wanted & OsmKinds.Nodes) != 0:
                        yield return ReadNode(field.Message(_data));
                        break;
                    case 2 when (wanted & OsmKinds.Nodes) != 0 && !denseRead:
                        denseRead = true;
                        foreach (OsmNode node in ReadDense(blockField.Message(_data)))
                        {
                            yield return node;
                        }

                        break;
                    case 3 when (wanted & OsmKinds.Ways) != 0:
                        yield return ReadWay(field.Message(_data));
                        break;
                    case 4 when (wanted & OsmKinds.Relations) != 0:
                        yield return ReadRelation(field.Message(_data));
                        break;
                }
            }
        }
    }

    private static OsmKinds KindsOf(ProtoReader group)
    {
        OsmKinds kinds = OsmKinds.None;
        while (group.Next(out ProtoField field))
        {
            kinds |= field.Number switch
            {
                1 or 2 => OsmKinds.Nodes,
                3 => OsmKinds.Ways,
                4 => OsmKinds.Relations,
                _ => OsmKinds.None,
            };
        }

        return kinds;
    }

    private void ReadStringTable()
    {
        int index = 0;
        var block = new ProtoReader(_data, 0, _length);
        while (block.Next(out ProtoField field))
        {
            if (field.Number != 1)
            {
                continue;
            }

            ProtoReader table = field.Message(_data);
            while (table.Next(out ProtoField entry))
            {
                if (entry.Number == 1)
                {
                    _spans[index++] = entry.Wire == ProtoField.BytesWire
                        ? (entry.Start, entry.Length)
                        : throw entry.WrongWire();
                }
            }
        }
    }

    private string Text(ulong index)
    {
        if (index >= (ulong)_strings.Length)
        {
            throw PbfError.Damaged("a string index is out of range");
        }

        int at = (int)index;
        string? text = _strings[at];
        if (text is null)
        {
            try
            {
                text = Utf8.GetString(_data, _spans[at].Start, _spans[at].Length);
            }
            catch (DecoderFallbackException)
            {
                throw PbfError.Damaged("a string is not valid UTF-8");
            }

            _strings[at] = text;
        }

        return text;
    }

    private static double Degrees(long offset, long granularity, long value, long limit)
    {
        long nanodegrees;
        try
        {
            nanodegrees = checked(offset + (granularity * value));
        }
        catch (OverflowException)
        {
            throw PbfError.Damaged("a coordinate overflows");
        }

        if (nanodegrees < -limit || nanodegrees > limit)
        {
            throw PbfError.Damaged("a coordinate is out of range");
        }

        return 0.000000001 * nanodegrees;
    }

    private double Latitude(long value) => Degrees(_latitudeOffset, _granularity, value, MaxLatitude);

    private double Longitude(long value) => Degrees(_longitudeOffset, _granularity, value, MaxLongitude);

    private static long Add(long sum, long delta)
    {
        long result = sum + delta;
        return ((sum ^ result) & (delta ^ result)) < 0 ? throw PbfError.Damaged("a sum of differences overflows") : result;
    }

    private OsmTags ReadTags(ProtoReader message)
    {
        var keys = new RepeatedVarints(_data, message, 2);
        var values = new RepeatedVarints(_data, message, 3);
        int count = keys.Count();
        if (values.Count() != count)
        {
            throw PbfError.Damaged("an object has not as many tag keys as values");
        }

        if (count == 0)
        {
            return OsmTags.None;
        }

        var tags = new OsmTag[count];
        for (int i = 0; i < count; i++)
        {
            keys.TryNext(out ulong key);
            values.TryNext(out ulong value);
            tags[i] = new OsmTag(Text(key), Text(value));
        }

        return new OsmTags(tags);
    }

    private OsmNode ReadNode(ProtoReader message)
    {
        long? id = null;
        long? latitude = null;
        long? longitude = null;
        ProtoReader fields = message;
        while (fields.Next(out ProtoField field))
        {
            switch (field.Number)
            {
                case 1:
                    id = field.Signed();
                    break;
                case 8:
                    latitude = field.Signed();
                    break;
                case 9:
                    longitude = field.Signed();
                    break;
            }
        }

        if (id is null || latitude is null || longitude is null)
        {
            throw PbfError.Damaged("a node lacks its id or a coordinate");
        }

        return new OsmNode(id.Value, Latitude(latitude.Value), Longitude(longitude.Value), ReadTags(message));
    }

    private IEnumerable<OsmNode> ReadDense(ProtoReader group)
    {
        (byte[] data, ProtoReader dense) = DenseMessage(group);
        var ids = new RepeatedVarints(data, dense, 1);
        var latitudes = new RepeatedVarints(data, dense, 8);
        var longitudes = new RepeatedVarints(data, dense, 9);
        var keysAndValues = new RepeatedVarints(data, dense, 10);
        int count = ids.Count();
        if (latitudes.Count() != count || longitudes.Count() != count)
        {
            throw PbfError.Damaged("the ids and coordinates of dense nodes differ in number");
        }

        // An empty list means that no node has a tag.
        bool tagged = keysAndValues.Count() > 0;
        var tags = new List<OsmTag>();
        long id = 0;
        long latitude = 0;
        long longitude = 0;
        for (int i = 0; i < count; i++)
        {
            ids.TryNext(out ulong idDelta);
            latitudes.TryNext(out ulong latitudeDelta);
            longitudes.TryNext(out ulong longitudeDelta);
            id = Add(id, ProtoReader.ZigZag(idDelta));
            latitude = Add(latitude, ProtoReader.ZigZag(latitudeDelta));
            longitude = Add(longitude, ProtoReader.ZigZag(longitudeDelta));
            yield return new OsmNode(
                id, Latitude(latitude), Longitude(longitude), tagged ? ReadDenseTags(ref keysAndValues, tags) : OsmTags.None);
        }

        if (keysAndValues.TryNext(out _))
        {
            throw PbfError.Damaged("there are more tag lists than dense nodes");
        }
    }

    // A group should hold its dense nodes in one field. Several are merged, which for protobuf is joining their bytes.
    private (byte[] Data, ProtoReader Dense) DenseMessage(ProtoReader group)
    {
        ProtoField first = default;
        int pieces = 0;
        int size = 0;
        ProtoReader fields = group;
        while (fields.Next(out ProtoField field))
        {
            if (field.Number == 2)
            {
                size += field.Bytes(_data).Length;
                if (pieces++ == 0)
                {
                    first = field;
                }
            }
        }

        if (pieces == 1)
        {
            return (_data, first.Message(_data));
        }

        var joined = new byte[size];
        int at = 0;
        while (group.Next(out ProtoField field))
        {
            if (field.Number == 2)
            {
                // Each piece must be a whole message: joined, a number cut off at its end would run on into the next.
                ProtoReader piece = field.Message(_data);
                while (piece.Next(out _))
                {
                }

                field.Bytes(_data).CopyTo(joined.AsSpan(at));
                at += field.Length;
            }
        }

        return (joined, new ProtoReader(joined, 0, size));
    }

    // Key and value indexes in turn; a 0 ends the list of one node.
    private OsmTags ReadDenseTags(ref RepeatedVarints keysAndValues, List<OsmTag> tags)
    {
        tags.Clear();
        while (true)
        {
            if (!keysAndValues.TryNext(out ulong key))
            {
                throw PbfError.Damaged("the tag list of the dense nodes ends too early");
            }

            if (key == 0)
            {
                return tags.Count == 0 ? OsmTags.None : new OsmTags([.. tags]);
            }

            if (!keysAndValues.TryNext(out ulong value) || value == 0)
            {
                throw PbfError.Damaged("a tag key of a dense node has no value");
            }

            tags.Add(new OsmTag(Text(key), Text(value)));
        }
    }

    private OsmWay ReadWay(ProtoReader message)
    {
        long? id = null;
        ProtoReader fields = message;
        while (fields.Next(out ProtoField field))
        {
            if (field.Number == 1)
            {
                id = (long)field.Varint();
            }
            else if (field.Number is 9 or 10 && !(field.Wire == ProtoField.BytesWire && field.Length == 0))
            {
                // A group holds no coordinates; it is simply the wrong wire type.
                if (field.Wire == 3)
                {
                    throw field.WrongWire();
                }

                throw new NotSupportedException(PbfReader.LocationsOnWaysMessage);
            }
        }

        if (id is null)
        {
            throw PbfError.Damaged("a way has no id");
        }

        var refs = new RepeatedVarints(_data, message, 8);
        var nodes = new long[refs.Count()];
        long node = 0;
        for (int i = 0; i < nodes.Length; i++)
        {
            refs.TryNext(out ulong delta);
            node = Add(node, ProtoReader.ZigZag(delta));
            nodes[i] = node;
        }

        return new OsmWay(id.Value, nodes, ReadTags(message));
    }

    private OsmRelation ReadRelation(ProtoReader message)
    {
        long? id = null;
        ProtoReader fields = message;
        while (fields.Next(out ProtoField field))
        {
            if (field.Number == 1)
            {
                id = (long)field.Varint();
            }
        }

        if (id is null)
        {
            throw PbfError.Damaged("a relation has no id");
        }

        var roles = new RepeatedVarints(_data, message, 8);
        var ids = new RepeatedVarints(_data, message, 9);
        var types = new RepeatedVarints(_data, message, 10);
        int count = ids.Count();
        if (roles.Count() != count || types.Count() != count)
        {
            throw PbfError.Damaged("the member lists of a relation differ in length");
        }

        var members = new OsmMember[count];
        long member = 0;
        for (int i = 0; i < count; i++)
        {
            roles.TryNext(out ulong role);
            ids.TryNext(out ulong delta);
            types.TryNext(out ulong type);
            if (type > (ulong)OsmKind.Relation)
            {
                throw PbfError.Damaged("a relation has a member of an unknown type");
            }

            member = Add(member, ProtoReader.ZigZag(delta));
            members[i] = new OsmMember((OsmKind)type, member, Text(role));
        }

        return new OsmRelation(id.Value, members, ReadTags(message));
    }
}
