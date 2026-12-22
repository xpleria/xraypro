using System.Collections.Concurrent;
using System.Text.Json;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// What is known of each file of a tile folder: where it lies and, once it has been decoded, its
/// lowest and highest height. With a cache folder it is kept in a file there.
/// </summary>
internal sealed class TileIndex(string? path)
{
    private readonly ConcurrentDictionary<string, TileEntry> _entries = new(StringComparer.Ordinal);
    private readonly Lock _file = new();
    private bool _read;
    private volatile bool _changed;

    /// <summary>The entry of a file, if the file is still the one it was made from.</summary>
    internal TileEntry? Find(string name, long length, long ticks)
    {
        Read();
        return _entries.TryGetValue(name, out TileEntry? entry) && entry.Length == length && entry.Ticks == ticks
            ? entry
            : null;
    }

    internal void Set(TileEntry entry)
    {
        _entries[entry.Name] = entry;
        _changed = true;
    }

    /// <summary>Forgets the files that are gone.</summary>
    internal void Keep(IReadOnlySet<string> names)
    {
        foreach (string name in _entries.Keys.Where(name => !names.Contains(name)))
        {
            _changed |= _entries.TryRemove(name, out _);
        }
    }

    internal void Save()
    {
        if (path is null || !_changed)
        {
            return;
        }

        lock (_file)
        {
            _changed = false;
            foreach (TileEntry other in Saved().Where(other => other.Decoded))
            {
                if (_entries.TryGetValue(other.Name, out TileEntry? own) && !own.Decoded
                    && own.Length == other.Length && own.Ticks == other.Ticks)
                {
                    _entries.TryUpdate(other.Name, other, own);
                }
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string partial = path + "." + Path.GetRandomFileName();
                File.WriteAllText(partial, JsonSerializer.Serialize(_entries.Values.OrderBy(e => e.Name, StringComparer.Ordinal)));

                // Whole or not at all.
                File.Move(partial, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The index only saves work; without it the files are read again.
                _changed = true;
            }
        }
    }

    private void Read()
    {
        lock (_file)
        {
            if (_read)
            {
                return;
            }

            _read = true;
            foreach (TileEntry entry in Saved())
            {
                _entries[entry.Name] = entry;
            }
        }
    }

    private TileEntry[] Saved()
    {
        if (path is null || !File.Exists(path))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<TileEntry[]>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}

/// <summary>One file; the heights are null until it has been decoded, and for a tile without data.</summary>
internal sealed record TileEntry(
    string Name, long Length, long Ticks, double West, double South, double SpacingX, double SpacingY,
    int Columns, int Rows, int? Epsg, int? VerticalEpsg, bool Decoded = false, float? Lowest = null, float? Highest = null)
{
    internal static TileEntry Of(string name, long length, long ticks, ElevationRaster raster) =>
        new TileEntry(
            name, length, ticks, raster.SouthWestX, raster.SouthWestY, raster.SpacingX, raster.SpacingY,
            raster.Columns, raster.Rows, raster.EpsgCode, raster.VerticalEpsgCode).With(raster.Heights);

    internal TileEntry With(float[] heights)
    {
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        foreach (float height in heights)
        {
            if (float.IsFinite(height))
            {
                (low, high) = (Math.Min(low, height), Math.Max(high, height));
            }
        }

        return this with { Decoded = true, Lowest = low <= high ? low : null, Highest = low <= high ? high : null };
    }
}
