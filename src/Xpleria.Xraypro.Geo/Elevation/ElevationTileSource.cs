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
    private Task<Index>? _index;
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

    /// <summary>Threads for one request; -1 is as many as there are processors. The result is the same.</summary>
    internal int Threads { get; init; } = -1;

    /// <inheritdoc/>
    public async ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Index index = await IndexAsync(ct).ConfigureAwait(false);
        Tile[] tiles = index.Tiles;
        var plane = new SourcePlane(Descriptor.Crs);
        (double west, double south, double east, double north) = plane.Envelope(bounds);
        // A folder without tiles answers with no data, so that the next source can be tried.
        double nominal = Math.Max(spacingMetres, Descriptor.NativeSpacingMetres) / (Descriptor.Crs.UtmZone == 0 ? SourcePlane.MetresPerDegree : 1);
        double sx = tiles.Length > 0 ? tiles[0].SpacingX : nominal, sy = tiles.Length > 0 ? tiles[0].SpacingY : nominal;
        double phaseX = tiles.Length > 0 ? tiles[0].West - (Math.Floor(tiles[0].West / sx) * sx) : 0;
        double phaseY = tiles.Length > 0 ? tiles[0].South - (Math.Floor(tiles[0].South / sy) * sy) : 0;

        // Whole blocks, counted from the same place for every request.
        double cell = sy * plane.MetresPerUnit(south).Y;
        int block = tiles.Length == 0 ? 1 : (int)Math.Clamp(Math.Floor((spacingMetres / cell) + 1e-6), 1, 4096);
        if (Descriptor.Crs.UtmZone == 0)
        {
            // Blocks must be the same on both sides of the 180 degree meridian.
            long turn = (long)Math.Round(360 / sx);
            while (turn % block != 0)
            {
                block--;
            }
        }

        long firstColumn = FloorDivide((long)Math.Floor((west - phaseX) / sx) - block, block);
        long lastColumn = FloorDivide((long)Math.Ceiling((east - phaseX) / sx) + block, block);
        long firstRow = FloorDivide((long)Math.Floor((south - phaseY) / sy) - block, block);
        long lastRow = FloorDivide((long)Math.Ceiling((north - phaseY) / sy) + block, block);
        long columns = lastColumn - firstColumn + 1, rows = lastRow - firstRow + 1;
        if (columns * rows > 128_000_000 || columns * rows * block * block > 2_000_000_000)
        {
            throw new RequestTooLargeException("The elevation window would be too large.");
        }

        // Where tiles overlap, each cell counts once; the first tile by name gives it. Without blocks
        // and overlaps a cell is its one sample, and nothing has to be summed.
        bool[]? taken = index.Overlap ? new bool[checked((int)(columns * rows * block * block))] : null;
        bool direct = block == 1 && taken is null;
        double[]? sums = direct ? null : new double[columns * rows];
        int[]? counts = direct ? null : new int[columns * rows];
        var heights = new float[columns * rows];
        if (direct)
        {
            Array.Fill(heights, float.NaN);
        }

        var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Threads };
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

            ElevationRaster raster = await RasterAsync(tile, ct).ConfigureAwait(false);

            // A row of blocks is summed by one thread, so every sum keeps the order of the samples.
            Parallel.For(FloorDivide(bottom, block), FloorDivide(top - 1, block) + 1, parallel, blockRow =>
            {
                long row = (blockRow - firstRow) * columns;
                long end = Math.Min(top, (blockRow + 1) * block);
                for (long j = Math.Max(bottom, blockRow * block); j < end; j++)
                {
                    for (long i = left; i < right; i++)
                    {
                        float height = raster.Heights[((j - j0) * tile.Columns) + (i - i0)];
                        if (!float.IsFinite(height))
                        {
                            continue;
                        }

                        if (direct)
                        {
                            // Adding 0 makes -0 the 0 that a sum would give.
                            heights[row + i - firstColumn] = height + 0f;
                            continue;
                        }

                        if (taken is not null)
                        {
                            int cellAt = (int)(((j - (firstRow * block)) * columns * block) + i - (firstColumn * block));
                            if (taken[cellAt])
                            {
                                continue;
                            }

                            taken[cellAt] = true;
                        }

                        long at = row + FloorDivide(i, block) - firstColumn;
                        sums![at] += height;
                        counts![at]++;
                    }
                }
            });
        }

        // A block is valid if at least half of its cells are.
        for (long k = 0; !direct && k < heights.Length; k++)
        {
            heights[k] = counts![k] * 2 >= block * block && counts[k] > 0 ? (float)(sums![k] / counts[k]) : float.NaN;
        }

        double offset = (block - 1) / 2.0;
        return ElevationGrid.Take(
            Descriptor,
            phaseX + (((firstColumn * block) + offset) * sx), phaseY + (((firstRow * block) + offset) * sy),
            block * sx, block * sy, (int)columns, (int)rows, heights);
    }

    private static long FloorDivide(long value, long by) => (value / by) - (value % by < 0 ? 1 : 0);

    // The list is made once and runs to its end; a cancelled request only stops waiting for it.
    private async Task<Index> IndexAsync(CancellationToken ct)
    {
        Task<Index> index;
        lock (_gate)
        {
            if (_index is null || _index.IsFaulted || _index.IsCanceled)
            {
                _index = Task.Run(ListAsync, CancellationToken.None);
            }

            index = _index;
        }

        return await index.WaitAsync(ct).ConfigureAwait(false);
    }

    // Extent and lattice of each file; each file is read once for this.
    private async Task<Index> ListAsync()
    {
        if (!Directory.Exists(_folder))
        {
            throw Unavailable("The elevation folder does not exist.");
        }

        var tiles = new List<Tile>();
        bool overlap = false;
        foreach (string path in Directory.EnumerateFiles(_folder)
            .Where(path => Extension(path) is ".tif" or ".tiff" or ".xyz")
            .Order(StringComparer.Ordinal))
        {
            var file = new FileInfo(path);
            var found = new Tile(path, file.Length, file.LastWriteTimeUtc, 0, 0, 0, 0, 0, 0);
            ElevationRaster raster = await RasterAsync(found, CancellationToken.None).ConfigureAwait(false);
            Tile tile = found with
            {
                West = raster.SouthWestX,
                South = raster.SouthWestY,
                SpacingX = raster.SpacingX,
                SpacingY = raster.SpacingY,
                Columns = raster.Columns,
                Rows = raster.Rows,
            };
            if (tiles.Count > 0 && !SameLattice(tiles[0], tile))
            {
                throw Unavailable("The tiles of the folder do not lie on one grid.");
            }

            overlap |= tiles.Exists(other => Overlaps(other, tile)
                || (Descriptor.Crs.UtmZone == 0
                    && (Overlaps(other, tile with { West = tile.West + 360 })
                        || Overlaps(other, tile with { West = tile.West - 360 }))));
            tiles.Add(tile);
        }

        return new Index([.. tiles], overlap);
    }

    private static bool Overlaps(Tile a, Tile b)
    {
        static bool Spans(double a, int countA, double b, int countB, double spacing) =>
            b < a + ((countA - 0.5) * spacing) && a < b + ((countB - 0.5) * spacing);
        return Spans(a.West, a.Columns, b.West, b.Columns, a.SpacingX)
            && Spans(a.South, a.Rows, b.South, b.Rows, a.SpacingY);
    }

    private static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant();

    private static bool SameLattice(Tile a, Tile b)
    {
        static bool Whole(double value) => Math.Abs(value - Math.Round(value)) < 1e-4;
        return Math.Abs((a.SpacingX / b.SpacingX) - 1) < 1e-7 && Math.Abs((a.SpacingY / b.SpacingY) - 1) < 1e-7
            && Whole((b.West - a.West) / a.SpacingX) && Whole((b.South - a.South) / a.SpacingY);
    }

    // A tile is loaded once however many requests wait; the load stops when nobody waits any more.
    private async ValueTask<ElevationRaster> RasterAsync(Tile tile, CancellationToken ct)
    {
        // A file that changed between two listings is another tile.
        string path = string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"{tile.Path}|{tile.Length}|{tile.Changed.Ticks}");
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
                load.Task = Task.Run(() => Decode(tile, cancel.Token), cancel.Token);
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

    private ElevationRaster Decode(Tile tile, CancellationToken ct)
    {
        // The data of a source and version do not change under a running instance.
        string path = tile.Path;
        var file = new FileInfo(path);
        if (!file.Exists || file.Length != tile.Length || file.LastWriteTimeUtc != tile.Changed)
        {
            throw Unavailable("A tile changed after the folder was listed.");
        }

        string? cached = CachePath(path);
        ElevationRaster? held = cached is not null && File.Exists(cached) ? TileFile.Read(cached) : null;
        ElevationRaster raster;
        if (held is not null)
        {
            raster = held;
        }
        else if (Extension(path) == ".xyz")
        {
            using var reader = new StreamReader(path);
            raster = XyzTileReader.Read(reader, ct, Descriptor.Crs.UtmZone == 0 ? 0 : Descriptor.NativeSpacingMetres);
        }
        else
        {
            raster = GeoTiffTileReader.Read(path);
        }

        // The cache is shared between descriptors, so its tiles are checked like the files.
        CheckSystem(raster.EpsgCode);
        CheckDatum(raster.VerticalEpsgCode);
        if (cached is not null && held is null)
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

    // A vertical system that a file states must be the descriptor's datum.
    private void CheckDatum(int? epsg)
    {
        string? name = epsg switch
        {
            null => Descriptor.Datum.Name,
            3855 => "EGM2008",
            5773 => "EGM96",
            5621 => "EVRF2007",
            5703 => "NAVD88",
            7837 => "DHHN2016",
            _ => null,
        };
        if (!string.Equals(name, Descriptor.Datum.Name, StringComparison.OrdinalIgnoreCase))
        {
            throw Unavailable(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"A tile states the vertical system EPSG:{epsg}, which the descriptor does not name."));
        }
    }

    private DataUnavailableException Unavailable(string message) => new(Descriptor.Source.Id, message, false);

    private sealed record Tile(
        string Path, long Length, DateTime Changed, double West, double South, double SpacingX, double SpacingY,
        int Columns, int Rows);

    private sealed record Index(Tile[] Tiles, bool Overlap);

    private sealed class Load(CancellationTokenSource cancel)
    {
        public CancellationTokenSource Cancel { get; } = cancel;

        public Task<ElevationRaster> Task { get; set; } = null!;

        public int Waiting { get; set; }
    }
}
