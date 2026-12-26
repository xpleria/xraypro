using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class PbfWriterTests
{
    // A small decoder of its own, from the description, to look at the writer's bytes.
    private sealed record Field(int Number, int Wire, ulong Value, byte[] Bytes);

    private static ulong Varint(byte[] data, ref int at)
    {
        ulong value = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte next = data[at++];
            value |= (ulong)(next & 127) << shift;
            if (next < 128)
            {
                return value;
            }
        }
    }

    private static List<Field> Fields(byte[] message)
    {
        var fields = new List<Field>();
        for (int at = 0; at < message.Length;)
        {
            ulong key = Varint(message, ref at);
            int wire = (int)(key & 7);
            Assert.True(wire is 0 or 2);
            ulong value = Varint(message, ref at);
            byte[] bytes = [];
            if (wire == 2)
            {
                bytes = message[at..(at + (int)value)];
                at += (int)value;
            }

            fields.Add(new Field((int)(key >> 3), wire, value, bytes));
        }

        return fields;
    }

    private static byte[][] All(byte[] message, int number) =>
        [.. Fields(message).Where(f => f.Number == number).Select(f => f.Bytes)];

    private static ulong[] Numbers(byte[] message, int number)
    {
        var numbers = new List<ulong>();
        foreach (byte[] packed in All(message, number))
        {
            for (int at = 0; at < packed.Length;)
            {
                numbers.Add(Varint(packed, ref at));
            }
        }

        return [.. numbers];
    }

    private static long Signed(ulong value) => (value & 1) == 0 ? (long)(value >> 1) : -(long)(value >> 1) - 1;

    private static long[] Deltas(byte[] message, int number)
    {
        long sum = 0;
        return [.. Numbers(message, number).Select(v => sum += Signed(v))];
    }

    private static List<(string Type, byte[] Content, bool Compressed)> Blocks(byte[] file)
    {
        var blocks = new List<(string, byte[], bool)>();
        for (int at = 0; at < file.Length;)
        {
            int headerLength = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            Assert.InRange(headerLength, 1, (64 * 1024) - 1);
            List<Field> header = Fields(file[(at + 4)..(at + 4 + headerLength)]);
            string type = Encoding.UTF8.GetString(header.Single(f => f.Number == 1).Bytes);
            int size = (int)header.Single(f => f.Number == 3).Value;
            at += 4 + headerLength;
            List<Field> blob = Fields(file[at..(at + size)]);
            at += size;
            Field? raw = blob.SingleOrDefault(f => f.Number == 1);
            byte[] content;
            if (raw is not null)
            {
                content = raw.Bytes;
            }
            else
            {
                using var zlib = new ZLibStream(
                    new MemoryStream(blob.Single(f => f.Number == 3).Bytes), CompressionMode.Decompress);
                using var plain = new MemoryStream();
                zlib.CopyTo(plain);
                content = plain.ToArray();
                Assert.Equal((ulong)content.Length, blob.Single(f => f.Number == 2).Value);
            }

            Assert.InRange(content.Length, 0, (32 * 1024 * 1024) - 1);
            blocks.Add((type, content, raw is null));
        }

        return blocks;
    }

    private static OsmTags Tags(params (string Key, string Value)[] tags) =>
        new([.. tags.Select(t => new OsmTag(t.Key, t.Value))]);

    [Fact]
    public void WritesTheBytesThatTheDescriptionAsksFor()
    {
        OsmObject[] objects =
        [
            new OsmNode(5, 1.5, -2.25, Tags(("a", "b"), ("", ""))),
            new OsmNode(3, -90, 180, OsmTags.None),
            new OsmWay(-7, [5, 3, 5], Tags(("a", "b"))),
            new OsmRelation(long.MaxValue, [new(OsmKind.Way, -7, "outer"), new(OsmKind.Node, 5, ""),
                new(OsmKind.Relation, 6, "outer")], OsmTags.None),
        ];
        using var stream = new MemoryStream();
        PbfWriter.Write(stream, objects, new GeoBounds(-1.000000001, -2, 3, 4));

        var blocks = Blocks(stream.ToArray());

        Assert.Equal(["OSMHeader", "OSMData"], blocks.Select(b => b.Type));
        byte[] header = blocks[0].Content;
        Assert.Equal(["OsmSchema-V0.6", "DenseNodes"], All(header, 4).Select(Encoding.UTF8.GetString));
        List<Field> box = Fields(All(header, 1).Single());
        Assert.Equal([1, 2, 3, 4], box.Select(f => f.Number));
        Assert.Equal([-2_000_000_000, 4_000_000_000, 3_000_000_000, -1_000_000_001], box.Select(f => Signed(f.Value)));

        Assert.True(blocks[1].Compressed);
        byte[] block = blocks[1].Content;
        // Granularity and offsets are left at their defaults of 100 and 0.
        Assert.All(Fields(block), f => Assert.True(f.Number is 1 or 2));
        string[] strings = [.. All(All(block, 1).Single(), 1).Select(Encoding.UTF8.GetString)];
        Assert.Equal("", strings[0]);
        byte[][] groups = All(block, 2);
        Assert.Equal(3, groups.Length);

        byte[] dense = Assert.Single(All(groups[0], 2));
        Assert.Equal([5, 3], Deltas(dense, 1));
        Assert.Equal([15_000_000, -900_000_000], Deltas(dense, 8));
        Assert.Equal([-22_500_000, 1_800_000_000], Deltas(dense, 9));
        ulong[] list = Numbers(dense, 10);
        Assert.Equal(6, list.Length);
        Assert.Equal(["a", "b", "", ""], list[..4].Select(i => strings[i]));
        Assert.DoesNotContain(0UL, list[..4]);
        Assert.Equal([0UL, 0UL], list[4..]);

        byte[] way = Assert.Single(All(groups[1], 3));
        Assert.Equal(unchecked((ulong)-7L), Fields(way).Single(f => f.Number == 1).Value);
        Assert.Equal([5, 3, 5], Deltas(way, 8));
        Assert.Equal("a", strings[Numbers(way, 2).Single()]);
        Assert.Equal("b", strings[Numbers(way, 3).Single()]);

        byte[] relation = Assert.Single(All(groups[2], 4));
        Assert.Equal(["outer", "", "outer"], Numbers(relation, 8).Select(i => strings[i]));
        Assert.Equal([-7, 5, 6], Deltas(relation, 9));
        Assert.Equal([1UL, 0UL, 2UL], Numbers(relation, 10));
    }

    [Fact]
    public void LeavesOutTheTagListOfNodesWithoutTags()
    {
        byte[] file = PbfWriter.Write([new OsmNode(1, 0, 0, OsmTags.None), new OsmNode(2, 0, 0, OsmTags.None)]);

        byte[] dense = All(All(Blocks(file)[1].Content, 2).Single(), 2).Single();

        Assert.Empty(All(dense, 10));
        Assert.All(PbfReader.ReadAll(file), node => Assert.Same(OsmTags.None, node.Tags));
    }

    [Fact]
    public void WritesAFileWithoutObjects()
    {
        using var stream = new MemoryStream();
        PbfWriter.Write(stream, []);

        Assert.Equal("OSMHeader", Assert.Single(Blocks(stream.ToArray())).Type);
        Assert.Empty(PbfReader.ReadAll(stream.ToArray()));
        Assert.True(stream.CanWrite);
    }

    [Fact]
    public void SplitsByNumberOfObjects()
    {
        OsmObject[] ways = [.. Enumerable.Range(1, 16_001).Select(i => new OsmWay(i, [i], OsmTags.None))];

        var blocks = Blocks(PbfWriter.Write(ways));

        Assert.Equal([8000, 8000, 1], blocks.Skip(1).Select(b => All(b.Content, 2).Sum(g => All(g, 3).Length)));
    }

    [Fact]
    public void SplitsBySizeAndRefusesAnObjectThatDoesNotFit()
    {
        string large = new('x', 7 * 1024 * 1024);
        OsmObject[] ways = [.. Enumerable.Range(1, 6).Select(i => new OsmWay(i, [], Tags(($"{i}", large + i))))];
        byte[] file = PbfWriter.Write(ways);
        Assert.True(Blocks(file).Count > 3);
        Assert.Equal(6, PbfReader.ReadAll(file).Length);

        // Larger than the recommended size, but allowed: it gets a block of its own.
        var allowed = new OsmWay(2, [], Tags(("k", new string('x', 20 * 1024 * 1024))));
        OsmObject small = new OsmWay(1, [], OsmTags.None);
        byte[] alone = PbfWriter.Write([small, allowed, small]);
        Assert.Equal(4, Blocks(alone).Count);
        Assert.Equal(3, PbfReader.ReadAll(alone).Length);

        var tooLarge = new OsmWay(3, [], Tags(("k", new string('x', 32 * 1024 * 1024))));
        Assert.Contains("does not fit", Assert.Throws<InvalidDataException>(() => PbfWriter.Write([small, tooLarge])).Message);
    }

    [Theory]
    [InlineData(90.0000001, 0)]
    [InlineData(-91, 0)]
    [InlineData(0, 180.0000001)]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.PositiveInfinity)]
    public void RefusesACoordinateOutOfRange(double latitude, double longitude)
    {
        PbfWriter.Write([new OsmNode(1, 90, -180, OsmTags.None)]);
        PbfWriter.Write(new MemoryStream(), [], new GeoBounds(-90, -180, 90, 180));
        Assert.Throws<InvalidDataException>(() => PbfWriter.Write([new OsmNode(1, latitude, longitude, OsmTags.None)]));
        Assert.Throws<InvalidDataException>(
            () => PbfWriter.Write(new MemoryStream(), [], new GeoBounds(latitude, longitude, latitude, longitude)));
    }

    [Fact]
    public void RefusesWhatCannotBeWritten()
    {
        static void Refused(OsmObject item) => Assert.Throws<InvalidDataException>(() => PbfWriter.Write([item]));
        PbfWriter.Write([new OsmWay(1, [long.MaxValue, 0], Tags(("k", "\ud83d\ude00")))]);
        Refused(new OsmWay(1, [long.MaxValue, long.MinValue], OsmTags.None));
        Refused(new OsmWay(1, [], Tags(("k", "\ud800"))));
        Refused(new OsmWay(1, [], new OsmTags(default(OsmTag))));
        Refused(new OsmRelation(1, [new((OsmKind)3, 1, "")], OsmTags.None));
        Refused(new OsmRelation(1, [new(OsmKind.Node, long.MinValue, ""), new(OsmKind.Node, 1, "")], OsmTags.None));
        Refused(null!);
    }

    [Fact]
    public void RoundTripKeepsEverything()
    {
        OsmObject[] objects =
        [
            new OsmWay(2, [], OsmTags.None),
            new OsmNode(long.MaxValue, 1, 2, Tags(("name", "Zürich 東京"), ("name", "twice"))),
            new OsmNode(long.MinValue, -1, -2, OsmTags.None),
            new OsmNode(long.MaxValue, 0, 0, Tags(("a", ""))),
            new OsmRelation(long.MinValue, [], Tags(("type", "x"))),
            new OsmRelation(1, [new(OsmKind.Relation, long.MaxValue, "r"), new(OsmKind.Node, 0, "")], OsmTags.None),
            new OsmWay(-2, [long.MinValue, -1, long.MaxValue - 1], OsmTags.None),
            new OsmNode(0, 0, 0, OsmTags.None),
        ];

        Assert.Equal(Show.All(objects), Show.Read(PbfWriter.Write(objects)));
    }

    [Fact]
    public void RoundTripRoundsToTheNearestStepAndThenKeepsTheBits()
    {
        var random = new Random(1);
        OsmNode[] nodes =
        [
            .. Enumerable.Range(0, 20_000).Select(i => new OsmNode(
                i, (random.NextDouble() * 180) - 90, (random.NextDouble() * 360) - 180, OsmTags.None)),
        ];

        OsmNode[] once = [.. PbfReader.ReadAll(PbfWriter.Write(nodes)).Cast<OsmNode>()];
        OsmNode[] twice = [.. PbfReader.ReadAll(PbfWriter.Write(once)).Cast<OsmNode>()];

        for (int i = 0; i < nodes.Length; i++)
        {
            Assert.InRange(once[i].Latitude - nodes[i].Latitude, -0.51e-7, 0.51e-7);
            Assert.InRange(once[i].Longitude - nodes[i].Longitude, -0.51e-7, 0.51e-7);
            Assert.Equal(BitConverter.DoubleToInt64Bits(once[i].Latitude), BitConverter.DoubleToInt64Bits(twice[i].Latitude));
            Assert.Equal(BitConverter.DoubleToInt64Bits(once[i].Longitude), BitConverter.DoubleToInt64Bits(twice[i].Longitude));
        }
    }

    [Fact]
    public void RoundTripKeepsTheBox()
    {
        var bounds = new GeoBounds(0.000000001 * -33_123_456_789, -180, 90, 0.000000001 * 151_000_000_001);
        using var stream = new MemoryStream();
        PbfWriter.Write(stream, [], bounds);
        stream.Position = 0;

        Assert.Equal(bounds, new PbfReader(stream).Bounds);
    }

    [Fact]
    public async Task MayBeCalledFromSeveralThreads()
    {
        Task[] tasks =
        [
            .. Enumerable.Range(0, 8).Select(t => Task.Run(
                () =>
                {
                    for (int i = 0; i < 50; i++)
                    {
                        OsmObject[] objects = [new OsmNode(t, 1, 2, Tags(("t", $"{t}-{i}"))), new OsmWay(i, [t], OsmTags.None)];
                        Assert.Equal(Show.All(objects), Show.Read(PbfWriter.Write(objects)));
                    }
                },
                TestContext.Current.CancellationToken)),
        ];

        await Task.WhenAll(tasks);
    }
}
