using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Xpleria.Xraypro.Core;

using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// Makes the terrain grid of a scene from the first source that covers the requested area. The
/// corners lie at whole multiples of the spacing from the frame's origin, and the same corner gets
/// the same height whatever area is requested or loaded.
/// </summary>
/// <remarks>
/// The water passed to a build must hold every body that reaches the loaded area and 1 km around it,
/// and every body beside those: a level is read from the shore, and water that is missing there counts as land.
/// </remarks>
public sealed class TerrainBuilder
{
    private const long MaximumCorners = 64_000_000;
    // Generous: water too many does no harm, water too few would count as shore.
    private const double WaterReachMetres = 1000;

    private readonly ImmutableArray<IElevationSource> _sources;
    private readonly SurfaceModelPolicy _policy;

    // A water level is found once per body and source; a changed outline is a new body.
    private readonly ConcurrentDictionary<(IElevationSource Source, FeatureId Water, string Shapes), double?> _levels = new();

    // Where finished levels are kept from one run to the next; only for sources that can say what their
    // heights depend on.
    internal string? LevelFolder { get; init; }

    /// <summary>Creates a builder; the sources are tried in their order.</summary>
    public TerrainBuilder(
        IEnumerable<IElevationSource> sources, SurfaceModelPolicy defaultPolicy = SurfaceModelPolicy.EstimateGround)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _sources = [.. sources];
        _policy = defaultPolicy;
        if (_sources.Length == 0)
        {
            throw new InvalidRequestException(nameof(sources), "at least one source is expected.");
        }

