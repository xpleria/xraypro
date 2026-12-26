using Xpleria.Xraypro.Geo.Map;
using static Xpleria.Xraypro.Geo.Tests.Map.Pb;

namespace Xpleria.Xraypro.Geo.Tests.Map;

internal static class Samples
{
    // Written out by hand; all blocks are stored raw.
    public static byte[] ByHand() =>
    [
        // ---- header block ----
        0x00, 0x00, 0x00, 0x0D,                                     // length of the BlobHeader: 13
        0x0A, 0x09, .. "OSMHeader"u8,                               // type
        0x18, 0x28,                                                 // datasize: 40
        0x0A, 0x26,                                                 // Blob.raw: 38 bytes
        0x0A, 0x08,                                                 // HeaderBlock.bbox: 8 bytes
        0x08, 0x03,                                                 // left -2
        0x10, 0x08,                                                 // right 4
        0x18, 0x0C,                                                 // top 6
        0x20, 0x0F,                                                 // bottom -8
        0x22, 0x0E, .. "OsmSchema-V0.6"u8,                          // required_features
        0x22, 0x0A, .. "DenseNodes"u8,                              // required_features

        // ---- block of objects ----
        0x00, 0x00, 0x00, 0x0B,                                     // length of the BlobHeader: 11
        0x0A, 0x07, .. "OSMData"u8,                                 // type
        0x18, 0x4E,                                                 // datasize: 78
        0x0A, 0x4C,                                                 // Blob.raw: 76 bytes
        0x0A, 0x12,                                                 // stringtable: 18 bytes
        0x0A, 0x00,                                                 // 0: blank
        0x0A, 0x04, .. "name"u8,                                    // 1
        0x0A, 0x01, .. "A"u8,                                       // 2
        0x0A, 0x05, .. "outer"u8,                                   // 3
        0x12, 0x14,                                                 // primitivegroup: 20 bytes
        0x12, 0x12,                                                 // dense: 18 bytes
        0x0A, 0x02, 0x14, 0x04,                                     // id 10, +2
        0x42, 0x02, 0x0A, 0x03,                                     // lat 5, -2
        0x4A, 0x02, 0x0D, 0x1C,                                     // lon -7, +14
        0x52, 0x04, 0x01, 0x02, 0x00, 0x00,                         // keys_vals: name=A; none
        0x12, 0x0E,                                                 // primitivegroup: 14 bytes
        0x1A, 0x0C,                                                 // way: 12 bytes
        0x08, 0x07,                                                 // id 7
        0x12, 0x01, 0x01,                                           // keys: name
        0x1A, 0x01, 0x02,                                           // vals: A
        0x42, 0x02, 0x14, 0x04,                                     // refs 10, +2
        0x12, 0x10,                                                 // primitivegroup: 16 bytes
        0x22, 0x0E,                                                 // relation: 14 bytes
        0x08, 0x09,                                                 // id 9
        0x42, 0x02, 0x03, 0x00,                                     // roles_sid: outer, blank
        0x4A, 0x02, 0x0E, 0x06,                                     // memids 7, +3
        0x52, 0x02, 0x01, 0x00,                                     // types: way, node
    ];

    public static readonly string[] ByHandObjects =
        ["N10(500,-700){name=A}", "N12(300,700){}", "W7(10,12){name=A}", "R9(W7:outer,N10:){}"];

    // Compressed blocks, plain and dense nodes, other settings, several groups.
    public static byte[] Varied() => Cat(
        FileBlock("OSMHeader", ZlibBlob(Cat(Str(4, "OsmSchema-V0.6"), Str(16, "test"), V(32, 5)))),
        FileBlock("OSMData", ZlibBlob(Cat(
            Table("", "k", "v"),
            Group(L(1, S(1, -3), Packed(2, 1), Packed(3, 2), S(8, 11), S(9, -12))),
            Group(L(2, Signed(1, 4, 1), Signed(8, 1, 1), Signed(9, 2, 2))),
            V(17, 1000), V(18, 500), V(19, 7), V(20, unchecked((ulong)-9L))))),
        FileBlock("OSMData", ZlibBlob(Cat(
            Table("", "k", "v"),
            Group(L(3, V(1, 1)), L(3, V(1, 2), Signed(8, 5, -6))),
            Group(L(4, V(1, 3), Packed(8, 1), Signed(9, -1), Packed(10, 2), Packed(2, 1), Packed(3, 2)))))));

