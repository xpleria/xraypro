using System.Diagnostics;
using System.Globalization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Ppi;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

/// <summary>
/// PPI over the real data of the test place. Measuring runs, not checks: they run only where XRAYPRO_DATA names the
/// data folder and XRAYPRO_MEASURE the file for the figures. XRAYPRO_TILES may name a folder that keeps the sorted
/// map. Pictures are written beside the figures. Every run stops by itself above 4 GB.
/// </summary>
public sealed class PpiMeasurements
{
    private const string Extract = "tuebingen-regbez-261221.osm.pbf";
    private const string Surface = "Copernicus_DSM*.tif";

    private static readonly GeoPoint Place = new(47.655, 9.480);

    /// <summary>
    /// Buildings one by one against built-up areas, both on the estimated ground, radius 10 km: how many blocks are
    /// hidden in one and visible in the other, for several assumed heights; and how much brighter towns are.
    /// </summary>
    [Fact]
    public async Task MeasureAreasAgainstSingleBuildings()
    {
        await RunAsync(async (map, surface, say, folder, ct) =>
        {
            var scenes = new GeoSceneSource(map, [surface]);
            var single = new Held(scenes, SceneObjects.Single);
            var areas = new Held(scenes, SceneObjects.AsAreas);
            foreach (double height in new double[] { 1_500, 3_000 })
            {
                SpokeSet buildings = await Scan(single, Place, height, 10_000, 30, ct);
                SpokeSet fine = await Scan(new Held(scenes, SceneObjects.Single), Place, height, 10_000, 10, ct);
                if (height == 1_500)
                {
                    Picture(fine, Path.Combine(folder, "ppi-10km-buildings.pgm"));
                }

                say(F($"radar at {height} m; blocks of 30 m from buildings drawn in cells of 30 m, against buildings in cells of 10 m:"));
                Compare(fine, buildings, "  buildings 30 m", say);
                foreach (float assumed in new float[] { 0, 3, 5, 7, 9, 12 })
                {
                    areas.Height = assumed;
                    SpokeSet towns = await Scan(areas, Place, height, 10_000, 30, ct);
                    Compare(buildings, towns, F($"  areas of {assumed} m against buildings 30 m"), say);
                    Compare(fine, towns, F($"  areas of {assumed} m against buildings 10 m"), say);
                    if (assumed != 5)
                    {
                        continue;
                    }

                    SpokeSet only = await Scan(
                        areas, Place, height, 10_000, 30, ct, new PpiOptions { Strength = new OnlyTowns() });
                    Brightness(buildings, towns, only, say);
                    if (height == 1_500)
                    {
                        Picture(towns, Path.Combine(folder, "ppi-10km-areas.pgm"));
                    }
                }
            }
        });
    }

    /// <summary>How high the steps of the estimated ground in large woods are, 20 x 20 km around the test place.</summary>
    [Fact]
    public Task MeasureTheStepsOfTheEstimatedGround() =>
        RunAsync((map, surface, say, _, ct) => StepsAsync(map, surface, say, ct));

    /// <summary>A whole turn out to 50 km on the plain surface model: time and memory, first and repeated.</summary>
    [Fact]
    public async Task MeasureTheWidePicture()
    {
        await RunAsync(async (map, surface, say, folder, ct) =>
        {
            var centre = new GeoPoint(47.5, 9.5);
            using var memory = new MemoryTrace(say);
            var scenes = new GeoSceneSource(map, [surface]) { Trace = memory.Say };
            foreach (string time in new[] { "first", "repeated" })
            {
                SpokeSet set = await Timed(F($"PPI, 360 degrees to 50 km, blocks of 50 m, {time}"), say, () => Scan(scenes, centre, 3_000, 50_000, 50, ct));
                (int valid, int outside, int unseen, int dark) = Count(set);
                say(F($"  blocks: {valid} valid, of them {dark} without an echo; {outside} outside, {unseen} without data"));
                foreach (Notice notice in set.Info.Notices)
                {
                    say(F($"  notice {notice.Code}: {notice.Text}"));
                }

                Picture(set, Path.Combine(folder, "ppi-50km.pgm"));
            }
        });
    }

