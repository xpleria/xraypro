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
/// <remarks>
/// Listing needs the extent of every file: a GeoTIFF states it in its header, an XYZ file must be
/// read whole. With a cache folder this is kept in an index there, and only new or changed files are
/// read again; without one the index is in memory only. <see cref="PrepareAsync"/> lists the folder
/// ahead of the first request.
/// </remarks>
public sealed partial class ElevationTileSource : IElevationSource, IStampedElevation
{
    private const int FormatVersion = 1;

    private readonly string _folder;
    private readonly ElevationCacheOptions _cache;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Load> _loading = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkedListNode<(string Path, ElevationRaster Raster)>> _held = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Path, ElevationRaster Raster)> _recent = new();
    private readonly TileIndex _known;
    private Listing? _listing;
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
        _known = new TileIndex(IndexPath());
    }

    /// <inheritdoc/>
    public ElevationDescriptor Descriptor { get; }

    /// <summary>Threads for one request; -1 is as many as there are processors. The result is the same.</summary>
    internal int Threads { get; init; } = -1;

    /// <summary>
    /// Lists the folder and fills the index, reading files in parallel, so that the first request
    /// does not have to. A cancelled or failed run keeps what it has finished.
    /// </summary>
    /// <exception cref="DataUnavailableException">The folder or one of its files cannot be used.</exception>
    public Task PrepareAsync(CancellationToken ct) => IndexAsync(ct);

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

        _known.Save();
        double offset = (block - 1) / 2.0;
        return ElevationGrid.Take(
            Descriptor,
            phaseX + (((firstColumn * block) + offset) * sx), phaseY + (((firstRow * block) + offset) * sy),
            block * sx, block * sy, (int)columns, (int)rows, heights);
    }

    private static long FloorDivide(long value, long by) => (value / by) - (value % by < 0 ? 1 : 0);

    // The list is made once; it stops when nobody waits for it any more.
    private async Task<Index> IndexAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Listing listing;
        lock (_gate)
        {
            if (_listing is null || _listing.Task.IsFaulted || _listing.Task.IsCanceled)
            {
                var cancel = new CancellationTokenSource();
                _listing = new Listing(cancel) { Task = Task.Run(() => ListAsync(cancel.Token), CancellationToken.None) };
            }

            listing = _listing;
            listing.Waiting++;
        }

        try
        {
            return await listing.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            bool abandoned;
            lock (_gate)
            {
                abandoned = --listing.Waiting == 0 && !listing.Task.IsCompleted;
                if (abandoned)
                {
                    _listing = null;
                    listing.Cancel.Cancel();
                }
            }

            // What was finished is saved when the caller hears of the cancellation.
            if (abandoned)
            {
                await ((Task)listing.Task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    // Extent and lattice of each file, from the index or else from the file.
    private async Task<Index> ListAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_folder))
        {
            throw Unavailable("The elevation folder does not exist.");
        }

        FileInfo[] files = [.. Directory.EnumerateFiles(_folder)
            .Where(path => Extension(path) is ".tif" or ".tiff" or ".xyz")
            .Order(StringComparer.Ordinal)
            .Select(path => new FileInfo(path))];
        var saved = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // Decoding an XYZ file takes much memory, so not one per processor on large machines.
            var parallel = new ParallelOptions
            {
                CancellationToken = ct,
                MaxDegreeOfParallelism = Threads > 0 ? Threads : Math.Min(Environment.ProcessorCount, 8),
            };
            await Parallel.ForEachAsync(
                files.Where(file => _known.Find(file.Name, file.Length, file.LastWriteTimeUtc.Ticks) is null),
                parallel,
                async (file, token) =>
                {
                    TileEntry read = await EntryAsync(file, token).ConfigureAwait(false);
                    var now = new FileInfo(file.FullName);
                    if (!now.Exists || now.Length != read.Length || now.LastWriteTimeUtc.Ticks != read.Ticks)
                    {
                        return;
                    }

                    _known.Set(read);
                    if (saved.Elapsed.TotalSeconds > 5)
                    {
                        saved.Restart();
                        _known.Save();
                    }
                }).ConfigureAwait(false);
        }
        finally
        {
            _known.Save();
        }

        _known.Keep(files.Select(file => file.Name).ToHashSet(StringComparer.Ordinal));
        _known.Save();
        var tiles = new Tile[files.Length];
        for (int i = 0; i < files.Length; i++)
        {
            FileInfo file = files[i];
            TileEntry entry = _known.Find(file.Name, file.Length, file.LastWriteTimeUtc.Ticks)
                ?? throw Unavailable("A tile changed while the folder was listed.");

            // The index is checked like the files; another descriptor may have written it.
            CheckSystem(entry.Epsg);
            CheckDatum(entry.VerticalEpsg);
            tiles[i] = new Tile(
                file.FullName, entry.Length, file.LastWriteTimeUtc, entry.West, entry.South,
                entry.SpacingX, entry.SpacingY, entry.Columns, entry.Rows);
            if (!SameLattice(tiles[0], tiles[i]))
            {
                throw Unavailable("The tiles of the folder do not lie on one grid.");
            }
        }

        return new Index(tiles, AnyOverlap(tiles));
    }

    private async ValueTask<TileEntry> EntryAsync(FileInfo file, CancellationToken ct)
    {
        long ticks = file.LastWriteTimeUtc.Ticks;
        if (Extension(file.Name) != ".xyz")
        {
            ElevationRaster header = GeoTiffTileReader.ReadHeader(file.FullName);
            return new TileEntry(
                file.Name, file.Length, ticks, header.SouthWestX, header.SouthWestY, header.SpacingX, header.SpacingY,
                header.Columns, header.Rows, header.EpsgCode, header.VerticalEpsgCode);
        }

        var tile = new Tile(file.FullName, file.Length, file.LastWriteTimeUtc, 0, 0, 0, 0, 0, 0);
        return TileEntry.Of(file.Name, file.Length, ticks, await RasterAsync(tile, ct).ConfigureAwait(false));
    }

    // In the cells of the first tile's lattice, into which the samples are put. Sorted by their west
    // edge, tiles need only be compared with those that start before they end.
    private bool AnyOverlap(Tile[] tiles)
    {
        if (tiles.Length == 0)
        {
            return false;
        }

        double sx = tiles[0].SpacingX, sy = tiles[0].SpacingY;
        double phaseX = tiles[0].West - (Math.Floor(tiles[0].West / sx) * sx);
        double phaseY = tiles[0].South - (Math.Floor(tiles[0].South / sy) * sy);
        var cells = tiles.Select(t => (
            West: (long)Math.Round((t.West - phaseX) / sx), South: (long)Math.Round((t.South - phaseY) / sy),
            t.Columns, t.Rows)).ToList();
        if (Descriptor.Crs.UtmZone == 0)
        {
            // Also across the 180 degree meridian.
            long turn = (long)Math.Round(360 / sx);
            cells.AddRange(cells.ConvertAll(c => (c.West + turn, c.South, c.Columns, c.Rows)));
        }

        cells.Sort((a, b) => a.West.CompareTo(b.West));
        for (int i = 0; i < cells.Count; i++)
        {
            var a = cells[i];
            for (int j = i + 1; j < cells.Count && cells[j].West < a.West + a.Columns; j++)
            {
                if (cells[j].South < a.South + a.Rows && a.South < cells[j].South + cells[j].Rows)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Everything its heights depend on: the source, the way of reading and every file with its size and
    // time. Missing tiles count too: a new one changes the stamp.
    async Task<string> IStampedElevation.StampAsync(CancellationToken ct)
    {
        Index index = await IndexAsync(ct).ConfigureAwait(false);
        var text = new System.Text.StringBuilder();
        text.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"{FormatVersion}|{Descriptor.Source.Id}|{Descriptor.Source.Credit.DatasetVersion}|{Descriptor.Kind}|{Descriptor.Crs}|{Descriptor.NativeSpacingMetres:R}|{Descriptor.Datum}");
        foreach (Tile tile in index.Tiles.OrderBy(t => t.Path, StringComparer.Ordinal))
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"|{Path.GetFileName(tile.Path)}:{tile.Length}:{tile.Changed.Ticks}");
        }

        return text.ToString();
    }

    // Next to the decoded tiles; the folder, the source and the way of reading the files name it.
    private string? IndexPath()
    {
        if (_cache.Folder is null)
        {
            return null;
        }

        string key = string.Join(
            '|', Path.GetFullPath(_folder), Descriptor.Source.Id, Descriptor.Source.Credit.DatasetVersion,
            Descriptor.Crs.UtmZone.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Descriptor.Crs.IsNorth ? "N" : "S",
            Descriptor.NativeSpacingMetres.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return Path.Combine(_cache.Folder, $"elevation-{FormatVersion}", Convert.ToHexString(hash) + ".index.json");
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

        // A GeoTIFF was listed by its header; its lowest and highest height are known from now on.
        if (_known.Find(file.Name, tile.Length, tile.Changed.Ticks) is { Decoded: false } entry)
        {
            _known.Set(entry.With(raster.Heights));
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
            '|', Descriptor.Source.Id, Descriptor.Source.Credit.DatasetVersion, file.FullName,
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

    private sealed class Listing(CancellationTokenSource cancel)
    {
        public CancellationTokenSource Cancel { get; } = cancel;

        public Task<Index> Task { get; set; } = null!;

        public int Waiting { get; set; }
    }

    private sealed class Load(CancellationTokenSource cancel)
    {
        public CancellationTokenSource Cancel { get; } = cancel;

        public Task<ElevationRaster> Task { get; set; } = null!;

        public int Waiting { get; set; }
    }
}