    public static readonly string[] VariedObjects =
    [
        "N-3(11007,-12009){k=v}", "N4(1007,1991){}", "N5(2007,3991){}",
        "W1(){}", "W2(5,-1){}", "R3(R-1:k){k=v}",
    ];
}

public sealed class PbfReaderTests
{
    private static Xpleria.Xraypro.Core.GeoBounds Box(long south, long west, long north, long east) =>
        new(0.000000001 * south, 0.000000001 * west, 0.000000001 * north, 0.000000001 * east);

    [Fact]
    public void ReadsAFileWrittenByHand()
    {
        using var stream = new MemoryStream(Samples.ByHand());
        var reader = new PbfReader(stream);

        Assert.Equal(Box(-8, -2, 6, 4), reader.Bounds);
        Assert.Equal(Samples.ByHandObjects, Show.All(reader.Read(true, true, true)));
    }

    [Fact]
    public void ReadsCompressedBlocksPlainNodesSettingsAndSeveralGroups()
    {
        Assert.Equal(Samples.VariedObjects, Show.Read(Samples.Varied()));
    }

    [Fact]
    public void CoordinatesAreCalculatedInTheStatedWay()
    {
        const long granularity = 1234;
        const long offset = -987_654_321;
        const long value = 71_234_567;
        byte[] file = Cat(PlainHeader(), Data(
            Table(""), Group(L(1, S(1, 1), S(8, value), S(9, -value))),
            V(17, granularity), V(19, unchecked((ulong)offset)), V(20, unchecked((ulong)offset))));

        var node = (OsmNode)Assert.Single(PbfReader.ReadAll(file));

        Assert.Equal(0.000000001 * (offset + (granularity * value)), node.Latitude);
        Assert.Equal(0.000000001 * (offset + (granularity * -value)), node.Longitude);
    }