    /// <summary>What a SAR area costs where only the surface model is there: the scene with its estimated ground.</summary>
    [Fact]
    public async Task MeasureAnEstimatedSarArea()
    {
        await RunAsync(async (map, surface, say, _, ct) =>
        {
            foreach (double side in new double[] { 1_000, 5_000 })
            {
                double north = side / 2 / 111_200, east = side / 2 / 75_000;
                var area = new GeoBounds(
                    Place.LatitudeDegrees - north, Place.LongitudeDegrees - east,
                    Place.LatitudeDegrees + north, Place.LongitudeDegrees + east);
                var request = new SceneRequest
                {
                    Frame = new LocalFrame(new GeoPosition(
                        Place.LatitudeDegrees, Place.LongitudeDegrees, 400, VerticalReference.MeanSeaLevel)),
                    RequestedArea = SceneFootprint.FromQuad(new GeoQuad(
                        new GeoPoint(area.SouthDegrees, area.WestDegrees), new GeoPoint(area.SouthDegrees, area.EastDegrees),
                        new GeoPoint(area.NorthDegrees, area.EastDegrees), new GeoPoint(area.NorthDegrees, area.WestDegrees))),
                    LoadedArea = area,
                    SmallestDetailMetres = 1,
                    Time = DateTimeOffset.UnixEpoch,
                    SurfacePolicy = SurfaceModelPolicy.EstimateGround,
                };
                var scenes = new GeoSceneSource(map, [surface]) { Trace = say };
                foreach (string time in new[] { "first", "repeated" })
                {
                    Scene scene = await Timed(
                        F($"scene of {side / 1000} x {side / 1000} km on GLO-30 alone, {time}"), say, () => scenes.GetSceneAsync(request, ct));
                    say(F($"  {scene.Solids.Length} buildings, {scene.Terrain.Heights.Length} terrain points"));
                }
            }
        });
    }

