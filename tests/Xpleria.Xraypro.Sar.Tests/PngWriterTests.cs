using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Output;
using Xpleria.Xraypro.Sar.Tests.Imaging;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>PNG files, read back by a reader that shares no code with the writer.</summary>
public sealed class PngWriterTests
{
    private const string Owner = "© Geobasisdaten Müller, 地図";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static SarRequest Request(GeoQuad? polygon = null)
    {
        var target = new GeoPoint(50, 9);
        GeoPoint below = Geodesy.From(target, 270, 3000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = target, SwathWidthMetres = 60 }, radar, 0).Value;
        if (polygon is GeoQuad quad)
        {
            // In the series of the scene's place, because the polygon has another centre.
            area = RequestConvention.Default.ToSarArea(new SarInputs { Polygon = quad }, area.Series).Value;
        }

        return new SarRequest { Area = area, PixelSpacingMetres = 0.5 };
    }

    private static GeoQuad Slanted()
    {
        GeoPoint On(double azimuth, double distance) => Geodesy.From(new GeoPoint(50, 9), azimuth, distance).Point;
        return new GeoQuad(On(0, 40), On(80, 35), On(190, 38), On(260, 30));
    }

    /// <summary>A box on level ground, with a credit.</summary>
    private static SarImager Imager()
    {
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(-500, -500, 500, 3, 3), new float[9], new VerticalDatum("test")),
            Credits = new CreditSet([new DataCredit
            {
                SourceId = "ground", AttributionText = Owner, ChangeNote = "resampled", LicenceName = "Test licence 2.0",
                LicenceUrl = new Uri("https://example.org/licence"), DatasetUrl = new Uri("https://example.org/data"),
                DatasetVersion = "2026-05", Duties = LicenceDuties.Attribution | LicenceDuties.NoteChanges,
            }]),
        };
        parts.Solids.Add(LineTracerTests.Box(-10, 0, -10, 10, 12));
        return new SarImager(new FixedSceneSource(Scene.Create(parts)));
    }

    private sealed record Png(int Rows, int Columns, int Bits, int[] Greys, bool ZeroIsTransparent, Dictionary<string, string> Texts);

    private static Png Read(byte[] file)
    {
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], file[..8]);
        var texts = new Dictionary<string, string>();
        using var packed = new MemoryStream();
        (int rows, int columns, int bits, bool transparent, string last) = (0, 0, 0, false, "");
        for (int at = 8; at < file.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            string type = Encoding.ASCII.GetString(file, at + 4, 4);
            ReadOnlySpan<byte> data = file.AsSpan(at + 8, length);
            Assert.Equal(Crc(file.AsSpan(at + 4, length + 4)), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8 + length)));
            Assert.Equal(at == 8, type == "IHDR");
            switch (type)
            {
                case "IHDR":
                    (columns, rows, bits) = (BinaryPrimitives.ReadInt32BigEndian(data), BinaryPrimitives.ReadInt32BigEndian(data[4..]), data[8]);
                    Assert.Equal([0, 0, 0, 0], data[9..].ToArray());
                    break;
                case "tRNS":
                    Assert.Equal(0, packed.Length);
                    Assert.Equal([0, 0], data.ToArray());
                    transparent = true;
                    break;
                case "iTXt":
                    int end = data.IndexOf((byte)0);
                    Assert.Equal([0, 0, 0, 0], data.Slice(end + 1, 4).ToArray());
                    texts.Add(Encoding.Latin1.GetString(data[..end]), Encoding.UTF8.GetString(data[(end + 5)..]));
                    break;
                case "IDAT":
                    packed.Write(data);
                    break;
                default:
                    Assert.Equal("IEND", type);
                    break;
            }

            last = type;
            at += length + 12;
        }

        Assert.Equal("IEND", last);
        packed.Position = 0;
        using var unpacked = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionMode.Decompress))
        {
            zlib.CopyTo(unpacked);
        }

        byte[] raw = unpacked.ToArray();
        int size = bits / 8;
        int line = 1 + (columns * size);
        Assert.Equal(rows * line, raw.Length);
        var greys = new int[rows * columns];
        for (int row = 0; row < rows; row++)
        {
            Span<byte> bytes = raw.AsSpan(row * line, line);
            Assert.Equal(1, bytes[0]);
            for (int i = 1 + size; i < line; i++)
            {
                bytes[i] += bytes[i - size];
            }

            for (int column = 0; column < columns; column++)
            {
                greys[(row * columns) + column] = size == 1
                    ? bytes[1 + column]
                    : BinaryPrimitives.ReadUInt16BigEndian(bytes[(1 + (2 * column))..]);
            }
        }

        return new Png(rows, columns, bits, greys, transparent, texts);
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) * 0xEDB88320);
            }
        }

        return ~crc;
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task EveryPixelHasItsGrey(bool sixteen, bool transparent)
    {
        SarImage image = await Imager().RenderAsync(Request(Slanted()), Token);
        using var stream = new MemoryStream();
        await PngWriter.WriteAsync(image, stream, new PngOptions { SixteenBits = sixteen, TransparentOutside = transparent }, Token);
        Png png = Read(stream.ToArray());
        Assert.Equal((image.Grid.Rows, image.Grid.Columns, sixteen ? 16 : 8), (png.Rows, png.Columns, png.Bits));
        Assert.Equal(transparent, png.ZeroIsTransparent);
        int greatest = sixteen ? 65535 : 255;
        int outside = 0;
        for (int i = 0; i < png.Greys.Length; i++)
        {
            if (image.Mask.Span[i] == (byte)SarPixelState.Outside)
            {
                outside++;
                Assert.Equal(0, png.Greys[i]);
                continue;
            }

            double decibels = 10 * Math.Log10(image.Intensity.Span[i]);
            double expected = Math.Clamp((decibels + 30) / 30, 0, 1) * greatest;
            Assert.InRange(png.Greys[i], Math.Max(transparent ? 1 : 0, expected - 0.51), Math.Max(1, expected + 0.51));
        }

        Assert.InRange(outside, 100, png.Greys.Length - 100);
    }

    [Fact]
    public async Task TheCreditsAreInTheFile()
    {
        using var stream = new MemoryStream();
        ProductInfo info = await Imager().RenderAsync(Request(), new PngWriter(stream), Token);
        Png png = Read(stream.ToArray());
        Assert.Equal(info.Credits.ToDisplayText(), png.Texts["Copyright"]);
        Assert.Contains(Owner, png.Texts["Copyright"], StringComparison.Ordinal);
        foreach (string part in new[] { Owner, "resampled", "Test licence 2.0", "https://example.org/licence", "https://example.org/data", "2026-05" })
        {
            Assert.Contains(part, png.Texts["Source"], StringComparison.Ordinal);
        }

        Assert.Contains("Synthetic", png.Texts["Description"], StringComparison.Ordinal);
        Assert.EndsWith(info.LibraryVersion, png.Texts["Software"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWriterForRowsAndAnImageInMemoryGiveTheSameFile()
    {
        using var rows = new MemoryStream();
        using var whole = new MemoryStream();
        await Imager().RenderAsync(Request(), new PngWriter(rows), Token);
        await PngWriter.WriteAsync(await Imager().RenderAsync(Request(), Token), whole, ct: Token);
        Assert.Equal(Read(rows.ToArray()).Greys, Read(whole.ToArray()).Greys);
        Assert.True(rows.CanWrite);
    }

    [Fact]
    public async Task ABrokenOffImageClosesThePackerAndWritesNothingMore()
    {
        SarImage image = await Imager().RenderAsync(Request(), Token);
        using var stream = new MemoryStream();
        var writer = new PngWriter(stream);
        await writer.AbortAsync(new IOException("Before the beginning."));
        await writer.BeginAsync(
            new SarImageHeader
            {
                Placement = image.Placement, Grid = image.Grid, Credits = image.Info.Credits, Notices = image.Info.Notices,
            },
            Token);
        ReadOnlyMemory<float> row = image.Intensity[..image.Grid.Columns];
        ReadOnlyMemory<byte> mask = image.Mask[..image.Grid.Columns];
        await writer.WriteRowsAsync(0, row, mask, Token);
        long written = stream.Length;
        await writer.AbortAsync(new IOException("The image failed."));
        Assert.Equal(written, stream.Length);
        Assert.True(stream.CanWrite);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await writer.WriteRowsAsync(1, row, mask, Token));
    }

    [Fact]
    public async Task AWriterServesOneImageAndRefusesLimitsOutOfOrder()
    {
        using var stream = new MemoryStream();
        var writer = new PngWriter(stream);
        await Imager().RenderAsync(Request(), writer, Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Imager().RenderAsync(Request(), writer, Token));
        Assert.Throws<InvalidRequestException>(() => new PngWriter(stream, new PngOptions { LowestDecibels = 0 }));
        Assert.Throws<InvalidRequestException>(() => new PngWriter(stream, new PngOptions { HighestDecibels = double.NaN }));
    }
}
