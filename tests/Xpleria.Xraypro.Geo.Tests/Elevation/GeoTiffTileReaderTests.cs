using System.Runtime.CompilerServices;
using BitMiracle.LibTiff.Classic;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

public sealed class GeoTiffTileReaderTests
{
    // The reader registers the GeoTIFF tags with the library. A file written before that lacks them,
    // so the outcome would depend on which test ran first.
    static GeoTiffTileReaderTests() => RuntimeHelpers.RunClassConstructor(typeof(GeoTiffTileReader).TypeHandle);

    [Fact]
    public void MissingFileIsUnavailable()
    {
        Assert.Throws<DataUnavailableException>(() => GeoTiffTileReader.Read("missing-elevation.tif"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ReadsRasterAndNoData(bool tiledFloat, bool point)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tif");
        try
        {
            using (Tiff tiff = Tiff.Open(path, "w"))
            {
                tiff.SetField(TiffTag.IMAGEWIDTH, 3);
                tiff.SetField(TiffTag.IMAGELENGTH, 2);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                tiff.SetField(TiffTag.BITSPERSAMPLE, tiledFloat ? 32 : 16);
                tiff.SetField(TiffTag.SAMPLEFORMAT, tiledFloat ? SampleFormat.IEEEFP : SampleFormat.INT);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISBLACK);
                tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
                tiff.SetField((TiffTag)33550, 3, new double[] { 0.1, 0.2, 0 });
                tiff.SetField((TiffTag)33922, 6, new double[] { 0, 0, 0, 9, 48, 0 });
                tiff.SetField((TiffTag)34735, 12, new ushort[] { 1, 1, 0, 2, 1025, 0, 1, (ushort)(point ? 2 : 1), (ushort)(point ? 3072 : 2048), 0, 1, (ushort)(point ? 32632 : 4326) });
                tiff.SetField((TiffTag)42113, "-9999");
                if (tiledFloat)
                {
                    tiff.SetField(TiffTag.TILEWIDTH, 16);
                    tiff.SetField(TiffTag.TILELENGTH, 16);
                    tiff.SetField(TiffTag.COMPRESSION, Compression.ADOBE_DEFLATE);
                    tiff.SetField(TiffTag.PREDICTOR, Predictor.FLOATINGPOINT);
                    byte[] tile = new byte[16 * 16 * 4];
                    for (int row = 0; row < 2; row++)
                        for (int col = 0; col < 3; col++)
                            BitConverter.GetBytes(row == 0 && col == 1 ? -9999f : (float)((row * 3) + col + 1)).CopyTo(tile, ((row * 16) + col) * 4);
                    Assert.True(tiff.WriteTile(tile, 0, 0, 0, 0, 0) > 0);
                }
                else
                {
                    tiff.SetField(TiffTag.ROWSPERSTRIP, 2);
                    for (int row = 0; row < 2; row++)
                    {
                        byte[] line = new byte[6];
                        for (int col = 0; col < 3; col++)
                            BitConverter.GetBytes((short)(row == 0 && col == 1 ? -9999 : (row * 3) + col + 1)).CopyTo(line, col * 2);
                        Assert.True(tiff.WriteScanline(line, row));
                    }
                }
            }
            ElevationRaster raster = GeoTiffTileReader.Read(path);
            Assert.Equal(3, raster.Columns);
            Assert.Equal(2, raster.Rows);
            Assert.Equal(point ? 9 : 9.05, raster.SouthWestX, 8);
            Assert.Equal(point ? 47.8 : 47.7, raster.SouthWestY, 8);
            Assert.Equal(point ? 32632 : 4326, raster.EpsgCode);
            Assert.Equal(new float[] { 4, 5, 6, 1, float.NaN, 3 }, raster.Heights);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData((ushort)5773, "EGM96")]
    [InlineData((ushort)5703, "NAVD88")]
    public async Task AVerticalSystemMustBeTheDescriptorsAlsoFromTheCache(ushort code, string datum)
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using (Tiff tiff = Tiff.Open(Path.Combine(folder, "tile.tif"), "w"))
            {
                tiff.SetField(TiffTag.IMAGEWIDTH, 2);
                tiff.SetField(TiffTag.IMAGELENGTH, 1);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                tiff.SetField(TiffTag.BITSPERSAMPLE, 16);
                tiff.SetField(TiffTag.SAMPLEFORMAT, SampleFormat.INT);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISBLACK);
                tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
                tiff.SetField((TiffTag)33550, 3, new double[] { 0.1, 0.1, 0 });
                tiff.SetField((TiffTag)33922, 6, new double[] { 0, 0, 0, 9, 48, 0 });
                // GeoKeys: geographic WGS 84 and the vertical system EPSG:5773, EGM96.
                tiff.SetField((TiffTag)34735, 12, new ushort[] { 1, 1, 0, 2, 2048, 0, 1, 4326, 4096, 0, 1, code });
                Assert.True(tiff.WriteScanline(new byte[4], 0));
            }

            ElevationTileSource Open(string name) => new(folder, new ElevationDescriptor(
                new SourceDescriptor(new DataCredit
                {
                    SourceId = "v",
                    AttributionText = "Synthetic heights",
                    LicenceName = "CC0",
                    LicenceUrl = new Uri("https://example.org/licence"),
                    DatasetUrl = new Uri("https://example.org/data"),
                    DatasetVersion = "1",
                    Duties = LicenceDuties.Attribution,
                }),
                ElevationKind.Ground, ElevationCrs.Wgs84, 11_000, new VerticalDatum(name), null),
                new ElevationCacheOptions(Path.Combine(folder, "cache")));
            var area = new GeoBounds(47.99, 9, 48.01, 9.1);

            // The right datum loads and fills the cache; a wrong one is refused from that cache.
            await Open(datum).GetElevationAsync(area, 1, TestContext.Current.CancellationToken);
            var error = await Assert.ThrowsAsync<DataUnavailableException>(async () =>
                await Open("DHHN2016").GetElevationAsync(area, 1, TestContext.Current.CancellationToken));
            Assert.Contains(
                code.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void RejectsFileWithoutGeoreference()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tif");
        try
        {
            using (Tiff tiff = Tiff.Open(path, "w"))
            {
                tiff.SetField(TiffTag.IMAGEWIDTH, 1);
                tiff.SetField(TiffTag.IMAGELENGTH, 1);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                tiff.SetField(TiffTag.BITSPERSAMPLE, 16);
                tiff.SetField(TiffTag.SAMPLEFORMAT, SampleFormat.INT);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISBLACK);
                Assert.True(tiff.WriteScanline(new byte[2], 0));
            }
            Assert.Throws<DataUnavailableException>(() => GeoTiffTileReader.Read(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReadsOptionalCopernicusTile()
    {
        string? directory = Environment.GetEnvironmentVariable("XRAYPRO_DATA");
        string? path = directory is null ? null : Path.Combine(directory, "Copernicus_DSM_COG_10_N47_00_E009_00_DEM.tif");
        if (path is null || !File.Exists(path)) Assert.Skip("Copernicus test data is not available.");
        ElevationRaster raster = GeoTiffTileReader.Read(path);
        Assert.Equal(3600, raster.Columns);
        Assert.Equal(3600, raster.Rows);
        Assert.Equal(9, raster.SouthWestX, 7);
        Assert.Equal(48, raster.SouthWestY + ((raster.Rows - 1) * raster.SpacingY), 7);
        Assert.Equal(4326, raster.EpsgCode);
        int x = (int)Math.Round((9.48 - raster.SouthWestX) / raster.SpacingX);
        int y = (int)Math.Round((47.65 - raster.SouthWestY) / raster.SpacingY);
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                Assert.True(float.IsFinite(raster.Heights[((y + dy) * raster.Columns) + x + dx]));
    }
}