    // Steps between neighbouring cells of the estimated ground that lie far from open ground: across the edges of tiles
    // of 64 cells, where an earlier rule had steps, anywhere between two such cells, and where they meet the ones that
    // were estimated from open ground near them. Beside them the steps of the surface at the same places.
    private static async Task StepsAsync(PbfMapSource map, IElevationSource surface, Action<string> say, CancellationToken ct)
    {
        const int tileCells = 64;
        const double north = 10_000 / 111_200.0, east = 10_000 / 75_000.0;
        var around = new GeoBounds(
            Place.LatitudeDegrees - north, Place.LongitudeDegrees - east,
            Place.LatitudeDegrees + north, Place.LongitudeDegrees + east);
        GroundEstimate estimate = await new GroundEstimator(surface, map).EstimateAsync(around, 30, -1, ct);
        ElevationGrid grid = estimate.Grid, raw = await surface.GetElevationAsync(around, 30, ct);
        Assert.Equal((grid.Columns, grid.Rows, grid.WestX, grid.SouthY), (raw.Columns, raw.Rows, raw.WestX, raw.SouthY));
        Lattice lattice = Lattice.Of(grid);
        long Tile(long cell) => (long)Math.Floor((double)cell / tileCells);

        // One list for each edge of two tiles; its key is the tile to the west or south, and the direction.
        var edges = new Dictionary<(long X, long Y, bool East), List<(int Cell, double Step)>>();
        var across = new List<double>();
        var acrossSurface = new List<double>();
        var rim = new List<double>();
        var rimSurface = new List<double>();
        var inside = new List<double>();
        var insideSurface = new List<double>();
        var nearOnly = new List<double>();
        var nearSurface = new List<double>();
        var high = new List<(double Step, double Seen, bool Rim, int Cell)>();
        for (int row = 0; row < grid.Rows - 1; row++)
        {
            for (int column = 0; column < grid.Columns - 1; column++)
            {
                int cell = (row * grid.Columns) + column;
                foreach (bool toEast in new[] { true, false })
                {
                    int next = toEast ? cell + 1 : cell + grid.Columns;
                    double step = grid.Heights.Span[next] - grid.Heights.Span[cell];
                    double seen = Math.Abs(raw.Heights.Span[next] - raw.Heights.Span[cell]);
                    if (double.IsFinite(step) && estimate.Marked[cell] && estimate.Marked[next]
                        && !estimate.Distant[cell] && !estimate.Distant[next])
                    {
                        nearOnly.Add(Math.Abs(step));
                        nearSurface.Add(seen);
                    }

                    if (!double.IsFinite(step) || !estimate.Marked[cell] || !estimate.Marked[next]
                        || (!estimate.Distant[cell] && !estimate.Distant[next]))
                    {
                        continue;
                    }

                    high.Add((Math.Abs(step), seen, estimate.Distant[cell] != estimate.Distant[next], cell));
                    if (estimate.Distant[cell] != estimate.Distant[next])
                    {
                        rim.Add(Math.Abs(step));
                        rimSurface.Add(seen);
                        continue;
                    }

                    inside.Add(Math.Abs(step));
                    insideSurface.Add(seen);
                    long x = lattice.FirstColumn + column, y = lattice.FirstRow + row;
                    if (toEast ? Tile(x) == Tile(x + 1) : Tile(y) == Tile(y + 1))
                    {
                        continue;
                    }

                    across.Add(Math.Abs(step));
                    acrossSurface.Add(seen);
                    (long, long, bool) key = (Tile(x), Tile(y), toEast);
                    if (!edges.TryGetValue(key, out List<(int Cell, double Step)>? steps))
                    {
                        edges[key] = steps = [];
                    }

                    steps.Add((cell, step));
                }
            }
        }

        say(F($"steps of the estimated ground: {estimate.Cells} cells, {estimate.Near} from open ground near, {estimate.Far} far from it, {estimate.Usual} of them mostly with the usual difference, {estimate.Limited} estimates cut to the limit"));
        Show("far cells across the edge of two tiles, by cells", across);
        Show("  the surface there", acrossSurface);
        Show("between far cell and near estimate, by cells", rim);
        Show("  the surface there", rimSurface);
        Show("between two near estimates", nearOnly);
        Show("  the surface there", nearSurface);
        Show("between any two far cells", inside);
        Show("  the surface there", insideSurface);
        foreach ((double step, double seen, bool atRim, int at) in high.OrderByDescending(h => h.Step).Take(10))
        {
            say(F($"  high: {step:F1} m, surface {seen:F1} m, {(atRim ? "at a near estimate" : "between far cells")}, {grid.SouthY + (at / grid.Columns * grid.SpacingY):F4} N, {grid.WestX + (at % grid.Columns * grid.SpacingX):F4} E"));
        }


        // The middle step of each edge, so that a long edge counts once.
        (double Step, int Cells, int At)[] whole =
        [
            .. edges.Values.Where(steps => steps.Count >= 5).Select(steps =>
            {
                (int cell, double step) = steps.OrderBy(s => s.Step).ElementAt(steps.Count / 2);
                return (Math.Abs(step), steps.Count, cell);
            }).OrderByDescending(edge => edge.Item1),
        ];
        Show("far cells across the edge of two tiles, by edges of 5 cells and more", [.. whole.Select(edge => edge.Step)]);
        foreach ((double step, int cells, int at) in whole.Take(5))
        {
            say(F($"  {step:F1} m over {cells} cells near {grid.SouthY + (at / grid.Columns * grid.SpacingY):F3} N, {grid.WestX + (at % grid.Columns * grid.SpacingX):F3} E"));
        }

        void Show(string what, List<double> steps)
        {
            if (steps.Count == 0)
            {
                say(F($"  {what}: none"));
                return;
            }

            steps.Sort();
            say(F($"  {what}: {steps.Count}, middle {steps[steps.Count / 2]:F1} m, 90 % below {steps[steps.Count * 9 / 10]:F1} m, greatest {steps[^1]:F1} m"));
        }
    }

