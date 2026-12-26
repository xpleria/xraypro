using Xpleria.Xraypro.Geo.Map;
using static Xpleria.Xraypro.Geo.Tests.Map.Pb;

namespace Xpleria.Xraypro.Geo.Tests.Map;

// Every refusal is shown beside the same file without the fault.
public sealed class PbfRefusalTests
{
    private static void Damaged(Func<bool, byte[]> make)
    {
        PbfReader.ReadAll(make(false));
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => PbfReader.ReadAll(make(true)));
        Assert.StartsWith("The PBF file is damaged: ", error.Message);
    }

    private static string Unsupported(Func<bool, byte[]> make)
    {
        PbfReader.ReadAll(make(false));
        return Assert.Throws<NotSupportedException>(() => PbfReader.ReadAll(make(true))).Message;
    }

    private static byte[] Block(params byte[][] fields) => Cat(PlainHeader(), Data(fields));

    private static byte[] Objects(params byte[][] objects) => One(objects);

    private static byte[] Node(long lat = 0, long lon = 0) => L(1, S(1, 1), S(8, lat), S(9, lon));

    [Theory]
    [InlineData("HistoricalInformation")]
    [InlineData("SomethingNew")]
    [InlineData("Sort.Type_then_ID")]
    public void RefusesAnUnsupportedRequiredFeature(string feature)
    {
        string message = Unsupported(bad => Cat(Header(Str(4, "OsmSchema-V0.6"), Str(4, bad ? feature : "DenseNodes"))));

        Assert.Contains(feature, message);
    }

    [Fact]
    public void IgnoresUnknownOptionalFeatures()
    {
        Assert.Empty(PbfReader.ReadAll(Header(Str(5, "HistoricalInformation"), Str(5, "Sort.Type_then_ID"))));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void RefusesLocationsOnWaysInTheHeader(int field)
    {
        string message = Unsupported(bad => Header(Str(field, bad ? "LocationsOnWays" : "DenseNodes")));

        Assert.Contains("LocationsOnWays", message);
        Assert.Contains("without locations on ways", message);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    public void RefusesAWayThatCarriesCoordinates(int field)
    {
        string message = Unsupported(bad => Objects(L(3, V(1, 1), Signed(8, 1), bad ? Signed(field, 5) : Signed(field))));

        Assert.Contains("without locations on ways", message);
    }

    [Theory]
    [InlineData(4, "lzma")]
    [InlineData(5, "bzip2")]
    [InlineData(6, "lz4")]
    [InlineData(7, "zstd")]
    public void RefusesOtherCompressions(int field, string name)
    {
        byte[] block = Table("");

        Assert.Contains(name, Unsupported(bad => Cat(
            PlainHeader(), FileBlock("OSMData", bad ? Cat(V(2, 2), L(field, [1, 2, 3])) : RawBlob(block)))));
        Assert.Contains(name, Unsupported(bad =>
            FileBlock("OSMHeader", bad ? Cat(V(2, 2), L(field, [1, 2, 3])) : RawBlob([]))));
    }

    [Fact]
    public void AnEmptyFileAndAFileWithoutHeaderAreDamaged()
    {
        Damaged(bad => bad ? [] : PlainHeader());
        Damaged(bad => bad ? FileBlock("Other", [1]) : PlainHeader());
        Damaged(bad => Cat(bad ? [] : PlainHeader(), Data(Table("")), PlainHeader()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileCutAtAnyPlaceIsDamagedOrEndsBetweenBlocks(bool compressed)
    {
        byte[] file = compressed ? Samples.Varied() : Samples.ByHand();
        string[] all = compressed ? Samples.VariedObjects : Samples.ByHandObjects;
        Assert.Equal(all, Show.Read(file));

        // The places between two blocks, found by walking the lengths.
        var ends = new Dictionary<int, int>();
        int[] objectsBefore = compressed ? [0, 3] : [0];
        int at = 0;
        while (at < file.Length)
        {
            int header = file[at + 3];
            int size = 0;
            int p = at + 4 + 2 + file[at + 5] + 1;
            for (int shift = 0; ; shift += 7)
            {
                size |= (file[p] & 0x7F) << shift;
                if (file[p++] < 0x80)
                {
                    break;
                }
            }

            at += 4 + header + size;
            ends.Add(at, ends.Count);
        }

        for (int length = 0; length < file.Length; length++)
        {
            byte[] cut = file[..length];
            if (ends.TryGetValue(length, out int index))
            {
                Assert.Equal(all[..objectsBefore[index]], Show.Read(cut));
            }
            else
            {
                Assert.Throws<InvalidDataException>(() => PbfReader.ReadAll(cut));
            }
        }
    }

    [Fact]
    public void RefusesWrongLengthsOfTheFrame()
    {
        byte[] blob = RawBlob([]);
        byte[] Frame(int headerDelta, int sizeDelta)
        {
            byte[] file = FileBlock("OSMHeader", blob);
            file[3] = (byte)(file[3] + headerDelta);
            file[^(blob.Length + 1)] = (byte)(blob.Length + sizeDelta);
            return file;
        }

        Damaged(bad => Frame(bad ? 1 : 0, 0));
        Damaged(bad => Frame(bad ? -1 : 0, 0));
        Damaged(bad => Frame(0, bad ? 1 : 0));
        Damaged(bad => Frame(0, bad ? -1 : 0));
        Damaged(bad =>
        {
            byte[] file = PlainHeader();
            file[0] = bad ? (byte)0xFF : (byte)0;
            return file;
        });
    }

    [Fact]
    public void RefusesMissingFieldsOfTheFrame()
    {
        byte[] blob = RawBlob([]);
        Damaged(bad => Frame(Cat(bad ? [] : Str(1, "OSMHeader"), V(3, (ulong)blob.Length)), blob));
        Damaged(bad => Frame(Cat(Str(1, "OSMHeader"), bad ? [] : V(3, (ulong)blob.Length)), blob));
        Damaged(bad => Frame(Cat(Str(1, "OSMHeader"), V(3, bad ? ulong.MaxValue : (ulong)blob.Length)), blob));
        Damaged(bad => FileBlock("OSMHeader", bad ? V(2, 0) : blob));
        Damaged(bad => FileBlock("OSMHeader", bad ? L(3, Zlib([])) : Cat(V(2, 0), L(3, Zlib([])))));
    }

    [Fact]
    public void KeepsTheLimitOfTheBlockHeader()
    {
        byte[] blob = RawBlob([]);
        byte[] File(int headerLength)
        {
            byte[] start = Cat(Str(1, "OSMHeader"), V(3, (ulong)blob.Length));
            // indexdata fills the header up: 1 byte key and 3 bytes length.
            byte[] header = Cat(start, L(2, new byte[headerLength - start.Length - 4]));
            Assert.Equal(headerLength, header.Length);
            return Frame(header, blob);
        }

        Damaged(bad => File(bad ? 64 * 1024 : (64 * 1024) - 1));
    }

    [Fact]
    public void KeepsTheLimitOfTheBlockWithoutReservingMemoryForIt()
    {
        const int limit = 32 * 1024 * 1024;
        // Both are sound blocks; only their sizes differ: one byte under the limit and at the limit.
        byte[] fits = Cat(Table(""), L(100, new byte[limit - 11]));
        byte[] large = Cat(Table(""), L(100, new byte[limit - 10]));
        Assert.Equal(limit - 1, fits.Length);
        Assert.Equal(limit, large.Length);
        Assert.Empty(PbfReader.ReadAll(Cat(PlainHeader(), FileBlock("OSMData", ZlibBlob(fits)))));
        Assert.Throws<InvalidDataException>(() => PbfReader.ReadAll(Cat(PlainHeader(), FileBlock("OSMData", ZlibBlob(large)))));
        Assert.Throws<InvalidDataException>(() => PbfReader.ReadAll(Cat(PlainHeader(), FileBlock("OSMData", RawBlob(large)))));

        // Small files that claim a great deal.
        byte[] zlib = L(3, Zlib(Table("")));
        Assert.Empty(PbfReader.ReadAll(Cat(PlainHeader(), FileBlock("OSMData", Cat(V(2, (ulong)Table("").Length), zlib)))));
        foreach (ulong claim in new ulong[] { limit - 1, int.MaxValue, ulong.MaxValue })
        {
            byte[] file = Cat(PlainHeader(), FileBlock("OSMData", Cat(V(2, claim), zlib)));
            byte[] header = Frame(Cat(Str(1, "OSMHeader"), V(3, claim)), []);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Throws<InvalidDataException>(() => PbfReader.ReadAll(file));
            Assert.Throws<InvalidDataException>(() => PbfReader.ReadAll(header));
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1024 * 1024);
        }
    }

    [Fact]
    public void RefusesACompressedBlockOfAnotherSizeOrWithBadData()
    {
        byte[] block = Cat(Table("", "k"), Group(L(3, V(1, 1))));
        byte[] packed = Zlib(block);
        byte[] File(int size, byte[] data) => Cat(PlainHeader(), FileBlock("OSMData", Cat(V(2, (ulong)size), L(3, data))));

        Damaged(bad => File(block.Length + (bad ? 1 : 0), packed));
        Damaged(bad => File(block.Length - (bad ? 1 : 0), packed));
        Damaged(bad => File(block.Length, bad ? [1, 2, 3, 4] : packed));
        Damaged(bad => File(block.Length, bad ? packed[..(packed.Length / 2)] : packed));
        byte[] wrongChecksum = [.. packed];
        wrongChecksum[^1] ^= 1;
        Damaged(bad => File(block.Length, bad ? wrongChecksum : packed));
        Damaged(bad => Cat(PlainHeader(), FileBlock("OSMData", Cat(V(2, (ulong)(block.Length + (bad ? 1 : 0))), L(1, block)))));
    }

    [Fact]
    public void RefusesEndlessAndTooLongNumbers()
    {
        byte[] max = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01];
        byte[] over = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x02];
        byte[] eleven = [0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x00];
        byte[] endless = [0x80, 0x80, 0x80];
        foreach (byte[] wrong in new[] { over, eleven, endless })
        {
            Damaged(bad => Block(Table(""), Key(100, 0), bad ? wrong : max));
            Damaged(bad => Objects(L(3, V(1, 1), L(8, bad ? wrong : max))));
        }
    }

    [Fact]
    public void RefusesLengthsBeyondTheParent()
    {
        // The keys of the first way claim one byte more than the way has, though the group goes on.
        Damaged(bad => Objects([0x1A, 0x04, 0x08, 0x01, 0x12, (byte)(bad ? 1 : 0), 0x1A, 0x02, 0x08, 0x02]));
        Damaged(bad => Objects([0x1A, (byte)(bad ? 3 : 2), 0x08, 0x01]));
        Damaged(bad => Block(Table(""), [0x12, (byte)(bad ? 1 : 0)]));
        Damaged(bad => Block(Table(""), Key(100, 1), new byte[bad ? 7 : 8]));
        Damaged(bad => Block(Table(""), Key(100, 5), new byte[bad ? 3 : 4]));
    }

    [Fact]
    public void RefusesBrokenFieldsAndGroups()
    {
        Damaged(bad => Block(Table(""), bad ? [0x00, 0x00] : V(100, 0)));
        Damaged(bad => Block(Table(""), Key(100, bad ? 6 : 0), [0x00]));
        Damaged(bad => Block(Table(""), Key(100, 3), bad ? [] : Key(100, 4)));
        Damaged(bad => Block(Table(""), Key(100, 3), Key(bad ? 101 : 100, 4)));
        Damaged(bad => Block(Table(""), bad ? Key(100, 4) : []));
        byte[] Nested(int depth) =>
            Cat([.. Enumerable.Repeat(Key(100, 3), depth), .. Enumerable.Repeat(Key(100, 4), depth)]);
        Damaged(bad => Block(Table(""), Nested(bad ? 100_000 : 64)));
    }

    [Fact]
    public void RefusesAKnownFieldOfAnotherWireType()
    {
        Damaged(bad => Objects(bad ? V(3, 1) : L(3, V(1, 1))));
        Damaged(bad => Objects(L(3, bad ? L(1, [1]) : V(1, 1))));
        Damaged(bad => Objects(L(3, V(1, 1), bad ? Cat(Key(8, 5), new byte[4]) : V(8, 1))));
        Damaged(bad => Block(Table(""), bad ? V(2, 0) : Group()));
        Damaged(bad => Block(L(1, bad ? V(1, 0) : Str(1, ""))));
    }

    [Fact]
    public void RefusesAStringIndexOutOfRange()
    {
        ulong Index(bool bad) => bad ? 4UL : 3UL;
        Damaged(bad => Objects(L(3, V(1, 1), Packed(2, Index(bad)), Packed(3, 1))));
        Damaged(bad => Objects(L(3, V(1, 1), Packed(2, 1), Packed(3, Index(bad)))));
        Damaged(bad => Objects(L(1, S(1, 1), S(8, 0), S(9, 0), Packed(2, 1), Packed(3, Index(bad)))));
        Damaged(bad => Objects(L(2, Signed(1, 1), Signed(8, 0), Signed(9, 0), Packed(10, 1, Index(bad), 0))));
        Damaged(bad => Objects(L(4, V(1, 1), Packed(8, Index(bad)), Signed(9, 1), Packed(10, 0))));
        Damaged(bad => Objects(L(4, V(1, 1), Packed(8, bad ? ulong.MaxValue : 3), Signed(9, 1), Packed(10, 0))));
    }

    [Fact]
    public void RefusesAStringThatIsNotUtf8()
    {
        Damaged(bad => Block(
            L(1, Str(1, ""), L(1, [bad ? (byte)0xFF : (byte)'a'])),
            Group(L(3, V(1, 1), Packed(2, 1), Packed(3, 1)))));
    }

    [Fact]
    public void RefusesListsOfDifferentLength()
    {
        Damaged(bad => Objects(L(3, V(1, 1), Packed(2, 1, 1), bad ? Packed(3, 2) : Packed(3, 2, 2))));
        Damaged(bad => Objects(L(4, V(1, 1), bad ? Packed(2, 1) : [])));
        Damaged(bad => Objects(L(1, S(1, 1), S(8, 0), S(9, 0), bad ? Packed(3, 1) : [])));

        byte[] Dense(int ids, int lats, int lons) => Objects(L(2,
            Signed(1, new long[ids]), Signed(8, new long[lats]), Signed(9, new long[lons])));
        Damaged(bad => Dense(bad ? 1 : 2, 2, 2));
        Damaged(bad => Dense(2, bad ? 1 : 2, 2));
        Damaged(bad => Dense(2, 2, bad ? 3 : 2));

        byte[] Tags(params ulong[] list) => Objects(L(2, Signed(1, 1, 1), Signed(8, 0, 0), Signed(9, 0, 0), Packed(10, list)));
        Damaged(bad => bad ? Tags(1, 2, 0) : Tags(1, 2, 0, 0));
        Damaged(bad => bad ? Tags(0, 0, 0) : Tags(0, 0));
        Damaged(bad => bad ? Tags(0, 1, 2) : Tags(0, 1, 2, 0));
        Damaged(bad => bad ? Tags(1, 0, 0) : Tags(1, 2, 0, 0));
        Damaged(bad => bad ? Tags(0, 1) : Tags(0, 0));
        Damaged(bad => Objects(L(2, bad ? Packed(10, 0) : [])));

        byte[] Members(int roles, int ids, int types) => Objects(L(4,
            V(1, 1), Packed(8, new ulong[roles]), Signed(9, new long[ids]), Packed(10, new ulong[types])));
        Damaged(bad => Members(bad ? 1 : 2, 2, 2));
        Damaged(bad => Members(2, bad ? 1 : 2, 2));
        Damaged(bad => Members(2, 2, bad ? 3 : 2));
    }

    [Fact]
    public void RefusesAnUnknownMemberType()
    {
        Damaged(bad => Objects(L(4, V(1, 1), Packed(8, 0), Signed(9, 1), Packed(10, bad ? 3UL : 2UL))));
    }

    [Fact]
    public void RefusesSumsThatOverflow()
    {
        long Step(bool bad) => bad ? 1 : 0;
        Damaged(bad => Objects(L(2, Signed(1, long.MaxValue, Step(bad)), Signed(8, 0, 0), Signed(9, 0, 0))));
        Damaged(bad => Objects(L(2, Signed(1, long.MinValue, -Step(bad)), Signed(8, 0, 0), Signed(9, 0, 0))));
        Damaged(bad => Objects(L(3, V(1, 1), Signed(8, long.MaxValue, Step(bad)))));
        Damaged(bad => Objects(L(4, V(1, 1), Packed(8, 0, 0), Signed(9, long.MaxValue, Step(bad)), Packed(10, 0, 0))));
        // A sum of coordinate differences that would wrap round to a harmless value.
        Damaged(bad => Objects(L(2,
            Signed(1, 1, 1, 1),
            Signed(8, 1, bad ? long.MaxValue : 1, bad ? long.MaxValue : -1),
            Signed(9, 0, 0, 0))));
        // granularity * value and offset + product.
        Damaged(bad => Block(Table(""), Group(Node(bad ? long.MaxValue / 50 : 1))));
        Damaged(bad => Block(Table(""), Group(Node(1)), V(19, bad ? (ulong)long.MaxValue : 0)));
    }

    [Fact]
    public void RefusesCoordinatesOutOfRange()
    {
        Damaged(bad => Objects(Node(lat: 900_000_000 + (bad ? 1 : 0))));
        Damaged(bad => Objects(Node(lat: -900_000_000 - (bad ? 1 : 0))));
        Damaged(bad => Objects(Node(lon: 1_800_000_000 + (bad ? 1 : 0))));
        Damaged(bad => Objects(Node(lon: -1_800_000_000 - (bad ? 1 : 0))));
        Damaged(bad => Objects(L(2, Signed(1, 1), Signed(8, 900_000_000 + (bad ? 1 : 0)), Signed(9, 0))));
        Assert.Equal(90.0, ((OsmNode)PbfReader.ReadAll(Objects(Node(lat: 900_000_000)))[0]).Latitude);
    }

    [Theory]
    [InlineData(1, 180_000_000_000)]
    [InlineData(2, 180_000_000_000)]
    [InlineData(3, 90_000_000_000)]
    [InlineData(4, 90_000_000_000)]
    public void RefusesABoxOutOfRangeOrWithoutASide(int side, long limit)
    {
        byte[] Box(long value, bool leaveOut) => Header(L(1,
            [.. Enumerable.Range(1, 4).Where(i => !(leaveOut && i == side)).Select(i => S(i, i == side ? value : 0))]));

        Damaged(bad => Box(limit + (bad ? 1 : 0), false));
        Damaged(bad => Box(-limit - (bad ? 1 : 0), false));
        Damaged(bad => Box(0, bad));
    }

    [Fact]
    public void RefusesAMissingStringTableOrRequiredField()
    {
        Damaged(bad => Block(bad ? [] : Table("")));
        Damaged(bad => Block(bad ? [] : Table(""), Group(L(3, V(1, 1)))));
        Damaged(bad => Objects(L(1, bad ? [] : S(1, 1), S(8, 0), S(9, 0))));
        Damaged(bad => Objects(L(1, S(1, 1), bad ? [] : S(8, 0), S(9, 0))));
        Damaged(bad => Objects(L(1, S(1, 1), S(8, 0), bad ? [] : S(9, 0))));
        Damaged(bad => Objects(L(3, bad ? [] : V(1, 1))));
        Damaged(bad => Objects(L(4, bad ? [] : V(1, 1))));
        Damaged(bad => Block(Table(""), V(17, bad ? 0UL : 1UL)));
        Damaged(bad => Block(Table(""), V(17, bad ? ulong.MaxValue : 1UL)));
    }

    private sealed class FailingStream(byte[] data, long failAt) : MemoryStream(data)
    {
        public override int Read(Span<byte> buffer) =>
            Position >= failAt ? throw new IOException("disk") : base.Read(buffer);

        public override int Read(byte[] buffer, int offset, int count) =>
            Position >= failAt ? throw new IOException("disk") : base.Read(buffer, offset, count);
    }

    [Fact]
    public void AFailureOfTheStreamPassesThrough()
    {
        byte[] file = Samples.ByHand();
        using var atStart = new FailingStream(file, 0);
        Assert.Equal("disk", Assert.Throws<IOException>(() => new PbfReader(atStart)).Message);

        using var later = new FailingStream(file, 60);
        var reader = new PbfReader(later);
        Assert.Equal("disk", Assert.Throws<IOException>(() => reader.Read(true, true, true).Count()).Message);

        using var never = new FailingStream(file, file.Length);
        Assert.Equal(4, new PbfReader(never).Read(true, true, true).Count());
    }

    private sealed class TrickleStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(1, buffer.Length)]);

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(1, count));
    }

    [Fact]
    public void AStreamThatGivesFewBytesAtATimeIsReadInFull()
    {
        using var stream = new TrickleStream(Samples.ByHand());

        Assert.Equal(Samples.ByHandObjects, Show.All(new PbfReader(stream).Read(true, true, true)));
    }

    [Fact]
    public async Task ChangingAnyByteGivesObjectsOrOneOfTheTwoExceptions()
    {
        byte[][] files =
        [
            Samples.ByHand(),
            Samples.Varied(),
            One(
                L(1, S(1, 1), Packed(2, 1), Packed(3, 2), S(8, 5), S(9, 5)),
                L(2, Signed(1, 4, 1), Signed(8, 1, 1), Signed(9, 2, 2), Packed(10, 1, 2, 0, 0)),
                L(3, V(1, 3), Signed(8, 4, 5)),
                L(4, V(1, 5), Packed(8, 3), Signed(9, 6), Packed(10, 1))),
        ];

        Task sweep = Task.Run(
            () =>
            {
                foreach (byte[] file in files)
                {
                    for (int at = 0; at < file.Length; at++)
                    {
                        byte old = file[at];
                        byte[] values =
                        [
                            0, 1, 2, 3, 4, 5, 8, 0x0A, 0x12, 0x7F, 0x80, 0x81, 0xFE, 0xFF,
                            (byte)(old + 1), (byte)(old - 1), (byte)(old ^ 0x80), (byte)(old ^ 0x04),
                        ];
                        foreach (byte value in values)
                        {
                            var changed = (byte[])file.Clone();
                            changed[at] = value;
                            long before = GC.GetAllocatedBytesForCurrentThread();
                            try
                            {
                                PbfReader.ReadAll(changed);
                            }
                            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                            {
                            }
                            catch (Exception error)
                            {
                                Assert.Fail($"Byte {at} as {value}: {error}");
                            }

                            long used = GC.GetAllocatedBytesForCurrentThread() - before;
                            Assert.True(used < 1024 * 1024, $"Byte {at} as {value} took {used} bytes.");
                        }
                    }
                }
            },
            TestContext.Current.CancellationToken);

        await sweep.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }
}
