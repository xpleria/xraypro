using System.Runtime.InteropServices;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>A decoded tile in binary form, for the cache folder.</summary>
internal static class TileFile
{
    private const uint Magic = 0x32545845; // "EXT2"

    internal static void Write(string path, ElevationRaster raster)
    {
        string partial = path + "." + Path.GetRandomFileName();
        using (var writer = new BinaryWriter(File.Create(partial)))
        {
            writer.Write(Magic);
            writer.Write(raster.Columns);
            writer.Write(raster.Rows);
            writer.Write(raster.SouthWestX);
            writer.Write(raster.SouthWestY);
            writer.Write(raster.SpacingX);
            writer.Write(raster.SpacingY);
            writer.Write(raster.EpsgCode ?? 0);
            writer.Write(raster.VerticalEpsgCode ?? 0);
            writer.Write(MemoryMarshal.AsBytes<float>(raster.Heights));
        }

        // Whole or not at all.
        File.Move(partial, path, overwrite: true);
    }

    /// <summary>Null if the file is not a whole tile; it is then decoded again.</summary>
    internal static ElevationRaster? Read(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.BaseStream.Length < 52 || reader.ReadUInt32() != Magic)
        {
            return null;
        }

        int columns = reader.ReadInt32(), rows = reader.ReadInt32();
        double x = reader.ReadDouble(), y = reader.ReadDouble(), sx = reader.ReadDouble(), sy = reader.ReadDouble();
        int epsg = reader.ReadInt32(), vertical = reader.ReadInt32();
        if (columns < 1 || rows < 1 || reader.BaseStream.Length != 52 + (4L * columns * rows))
        {
            return null;
        }

        var heights = new float[columns * rows];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(heights.AsSpan()));
        return new ElevationRaster(columns, rows, x, y, sx, sy, heights, epsg == 0 ? null : epsg, vertical == 0 ? null : vertical);
    }
}