    [Fact]
    public void BoundsAreAbsentWhenTheHeaderStatesNone()
    {
        using var stream = new MemoryStream(PlainHeader());
        var reader = new PbfReader(stream);

        Assert.Null(reader.Bounds);
        Assert.Empty(reader.Read(true, true, true));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public void ReadsOnlyTheKindsAskedFor(bool nodes, bool ways, bool relations)
    {
        using var stream = new MemoryStream(Samples.ByHand());
        var reader = new PbfReader(stream);
        string[] expected =
        [
            .. Samples.ByHandObjects.Where(o => (nodes && o[0] == 'N') || (ways && o[0] == 'W') || (relations && o[0] == 'R')),
        ];

        Assert.Equal(expected, Show.All(reader.Read(nodes, ways, relations)));
    }

    [Fact]
    public void EachCallStartsAgainAndSkipsNothingThatItNeeds()
    {
        using var stream = new MemoryStream(Samples.Varied());
        var reader = new PbfReader(stream);
        string[] Only(char kind) => [.. Samples.VariedObjects.Where(o => o[0] == kind)];

        Assert.Equal(Only('R'), Show.All(reader.Read(false, false, true)));
        Assert.Equal(Only('N'), Show.All(reader.Read(true, false, false)));
        Assert.Equal(Only('W'), Show.All(reader.Read(false, true, false)));
        Assert.Equal(Samples.VariedObjects, Show.All(reader.Read(true, true, true)));
    }

    [Fact]
    public void TwoPassesMayBeInterleaved()
    {
        using var stream = new MemoryStream(Samples.Varied());
        var reader = new PbfReader(stream);
        using IEnumerator<OsmObject> first = reader.Read(true, true, true).GetEnumerator();
        using IEnumerator<OsmObject> second = reader.Read(true, true, true).GetEnumerator();
        foreach (string expected in Samples.VariedObjects)
        {
            Assert.True(first.MoveNext());
            Assert.Equal(expected, Show.One(first.Current));
            Assert.True(second.MoveNext());
            Assert.Equal(expected, Show.One(second.Current));
        }
    }

    [Fact]
    public void ReadsBlockByBlockAsTheCallerGoesOn()
    {
        byte[] first = Cat(PlainHeader(), Data(Table(""), Group(L(3, V(1, 1)), L(3, V(1, 2)))));
        byte[] file = Cat(first, Data(Table(""), Group(L(3, V(1, 3)))));
        using var stream = new MemoryStream(file);
        var reader = new PbfReader(stream);
        using IEnumerator<OsmObject> objects = reader.Read(true, true, true).GetEnumerator();

        Assert.True(objects.MoveNext());
        Assert.Equal(first.Length, stream.Position);
        Assert.True(objects.MoveNext());
        Assert.Equal(first.Length, stream.Position);
        Assert.True(objects.MoveNext());
        Assert.Equal(file.Length, stream.Position);
    }

    [Fact]
    public void ALaterPassDoesNotUnpackBlocksWithoutWantedObjects()
    {
        byte[] head = PlainHeader();
        byte[] ways = Data(Table(""), Group(L(3, V(1, 1))));
        byte[] file = Cat(head, ways, Data(Table(""), Group(L(4, V(1, 2)))));
        using var stream = new MemoryStream(file);
        var reader = new PbfReader(stream);
        Assert.Equal(2, reader.Read(true, true, true).Count());

        // Spoil the block of ways: only a pass that wants ways may notice.
        stream.Position = head.Length + ways.Length - 1;
        stream.WriteByte(0x80);

        Assert.Equal(["R2(){}"], Show.All(reader.Read(false, false, true)));
        Assert.Throws<InvalidDataException>(() => reader.Read(false, true, false).Count());
    }

    [Fact]
    public void SkipsUnknownFieldsOfEveryWireTypeEverywhere()
    {
        byte[] u = Unknown();
        byte[] header = Cat(u, L(1, u, S(1, 0), S(2, 0), S(3, 0), S(4, 0)), Str(4, "DenseNodes"), u);
        byte[] block = Cat(
            u,
            L(1, u, Str(1, ""), u, Str(1, "k")),
            L(2, u, L(1, u, S(1, 1), S(8, 0), S(9, 0), u), u),
            L(2, u, L(2, u, Signed(1, 2), u, Signed(8, 0), Signed(9, 0), u), u),
            L(2, u, L(3, u, V(1, 3), Signed(8, 4), u), u),
            L(2, u, L(4, u, V(1, 5), Packed(8, 1), Signed(9, 6), Packed(10, 0), u), L(5, V(1, 1)), u),
            u);
        byte[] Block(string type, byte[] content)
        {
            byte[] blob = Cat(u, RawBlob(content), u);
            return Frame(Cat(u, Str(1, type), L(2, [1]), V(3, (ulong)blob.Length), u), blob);
        }

        byte[] file = Cat(Block("OSMHeader", header), Block("OSMData", block));

        Assert.Equal(["N1(0,0){}", "N2(0,0){}", "W3(4){}", "R5(N6:k){}"], Show.Read(file));
    }

    [Fact]
    public void SkipsBlocksOfAnUnknownType()
    {
        byte[] other = FileBlock("SomethingElse", [0xFF, 0xFF, 0xFF]);
        byte[] file = Cat(other, PlainHeader(), other, Data(Table(""), Group(L(3, V(1, 1)))), other);

        Assert.Equal(["W1(){}"], Show.Read(file));
    }

    [Fact]
    public void ReadsPastUserNamesVersionsChangeSetsAndTimes()
    {
        byte[] info = L(4, V(1, 3), V(2, 1000), V(3, 4), V(4, 5), V(5, 1), V(6, 1));
        byte[] denseInfo = L(5, Packed(1, 3), Signed(2, 1000), Signed(3, 4), Signed(4, 5), Signed(5, 1), Packed(6, 1));
        byte[] file = One(
            L(1, S(1, 1), info, S(8, 0), S(9, 0)),
            L(2, Signed(1, 2), denseInfo, Signed(8, 0), Signed(9, 0)),
            L(3, V(1, 3), info),
            L(4, V(1, 4), info));

        Assert.Equal(["N1(0,0){}", "N2(0,0){}", "W3(){}", "R4(){}"], Show.Read(file));
    }

    [Fact]
    public void ReadsDenseNodesWithoutTagsWithAndWithoutTheList()
    {
        byte[] without = One(L(2, Signed(1, 1, 1), Signed(8, 0, 0), Signed(9, 0, 0)));
        byte[] zeros = One(L(2, Signed(1, 1, 1), Signed(8, 0, 0), Signed(9, 0, 0), Packed(10, 0, 0)));

        foreach (byte[] file in new[] { without, zeros })
        {
            Assert.All(PbfReader.ReadAll(file), node => Assert.Same(OsmTags.None, node.Tags));
            Assert.Equal(["N1(0,0){}", "N2(0,0){}"], Show.Read(file));
        }
    }

    [Fact]
    public void ReadsRepeatedFieldsUnpackedAndInPieces()
    {
        byte[] file = One(
            L(1, S(1, 1), V(2, 1), V(3, 2), V(2, 2), Packed(3, 1), S(8, 0), S(9, 0)),
            L(3, V(1, 2), S(8, 5), Signed(8, 1, 1), S(8, 1), V(2, 1), V(3, 2)),
            L(4, V(1, 3), V(8, 3), Packed(8, 1), S(9, 4), Signed(9, 1), V(10, 0), Packed(10, 1)),
            L(2, S(1, 4), Signed(8, 1), Signed(1, 1), S(9, 0), S(8, 1), Signed(9, 0), V(10, 1), Packed(10, 2, 0), V(10, 0)));

        Assert.Equal(
            ["N1(0,0){k=v,v=k}", "W2(5,6,7,8){k=v}", "R3(N4:r,W5:k){}", "N4(100,0){k=v}", "N5(200,0){}"],
            Show.Read(file));
    }

    [Fact]
    public void ReadsFieldsInAnyOrder()
    {
        byte[] file = Cat(PlainHeader(), Data(
            V(20, 2),
            Group(L(1, S(9, 1), S(8, 1), Packed(3, 2), Packed(2, 1), S(1, 1))),
            V(19, 1),
            Group(L(3, Signed(8, 3), Packed(3, 2), Packed(2, 1), V(1, 2))),
            V(17, 10),
            Table("", "k", "v")));

        Assert.Equal(["N1(11,12){k=v}", "W2(3){k=v}"], Show.Read(file));
    }

    [Fact]
    public void TheLastValueOfASingleFieldCounts()
    {
        byte[] box = L(1, S(1, 1), S(1, 2), S(2, 3), S(3, 4), S(4, 5));
        byte[] more = L(1, S(4, 6));
        byte[] block = Cat(
            Table("", "k"),
            Group(L(1, S(1, 1), S(1, 2), S(8, 1), S(8, 3), S(9, 1), S(9, 4)), L(3, V(1, 1), V(1, 5))),
            V(17, 1), V(17, 1000),
            Table("v"));
        byte[] blob = Cat(L(4, [1]), V(2, 3), RawBlob(block), V(2, (ulong)block.Length));
        byte[] file = Cat(
            Header(box, more, Str(4, "DenseNodes")),
            Frame(Cat(Str(1, "Other"), V(3, 1), Str(1, "OSMData"), V(3, (ulong)blob.Length)), blob));
        using var stream = new MemoryStream(file);
        var reader = new PbfReader(stream);

        Assert.Equal(Box(6, 2, 4, 3), reader.Bounds);
        Assert.Equal(["N2(3000,4000){}", "W5(){}"], Show.All(reader.Read(true, true, true)));
    }

    [Fact]
    public void SeveralDenseFieldsAndStringTablesOfOneMessageAreMerged()
    {
        byte[] file = Cat(PlainHeader(), Data(
            Table("", "k"),
            Group(L(2, Signed(1, 1), Signed(8, 1), Signed(9, 1), Packed(10, 1, 2, 0)),
                  L(2, Signed(1, 1), Signed(8, 1), Signed(9, 1), Packed(10, 0))),
            Table("v")));

        Assert.Equal(["N1(100,100){k=v}", "N2(200,200){}"], Show.Read(file));
    }

    [Fact]
    public void AllowsSeveralHeadersAndChecksEachOfThem()
    {
        byte[] ways = Data(Table(""), Group(L(3, V(1, 1))));
        Assert.Equal(2, PbfReader.ReadAll(Cat(PlainHeader(), ways, PlainHeader(), ways)).Length);
        Assert.Throws<NotSupportedException>(
            () => PbfReader.ReadAll(Cat(PlainHeader(), ways, Header(Str(4, "HistoricalInformation")), ways)));
    }

    [Fact]
    public async Task ReadAllMayBeCalledFromSeveralThreads()
    {
        byte[] file = Samples.Varied();
        Task[] tasks =
        [
            .. Enumerable.Range(0, 8).Select(_ => Task.Run(
                () =>
                {
                    for (int i = 0; i < 200; i++)
                    {
                        Assert.Equal(Samples.VariedObjects, Show.Read(file));
                    }
                },
                TestContext.Current.CancellationToken)),
        ];

        await Task.WhenAll(tasks);
    }
}