        if (_sources.Any(source => source.Descriptor.Source.Credit.DatasetUrl is null))
        {
            throw new InvalidRequestException(nameof(sources), "a credit with its DatasetUrl is expected.");
        }
    }

    /// <summary>Threads for one build; -1 is as many as there are processors. The result is the same.</summary>
    internal int Threads { get; init; } = -1;

    // For a measuring run.
    internal Action<string>? Trace { get; set; }

    // Where the time for levels goes in a measuring run.
    private long _hostTicks, _keyTicks;

    /// <summary>Builds the terrain.</summary>
    /// <exception cref="DataUnavailableException">No source covers the requested area.</exception>
    public async ValueTask<TerrainBuildResult> BuildAsync(
        SceneRequest request, IReadOnlyList<WaterBody> water, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(water);
        var reasons = new List<string>();
        foreach (IElevationSource source in _sources)
        {
            ElevationDescriptor descriptor = source.Descriptor;
            string id = descriptor.Source.Id;
            if ((request.RequiredElevationSource is { } required && required != id)
                || (request.RequiredTerrain is { } fixedTo && (fixedTo.SourceId != id
                    || fixedTo.DatasetVersion != descriptor.Source.Credit.DatasetVersion || fixedTo.Method is not null)))
            {
                continue;
            }

            SurfaceModelPolicy policy = request.SurfacePolicy ?? _policy;
            if (descriptor.Kind == ElevationKind.Surface && policy != SurfaceModelPolicy.UseWithoutObjects)
            {
                reasons.Add(policy == SurfaceModelPolicy.EstimateGround
                    ? $"{id} is a surface model and the estimator ground/1 is not available"
                    : $"{id} is a surface model, which the policy refuses");
                continue;
            }

            if (await TryAsync(source, request, water, ct).ConfigureAwait(false) is { } result)
            {
                return reasons.Count == 0 && ReferenceEquals(source, _sources[0]) ? result : Fallback(result, id);
            }

            reasons.Add($"{id} does not cover the requested area");
        }

        string wanted = request.RequiredElevationSource ?? request.RequiredTerrain?.SourceId ?? "elevation";
        throw new DataUnavailableException(
            wanted,
            reasons.Count == 0
                ? "The required elevation source or dataset version is not available."
                : $"No elevation source can be used: {string.Join("; ", reasons)}.",
            false);
    }

    // The levels of the standing water at the area, as a build would give them.
    internal async ValueTask<IReadOnlyList<double>> WaterLevelsAsync(
        IElevationSource source, IReadOnlyList<WaterBody> water, GeoBounds area, CancellationToken ct)
    {
        var plane = new SourcePlane(source.Descriptor.Crs);
        WaterShape[] all = [.. water.OrderBy(body => body.Kind == WaterKind.Sea).ThenBy(body => body.Id.Value, StringComparer.Ordinal)
            .Select(body => new WaterShape(body, plane))];
        var levels = new List<double>();
        foreach (WaterShape shape in all)
        {
            if (shape.Body.Kind != WaterKind.River
                && Touches(shape, plane.Envelope(area), plane, CellFiller.MarginReachMetres)
                && await LevelAsync(source, plane, shape, all, ct).ConfigureAwait(false) is double level)
            {
                levels.Add(level);
            }
        }

        return levels;
    }

    private async ValueTask<double?> LevelAsync(
        IElevationSource source, SourcePlane plane, WaterShape shape, WaterShape[] all, CancellationToken ct)
    {
        // The sea has no shore to read: it lies at 0 of the source's datum, the same everywhere.
        if (shape.Body.Kind == WaterKind.Sea)
        {
            return 0;
        }

        long from = Stopwatch.GetTimestamp();

        // A body wholly inside another of standing water takes the outer one's level: no step between them.
        // The largest comes first, then the smallest id, so that two equal outlines agree.
        WaterShape host = all
            .Where(other => other.Body.Kind == WaterKind.Standing && (other == shape || other.Holds(shape)))
            .OrderByDescending(other => (other.East - other.West) * (other.North - other.South))
            .ThenBy(other => other.Body.Id.Value, StringComparer.Ordinal)
            .First();

        _hostTicks += Stopwatch.GetTimestamp() - from;
        from = Stopwatch.GetTimestamp();

        // Other water beside the shore is not land, so it belongs to what the level depends on.
        WaterShape[] neighbours = [.. all.Where(other => other != host
            && Touches(other, (host.West, host.South, host.East, host.North), plane, WaterReachMetres))];
        var key = (source, host.Body.Id, string.Concat(neighbours.Prepend(host).Select(s => Fingerprint(s.Body))));
        _keyTicks += Stopwatch.GetTimestamp() - from;
        if (!_levels.TryGetValue(key, out double? level))
        {
            string? stored = LevelFolder is not null && source is IStampedElevation files
                ? LevelStore.PathFor(LevelFolder, await files.StampAsync(ct).ConfigureAwait(false), key.Item3)
                : null;
            if (stored is null || !LevelStore.TryRead(stored, out level))
            {
                level = await WaterLevel.FindAsync(source, plane, host, neighbours, ct).ConfigureAwait(false);
                if (stored is not null)
                {
                    LevelStore.Write(stored, level);
                }
            }

            _levels[key] = level;
        }

        return level;
    }

    private static TerrainBuildResult Fallback(TerrainBuildResult result, string id) => result with
    {
        Terrain = result.Terrain with
        {
            Notices = result.Terrain.Notices.Add(new Notice("terrain.fallback", $"The terrain comes from {id}.")),
        },
    };

    // Null: the source does not cover the requested area.
    private async ValueTask<TerrainBuildResult?> TryAsync(
        IElevationSource source, SceneRequest request, IReadOnlyList<WaterBody> water, CancellationToken ct)
    {
        ElevationDescriptor descriptor = source.Descriptor;
        double spacing = Math.Max(request.SmallestDetailMetres, descriptor.NativeSpacingMetres);
        if (!(spacing > 0) || !double.IsFinite(spacing))
        {
            throw new InvalidRequestException(nameof(request.SmallestDetailMetres), "a length above 0 is expected.");
        }

        var laps = new Laps(Trace, "terrain");
        var plane = new SourcePlane(descriptor.Crs);
        (long west, long south, int columns, int rows) = Corners(request, spacing);
        TerrainLayout layout = new(west * spacing, south * spacing, spacing, columns, rows);

        // The loaded area and a little more; the far reach is read only if something is missing.
        GeoBounds near = Around(request.Frame, west, south, columns, rows, spacing, 2 * spacing + 10);
        (double, double, double, double) envelope = plane.Envelope(near);
        var shapes = new List<(WaterShape, double?)>();
        long made = Stopwatch.GetTimestamp();
        WaterShape[] all = [.. water.OrderBy(body => body.Kind == WaterKind.Sea).ThenBy(body => body.Id.Value, StringComparer.Ordinal)
            .Select(body => new WaterShape(body, plane))];
        Trace?.Invoke(FormattableString.Invariant(
            $"  water shapes made: {Stopwatch.GetElapsedTime(made).TotalSeconds:F3} s"));
        (_hostTicks, _keyTicks) = (0, 0);

        // Before the levels, which cost many requests, and the grid, which may be refused for its size.
        if (source is IElevationCoverageSource knows
            && await LacksDataAsync(knows, request, plane, all, near, spacing, ct).ConfigureAwait(false))
        {
            laps.Done("coverage check, source left out");
            return null;
        }

        laps.Done("coverage check");
        foreach (WaterShape shape in all)
        {
            WaterBody body = shape.Body;
            if (!Touches(shape, envelope, plane, CellFiller.MarginReachMetres))
            {
                continue;
            }

            double? level = null;
            if (body.Kind != WaterKind.River)
            {
                level = await LevelAsync(source, plane, shape, all, ct).ConfigureAwait(false);
            }

            shapes.Add((shape, level));
        }

        laps.Done("water levels");
        Trace?.Invoke(FormattableString.Invariant(
            $"  levels: outer body {(double)_hostTicks / Stopwatch.Frequency:F3} s, neighbours and keys {(double)_keyTicks / Stopwatch.Frequency:F3} s"));
        Trace?.Invoke(FormattableString.Invariant(
            $"  water in the terrain: {shapes.Count} parts, {shapes.Count(s => s.Item2 is not null)} with a level"));
        ElevationGrid grid = await source.GetElevationAsync(near, spacing, ct).ConfigureAwait(false);
        if (grid.Heights.Span.ContainsAnyExceptInRange(float.MinValue, float.MaxValue))
        {
            double reach = CellFiller.MarginReachMetres + (2 * spacing) + 10;
            GeoBounds far = Around(request.Frame, west, south, columns, rows, spacing, reach);
            grid = await source.GetElevationAsync(far, spacing, ct).ConfigureAwait(false);
        }

        laps.Done("elevation");
        var filler = new CellFiller(grid, plane, shapes);
        var lattice = Lattice.Of(grid);

        // The error of the conversion, 0.5 mm, as a share of the smaller side of a cell. Taken at the
        // frame's origin, so that it does not change with the loaded area.
        (double metresX, double metresY) = plane.MetresPerUnit(plane.ToSource(request.Frame.Origin.Point).Y);
        double slack = 0.5e-3 / Math.Min(grid.SpacingX * metresX, grid.SpacingY * metresY);
        var builder = new TerrainGridBuilder(layout, descriptor.Datum);
        if (!Covers(request, plane, grid, lattice, filler, shapes, ct))
        {
            return null;
        }

        laps.Done("filling");

        // Rows are independent of each other; the counts are sums and do not depend on their order.
        var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Threads };
        var total = new Tally();
        var nodes = new NodeGrid(request.Frame, plane, spacing);
        var before = Trace is null ? default : Counters();
        long rowSum = 0, rowMost = 0;
        var workers = new HashSet<int>();
        bool covered = Parallel.For(0, rows, parallel, () => new Tally(), (row, loop, tally) =>
        {
            long began = Stopwatch.GetTimestamp();
            NodeGrid.Block? last = null;
            for (int column = 0; column < columns && !loop.IsStopped; column++)
            {
                double east = (west + column) * spacing, north = (south + row) * spacing;
                (float up, CellState worst, double top) = Corner(nodes, grid, lattice, filler, slack, east, north, ref last);
                builder.Set(column, row, up);
                tally.Gaps |= worst == CellState.Gap;
                tally.Levelled |= worst == CellState.WaterLevel;
                tally.River |= worst == CellState.River;

                // Where the corner lies is converted exactly: the areas have sharp edges.
                GeoPoint place = request.Frame.ToGeographic(new LocalPoint(east, north, top)).Point;
                bool requested = request.RequestedArea.Contains(place);
                if (requested && (worst == CellState.None || (worst == CellState.Margin && !OnWater(filler, plane, place))))
                {
                    loop.Stop();
                    return tally;
                }

                tally.Valid += worst == CellState.None ? 0 : 1;
                if (!requested && request.LoadedArea.Contains(place))
                {
                    tally.Margin++;
                    tally.Filled += worst == CellState.Margin ? 1 : 0;
                    tally.Empty += worst == CellState.None ? 1 : 0;
                }
            }

            if (Trace is not null)
            {
                long took = Stopwatch.GetTimestamp() - began;
                Interlocked.Add(ref rowSum, took);
                long most;
                while (took > (most = Interlocked.Read(ref rowMost)) && Interlocked.CompareExchange(ref rowMost, took, most) != most)
                {
                }

                lock (workers)
                {
                    workers.Add(Environment.CurrentManagedThreadId);
                }
            }

            return tally;
        }, tally =>
        {
            lock (total)
            {
                total.Add(tally);
            }
        }).IsCompleted;

        if (!covered)
        {
            return null;
        }

        (long margin, long filled, long empty, long valid) = (total.Margin, total.Filled, total.Empty, total.Valid);
        (bool gaps, bool levelled, bool river) = (total.Gaps, total.Levelled, total.River);

        if (valid == 0)
        {
            return null;
        }

        laps.Done("grid");
        if (Trace is not null)
        {
            var after = Counters();
            Trace(FormattableString.Invariant(
                $"  grid loop: {rows} rows, {workers.Count} threads, row time summed {(double)rowSum / Stopwatch.Frequency:F2} s, longest row {(double)rowMost / Stopwatch.Frequency:F3} s; processor time {(after.Processor - before.Processor).TotalSeconds:F2} s, collector paused {(after.Paused - before.Paused).TotalSeconds:F2} s in {after.Collections - before.Collections} collections, allocated {(after.Allocated - before.Allocated) >> 20} MB, lock waits {after.Contentions - before.Contentions}"));
            Trace(FormattableString.Invariant(
                $"  grid cells: {grid.Columns} x {grid.Rows}, column index made in {filler.IndexSeconds:F3} s, filled: {filler.Filled()}"));
            // The same loop in parts, to see which of them makes the threads wait.
            void Try(string what, bool cells, bool blocks, bool whole, int threads)
            {
                GC.Collect();
                CellFiller fill = cells ? filler : new CellFiller(grid, plane, shapes);
                NodeGrid at = blocks ? nodes : new NodeGrid(request.Frame, plane, spacing);
                var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = threads };
                long own = 0;
                var start = Counters();
                long from = Stopwatch.GetTimestamp();
                Parallel.For(0, rows, options, row =>
                {
                    long held = GC.GetAllocatedBytesForCurrentThread();
                    NodeGrid.Block? last = null;
                    for (int column = 0; column < columns; column++)
                    {
                        double east = (west + column) * spacing, north = (south + row) * spacing;
                        (_, CellState worst, double top) = Corner(at, grid, lattice, fill, slack, east, north, ref last);
                        if (whole)
                        {
                            GeoPoint place = request.Frame.ToGeographic(new LocalPoint(east, north, top)).Point;
                            if (request.RequestedArea.Contains(place) && worst == CellState.Margin)
                            {
                                OnWater(fill, plane, place);
                            }

                            request.LoadedArea.Contains(place);
                        }
                    }

                    Interlocked.Add(ref own, GC.GetAllocatedBytesForCurrentThread() - held);
                });
                double wall = Stopwatch.GetElapsedTime(from).TotalSeconds;
                var end = Counters();
                Trace(FormattableString.Invariant(
                    $"  grid trial, {what}: {wall:F3} s, processor {(end.Processor - start.Processor).TotalSeconds:F2} s, {end.Collections - start.Collections} collections paused {(end.Paused - start.Paused).TotalSeconds:F2} s, allocated by the loop {own >> 20} MB of {(end.Allocated - start.Allocated) >> 20} MB, lock waits {end.Contentions - start.Contentions}"));
            }

            Try("cells and nodes ready", true, true, false, Threads);
            Try("cells and nodes ready, with the places", true, true, true, Threads);
            Try("cells new", false, true, false, Threads);
            Try("nodes new", true, false, false, Threads);
            Try("both new", false, false, false, Threads);
            Try("both new, one thread for each processor", false, false, false, Environment.ProcessorCount);
            Try("both new, 4 threads", false, false, false, 4);
            Try("both new, 1 thread", false, false, false, 1);
            Probe(request, plane, grid, lattice, shapes, slack, spacing, (west, south, columns, rows));
            laps.Done("grid probe, not part of a build");
        }

        TerrainBuildResult result = Result(request, descriptor, builder, shapes, levelled, gaps || river, margin, filled, empty);
        laps.Done("result");
        return result;
    }

    // Process-wide, for measuring only.
    private static (TimeSpan Processor, TimeSpan Paused, int Collections, long Allocated, long Contentions) Counters()
    {
        using var process = Process.GetCurrentProcess();
        return (process.TotalProcessorTime, GC.GetTotalPauseDuration(), GC.CollectionCount(0),
            GC.GetTotalAllocatedBytes(), Monitor.LockContentionCount);
    }

    // What the parts of a corner cost, on one thread, on every few corners of the grid. For measuring only.
    private void Probe(
        SceneRequest request, SourcePlane plane, ElevationGrid grid, Lattice lattice,
        List<(WaterShape, double?)> shapes, double slack, double spacing,
        (long West, long South, int Columns, int Rows) corners)
    {
        long all = (long)corners.Columns * corners.Rows, step = Math.Max(1, all / 100_000) | 1;
        var filler = new CellFiller(grid, plane, shapes);
        var nodes = new NodeGrid(request.Frame, plane, spacing);
        double[] Pass(bool places)
        {
            var ups = new List<double>();
            NodeGrid.Block? last = null;
            for (long at = 0; at < all; at += step)
            {
                double east = (corners.West + (at % corners.Columns)) * spacing;
                double north = (corners.South + (at / corners.Columns)) * spacing;
                if (places)
                {
                    ups.Add(request.Frame.ToGeographic(new LocalPoint(east, north, 0)).Point.LatitudeDegrees);
                }
                else
                {
                    ups.Add(Corner(nodes, grid, lattice, filler, slack, east, north, ref last).Up);
                }
            }

            return [.. ups];
        }

        long from = Stopwatch.GetTimestamp();
        int count = Pass(false).Length;
        double first = Stopwatch.GetElapsedTime(from).TotalMicroseconds / count;
        from = Stopwatch.GetTimestamp();
        Pass(false);
        double again = Stopwatch.GetElapsedTime(from).TotalMicroseconds / count;
        from = Stopwatch.GetTimestamp();
        Pass(true);
        double place = Stopwatch.GetElapsedTime(from).TotalMicroseconds / count;
        Trace!(FormattableString.Invariant(
            $"  grid: {all} corners, {Environment.ProcessorCount} processors, {Threads} threads asked; per corner on one thread: height with cells to fill {first:F2} us, with cells filled {again:F2} us, exact place {place:F2} us"));
    }

    // True only where Covers would fail as well: a cell of the requested area that is not water, with no file
    // in it or within the reach of the gap rule, has no height of its own and none that fills a gap.
    private static async ValueTask<bool> LacksDataAsync(
        IElevationCoverageSource source, SceneRequest request, SourcePlane plane, WaterShape[] water,
        GeoBounds near, double spacing, CancellationToken ct)
    {
        const int Places = 64;
        ElevationCoverage cells = await source.CoverageAsync(near, spacing, ct).ConfigureAwait(false);
        GeoBounds area = request.LoadedArea;
        double width = area.EastDegrees - area.WestDegrees;
        width += width < 0 ? 360 : 0;
        for (int j = 0; j < Places; j++)
        {
            ct.ThrowIfCancellationRequested();
            double latitude = area.SouthDegrees + ((area.NorthDegrees - area.SouthDegrees) * (j + 0.5) / Places);
            for (int i = 0; i < Places; i++)
            {
                double longitude = Math.IEEERemainder(area.WestDegrees + (width * (i + 0.5) / Places), 360);
                (double x, double y) = plane.ToSource(new GeoPoint(latitude, longitude));

                // The centre of the cell of the answer in which the place lies: that is what Covers judges.
                x = cells.CentreX + (Math.Round((x - cells.CentreX) / cells.CellX) * cells.CellX);
                y = cells.CentreY + (Math.Round((y - cells.CentreY) / cells.CellY) * cells.CellY);
                if (!request.RequestedArea.Contains(plane.ToGeographic(x, y)))
                {
                    continue;
                }

                // The cell itself and the gap rule's cells on every side, and one more.
                (double metresX, double metresY) = plane.MetresPerUnit(y);
                double reachX = (Reach(cells.CellX * metresX) + 1) * cells.CellX;
                double reachY = (Reach(cells.CellY * metresY) + 1) * cells.CellY;

                // Water with a level ends a gap too.
                if (!cells.HasFile(x - reachX, y - reachY, x + reachX, y + reachY)
                    && !Array.Exists(water, shape => Near(shape, plane, x, y, reachX, reachY)))
                {
                    return true;
                }
            }
        }

        return false;

        static int Reach(double cellMetres) => Math.Max(1, (int)Math.Floor((CellFiller.GapMetres / cellMetres) + 1e-9));

        // Flowing water only as far as it covers the place itself; standing water by its box.
        static bool Near(WaterShape shape, SourcePlane plane, double x, double y, double reachX, double reachY)
        {
            if (shape.Body.Kind == WaterKind.River)
            {
                return shape.Contains(x, y);
            }

            double at = plane.Near(x, (shape.West + shape.East) / 2);
            return at >= shape.West - reachX && at <= shape.East + reachX
                && y >= shape.South - reachY && y <= shape.North + reachY;
        }
    }

    private sealed class Tally
    {
        public long Margin, Filled, Empty, Valid;
        public bool Gaps, Levelled, River;

        public void Add(Tally other)
        {
            Margin += other.Margin;
            Filled += other.Filled;
            Empty += other.Empty;
            Valid += other.Valid;
            Gaps |= other.Gaps;
            Levelled |= other.Levelled;
            River |= other.River;
        }
    }

    // Page 35: every cell of the source in the requested area that is not water has a height after
    // the gaps are filled. Only cells without data, or on water without a level, can fail this.
    private bool Covers(
        SceneRequest request, SourcePlane plane, ElevationGrid grid, Lattice lattice, CellFiller filler,
        List<(WaterShape Shape, double? Level)> water, CancellationToken ct)
    {
        bool waterWithoutLevel = water.Exists(entry => entry.Shape.Body.Kind != WaterKind.River && entry.Level is null);

        // The requested area lies in the loaded one; the far reach around it need not be looked at.
        (double west, double south, double east, double north) = plane.Envelope(request.LoadedArea);
        (int firstColumn, int firstRow, _, _) = lattice.Locate(west, south);
        (int lastColumn, int lastRow, _, _) = lattice.Locate(east, north);
        var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Threads };
        int bottom = Math.Max(0, firstRow), top = Math.Min(grid.Rows - 1, lastRow + 1);
        return Parallel.For(bottom, Math.Max(bottom, top + 1), parallel, (row, loop) =>
        {
            for (int column = Math.Max(0, firstColumn);
                column <= Math.Min(grid.Columns - 1, lastColumn + 1) && !loop.IsStopped; column++)
            {
                if (!waterWithoutLevel && float.IsFinite(grid.At(column, row)))
                {
                    continue;
                }

                double x = lattice.X(column), y = lattice.Y(row);
                if (!request.RequestedArea.Contains(plane.ToGeographic(x, y)))
                {
                    continue;
                }

                CellState state = filler.At(column, row).State;
                if (state == CellState.None
                    || (state == CellState.Margin && !water.Exists(entry => entry.Shape.Contains(x, y))))
                {
                    loop.Stop();
                }
            }
        }).IsCompleted;
    }

    private static TerrainBuildResult Result(
        SceneRequest request, ElevationDescriptor descriptor, TerrainGridBuilder builder,
        List<(WaterShape Shape, double? Level)> water, bool levelled, bool gaps, long margin, long filled, long empty)
    {
        var notices = ImmutableArray.CreateBuilder<Notice>();
        if (levelled)
        {
            const string Shore = "The level of standing water is estimated from its shore.";
            const string Sea = "The sea lies at height 0 of the elevation source's datum.";
            bool sea = water.Exists(entry => entry.Shape.Body.Kind == WaterKind.Sea);
            bool lakes = water.Exists(entry => entry.Shape.Body.Kind == WaterKind.Standing);
            notices.Add(new Notice("water.level-estimated", !sea ? Shore : lakes ? $"{Shore} {Sea}" : Sea));
        }

        double share = margin == 0 ? 0 : (double)filled / margin;
        if (filled > 0 || empty > 0)
        {
            notices.Add(new Notice("terrain.margin-filled", string.Create(
                CultureInfo.InvariantCulture,
                $"{share:P1} of the margins was filled from farther away; {(double)empty / margin:P1} has no data.")));
        }

        var changes = new List<string> { "resampled to the scene's grid" };
        if (levelled)
        {
            changes.Add("water set to a level");
        }

        if (gaps || filled > 0)
        {
            changes.Add("gaps filled");
        }

        DataCredit credit = descriptor.Source.Credit with { ChangeNote = string.Join("; ", changes) };
        TerrainGrid terrain = descriptor.Kind == ElevationKind.Ground ? builder.ToGround() : builder.ToSurface();
        var result = new TerrainResult(
            request.Frame, terrain, new TerrainOrigin(descriptor.Source.Id, credit.DatasetVersion, null),
            new CreditSet([credit]), notices.ToImmutable());
        return new TerrainBuildResult(result, share);
    }

    // The place of a corner depends a little on its height, because verticals lean away from the
    // frame's up axis: the up is looked for whose height the source has at that place. Three rounds
    // bring it far within a millimetre. Top is the last up tried, or where the data ended.
    private static (float Up, CellState State, double Top) Corner(
        NodeGrid nodes, ElevationGrid grid, Lattice lattice, CellFiller filler, double near,
        double east, double north, ref NodeGrid.Block? last)
    {
        NodeGrid.Column column = nodes.Above(east, north, ref last);
        double up = 0;
        CellState state = CellState.None;
        for (int turn = 0; turn < 3; turn++)
        {
            (double x, double y, double level) = column.At(up);
            (double height, state) = Sample(grid, lattice, filler, x, y, near);
            if (double.IsNaN(height))
            {
                return (float.NaN, CellState.None, up);
            }

            up += height - level;
        }

        return ((float)up, state, up);
    }

    // Bilinear between the four surrounding centres; a centre with weight and no data spoils the value.
    // A centre that weighs no more than near is one the place may not reach at all: it neither spoils
    // the value nor marks it.
    internal static (double Height, CellState State) Sample(
        ElevationGrid grid, Lattice lattice, CellFiller filler, double x, double y, double near)
    {
        (int c, int r, double fx, double fy) = lattice.Locate(x, y);
        double sum = 0, used = 0;
        CellState state = CellState.Source;
        foreach ((int dc, int dr, double weight) in (ReadOnlySpan<(int, int, double)>)
            [(0, 0, (1 - fx) * (1 - fy)), (1, 0, fx * (1 - fy)), (0, 1, (1 - fx) * fy), (1, 1, fx * fy)])
        {
            // A place on a line of centres must not ask the cells beside it for data.
            if (weight < 1e-9)
            {
                continue;
            }

            (float height, CellState cell) = (uint)(c + dc) < (uint)grid.Columns && (uint)(r + dr) < (uint)grid.Rows
                ? filler.At(c + dc, r + dr)
                : (float.NaN, CellState.None);
            if (cell == CellState.None)
            {
                if (weight > near)
                {
                    return (double.NaN, CellState.None);
                }

                continue;
            }

            sum += weight * height;
            used += weight;
            state = cell > state && weight > near ? cell : state;
        }

        // Only a centre that was left out changes the sum of the weights.
        return used > 1 - (2 * near) ? (used < 1 - 1e-6 ? sum / used : sum, state) : (double.NaN, CellState.None);
    }

    private static string Fingerprint(WaterBody body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (ImmutableArray<GeoPoint> ring in body.Islands.Prepend(body.Outline))
        {
            hash.AppendData(BitConverter.GetBytes(ring.Length));
            hash.AppendData(MemoryMarshal.AsBytes(ring.AsSpan()));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool OnWater(CellFiller filler, SourcePlane plane, GeoPoint place)
    {
        (double x, double y) = plane.ToSource(place);
        return filler.OnWater(x, y);
    }

    private static bool Touches(
        WaterShape shape, (double West, double South, double East, double North) area, SourcePlane plane, double reach)
    {
        (double mx, double my) = plane.MetresPerUnit((area.South + area.North) / 2);
        double middle = (shape.West + shape.East) / 2;
        double turn = plane.Near((area.West + area.East) / 2, middle) - ((area.West + area.East) / 2);
        area = (area.West + turn, area.South, area.East + turn, area.North);
        return shape.West - (reach / mx) <= area.East && shape.East + (reach / mx) >= area.West
            && shape.South - (reach / my) <= area.North && shape.North + (reach / my) >= area.South;
    }

    // Whole multiples of the spacing that enclose the loaded area.
    private static (long West, long South, int Columns, int Rows) Corners(SceneRequest request, double spacing)
    {
        GeoBounds area = request.LoadedArea;
        double width = area.EastDegrees - area.WestDegrees;
        width += width < 0 ? 360 : 0;
        double west = double.MaxValue, south = double.MaxValue, east = double.MinValue, north = double.MinValue;
        for (int i = 0; i <= 8; i++)
        {
            for (int j = 0; j <= 8; j++)
            {
                LocalPoint point = request.Frame.ToLocal(new GeoPosition(
                    area.SouthDegrees + ((area.NorthDegrees - area.SouthDegrees) * j / 8),
                    Math.IEEERemainder(area.WestDegrees + (width * i / 8), 360),
                    0, VerticalReference.MeanSeaLevel));
                (west, south) = (Math.Min(west, point.EastMetres), Math.Min(south, point.NorthMetres));
                (east, north) = (Math.Max(east, point.EastMetres), Math.Max(north, point.NorthMetres));
            }
        }

        double firstColumn = Math.Floor(west / spacing), firstRow = Math.Floor(south / spacing);
        double columns = Math.Max(2, Math.Ceiling(east / spacing) - firstColumn + 1);
        double rows = Math.Max(2, Math.Ceiling(north / spacing) - firstRow + 1);
        return columns * rows <= MaximumCorners
            ? ((long)firstColumn, (long)firstRow, (int)columns, (int)rows)
            : throw new RequestTooLargeException("The terrain grid of the loaded area would be too large.");
    }

    private static GeoBounds Around(
        LocalFrame frame, long west, long south, int columns, int rows, double spacing, double reach)
    {
        double left = (west * spacing) - reach, right = ((west + columns - 1) * spacing) + reach;
        double bottom = (south * spacing) - reach, top = ((south + rows - 1) * spacing) + reach;
        var points = new List<GeoPoint>(36);
        for (int i = 0; i <= 8; i++)
        {
            double east = left + ((right - left) * i / 8), north = bottom + ((top - bottom) * i / 8);
            foreach ((double e, double n) in (ReadOnlySpan<(double, double)>)
                [(east, bottom), (east, top), (left, north), (right, north)])
            {
                points.Add(frame.ToGeographic(new LocalPoint(e, n, 0)).Point);
            }
        }

        return GeoBounds.From(points);
    }
}