    private static ValueTask<SpokeSet> Scan(
        ISceneSource scenes, GeoPoint below, double height, double range, double length, CancellationToken ct,
        PpiOptions? options = null) =>
        new PpiRadar(scenes, null, options).ScanAsync(
            new PpiRequest
            {
                Radar = new PlatformState(
                    new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, height, VerticalReference.MeanSeaLevel),
                    null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero)),
                Scan = PpiRequest.TallBeam(0, 360, 1, 0, range),
                BlockLengthMetres = length,
            },
            ct);

    // Shares of the valid blocks behind the point below the radar. A finer picture is brought to the longer blocks:
    // a block is hidden there if all its parts are.
    private static void Compare(SpokeSet reference, SpokeSet other, string what, Action<string> say)
    {
        foreach ((string part, Func<double, bool> inside) in new (string, Func<double, bool>)[]
            { ("all", _ => true), ("northern half, mostly land", azimuth => azimuth is < 90 or > 270) })
        {
            int blocks = 0, onlyOther = 0, onlyReference = 0, darkReference = 0, darkOther = 0;
            foreach ((Spoke a, Spoke b) in reference.Spokes.Zip(other.Spokes).Where(pair => inside(pair.First.AzimuthDegrees)))
            {
                int parts = (int)Math.Round(b.BlockLengthMetres / a.BlockLengthMetres);
                double nearest = reference.Info.Radar!.Position.HeightMetres;
                for (int i = 0; i < b.Blocks.Length && (i + 1) * parts <= a.Blocks.Length; i++)
                {
                    if (i * b.BlockLengthMetres < nearest || (b.States is { } right && right.Span[i] != BlockState.Valid)
                        || (a.States is { } left && left.Slice(i * parts, parts).ToArray().Any(state => state != BlockState.Valid)))
                    {
                        continue;
                    }

                    bool hidden = !a.Blocks.Span.Slice(i * parts, parts).ContainsAnyExcept((ushort)0);
                    bool dark = b.Blocks.Span[i] == 0;
                    blocks++;
                    darkReference += hidden ? 1 : 0;
                    darkOther += dark ? 1 : 0;
                    onlyReference += hidden && !dark ? 1 : 0;
                    onlyOther += dark && !hidden ? 1 : 0;
                }
            }

            say(F($"{what}, {part}: {blocks} blocks; hidden {Share(darkReference)} and {Share(darkOther)}; hidden only in the first {Share(onlyReference)}, only in the second {Share(onlyOther)}, together {Share(onlyReference + onlyOther)}"));

            string Share(int count) => F($"{100.0 * count / Math.Max(1, blocks):F2} %");
        }
    }

    // Blocks behind the point below the radar whose echo comes to at least 90 % from built-up areas: the mean echo of
    // the areas over that of the single buildings, and the mean of the differences in decibels.
    private static void Brightness(SpokeSet single, SpokeSet areas, SpokeSet only, Action<string> say)
    {
        const double perDecibel = 1022 / 40.0;
        double singleSum = 0, areaSum = 0, differences = 0;
        int blocks = 0, both = 0;
        for (int s = 0; s < areas.Spokes.Length; s++)
        {
            Spoke a = single.Spokes[s], b = areas.Spokes[s];
            ReadOnlySpan<ushort> one = a.Blocks.Span, other = b.Blocks.Span, town = only.Spokes[s].Blocks.Span;
            for (int i = 0; i < other.Length; i++)
            {
                if (i * b.BlockLengthMetres < areas.Info.Radar!.Position.HeightMetres
                    || town[i] == 0 || town[i] < other[i] + (10 * Math.Log10(0.9) * perDecibel)
                    || (a.States is { } left && left.Span[i] != BlockState.Valid)
                    || (b.States is { } right && right.Span[i] != BlockState.Valid))
                {
                    continue;
                }

                blocks++;
                singleSum += Echo(one[i]);
                areaSum += Echo(other[i]);
                if (one[i] > 0)
                {
                    both++;
                    differences += (other[i] - one[i]) / perDecibel;
                }
            }
        }

        say(F($"  built-up blocks: {blocks}; areas of 5 m against buildings 30 m: mean echo {10 * Math.Log10(areaSum / singleSum):+0.0;-0.0} dB; mean difference of the {both} blocks with an echo in both {differences / Math.Max(1, both):+0.0;-0.0} dB"));

        static double Echo(ushort value) => value == 0 ? 0 : Math.Pow(10, ((value - 1) / perDecibel / 10) - 4);
    }

    private static (int Valid, int Outside, int Unseen, int Dark) Count(SpokeSet set)
    {
        int valid = 0, outside = 0, unseen = 0, dark = 0;
        foreach (Spoke spoke in set.Spokes)
        {
            for (int i = 0; i < spoke.Blocks.Length; i++)
            {
                BlockState state = spoke.States?.Span[i] ?? BlockState.Valid;
                valid += state == BlockState.Valid ? 1 : 0;
                outside += state == BlockState.OutsideCoverage ? 1 : 0;
                unseen += state == BlockState.NotObserved ? 1 : 0;
                dark += state == BlockState.Valid && spoke.Blocks.Span[i] == 0 ? 1 : 0;
            }
        }

        return (valid, outside, unseen, dark);
    }

    // Adds to each line the greatest memory since the line before, and what is still in use after a full collection
    // at the end of a stage if XRAYPRO_LIVE is set: that costs time and lowers what comes after, so such a run says nothing on the peak.
    private sealed class MemoryTrace : IDisposable
    {
        private readonly bool _live = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XRAYPRO_LIVE"));
        private readonly Action<string> _say;
        private readonly Timer _timer;
        private long _heap;
        private long _set;

        public MemoryTrace(Action<string> say)
        {
            _say = say;
            _timer = new Timer(_ => Look(), null, 50, 50);
        }

        public void Say(string line)
        {
            Look();
            string text = F($"{line} | heap at most {Interlocked.Exchange(ref _heap, 0) >> 20} MB, working set at most {Interlocked.Exchange(ref _set, 0) >> 20} MB");
            _say(_live && line.StartsWith("  stage", StringComparison.Ordinal) ? text + F($", in use {GC.GetTotalMemory(true) >> 20} MB") : text);
        }

        public void Dispose() => _timer.Dispose();

        private void Look()
        {
            _heap = Math.Max(_heap, GC.GetTotalMemory(false));
            _set = Math.Max(_set, Environment.WorkingSet);
        }
    }

    // Time, and the greatest working set while it runs.
    private static async Task<T> Timed<T>(string what, Action<string> say, Func<ValueTask<T>> work)
    {
        GC.Collect();
        long before = Environment.WorkingSet, most = before;
        var clock = Stopwatch.StartNew();
        Task<T> running = Task.Run(() => work().AsTask());
        while (await Task.WhenAny(running, Task.Delay(50, CancellationToken.None)) != running)
        {
            most = Math.Max(most, Environment.WorkingSet);
        }

        T result = await running;
        say(F($"{what}: {clock.Elapsed.TotalSeconds:F2} s, working set {before >> 20} MB before, at most {Math.Max(most, Environment.WorkingSet) >> 20} MB"));
        return result;
    }

    // North up, slant range outward, the radar in the middle; a grey picture without a library.
    private static void Picture(SpokeSet set, string path)
    {
        const int side = 1_200;
        var pixels = new byte[side * side];
        Spoke first = set.Spokes[0];
        double scale = first.Blocks.Length * first.BlockLengthMetres / (side / 2.0);
        for (int i = 0; i < pixels.Length; i++)
        {
            double east = (i % side) + 0.5 - (side / 2.0), north = (side / 2.0) - (i / side) - 0.5;
            int block = (int)(Math.Sqrt((east * east) + (north * north)) * scale / first.BlockLengthMetres);
            if (block < first.Blocks.Length)
            {
                double azimuth = (Math.Atan2(east, north) * 180 / Math.PI) + 720;
                double from = first.AzimuthDegrees - (set.SpokeSpacingDegrees / 2);
                int spoke = (int)((azimuth - from) / set.SpokeSpacingDegrees) % set.Spokes.Length;
                pixels[i] = (byte)(set.Spokes[spoke].Blocks.Span[block] / 4);
            }
        }

        using FileStream file = File.Create(path);
        file.Write(System.Text.Encoding.ASCII.GetBytes(F($"P5\n{side} {side}\n255\n")));
        file.Write(pixels);
    }

    private static async Task RunAsync(Func<PbfMapSource, IElevationSource, Action<string>, string, CancellationToken, Task> work)
    {
        string? data = Environment.GetEnvironmentVariable("XRAYPRO_DATA");
        string? report = Environment.GetEnvironmentVariable("XRAYPRO_MEASURE");
        Assert.SkipUnless(!string.IsNullOrEmpty(report) && data is not null, "Measuring was not asked for.");
        var writing = new Lock();
        void Say(string line)
        {
            lock (writing)
            {
                File.AppendAllText(report!, line + Environment.NewLine);
            }
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var guard = new Timer(
            _ =>
            {
                if (Environment.WorkingSet > 4L << 30 && !stop.IsCancellationRequested)
                {
                    Say("stopped above 4 GB");
                    stop.Cancel();
                }
            },
            null, 200, 200);
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            foreach (string file in Directory.GetFiles(data!, Surface))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }

            string? kept = Environment.GetEnvironmentVariable("XRAYPRO_TILES");
            var map = new PbfMapSource(
                Path.Combine(data!, Extract), Credit("osm"), string.IsNullOrEmpty(kept) ? Path.Combine(folder, "map") : kept);
            await map.PrepareAsync(stop.Token);
            var surface = new ElevationTileSource(folder, new ElevationDescriptor(
                Credit("glo30"), ElevationKind.Surface, ElevationCrs.Wgs84, 30, new VerticalDatum("EGM2008"), null));
            await work(map, surface, Say, Path.GetDirectoryName(Path.GetFullPath(report!))!, stop.Token);
        }
        finally
        {
            // The timer may still be in its last call.
            await guard.DisposeAsync();
            Directory.Delete(folder, true);
        }
    }

    private static SourceDescriptor Credit(string id) => new(new DataCredit
    {
        SourceId = id,
        AttributionText = "Local measurement only",
        LicenceName = "see the data folder",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // Only built-up areas echo, as strongly as in the usual table.
    private sealed class OnlyTowns : IEchoStrength
    {
        public string Name => "measuring/towns";

        public double Of(SurfaceClass material) => material == SurfaceClass.BuiltUp ? new EchoStrength().Of(material) : 0;
    }

    // Asks for the estimated ground and one way of objects, whatever PPI wants, keeps the scene, and can give the
    // built-up areas another height. One block length and one place for each.
    private sealed class Held(ISceneSource inner, SceneObjects objects) : ISceneSource
    {
        private Scene? _scene;

        public float Height { get; set; } = 5;

        public async ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            _scene ??= await inner.GetSceneAsync(
                new SceneRequest
                {
                    Frame = request.Frame,
                    RequestedArea = request.RequestedArea,
                    LoadedArea = request.LoadedArea,
                    SmallestDetailMetres = request.SmallestDetailMetres,
                    Time = request.Time,
                    SurfacePolicy = SurfaceModelPolicy.EstimateGround,
                    Objects = objects,
                },
                ct);
            if (objects == SceneObjects.Single)
            {
                return _scene;
            }

            var parts = new SceneParts
            {
                Frame = _scene.Frame, Terrain = _scene.Terrain, Credits = _scene.Credits, Report = _scene.Report,
            };
            foreach (SurfacePatch patch in _scene.Surfaces)
            {
                parts.Surfaces.Add(patch.Class == SurfaceClass.BuiltUp ? patch with { MeanObjectHeightMetres = Height } : patch);
            }

            foreach (BridgeDeck deck in _scene.Bridges)
            {
                parts.Bridges.Add(deck);
            }

            foreach (Prop prop in _scene.Props)
            {
                parts.Props.Add(prop);
            }

            return Scene.Create(parts);
        }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
