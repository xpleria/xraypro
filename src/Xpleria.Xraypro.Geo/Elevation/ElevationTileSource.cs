using System.Text.Json;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>Where decoded tiles are kept.</summary>
/// <param name="Folder">Folder for the binary cache; without one the cache is in memory only.</param>
/// <param name="MemoryLimitBytes">Heights held in memory; the least recently used tiles are dropped.</param>
public sealed record ElevationCacheOptions(string? Folder = null, long MemoryLimitBytes = 512L * 1024 * 1024);

/// <summary>
/// A folder of GeoTIFF or XYZ tiles. All tiles lie on one lattice. A point or a whole tile that is
/// missing has no data. The folder is listed on first use; a new instance is the way to take up new data.
/// </summary>
public sealed class ElevationTileSource : IElevationSource
{
    private const int FormatVersion = 1;

    private readonly string _folder;
    private readonly ElevationCacheOptions _cache;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Load> _loading = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkedListNode<(string Path, ElevationRaster Raster)>> _held = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Path, ElevationRaster Raster)> _recent = new();
    private readonly SemaphoreSlim _indexGate = new(1, 1);
    private Tile[]? _tiles;
    private long _heldBytes;

    /// <summary>Creates a source.</summary>
    public ElevationTileSource(string folder, ElevationDescriptor descriptor, ElevationCacheOptions? cache = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Source.Credit.DatasetUrl is null)
        {
            throw new InvalidRequestException(nameof(descriptor), "a credit with its DatasetUrl is expected.");
        }

        if (descriptor.Kind is not (ElevationKind.Ground or ElevationKind.Surface))
        {
            throw new InvalidRequestException(nameof(descriptor), "a ground or a surface model is expected.");
        }

        _folder = folder;
        Descriptor = descriptor;
        _cache = cache ?? new ElevationCacheOptions();
    }

    /// <inheritdoc/>
    public ElevationDescriptor Descriptor { get; }

    /// <inheritdoc/>
    public async ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
    {
        Tile[] tiles = await IndexAsync(ct).ConfigureAwait(false);
        var plane = new SourcePlane(Descriptor.Crs);
        (double west, double south, double east, double north) = plane.Envelope(bounds);
        double sx = tiles[0].SpacingX, sy = tiles[0].SpacingY;
        double phaseX = tiles[0].West - (Math.Floor(tiles[0].West / sx) * sx);
        double phaseY = tiles[0].South - (Math.Floor(tiles[0].South / sy) * sy);

        // Whole blocks, counted from the same place for every request.
        double cell = sy * plane.MetresPerUnit(tiles[0].South).Y;
        int block = (int)Math.Clamp(Math.Floor((spacingMetres / cell) + 1e-6), 1, 4096);
        long firstColumn = FloorDivide((long)Math.Floor((west - phaseX) / sx) - block, block);
        long lastColumn = FloorDivide((long)Math.Ceiling((east - phaseX) / sx) + block, block);
        long firstRow = FloorDivide((long)Math.Floor((south - phaseY) / sy) - block, block);
        long lastRow = FloorDivide((long)Math.Ceiling((north - phaseY) / sy) + block, block);
        long columns = lastColumn - firstColumn + 1, rows = lastRow - firstRow + 1;
        if (columns * rows > 128_000_000 || columns * rows * block * block > 2_000_000_000)
        {
            throw new RequestTooLargeException("The elevation window would be too large.");
        }

        var sums = new double[columns * rows];
        var counts = new int[columns * rows];
        foreach (Tile tile in tiles)
        {
            // Lattice index of the tile's south-west sample, moved by whole turns to the window.
            double x = tile.West;
            if (Descriptor.Crs.UtmZone == 0)
            {
                x += Math.Round((west - x) / 360) * 360;
            }

            long i0 = (long)Math.Round((x - phaseX) / sx), j0 = (long)Math.Round((tile.South - phaseY) / sy);
            long left = Math.Max(i0, firstColumn * block), right = Math.Min(i0 + tile.Columns, (lastColumn + 1) * block);
            long bottom = Math.Max(j0, firstRow * block), top = Math.Min(j0 + tile.Rows, (lastRow + 1) * block);
            if (left >= right || bottom >= top)
            {
                continue;
            }

            ElevationRaster raster = await RasterAsync(tile.Path, ct).ConfigureAwait(false);
            for (long j = bottom; j < top; j++)
            {
                ct.ThrowIfCancellationRequested();
                long row = (FloorDivide(j, block) - firstRow) * columns;
                for (long i = left; i < right; i++)
                {
                    float height = raster.Heights[((j - j0) * tile.Columns) + (i - i0)];
                    if (float.IsFinite(height))
                    {
                        long at = row + FloorDivide(i, block) - firstColumn;
                        sums[at] += height;
                        counts[at]++;
                    }
                }
            }
        }

        // A block is valid if at least half of its cells are.
        var heights = new float[columns * rows];
        for (long k = 0; k < heights.Length; k++)
        {
            heights[k] = counts[k] * 2 >= block * block && counts[k] > 0 ? (float)(sums[k] / counts[k]) : float.NaN;
        }

        double offset = (block - 1) / 2.0;
        return ElevationGrid.Take(
            Descriptor,
            phaseX + (((firstColumn * block) + offset) * sx), phaseY + (((firstRow * block) + offset) * sy),
            block * sx, block * sy, (int)columns, (int)rows, heights);
    }

    private static long FloorDivide(long value, long by) => (value / by) - (value % by < 0 ? 1 : 0);

    // Extent and lattice of each file; each file is read once for this.
    private async ValueTask<Tile[]> IndexAsync(CancellationToken ct)
    {
        await _indexGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_tiles is not null)
            {
                return _tiles;
            }

            if (!Directory.Exists(_folder))
            {
                throw Unavailable("The elevation folder does not exist.");
            }

            var tiles = new List<Tile>();
            foreach (string path in Directory.EnumerateFiles(_folder)
                .Where(path => Extension(path) is ".tif" or ".tiff" or ".xyz")
                .Order(StringComparer.Ordinal))
            {
                ElevationRaster raster = await RasterAsync(path, ct).ConfigureAwait(false);
                var tile = new Tile(
                    path, raster.SouthWestX, raster.SouthWestY, raster.SpacingX, raster.SpacingY,
                    raster.Columns, raster.Rows);
                if (tiles.Count > 0 && !SameLattice(tiles[0], tile))
                {
                    throw Unavailable("The tiles of the folder do not lie on one grid.");
                }

                tiles.Add(tile);
            }

            return _tiles = tiles.Count > 0 ? [.. tiles] : throw Unavailable("The folder holds no elevation tiles.");
        }
        finally
        {
            _indexGate.Release();
        }
    }

    private static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant();

    private static bool SameLattice(Tile a, Tile b)
    {
        static bool Whole(double value) => Math.Abs(value - Math.Round(value)) < 1e-4;
        return Math.Abs((a.SpacingX / b.SpacingX) - 1) < 1e-9 && Math.Abs((a.SpacingY / b.SpacingY) - 1) < 1e-9
            && Whole((b.West - a.West) / a.SpacingX) && Whole((b.South - a.South) / a.SpacingY);
    }

    // A tile is loaded once however many requests wait; the load stops when nobody waits any more.
    private async ValueTask<ElevationRaster> RasterAsync(string path, CancellationToken ct)
    {
        Load load;
        lock (_gate)
        {
            if (_held.TryGetValue(path, out var node))
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
                return node.Value.Raster;
            }

            if (!_loading.TryGetValue(path, out load!))
            {
                var cancel = new CancellationTokenSource();
                load = new Load(cancel);
                _loading[path] = load;
                load.Task = Task.Run(() => Decode(path, cancel.Token), cancel.Token);
            }

            load.Waiting++;
        }

        try
        {
            ElevationRaster raster = await load.Task.WaitAsync(ct).ConfigureAwait(false);
            Hold(path, raster);
            return raster;
        }
        finally
        {
            lock (_gate)
            {
                if (--load.Waiting == 0 && _loading.TryGetValue(path, out Load? current) && current == load)
                {
                    _loading.Remove(path);
                    if (!load.Task.IsCompleted)
                    {
                        load.Cancel.Cancel();
                    }
                }
            }
        }
    }

    private void Hold(string path, ElevationRaster raster)
    {
        lock (_gate)
        {
            if (_held.ContainsKey(path))
            {
                return;
            }

            _held[path] = _recent.AddFirst((path, raster));
            _heldBytes += 4L * raster.Heights.Length;
            while (_heldBytes > _cache.MemoryLimitBytes && _recent.Last is { } last)
            {
                _recent.RemoveLast();
                _held.Remove(last.Value.Path);
                _heldBytes -= 4L * last.Value.Raster.Heights.Length;
            }
        }
    }

    private ElevationRaster Decode(string path, CancellationToken ct)
    {
        string? cached = CachePath(path);
        if (cached is not null && File.Exists(cached) && TileFile.Read(cached) is { } held)
        {
            return held;
        }

        ElevationRaster raster;
        if (Extension(path) == ".xyz")
        {
            using var reader = new StreamReader(path);
            raster = XyzTileReader.Read(reader, ct);
        }
        else
        {
            raster = GeoTiffTileReader.Read(path);
        }

        CheckSystem(raster.EpsgCode);
        if (cached is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);

            // The credit lies next to the data, so cached data never loses its licence.
            File.WriteAllText(cached + ".credit.json", JsonSerializer.Serialize(Descriptor.Source.Credit));
            TileFile.Write(cached, raster);
        }

        return raster;
    }

    // Source, dataset version, tile and format version; a changed file gets a new name.
    private string? CachePath(string path)
    {
        if (_cache.Folder is null)
        {
            return null;
        }

        var file = new FileInfo(path);
        string key = string.Join(
            '|', Descriptor.Source.Id, Descriptor.Source.Credit.DatasetVersion, file.Name,
            file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
            file.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Descriptor.Crs.UtmZone.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Descriptor.Crs.IsNorth ? "N" : "S");
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return Path.Combine(_cache.Folder, $"elevation-{FormatVersion}", Convert.ToHexString(hash) + ".tile");
    }

    // A file that states its system must agree with the descriptor.
    private void CheckSystem(int? epsg)
    {
        if (epsg is not int code)
        {
            return;
        }

        ElevationCrs crs = Descriptor.Crs;
        bool agrees = crs.UtmZone == 0
            ? code is 4326 or 4258
            : code == (crs.IsNorth ? 32600 : 32700) + crs.UtmZone || (crs.IsNorth && code == 25800 + crs.UtmZone);
        if (!agrees)
        {
            throw Unavailable(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"A tile states the system EPSG:{code}, which the descriptor does not name."));
        }
    }

    private DataUnavailableException Unavailable(string message) => new(Descriptor.Source.Id, message, false);

    private sealed record Tile(
        string Path, double West, double South, double SpacingX, double SpacingY, int Columns, int Rows);

    private sealed class Load(CancellationTokenSource cancel)
    {
        public CancellationTokenSource Cancel { get; } = cancel;

        public Task<ElevationRaster> Task { get; set; } = null!;

        public int Waiting { get; set; }
    }
}
