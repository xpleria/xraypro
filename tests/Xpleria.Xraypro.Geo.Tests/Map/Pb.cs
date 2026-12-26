using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

// Builds PBF bytes for the tests from the public description. It shares no code with the reader or the writer.
internal static class Pb
{
    public static byte[] Cat(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    public static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            byte next = (byte)(value % 128);
            value /= 128;
            bytes.Add((byte)(value > 0 ? next + 128 : next));
        }
        while (value > 0);
        return [.. bytes];
    }

    public static ulong Zig(long value) => value >= 0 ? (ulong)value * 2 : ((ulong)(-(value + 1)) * 2) + 1;

    public static byte[] Key(int field, int wire) => Varint((ulong)((field * 8) + wire));

    // A plain number (wire type 0).
    public static byte[] V(int field, ulong value) => Cat(Key(field, 0), Varint(value));

    // A signed number of type sint.
    public static byte[] S(int field, long value) => V(field, Zig(value));

    // A length-delimited field (wire type 2).
    public static byte[] L(int field, params byte[][] parts)
    {
        byte[] content = Cat(parts);
        return Cat(Key(field, 2), Varint((ulong)content.Length), content);
    }

    public static byte[] Str(int field, string text) => L(field, Encoding.UTF8.GetBytes(text));

    public static byte[] Packed(int field, params ulong[] values) => L(field, [.. values.Select(Varint)]);

    public static byte[] Signed(int field, params long[] values) => Packed(field, [.. values.Select(Zig)]);

    // Fields that no reader knows, one of every wire type.
    public static byte[] Unknown() => Cat(
        V(100, 300),
        Key(101, 1), new byte[8],
        L(102, [1, 2, 3]),
        Key(103, 3), V(1, 5), Key(104, 3), L(2, [9]), Key(104, 4), Key(103, 4),
        Key(105, 5), new byte[4]);

    public static byte[] Zlib(byte[] data)
    {
        // The runtime writes nothing at all for no bytes; this is the whole stream of RFC 1950 for them.
        if (data.Length == 0)
        {
            return [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01];
        }

        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, true))
        {
            zlib.Write(data);
        }

        return packed.ToArray();
    }

    public static byte[] RawBlob(byte[] data) => L(1, data);

    public static byte[] ZlibBlob(byte[] data) => Cat(V(2, (ulong)data.Length), L(3, Zlib(data)));

    // Length in network byte order, BlobHeader, Blob.
    public static byte[] Frame(byte[] blobHeader, byte[] blob)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, blobHeader.Length);
        return Cat(length, blobHeader, blob);
    }

    public static byte[] FileBlock(string type, byte[] blob) => Frame(Cat(Str(1, type), V(3, (ulong)blob.Length)), blob);

    public static byte[] Header(params byte[][] fields) => FileBlock("OSMHeader", RawBlob(Cat(fields)));

    public static byte[] PlainHeader() => Header(Str(4, "OsmSchema-V0.6"), Str(4, "DenseNodes"));

    public static byte[] Data(params byte[][] fields) => FileBlock("OSMData", RawBlob(Cat(fields)));

    public static byte[] Table(params string[] strings) => L(1, [.. strings.Select(text => Str(1, text))]);

    public static byte[] Group(params byte[][] objects) => L(2, objects);

    // A header and one block with the strings "", "k", "v", "r" and one group.
    public static byte[] One(params byte[][] objects) => Cat(PlainHeader(), Data(Table("", "k", "v", "r"), Group(objects)));
}

internal static class Show
{
    public static string[] All(IEnumerable<OsmObject> objects) => [.. objects.Select(One)];

    public static string[] Read(byte[] file) => All(PbfReader.ReadAll(file));

    // Coordinates are shown in whole nanodegrees.
    public static string One(OsmObject item)
    {
        string body = item switch
        {
            OsmNode node => $"{Nano(node.Latitude)},{Nano(node.Longitude)}",
            OsmWay way => string.Join(',', way.Nodes),
            OsmRelation relation => string.Join(',', relation.Members.Select(m => $"{m.Kind.ToString()[0]}{m.Id}:{m.Role}")),
            _ => "?",
        };
        return $"{item.Kind.ToString()[0]}{item.Id}({body}){{{string.Join(',', item.Tags.Select(t => $"{t.Key}={t.Value}"))}}}";
    }

    private static string Nano(double degrees) => Math.Round(degrees * 1e9).ToString(CultureInfo.InvariantCulture);
}
