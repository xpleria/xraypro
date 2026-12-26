using Xpleria.Xraypro.Geo.Map;
using static Xpleria.Xraypro.Geo.Tests.Map.Pb;

namespace Xpleria.Xraypro.Geo.Tests.Map;

// Faults found by review, each beside the file without the fault.
public sealed class PbfFaultTests
{
    private static void Damaged(Func<bool, byte[]> make, params string[] sound)
    {
        Assert.Equal(sound, Show.Read(make(false)));
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => PbfReader.ReadAll(make(true)));
        Assert.StartsWith("The PBF file is damaged: ", error.Message);
    }

    private static byte[] EmptyGroup(int field) => Cat(Key(field, 3), Key(field, 4));

    [Fact]
    public void RefusesAKindOfObjectWrittenAsAGroup()
    {
        Damaged(bad => One(bad ? Cat(Key(3, 3), V(1, 7), Key(3, 4)) : L(3, V(1, 7))), "W7(){}");
        Damaged(bad => One(bad ? EmptyGroup(1) : L(1, S(1, 1), S(8, 0), S(9, 0))), "N1(0,0){}");
        Damaged(bad => One(bad ? EmptyGroup(2) : L(2)));
        Damaged(bad => One(bad ? EmptyGroup(4) : L(4, V(1, 5))), "R5(){}");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void RefusesAListOfAWayWrittenAsAGroup(int field)
    {
        Damaged(bad => One(L(3, V(1, 7), bad ? EmptyGroup(field) : L(field))), "W7(){}");
    }

    [Fact]
    public void RefusesOtherKnownFieldsWrittenAsGroups()
    {
        Damaged(bad => One(L(3, bad ? EmptyGroup(1) : V(1, 7))), "W7(){}");
        Damaged(bad => One(L(1, S(1, 1), S(8, 0), S(9, 0), bad ? EmptyGroup(2) : L(2))), "N1(0,0){}");
        Damaged(bad => One(L(2, bad ? EmptyGroup(1) : L(1))));
        Damaged(bad => One(L(4, V(1, 5), bad ? EmptyGroup(9) : L(9))), "R5(){}");
        Damaged(bad => Cat(PlainHeader(), Data(Table(""), bad ? EmptyGroup(2) : L(2))));
        Damaged(bad => Cat(PlainHeader(), Data(Table(""), bad ? EmptyGroup(17) : V(17, 100))));
        Damaged(bad => Cat(PlainHeader(), Data(L(1, Str(1, ""), bad ? EmptyGroup(1) : Str(1, "")))));
        Damaged(bad => Header(bad ? EmptyGroup(1) : []));
        Damaged(bad => Cat(PlainHeader(), FileBlock("OSMData", Cat(bad ? EmptyGroup(2) : [], RawBlob(Table(""))))));
    }

    [Fact]
    public void SkipsAGroupOfAnUnknownNumberBesideKnownFields()
    {
        // 11 is unknown in a block, a group and a way; 9, say, is the latitudes of a way.
        byte[] group = Cat(Key(11, 3), V(3, 1), Key(11, 4));

        Assert.Equal(["W7(5){}"], Show.Read(One(group, L(3, group, V(1, 7), group, Signed(8, 5), group), group)));
    }

    [Fact]
    public void RefusesADenseMessageThatIsCutOffBeforeAnother()
    {
        byte[] First(bool bad) => bad ? [0x08, 0x80] : [0x08, 0x80, 0x01];
        byte[] Second(bool bad) => bad ? [0x01, 0x40, 0x00, 0x48, 0x00] : [0x40, 0x00, 0x48, 0x00];

        Damaged(bad => One(L(2, First(bad)), L(2, Second(bad))), "N64(0,0){}");
    }

    [Fact]
    public void RefusesABlockTypeThatIsNotUtf8()
    {
        byte[] File(bool bad)
        {
            byte[] type = bad ? [.. "OSMData"u8, 0xFF] : [.. "OSMData"u8];
            byte[] blob = RawBlob(Cat(Table(""), Group(L(3, V(1, 7)))));
            return Cat(PlainHeader(), Frame(Cat(L(1, type), V(3, (ulong)blob.Length)), blob));
        }

        Damaged(File, "W7(){}");
    }

    [Fact]
    public void SkipsAnUnknownBlockTypeWithLettersBeyondAscii()
    {
        byte[] other = FileBlock("OSMData\u00FF\u20AC", [0xFF]);

        Assert.Equal(["W7(){}"], Show.Read(Cat(other, One(L(3, V(1, 7))), other)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void RefusesAZlibStreamWithoutTheEndOfItsChecksum(int missing)
    {
        byte[] block = Cat(Table(""), Group(L(3, V(1, 7))));
        byte[] packed = Zlib(block);

        Damaged(
            bad => Cat(PlainHeader(), FileBlock("OSMData", Cat(V(2, (ulong)block.Length), L(3, bad ? packed[..^missing] : packed)))),
            "W7(){}");
    }

    [Fact]
    public void RefusesAZlibStreamCutAtAnyPlace()
    {
        byte[] block = Cat(Table(""), Group(L(3, V(1, 7))));
        byte[] packed = Zlib(block);

        for (int length = 0; length < packed.Length; length++)
        {
            byte[] file = Cat(PlainHeader(), FileBlock("OSMData", Cat(V(2, (ulong)block.Length), L(3, packed[..length]))));
            Assert.Throws<InvalidDataException>(() => PbfReader.ReadAll(file));
        }
    }

    [Fact]
    public void RefusesAnEmptyZlibStreamAndReadsTheStreamOfNoBytes()
    {
        Damaged(bad => FileBlock("OSMHeader", Cat(V(2, 0), L(3, bad ? [] : Zlib([])))));
    }

    [Fact]
    public void ReadsCompressedBlocksOfManySizes()
    {
        // Bytes of all ones make the sums of the checksum as large as they get.
        foreach (int size in Enumerable.Range(0, 40).Concat([5_550, 5_552, 5_553, 11_104, 300_000]))
        {
            var filler = new byte[size];
            Array.Fill(filler, (byte)0xFF);
            byte[] block = Cat(Table(""), L(100, filler), Group(L(3, V(1, 7))));

            Assert.Equal(["W7(){}"], Show.Read(Cat(PlainHeader(), FileBlock("OSMData", ZlibBlob(block)))));
        }
    }
}
