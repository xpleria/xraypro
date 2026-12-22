using System.Globalization;
using BitMiracle.LibTiff.Classic;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>Reads a georeferenced, single-band elevation TIFF.</summary>
internal static class GeoTiffTileReader
{
    private static readonly Tiff.TiffExtendProc? PreviousExtender;
    private static readonly TiffFieldInfo[] Fields =
    [
        new((TiffTag)33550, -1, -1, TiffType.DOUBLE, FieldBit.Custom, true, true, "ModelPixelScale"),
        new((TiffTag)33922, -1, -1, TiffType.DOUBLE, FieldBit.Custom, true, true, "ModelTiepoint"),
        new((TiffTag)34735, -1, -1, TiffType.SHORT, FieldBit.Custom, true, true, "GeoKeyDirectory"),
        new((TiffTag)34736, -1, -1, TiffType.DOUBLE, FieldBit.Custom, true, true, "GeoDoubleParams"),
        new((TiffTag)34737, -1, -1, TiffType.ASCII, FieldBit.Custom, true, false, "GeoAsciiParams"),
        new((TiffTag)42113, -1, -1, TiffType.ASCII, FieldBit.Custom, true, false, "GDAL_NODATA"),
    ];

    static GeoTiffTileReader() => PreviousExtender = Tiff.SetTagExtender(ExtendTags);

    private static void ExtendTags(Tiff tiff)
    {
        PreviousExtender?.Invoke(tiff);
        tiff.MergeFieldInfo(Fields, Fields.Length);
    }

    /// <summary>Reads the first image, placing its southernmost row first.</summary>
    internal static ElevationRaster Read(string path) => Read(path, heightsToo: true);

    /// <summary>Extent, lattice and systems as the header states them; the heights are left out.</summary>
    internal static ElevationRaster ReadHeader(string path) => Read(path, heightsToo: false);

    private static ElevationRaster Read(string path, bool heightsToo)
    {
        try
        {
            if (!File.Exists(path)) throw new InvalidDataException("TIFF does not exist.");
            using Tiff tiff = Tiff.Open(path, "r") ?? throw new InvalidDataException("Cannot open TIFF.");
            int width = tiff.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
            int height = tiff.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
            int bits = tiff.GetFieldDefaulted(TiffTag.BITSPERSAMPLE)[0].ToInt();
            int samples = tiff.GetFieldDefaulted(TiffTag.SAMPLESPERPIXEL)[0].ToInt();
            int format = tiff.GetFieldDefaulted(TiffTag.SAMPLEFORMAT)[0].ToInt();
            if (width <= 0 || height <= 0 || samples != 1 || !((bits == 32 && format == 3) || (bits == 16 && format == 2)))
                throw new InvalidDataException("Expected single-band float32 or signed int16 data.");
            double[] scale = tiff.GetField((TiffTag)33550)?[1].ToDoubleArray() ?? throw new InvalidDataException("Missing pixel scale.");
            double[] tie = tiff.GetField((TiffTag)33922)?[1].ToDoubleArray() ?? throw new InvalidDataException("Missing tiepoint.");
            if (scale.Length < 2 || tie.Length < 6 || !double.IsFinite(scale[0]) || !double.IsFinite(scale[1]) || scale[0] <= 0 || scale[1] <= 0 || !double.IsFinite(tie[0]) || !double.IsFinite(tie[1]) || !double.IsFinite(tie[3]) || !double.IsFinite(tie[4]))
                throw new InvalidDataException("Invalid georeference.");
            bool area = true;
            int? epsg = null;
            int? vertical = null;
            ushort[]? keys = tiff.GetField((TiffTag)34735)?[1].ToUShortArray();
            if (keys is not null)
            {
                if (keys.Length < 4 || keys.Length < 4 + (keys[3] * 4))
                    throw new InvalidDataException("Invalid GeoKey directory.");
                for (int i = 4; i < 4 + (keys[3] * 4); i += 4)
                {
                    if (keys[i + 1] != 0 || keys[i + 2] != 1) continue;
                    if (keys[i] == 4096 && keys[i + 3] != 32767) vertical = keys[i + 3];
                    if (keys[i] == 1025) area = keys[i + 3] != 2;
                    if ((keys[i] == 2048 || keys[i] == 3072) && keys[i + 3] != 32767)
                    {
                        if (keys[i] == 3072 || epsg is null) epsg = keys[i + 3];
                    }
                }
            }
            float? noData = null;
            string? noDataText = tiff.GetField((TiffTag)42113)?[0].ToString();
            if (noDataText is not null && float.TryParse(noDataText.TrimEnd('\0'), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)) noData = parsed;
            double shift = area ? 0.5 : 0;
            double west = tie[3] + ((shift - tie[0]) * scale[0]);
            double south = tie[4] - (((height - 1 + shift) - tie[1]) * scale[1]);
            if (!heightsToo)
                return new ElevationRaster(width, height, west, south, scale[0], scale[1], [], epsg, vertical);
            int bytes = bits / 8;
            float[] heights = new float[checked(width * height)];
            void Copy(byte[] buffer, int offset, int x, int y)
            {
                float value = bits == 32 ? BitConverter.ToSingle(buffer, offset) : BitConverter.ToInt16(buffer, offset);
                heights[((height - 1 - y) * width) + x] = noData.HasValue && value.Equals(noData.Value) ? float.NaN : value;
            }
            if (tiff.IsTiled())
            {
                int tileWidth = tiff.GetField(TiffTag.TILEWIDTH)[0].ToInt();
                int tileHeight = tiff.GetField(TiffTag.TILELENGTH)[0].ToInt();
                byte[] buffer = new byte[tiff.TileSize()];
                for (int y = 0; y < height; y += tileHeight)
                    for (int x = 0; x < width; x += tileWidth)
                    {
                        if (tiff.ReadTile(buffer, 0, x, y, 0, 0) < 0) throw new InvalidDataException("Cannot read TIFF tile.");
                        for (int row = 0; row < Math.Min(tileHeight, height - y); row++)
                            for (int col = 0; col < Math.Min(tileWidth, width - x); col++)
                                Copy(buffer, ((row * tileWidth) + col) * bytes, x + col, y + row);
                    }
            }
            else
            {
                byte[] buffer = new byte[tiff.ScanlineSize()];
                for (int y = 0; y < height; y++)
                {
                    if (!tiff.ReadScanline(buffer, y)) throw new InvalidDataException("Cannot read TIFF scanline.");
                    for (int x = 0; x < width; x++) Copy(buffer, x * bytes, x, y);
                }
            }
            return new ElevationRaster(width, height, west, south, scale[0], scale[1], heights, epsg, vertical);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            throw new DataUnavailableException("GeoTIFF", "Elevation tile cannot be read.", false, ex);
        }
    }
}
