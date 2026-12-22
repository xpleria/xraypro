using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

// The lowest and highest cell of fixed blocks of each file, found once and kept beside the decoded tiles.
public sealed partial class ElevationTileSource : IElevationExtentSource
{
    private const int ExtentVersion = 1;
    private const double BlockMetres = 1000;

    private readonly Dictionary<string, Blocks> _extremes = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public async ValueTask<ElevationExtent?> GetExtentAsync(GeoBounds bounds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Index index = await IndexAsync(ct).ConfigureAwait(false);
        var plane = new SourcePlane(Descriptor.Crs);
        (double west, double south, double east, double north) = plane.Envelope(bounds);
        float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
        foreach (Tile tile in index.Tiles)
        {
            double x = tile.West;
            if (Descriptor.Crs.UtmZone == 0)
            {
                x += Math.Round((west - x) / 360) * 360;
            }

            // In samples of the tile, with one more on each side, so that a block of averaged cells is covered.
            long left = (long)Math.Floor((west - x) / tile.SpacingX) - 1;
            long right = (long)Math.Ceiling((east - x) / tile.SpacingX) + 1;
            long bottom = (long)Math.Floor((south - tile.South) / tile.SpacingY) - 1;
            long top = (long)Math.Ceiling((north - tile.South) / tile.SpacingY) + 1;
            if (right < 0 || top < 0 || left >= tile.Columns || bottom >= tile.Rows)
            {
                continue;
            }

            Blocks blocks = await BlocksAsync(tile, ct).ConfigureAwait(false);
            int lastColumn = (int)Math.Min(right, tile.Columns - 1) / blocks.Size;
            int lastRow = (int)Math.Min(top, tile.Rows - 1) / blocks.Size;
            for (int row = (int)Math.Max(bottom, 0) / blocks.Size; row <= lastRow; row++)
            {
                for (int column = (int)Math.Max(left, 0) / blocks.Size; column <= lastColumn; column++)
                {
                    int at = 2 * ((row * blocks.Columns) + column);
                    lowest = Math.Min(lowest, blocks.Values[at]);
                    highest = Math.Max(highest, blocks.Values[at + 1]);
                }
            }
        }

        _known.Save();
        return lowest <= highest ? new ElevationExtent(lowest, highest) : null;
    }

    private async ValueTask<Blocks> BlocksAsync(Tile tile, CancellationToken ct)
    {
        // The same file, size and time that the level store goes by.
        string name = string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"{tile.Path}|{tile.Length}|{tile.Changed.Ticks}");
        lock (_gate)
        {
            if (_extremes.TryGetValue(name, out Blocks? held))
            {
                return held;
            }
        }

        double metres = tile.SpacingY * (Descriptor.Crs.UtmZone == 0 ? SourcePlane.MetresPerDegree : 1);
        int size = (int)Math.Clamp(Math.Round(BlockMetres / metres), 1, 1 << 20);
        int columns = (tile.Columns + size - 1) / size, rows = (tile.Rows + size - 1) / size;
        string? path = CachePath(tile.Path) is { } cached ? Path.ChangeExtension(cached, ".extent") : null;
        Blocks? blocks = path is null ? null : ReadBlocks(path, size, columns, rows);
        if (blocks is null)
        {
            ElevationRaster raster = await RasterAsync(tile, ct).ConfigureAwait(false);
            var values = new float[2 * columns * rows];
            for (int i = 0; i < values.Length; i += 2)
            {
                values[i] = float.PositiveInfinity;
                values[i + 1] = float.NegativeInfinity;
            }

            for (int row = 0; row < tile.Rows; row++)
            {
                for (int column = 0; column < tile.Columns; column++)
                {
                    float height = raster.Heights[(row * tile.Columns) + column];
                    if (float.IsFinite(height))
                    {
                        int at = 2 * (((row / size) * columns) + (column / size));
                        values[at] = Math.Min(values[at], height);
                        values[at + 1] = Math.Max(values[at + 1], height);
                    }
                }
            }

            blocks = new Blocks(size, columns, values);
            if (path is not null)
            {
                WriteBlocks(path, blocks);
            }
        }

        lock (_gate)
        {
            _extremes[name] = blocks;
        }

        return blocks;
    }

    // A file that cannot be read, or that does not fit, counts as absent.
    private static Blocks? ReadBlocks(string path, int size, int columns, int rows)
    {
        try
        {
            using var from = new BinaryReader(File.OpenRead(path));
            if (from.BaseStream.Length != 8 + (8L * columns * rows)
                || from.ReadInt32() != ExtentVersion || from.ReadInt32() != size)
            {
                return null;
            }

            var values = new float[2 * columns * rows];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = from.ReadSingle();
            }

            return new Blocks(size, columns, values);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteBlocks(string path, Blocks blocks)
    {
        string beside = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var into = new BinaryWriter(File.Create(beside)))
            {
                into.Write(ExtentVersion);
                into.Write(blocks.Size);
                foreach (float value in blocks.Values)
                {
                    into.Write(value);
                }
            }

            File.Move(beside, path, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Costs time in a later run, not a result.
        }
    }

    // Lowest and highest of each block of Size x Size samples, south row first.
    private sealed record Blocks(int Size, int Columns, float[] Values);
}
