using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

/// <summary>
/// A measuring run over the real data of the test place, not a check. It runs only where XRAYPRO_DATA
/// names the data folder and XRAYPRO_MEASURE names the file for the figures. XRAYPRO_TILES may name a
/// folder that keeps the sorted tiles and the found water levels, so that a later run does not sort or
/// search them again.
/// </summary>
public sealed class RealMapMeasurements
{
    private const string Extract = "tuebingen-regbez-261221.osm.pbf";

    private const string Surface = "Copernicus_DSM_COG_10_N47_00_E009_00_DEM.tif";

    private static readonly GeoBounds Place = new(47.645, 9.460, 47.665, 9.500);

    [Fact]
    public async Task MeasureTheTestPlace()
    {
        string? data = Environment.GetEnvironmentVariable("XRAYPRO_DATA");
        string? report = Environment.GetEnvironmentVariable("XRAYPRO_MEASURE");
        Assert.SkipUnless(!string.IsNullOrEmpty(report) && data is not null, "Measuring was not asked for.");
        Assert.True(
            File.Exists(Path.Combine(data!, Extract)) && File.Exists(Path.Combine(data!, Surface))
                && Directory.EnumerateFiles(data!, "dgm1_*.zip").Any(),
            "The data folder lacks the extract or a tile.");
        CancellationToken ct = TestContext.Current.CancellationToken;
        void Say(string line) => File.AppendAllText(report!, line + Environment.NewLine);

        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // 1. The first sort, before anything else takes memory, and a request after it.
            string? kept = Environment.GetEnvironmentVariable("XRAYPRO_TILES");
            var map = new PbfMapSource(
                Path.Combine(data!, Extract), Credit("osm"),
                string.IsNullOrEmpty(kept) ? Path.Combine(folder, "map") : kept);
            string sorted = map.TileFolder()!;
            bool before = Directory.Exists(sorted);
            string Peak()
            {
                using Process process = Process.GetCurrentProcess();
                return F($"peak working set of the test process so far {process.PeakWorkingSet64 >> 20} MB");
            }

            var clock = Stopwatch.StartNew();
            await map.PrepareAsync(ct);
            Say(F($"tiles were already sorted: {before}; PrepareAsync: {clock.Elapsed.TotalSeconds:F1} s, {Peak()}"));
            clock.Restart();
            int tileCount = await map.ReadEveryTileAsync(ct);
            Say(F($"every tile read once: {tileCount} tiles in {clock.Elapsed.TotalSeconds:F1} s"));
            clock.Restart();
            await map.GetFeaturesAsync(Place, MapLayers.All, ct);
            Say(F($"first request: {clock.Elapsed.TotalSeconds:F1} s, {Peak()}"));

            FileInfo[] tiles = [.. new DirectoryInfo(sorted).EnumerateFiles("*.pbf")];
            long Bytes(string name) => tiles.FirstOrDefault(tile => tile.Name == name)?.Length ?? 0;
            Say(F($"sorted tiles: {tiles.Length} files, {tiles.Sum(tile => tile.Length)} bytes total, large tile {Bytes("large.pbf")} bytes, large water tile {Bytes("w-large.pbf")} bytes, road tiles {tiles.Where(tile => tile.Name.StartsWith("r-", StringComparison.Ordinal)).Sum(tile => tile.Length)} bytes"));

            clock.Restart();
            MapData place = await map.GetFeaturesAsync(Place, MapLayers.All, ct);
            Say(F($"same request again: {clock.Elapsed.TotalSeconds:F2} s"));
            clock.Restart();
            await map.GetFeaturesAsync(new GeoBounds(47.70, 9.55, 47.72, 9.59), MapLayers.All, ct);
            Say(F($"request elsewhere: {clock.Elapsed.TotalSeconds:F2} s"));

            StepThree(place, Say);

            (IElevationSource ground, IElevationSource surface) = Elevation(data!, folder);
            var timedMap = new TimedMap(map);
            IElevationSource[] sources = [new TimedElevation(ground, Say), new TimedElevation(surface, Say)];
            string? levels = string.IsNullOrEmpty(kept) ? null : kept;
            var scenes = new GeoSceneSource(timedMap, sources, cacheFolder: levels);

            // 3 and 4. The test block: 1 km square around the town hall, with the time of each stage.
            SceneRequest block = Request(new GeoBounds(47.6465, 9.4743, 47.6555, 9.4877), 1);
            var rejected = new HashSet<(string Object, string Key, string Value)>();
            map.Rejected = (item, key, value) => rejected.Add((item, key, value));
            scenes.Trace = line => { if (line.StartsWith("  stage", StringComparison.Ordinal)) { Say(line); } };
            timedMap.Say = Say;
            clock.Restart();
            Scene scene = await scenes.GetSceneAsync(block, ct);
            Say(F($"test block, GetSceneAsync: {clock.Elapsed.TotalSeconds:F2} s"));
            map.Rejected = null;
            clock.Restart();
            await scenes.GetSceneAsync(block, ct);
            Say(F($"test block, second GetSceneAsync, same scene source: {clock.Elapsed.TotalSeconds:F2} s"));
            clock.Restart();
            await new GeoSceneSource(timedMap, sources, cacheFolder: levels) { Trace = scenes.Trace }.GetSceneAsync(block, ct);
            Say(F($"test block, second GetSceneAsync, new scene source: {clock.Elapsed.TotalSeconds:F2} s"));
            clock.Restart();
            await scenes.GetHeightExtentAsync(block, ct);
            Say(F($"test block, GetHeightExtentAsync, after GetSceneAsync and with its water levels cached: {clock.Elapsed.TotalSeconds:F2} s"));
            clock.Restart();
            var fresh = new GeoSceneSource(timedMap, sources, cacheFolder: levels) { Trace = scenes.Trace };
            await fresh.GetHeightExtentAsync(block, ct);
            Say(F($"test block, GetHeightExtentAsync, by a new scene source: {clock.Elapsed.TotalSeconds:F2} s"));
            timedMap.Say = null;
            Say(F($"test block, terrain from {scene.Report.Terrain.SourceId}, heights {scene.Report.BuildingHeights}"));
            foreach (Notice notice in scene.Report.Notices)
            {
                Say(F($"  notice {notice.Code}: {notice.Text}"));
            }

            Say(F($"unreadable tags of the test block request, by key: {rejected.Count}"));
            foreach (var key in rejected.GroupBy(r => r.Key).OrderByDescending(g => g.Count()))
            {
                string values = string.Join(", ", key.GroupBy(r => r.Value).OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key, StringComparer.Ordinal).Take(5).Select(g => F($"\"{g.Key}\" x {g.Count()}")));
                Say(F($"  {key.Key}: {key.Count()}; {values}"));
            }

            await Bounds(map, sources, scene, block, Say, ct);
            await Water(
                () => new PbfMapSource(Path.Combine(data!, Extract), Credit("osm"), Path.GetDirectoryName(sorted)),
                timedMap.LargestWater!.Value, Say, ct);

            // 5. The bridges of the whole test place, with every support.
            Say("bridge heights are metres above the frame's tangent plane, its origin at 400 m");
            scenes.Trace = Say;
            Scene wide = await scenes.GetSceneAsync(Request(Place, 4), ct);
            scenes.Trace = null;
            Say(F($"test place, terrain from {wide.Report.Terrain.SourceId}"));
            foreach (Notice notice in wide.Report.Notices.Where(n => n.Code.Contains("bridge", StringComparison.Ordinal)))
            {
                Say(F($"  notice {notice.Code}: {notice.Text}"));
            }

            MapData around = await map.GetFeaturesAsync(Grow(Place, 0.01), MapLayers.All, ct);
            Bridges(wide, around, Say);

            // The same on the finest terrain, to see what the spacing of 4 m does to the ends.
            try
            {
                Say("test place again with terrain at 1 m:");
                Bridges(await scenes.GetSceneAsync(Request(Place, 1), ct), around, Say);
            }
            catch (XrayproException error)
            {
                Say(F($"  not possible: {error.Message}"));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Ground targets of a region, in growing steps. Every line is written at once, and the run stops by itself
    // above 4 GB, so that a stopped run still tells something.
    [Fact]
    public async Task MeasureGroundTargets()
    {
        (PbfMapSource map, Action<string> say, string folder) = await RoadMapAsync();
        try
        {
            using var guard = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var centre = new GeoPoint(48.4, 9.2);
            var noon = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

            // One line for each map request, with its place, so that a slow cell can be found.
            map.Trace = line => say("    " + line);
            foreach (double radius in new double[] { 10_000, 25_000, 50_000, 100_000 })
            {
                var area = new GeoBounds(
                    Geodesy.From(centre, 180, radius).Point.LatitudeDegrees, Geodesy.From(centre, 270, radius).Point.LongitudeDegrees,
                    Geodesy.From(centre, 0, radius).Point.LatitudeDegrees, Geodesy.From(centre, 90, radius).Point.LongitudeDegrees);
                var world = new World.RadarWorld(new World.WorldOptions { Seed = 1, RouteTimeout = TimeSpan.FromHours(2) }, map);
                foreach ((string what, DateTimeOffset time) in new[] { ("first", noon), ("repeated", noon), ("10 minutes later", noon.AddMinutes(10)) })
                {
                    var clock = Stopwatch.StartNew();
                    Task<SourceResult<Target>> asked = world.GetTargetsAsync(
                        new TargetQuery(area, TargetType.Ground, [time], null), guard.Token).AsTask();
                    string Figures()
                    {
                        using Process process = Process.GetCurrentProcess();
                        (long cells, long nodes) = world.RoadsLoaded;
                        return F($"radius {radius / 1000} km, {what}: {clock.Elapsed.TotalSeconds:F1} s, {cells} cells built, {nodes} nodes, working set {process.WorkingSet64 >> 20} MB, managed heap {GC.GetTotalMemory(false) >> 20} MB");
                    }

                    int ticks = 0;
                    while (await Task.WhenAny(asked, Task.Delay(200, CancellationToken.None)) != asked)
                    {
                        if (Environment.WorkingSet > 4L << 30)
                        {
                            say("stopped above 4 GB: " + Figures());
                            await guard.CancelAsync();
                            await Task.WhenAny(asked);
                            return;
                        }

                        if (++ticks % 25 == 0)
                        {
                            say("  " + Figures());
                        }
                    }

                    SourceResult<Target> found = await asked;
                    say(F($"{Figures()}, {found.Items.Length} targets in the box"));
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // An MTI scan of ground targets from the roads over real terrain: 120 degrees, looking east, in growing ranges.
    // Every line is written at once, and a scan stops by itself above 4 GB.
    [Fact]
    public async Task MeasureGroundScan()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (PbfMapSource map, Action<string> say, string folder) = await RoadMapAsync();
        try
        {
            string data = Environment.GetEnvironmentVariable("XRAYPRO_DATA")!;
            Assert.True(
                File.Exists(Path.Combine(data, Surface)) && Directory.EnumerateFiles(data, "dgm1_*.zip").Any(),
                "The data folder lacks a terrain tile.");
            string? kept = Environment.GetEnvironmentVariable("XRAYPRO_TILES");
            string levels = string.IsNullOrEmpty(kept) ? Path.Combine(folder, "levels") : kept;
            string tiles = Path.GetDirectoryName(map.TileFolder()!)!;
            (IElevationSource ground, IElevationSource surface) = Elevation(data, folder);
            IElevationSource[] sources = [ground, surface];
            var noon = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

            // The radar of the wide scan of the test place stands south of the extract, so that a short range
            // finds few roads or none. The second radar stands inside it.
            (string Name, GeoPoint Below)[] radars =
            [
                ("radar of the wide scan, 47.50 9.15", new GeoPoint(47.5, 9.15)),
                ("radar inside the extract, 47.60 9.20", new GeoPoint(47.6, 9.2)),
            ];
            MtiRequest Scanning(GeoPoint below, double range, DateTimeOffset time) => new()
            {
                Type = TargetType.Ground,
                Radar = new PlatformState(
                    new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3_000, VerticalReference.MeanSeaLevel),
                    new Velocity(0, 0, 0), 0, noon),
                Time = time,
                Scan = Scan.Create(new Sector(90, 120, 0, 180, 0, range), 2),
            };

            // The terrain files are unpacked above; a short scan of each radar opens them.
            var opening = Stopwatch.StartNew();
            foreach ((_, GeoPoint below) in radars)
            {
                await new MtiRadar(new FixedTargets([]), terrain: new GeoSceneSource(map, sources, cacheFolder: levels))
                    .ScanAsync(Scanning(below, 1_000, noon), ct);
            }

            say(F($"ground scan: map tiles sorted and terrain opened before the first range, {opening.Elapsed.TotalSeconds:F1} s for the latter. Each world has its own map source and scene source; water levels are kept in a folder."));

            foreach ((string name, GeoPoint below) in radars)
            {
                say(name);
                foreach (double range in new double[] { 10_000, 25_000, 50_000 })
                {
                    async Task<GroundScanner> Fresh(TimeSpan timeout)
                    {
                        var own = new PbfMapSource(Path.Combine(data, Extract), Credit("osm"), tiles);
                        await own.PrepareAsync(ct);
                        var targets = new TimedTargets(
                            new World.RadarWorld(new World.WorldOptions { Seed = 1, RouteTimeout = timeout }, own));
                        var radar = new MtiRadar(targets, terrain: new GeoSceneSource(own, sources, cacheFolder: levels))
                        {
                            Trace = line => say("      " + line),
                        };
                        return new GroundScanner(radar, targets);
                    }

                    string at = F($"{range / 1000} km");
                    GroundScanner usual = await Fresh(TimeSpan.FromSeconds(30));
                    for (int attempt = 1; attempt <= 10; attempt++)
                    {
                        if (await usual.Run(Scanning(below, range, noon), F($"{at}, timeout 30 s, attempt {attempt}"), say, ct) != Outcome.Refused)
                        {
                            break;
                        }
                    }

                    GroundScanner patient = await Fresh(TimeSpan.FromMinutes(10));
                    foreach ((string what, DateTimeOffset time) in new[] { ("first", noon), ("repeated", noon), ("10 s later", noon.AddSeconds(10)) })
                    {
                        if (await patient.Run(Scanning(below, range, time), $"{at}, timeout 10 min, {what}", say, ct) != Outcome.Scanned)
                        {
                            break;
                        }
                    }
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private enum Outcome
    {
        Scanned,
        Refused,
        Stopped,
    }

    private sealed record GroundScanner(MtiRadar Radar, TimedTargets Targets)
    {
        public async Task<Outcome> Run(MtiRequest request, string what, Action<string> say, CancellationToken ct)
        {
            using var guard = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Targets.Reset();
            var clock = Stopwatch.StartNew();
            Task<MtiScan> asked = Radar.ScanAsync(request, guard.Token).AsTask();
            long most = Environment.WorkingSet;
            while (await Task.WhenAny(asked, Task.Delay(200, CancellationToken.None)) != asked)
            {
                most = Math.Max(most, Environment.WorkingSet);
                if (most > 4L << 30)
                {
                    say(F($"{what}: stopped above 4 GB after {clock.Elapsed.TotalSeconds:F1} s"));
                    await guard.CancelAsync();
                    await Task.WhenAny(asked);
                    return Outcome.Stopped;
                }
            }

            try
            {
                MtiScan scan = await asked;
                double seconds = clock.Elapsed.TotalSeconds;
                most = Math.Max(most, Environment.WorkingSet);
                say(F($"{what}: {seconds:F1} s, of it targets {Targets.Seconds:F1} s and the scan itself {seconds - Targets.Seconds:F1} s; {Targets.Found} targets, {scan.Plots.Count} plots, {scan.Tracks.Count} tracks; working set at the most {most >> 20} MB"));
                foreach (Notice notice in scan.Info.Notices)
                {
                    say(F($"      notice {notice.Code}: {notice.Text}"));
                }

                return Outcome.Scanned;
            }
            catch (DataUnavailableException error)
            {
                say(F($"{what}: refused after {clock.Elapsed.TotalSeconds:F1} s: {error.Message}; working set at the most {most >> 20} MB"));

                // Missing data stays missing; only a refusal that may pass is worth another attempt.
                return error.MayRetry ? Outcome.Refused : Outcome.Stopped;
            }
        }
    }

    // Notes how long the targets take and how many there are.
    private sealed class TimedTargets(ITargetSource inner) : ITargetSource
    {
        public IReadOnlyList<SeedUse> Seeds => inner.Seeds;

        public double Seconds { get; private set; }

        public int Found { get; private set; }

        public void Reset() => (Seconds, Found) = (0, 0);

        public async ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            SourceResult<Target> found = await inner.GetTargetsAsync(query, ct);
            (Seconds, Found) = (clock.Elapsed.TotalSeconds, found.Items.Length);
            return found;
        }
    }

    // Maritime targets of three waters, in growing steps: a lake, a sea with islands and an open sea made up here.
    // Every line is written at once, and a step stops by itself above 4 GB.
    [Fact]
    public async Task MeasureMaritimeTargets()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (PbfMapSource lake, Action<string> say, string folder) = await RoadMapAsync();
        try
        {
            say("Lake Constance, from the usual extract");
            await Vessels(lake, new GeoPoint(47.62, 9.40), [25_000, 50_000], true, say, ct);

            string? coast = Environment.GetEnvironmentVariable("XRAYPRO_COAST");
            string extract = coast is null ? "" : Path.Combine(coast, "malta-latest.osm.pbf");
            if (File.Exists(extract))
            {
                var malta = new PbfMapSource(extract, Credit("osm"), Path.Combine(folder, "malta"));
                await malta.PrepareAsync(ct);
                using (ExtractStream stream = ExtractStream.Open(extract, "osm"))
                {
                    GeoBounds box = PbfHeader.ReadBounds(stream)!.Value;
                    say(F($"Malta; the extract covers {box.SouthDegrees:F2} to {box.NorthDegrees:F2} north, {box.WestDegrees:F2} to {box.EastDegrees:F2} east. Where a region or the reach of its cells goes beyond that, the sea ends at the edge of the extract."));
                }

                await Vessels(malta, new GeoPoint(35.92, 14.42), [25_000, 50_000], true, say, ct);
                await HardWaters(malta, say, ct);
            }
            else
            {
                say("Malta: not measured, XRAYPRO_COAST has no malta-latest.osm.pbf");
            }

            say("open sea, made up: one water area");
            await Vessels(new OpenSea(), new GeoPoint(30, -40), [25_000, 50_000, 100_000], false, say, ct);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task Vessels(
        IMapSource map, GeoPoint centre, double[] radii, bool checkLand, Action<string> say, CancellationToken ct)
    {
        var noon = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        foreach (double radius in radii)
        {
            var area = new GeoBounds(
                Geodesy.From(centre, 180, radius).Point.LatitudeDegrees, Geodesy.From(centre, 270, radius).Point.LongitudeDegrees,
                Geodesy.From(centre, 0, radius).Point.LatitudeDegrees, Geodesy.From(centre, 90, radius).Point.LongitudeDegrees);
            long before = GC.GetTotalMemory(true);
            var world = new World.RadarWorld(new World.WorldOptions { Seed = 1, RouteTimeout = TimeSpan.FromMinutes(10) }, map);
            List<(double Degrees, double Seconds)[]> routes = Collect(world);

            (TimeSpan Map, TimeSpan Grid, TimeSpan Allowed, TimeSpan Routes) spent = default;
            foreach (string what in new[] { "first", "repeated" })
            {
                if (await Asked(world, area, [noon], F($"radius {radius / 1000} km, {what}"), say, ct) is null)
                {
                    return;
                }

                var now = world.Maritime!.Spent;
                say(F($"    summed over what runs at once: map requests {(now.Map - spent.Map).TotalSeconds:F1} s, grids {(now.Grid - spent.Grid).TotalSeconds:F1} s, allowed places {(now.Allowed - spent.Allowed).TotalSeconds:F1} s, routes {(now.Routes - spent.Routes).TotalSeconds:F1} s"));
                spent = now;
                (int cells, int vessels) = world.Maritime.Loaded;
                say(F($"    {cells} cells, {vessels} vessels in them, held {(GC.GetTotalMemory(true) - before) >> 20} MB"));
            }

            if (checkLand && !await Land(world, map, area, noon, F($"radius {radius / 1000} km"), say, ct))
            {
                return;
            }

            TurnFigures(F($"radius {radius / 1000} km"), routes, say);

            // The lake and the island hold few vessels; a denser world tries the land check on more of them.
            if (checkLand && radius == radii[0])
            {
                var dense = new World.RadarWorld(
                    new World.WorldOptions { Seed = 1, RouteTimeout = TimeSpan.FromMinutes(10), MaritimeTargetsPerSquareKilometre = 0.1 }, map);
                List<(double Degrees, double Seconds)[]> denseRoutes = Collect(dense);
                await Land(dense, map, area, noon, F($"radius {radius / 1000} km, ten times as many vessels"), say, ct);
                TurnFigures(F($"radius {radius / 1000} km, ten times as many vessels"), denseRoutes, say);
            }
        }
    }

    private static List<(double Degrees, double Seconds)[]> Collect(World.RadarWorld world)
    {
        var routes = new List<(double Degrees, double Seconds)[]>();
        world.Maritime!.Planned = route =>
        {
            lock (routes)
            {
                routes.Add([.. route.Turns()]);
            }
        };
        return routes;
    }

    // One turn is a run of short lines that turn.
    private static void TurnFigures(string what, List<(double Degrees, double Seconds)[]> routes, Action<string> say)
    {
        double highest = 0;
        int turns = 0, fast = 0, turned = 0;
        foreach ((double Degrees, double Seconds)[] route in routes)
        {
            double rate = 0;
            bool turning = false;
            int before = turns;
            foreach ((double degrees, double seconds) in route.Append((0, 1)))
            {
                if (degrees > 0.01)
                {
                    turning = true;
                    rate = Math.Max(rate, degrees / seconds);
                }
                else if (turning)
                {
                    turns++;
                    fast += rate > 10 ? 1 : 0;
                    highest = Math.Max(highest, rate);
                    (turning, rate) = (false, 0);
                }
            }

            turned += turns > before ? 1 : 0;
        }

        say(F($"{what}: {routes.Count} routes planned, {turned} of them turn, {turns} turns, {fast} above 10 degrees/s, highest {highest:F1} degrees/s"));
    }

    // Routes between places where a vessel has to turn, at three speeds, through the same network and route code.
    private static async Task HardWaters(PbfMapSource map, Action<string> say, CancellationToken ct)
    {
        (string Name, GeoPoint From, GeoPoint To)[] trips =
        [
            ("Grand Harbour to the open sea", new(35.8890, 14.5200), new(35.9100, 14.5500)),
            ("Marsamxett to the Grand Harbour", new(35.9010, 14.5050), new(35.8890, 14.5200)),
            ("Marsaxlokk harbour to the east", new(35.8350, 14.5450), new(35.8600, 14.6000)),
            ("Mgarr harbour to Cirkewwa, through the channel", new(36.0240, 14.2990), new(35.9900, 14.3270)),
            ("Mgarr harbour past Comino", new(36.0240, 14.2990), new(36.0050, 14.3600)),
            ("the Grand Harbour to Mgarr harbour", new(35.8890, 14.5200), new(36.0240, 14.2990)),
        ];
        var all = new List<(double Degrees, double Seconds)[]>();
        foreach ((string name, GeoPoint from, GeoPoint to) in trips)
        {
            var centre = new GeoPoint(
                (from.LatitudeDegrees + to.LatitudeDegrees) / 2, (from.LongitudeDegrees + to.LongitudeDegrees) / 2);
            var around = new GeoBounds(
                centre.LatitudeDegrees - 0.25, centre.LongitudeDegrees - 0.3,
                centre.LatitudeDegrees + 0.25, centre.LongitudeDegrees + 0.3);
            MapData data = await map.GetFeaturesAsync(around, MapLayers.Water, ct);
            var plane = World.Ground.RoadPlane.At(centre);
            var network = World.Maritime.WaterNetwork.Build(plane, data.Water, 20_000, ct);

            // The open place of the network nearest to the wanted one.
            (int Node, double Metres) Nearest(GeoPoint wanted)
            {
                (double east, double north) = plane.Offset(plane.Centre, World.Ground.RoadPoint.Of(wanted));
                var at = new World.Maritime.Place(east, north);
                (int node, double metres) = (-1, double.PositiveInfinity);
                for (int i = 0; i < network.Nodes; i++)
                {
                    if (network.IsOpen(i) && (network.At(i) - at).Length < metres)
                    {
                        (node, metres) = (i, (network.At(i) - at).Length);
                    }
                }

                return (node, metres);
            }

            (int first, double off) = Nearest(from);
            (int last, double offEnd) = Nearest(to);
            List<World.Maritime.Place>? way = first < 0 || last < 0 || first == last ? null : network.Route(first, last, ct);
            if (way is null)
            {
                say(F($"{name}: no way; the nearest water is {off:F0} and {offEnd:F0} m from the places"));
                continue;
            }

            foreach (double speed in new double[] { 2, 8, 15 })
            {
                var route = World.Maritime.VesselRoute.Along(network, way, speed, ct);
                (double Degrees, double Seconds)[] lines = [.. route.Turns()];
                all.Add(lines);
                double seconds = lines.Sum(line => line.Seconds) + 60;
                TargetState[] states = [.. Enumerable.Range(0, (int)(seconds / 2) + 2).Select(i => route.At(i * 2))];
                Func<GeoPoint, bool> wet = Wet(data);
                int ashore = states.Count(state => !wet(state.Position.Point));
                TurnFigures(F($"{name}, {speed} m/s, {seconds:F0} s, ends {off:F0} and {offEnd:F0} m off, {ashore} of {states.Length} places on land"), [lines], say);
            }
        }

        TurnFigures("all routes through hard waters", all, say);
    }

    // Whether a place is inside the outline and outside the islands of some water area of the map.
    private static Func<GeoPoint, bool> Wet(MapData data)
    {
        var water = data.Water.Select(body => (
            Rings: body.Islands.Prepend(body.Outline).ToArray(),
            South: body.Outline.Min(p => p.LatitudeDegrees), North: body.Outline.Max(p => p.LatitudeDegrees),
            West: body.Outline.Min(p => p.LongitudeDegrees), East: body.Outline.Max(p => p.LongitudeDegrees))).ToArray();
        return at => water.Any(body =>
        {
            if (at.LatitudeDegrees < body.South || at.LatitudeDegrees > body.North
                || at.LongitudeDegrees < body.West || at.LongitudeDegrees > body.East)
            {
                return false;
            }

            // Inside the outline and outside the islands: an odd number of edges to the east.
            bool inside = false;
            foreach (var ring in body.Rings)
            {
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    GeoPoint a = ring[i], b = ring[j];
                    if (a.LatitudeDegrees > at.LatitudeDegrees != b.LatitudeDegrees > at.LatitudeDegrees
                        && at.LongitudeDegrees < a.LongitudeDegrees + ((at.LatitudeDegrees - a.LatitudeDegrees)
                            / (b.LatitudeDegrees - a.LatitudeDegrees) * (b.LongitudeDegrees - a.LongitudeDegrees)))
                    {
                        inside = !inside;
                    }
                }
            }

            return inside;
        });
    }

    // One request, with the most memory seen while it ran; null if it was stopped or refused.
    private static async Task<SourceResult<Target>?> Asked(
        World.RadarWorld world, GeoBounds area, DateTimeOffset[] times, string what, Action<string> say, CancellationToken ct)
    {
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var clock = Stopwatch.StartNew();
        Task<SourceResult<Target>> asked = world.GetTargetsAsync(
            new TargetQuery(area, TargetType.Maritime, times, null), guard.Token).AsTask();
        long most = Environment.WorkingSet;
        int ticks = 0;
        while (await Task.WhenAny(asked, Task.Delay(200, CancellationToken.None)) != asked)
        {
            most = Math.Max(most, Environment.WorkingSet);
            if (most > 4L << 30)
            {
                say(F($"{what}: stopped above 4 GB after {clock.Elapsed.TotalSeconds:F1} s"));
                await guard.CancelAsync();
                await Task.WhenAny(asked);
                return null;
            }

            if (++ticks % 25 == 0)
            {
                (int cells, int vessels) = world.Maritime!.Loaded;
                say(F($"  {what}: {clock.Elapsed.TotalSeconds:F1} s, {cells} cells, {vessels} vessels, working set {Environment.WorkingSet >> 20} MB"));
            }
        }

        try
        {
            SourceResult<Target> found = await asked;
            say(F($"{what}: {clock.Elapsed.TotalSeconds:F1} s, {found.Items.Length} targets in the box, working set {Environment.WorkingSet >> 20} MB, at the most {most >> 20} MB"));
            foreach (Notice notice in found.Notices)
            {
                say(F($"    notice {notice.Code}: {notice.Text}"));
            }

            return found;
        }
        catch (DataUnavailableException error)
        {
            say(F($"{what}: refused after {clock.Elapsed.TotalSeconds:F1} s: {error.Message}"));
            return null;
        }
    }

    // Every vessel at 100 times over two periods, against the outlines and islands the map gives.
    private static async Task<bool> Land(
        World.RadarWorld world, IMapSource map, GeoBounds area, DateTimeOffset noon, string what,
        Action<string> say, CancellationToken ct)
    {
        DateTimeOffset[] times = [.. Enumerable.Range(0, 100).Select(i => noon.AddSeconds(i * 72))];
        if (await Asked(world, area, times, what + ", 100 times", say, ct) is not { } found)
        {
            return false;
        }

        // A vessel that is in the box once is never farther than 40 km from it.
        MapData data = await map.GetFeaturesAsync(Grow(area, 0.6), MapLayers.Water, ct);
        Func<GeoPoint, bool> wet = Wet(data);
        var rings = data.Water.SelectMany(body => body.Islands.Prepend(body.Outline)).ToArray();
        double Shore(GeoPoint at)
        {
            double east = 111_320 * Math.Cos(at.LatitudeDegrees * Math.PI / 180), nearest = double.PositiveInfinity;
            foreach (var ring in rings)
            {
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    double ax = (ring[i].LongitudeDegrees - at.LongitudeDegrees) * east;
                    double ay = (ring[i].LatitudeDegrees - at.LatitudeDegrees) * 111_320;
                    double dx = ((ring[j].LongitudeDegrees - at.LongitudeDegrees) * east) - ax;
                    double dy = ((ring[j].LatitudeDegrees - at.LatitudeDegrees) * 111_320) - ay;
                    double square = (dx * dx) + (dy * dy);
                    double share = square == 0 ? 0 : Math.Clamp(-((ax * dx) + (ay * dy)) / square, 0, 1);
                    double x = ax + (share * dx), y = ay + (share * dy);
                    nearest = Math.Min(nearest, Math.Sqrt((x * x) + (y * y)));
                }
            }

            return nearest;
        }

        int ashore = 0;
        foreach (Target vessel in found.Items)
        {
            for (int i = 0; i < times.Length; i++)
            {
                GeoPoint at = vessel.States[i].Position.Point;
                if (!wet(at) && ++ashore <= 50)
                {
                    say(F($"    ON LAND: {times[i]:HH:mm:ss}, {at.LatitudeDegrees:F6} {at.LongitudeDegrees:F6}, {Shore(at):F1} m from the shore"));
                }
            }
        }

        say(F($"{what}: {found.Items.Length} vessels at {times.Length} times, {ashore} places on land"));
        return true;
    }

    private sealed class OpenSea : IMapSource
    {
        public SourceDescriptor Descriptor => Credit("made-up");

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct) =>
            ValueTask.FromResult(new MapData
            {
                Water =
                [
                    new WaterBody(
                        new FeatureId("sea"), WaterKind.Sea,
                        [new GeoPoint(27, -43), new GeoPoint(27, -37), new GeoPoint(33, -37), new GeoPoint(33, -43)], []),
                ],
            });
    }

    // What one home cell holds and allocates: the map request, the network, the allowed points and the routes.
    [Fact]
    public async Task MeasureOneRoadCell()
    {
        (PbfMapSource map, Action<string> say, string folder) = await RoadMapAsync();
        try
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            foreach (GeoPoint centre in new[] { new GeoPoint(48.4, 9.2), new GeoPoint(48.52, 9.05) })
            {
                var bounds = new GeoBounds(
                    centre.LatitudeDegrees - 0.0907, centre.LongitudeDegrees - 0.137,
                    centre.LatitudeDegrees + 0.0907, centre.LongitudeDegrees + 0.137);
                long held = 0, allocated = 0;
                var clock = new Stopwatch();
                void Start()
                {
                    held = GC.GetTotalMemory(true);
                    allocated = GC.GetTotalAllocatedBytes(true);
                    clock.Restart();
                }

                void Done(string what)
                {
                    double seconds = clock.Elapsed.TotalSeconds;
                    long made = GC.GetTotalAllocatedBytes(true) - allocated;
                    using Process process = Process.GetCurrentProcess();
                    say(F($"  {what}: {seconds:F2} s, allocated {made >> 20} MB, held {(GC.GetTotalMemory(true) - held) >> 20} MB, peak working set {process.PeakWorkingSet64 >> 20} MB"));
                }

                say(F($"road cell at {centre.LatitudeDegrees}, {centre.LongitudeDegrees}, {Size(bounds)}"));
                Start();
                MapData data = await map.GetFeaturesAsync(bounds, MapLayers.Roads, ct);
                Done(F($"map request, {data.Ways.Length} ways, tile cache {map.HeldBytes >> 20} MB by its estimate"));
                Start();
                data = await map.GetFeaturesAsync(bounds, MapLayers.Roads, ct);
                Done("the same request again, its answer replacing the first");
                Start();
                var network = World.Ground.RoadNetwork.Build(World.Ground.RoadPlane.At(centre), data.Ways, 10_000, ct);
                Done(F($"network, {network.Nodes.Length} nodes, {network.Bytes >> 10} KB by its estimate"));
                if (network.Nodes.Length == 0)
                {
                    say("  no roads here");
                    continue;
                }

                int[] homes = [.. Enumerable.Range(1, 5).Select(i => i * network.Nodes.Length / 6)];
                Start();
                int[][] allowed = [.. homes.Select(home => network.Allowed(home, 480_000, ct))];
                Done(F($"allowed points of 5 homes, {allowed.Sum(a => a.Length)} in all"));
                Start();
                var routes = allowed.Select(a => network.Route(a[0], a[^1], ct)).ToList();
                Done(F($"5 routes, {routes.Sum(r => r?.Nodes.Length ?? 0)} nodes"));
                GC.KeepAlive(data);
                GC.KeepAlive(routes);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<(PbfMapSource Map, Action<string> Say, string Folder)> RoadMapAsync()
    {
        string? data = Environment.GetEnvironmentVariable("XRAYPRO_DATA");
        string? report = Environment.GetEnvironmentVariable("XRAYPRO_MEASURE");
        Assert.SkipUnless(!string.IsNullOrEmpty(report) && data is not null, "Measuring was not asked for.");
        string folder = Directory.CreateTempSubdirectory().FullName;
        string? kept = Environment.GetEnvironmentVariable("XRAYPRO_TILES");
        var map = new PbfMapSource(
            Path.Combine(data!, Extract), Credit("osm"),
            string.IsNullOrEmpty(kept) ? Path.Combine(folder, "map") : kept);
        await map.PrepareAsync(TestContext.Current.CancellationToken);
        var writing = new Lock();
        void Say(string line)
        {
            // Two map requests run at once, and both write through the trace.
            lock (writing)
            {
                File.AppendAllText(report!, line + Environment.NewLine);
            }
        }

        return (map, Say, folder);
    }

    // How much of their outline the parts of buildings cover, at the test place and in the whole extract.
    [Fact]
    public async Task MeasureBuildingParts()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string? data = Environment.GetEnvironmentVariable("XRAYPRO_DATA");
        string? report = Environment.GetEnvironmentVariable("XRAYPRO_MEASURE");
        Assert.SkipUnless(!string.IsNullOrEmpty(report) && data is not null, "Measuring was not asked for.");
        string folder = Directory.CreateTempSubdirectory().FullName;
        string? kept = Environment.GetEnvironmentVariable("XRAYPRO_TILES");
        var map = new PbfMapSource(
            Path.Combine(data!, Extract), Credit("osm"), string.IsNullOrEmpty(kept) ? Path.Combine(folder, "map") : kept);
        await map.PrepareAsync(ct);
        void say(string line) => File.AppendAllText(report!, line + Environment.NewLine);
        string path = Path.Combine(Environment.GetEnvironmentVariable("XRAYPRO_DATA")!, Extract);
        GeoBounds whole;
        using (ExtractStream stream = ExtractStream.Open(path, "osm"))
        {
            whole = PbfHeader.ReadBounds(stream)!.Value;
        }

        await Shares("test place", [new GeoBounds(47.645, 9.460, 47.665, 9.500)]);
        const double side = 0.1;
        await Shares("whole extract", Enumerable.Range(0, (int)Math.Ceiling((whole.NorthDegrees - whole.SouthDegrees) / side))
            .SelectMany(y => Enumerable.Range(0, (int)Math.Ceiling((whole.EastDegrees - whole.WestDegrees) / side))
                .Select(x => new GeoBounds(
                    whole.SouthDegrees + (y * side), whole.WestDegrees + (x * side),
                    whole.SouthDegrees + ((y + 1) * side), whole.WestDegrees + ((x + 1) * side)))));
        Directory.Delete(folder, true);

        async Task Shares(string name, IEnumerable<GeoBounds> areas)
        {
            var seen = new HashSet<FeatureId>();
            double[] limits = [0.1, 0.25, 0.5, 0.7, 0.8, 0.85, 0.9, 0.95, double.PositiveInfinity];
            int[] counts = new int[limits.Length];
            foreach (GeoBounds area in areas)
            {
                MapData data = await map.GetFeaturesAsync(area, MapLayers.Buildings, ct);
                foreach (MapBuilding building in data.Buildings.Where(b => !b.Parts.IsEmpty && seen.Add(b.Id)))
                {
                    double share = PartCover.Share(building.Area, building.Parts.Where(p => p.Id != building.Id));
                    counts[Array.FindIndex(limits, limit => share < limit)]++;
                }
            }

            say(F($"parts, {name}: {seen.Count} buildings with parts, {counts.Take(7).Sum()} below 90 %; shares below {string.Join(" / ", limits)}: {string.Join(" / ", counts)}"));
        }
    }

    // Where the time of sorting an extract goes. Sorts into a new folder.
    [Fact]
    public async Task MeasureTheSort()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string? data = Environment.GetEnvironmentVariable("XRAYPRO_DATA");
        string? report = Environment.GetEnvironmentVariable("XRAYPRO_MEASURE");
        Assert.SkipUnless(!string.IsNullOrEmpty(report) && data is not null, "Measuring was not asked for.");
        string folder = Directory.CreateTempSubdirectory().FullName;
        var map = new PbfMapSource(Path.Combine(data!, Extract), Credit("osm"), folder)
        {
            Trace = line => File.AppendAllText(report!, line + Environment.NewLine),
        };

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await map.PrepareAsync(ct);
        File.AppendAllText(report!, FormattableString.Invariant(
            $"sort, PrepareAsync: {clock.Elapsed.TotalSeconds:F1} s{Environment.NewLine}"));

        // One value for the names and bytes of all files, to compare two states of the code.
        using var all = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        string[] files = [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
        foreach (string file in files)
        {
            all.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(file)));
            all.AppendData(File.ReadAllBytes(file));
        }

        File.AppendAllText(report!, FormattableString.Invariant(
            $"sort, {files.Length} files: {Convert.ToHexString(all.GetHashAndReset())}{Environment.NewLine}"));
        Directory.Delete(folder, true);
    }

    // 3b. The error of step 3: hide the level count and compare the estimate with the height from levels.
    private static void StepThree(MapData place, Action<string> say)
    {
        var frame = new LocalFrame(new GeoPosition(47.655, 9.480, 0, VerticalReference.MeanSeaLevel));
        var errors = new Dictionary<string, List<double>>();
        var counts = new NoticeCounts();
        foreach (MapBuilding b in place.Buildings.Where(b => b.Levels is >= 1 && b.HeightMetres is null))
        {
            ImmutableArray<PlanePoint> outline =
            [
                .. b.Area.Outer.Select(p =>
                {
                    LocalPoint local = frame.ToLocal(
                        new GeoPosition(p.LatitudeDegrees, p.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
                    return new PlanePoint((float)local.EastMetres, (float)local.NorthMetres);
                }),
            ];
            if (outline.Length < 3)
            {
                continue;
            }

            var hidden = new MapBuilding
            {
                Id = b.Id,
                Area = b.Area,
                Type = b.Type,
                MinHeightMetres = b.MinHeightMetres,
                MinLevel = b.MinLevel,
                Roof = b.Roof,
                RoofHeightMetres = b.RoofHeightMetres,
                RoofAngleDegrees = b.RoofAngleDegrees,
                RoofLevels = b.RoofLevels,
            };
            double error = HeightRule.Apply(hidden, b.Type, outline, 0, "measure", counts).TopUpMetres.Value
                - HeightRule.Apply(b, b.Type, outline, 0, "measure", counts).TopUpMetres.Value;
            string group = b.Type is "house" or "detached" or "semidetached_house" or "terrace" or "residential"
                or "apartments" or "dormitory" or "farm" ? "living"
                : b.Type is "office" or "commercial" or "retail" or "supermarket" or "school" or "university"
                    or "hospital" or "hotel" or "public" or "civic" or "government" or "train_station" ? "commercial"
                : "other";
            foreach (string key in new[] { group, "all" })
            {
                if (!errors.TryGetValue(key, out List<double>? list))
                {
                    errors[key] = list = [];
                }

                list.Add(error);
            }
        }

        foreach ((string group, List<double> list) in errors.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            double[] size = [.. list.Select(Math.Abs).Order()];
            say(F($"step 3 against levels, {group}: {list.Count} buildings, mean {list.Average():F2} m, mean absolute {size.Average():F2} m, 90th percentile {size[(int)(0.9 * (size.Length - 1))]:F2} m"));
        }
    }

    // Bounds over 100 x 100 km, first and from what is stored, and over the test block beside its loaded scene.
    private static async Task Bounds(
        PbfMapSource map, IElevationSource[] sources, Scene scene, SceneRequest block, Action<string> say, CancellationToken ct)
    {
        HeightExtent small = await new GeoSceneSource(map, sources).GetHeightExtentAsync(block, ct);
        double lowest = double.PositiveInfinity, highest = double.NegativeInfinity;
        TerrainLayout layout = scene.Terrain.Layout;
        double Level(double east, double north, double up) =>
            scene.Frame.ToGeographic(new LocalPoint(east, north, up)).HeightMetres;
        for (int row = 0; row < layout.Rows; row++)
        {
            for (int column = 0; column < layout.Columns; column++)
            {
                float up = scene.Terrain.Heights.Span[(row * layout.Columns) + column];
                if (float.IsFinite(up))
                {
                    double height = Level(
                        layout.WestMetres + (column * layout.SpacingMetres), layout.SouthMetres + (row * layout.SpacingMetres), up);
                    lowest = Math.Min(lowest, height);
                    highest = Math.Max(highest, height);
                }
            }
        }

        double top = scene.Solids
            .SelectMany(s => s.Outline.Select(p => Level(p.EastMetres, p.NorthMetres, s.TopUpMetres.Value)))
            .Concat(scene.Bridges.SelectMany(b => b.Sections.Value)
                .Select(c => Level(c.Left.EastMetres, c.Left.NorthMetres, c.UpMetres)))
            .Append(highest).Max();
        say(F($"bounds of the test block: ground {small.LowestGroundMetres:F1} to {small.HighestGroundMetres:F1} m, top {small.HighestTopMetres:F1} m; of its loaded scene {lowest:F1} to {highest:F1} m, top {top:F1} m"));

        var propClock = System.Diagnostics.Stopwatch.StartNew();
        SourceResult<Prop> props = await new Xpleria.Xraypro.World.Props.PropSource(1, map).GetPropsAsync(block.LoadedArea, ct);
        say(F($"props of the test block: {props.Items.Count(p => p.Kind == PropKind.Tree)} trees, {props.Items.Count(p => p.Kind == PropKind.Car)} cars in {propClock.Elapsed.TotalSeconds:F1} s (map read before)"));

        propClock.Restart();
        props = await new Xpleria.Xraypro.World.Props.PropSource(1, map).GetPropsAsync(Place, ct);
        say(F($"props of the test place: {props.Items.Count(p => p.Kind == PropKind.Tree)} trees, {props.Items.Count(p => p.Kind == PropKind.Car)} cars in {propClock.Elapsed.TotalSeconds:F1} s (with reading the map)"));
        foreach (Notice notice in props.Notices.Where(n => n.Code == "props.limit"))
        {
            say(F($"  {notice.Text}"));
        }

        var bounds = new GeoBounds(47.6 - 0.45, 9.48 - 0.666, 47.6 + 0.45, 9.48 + 0.666);
        SceneRequest wide = Request(bounds, 1);
        foreach (string time in new[] { "first", "stored" })
        {
            var clock = Stopwatch.StartNew();
            var scenes = new GeoSceneSource(map, sources) { Trace = say };
            HeightExtent all = await scenes.GetHeightExtentAsync(wide, ct);
            say(F($"bounds of 100 x 100 km, {time} time: {clock.Elapsed.TotalSeconds:F2} s; ground {all.LowestGroundMetres:F1} to {all.HighestGroundMetres:F1} m, top {all.HighestTopMetres:F1} m"));
        }

        await WideSector(map, sources, say, ct);

        // How much of the area the terrain files cover: the share of places that have a height.
        // In tenths of each side: one request for the whole area is refused as too large.
        int with = 0, places = 0;
        double height10 = (bounds.NorthDegrees - bounds.SouthDegrees) / 10;
        double width10 = (bounds.EastDegrees - bounds.WestDegrees) / 10;
        for (int row = 0; row < 10; row++)
        {
            for (int column = 0; column < 10; column++)
            {
                double south = bounds.SouthDegrees + (row * height10), west = bounds.WestDegrees + (column * width10);
                ElevationGrid grid = await sources[0].GetElevationAsync(
                    new GeoBounds(south, west, south + height10, west + width10), 250, ct);
                foreach (float height in grid.Heights.Span)
                {
                    with += float.IsFinite(height) ? 1 : 0;
                }

                places += grid.Heights.Length;
            }
        }

        say(F($"  terrain files cover {100.0 * with / places:F1} % of that area"));
    }

    // One wide MTI sector over real terrain: 120 degrees out to 50 km, looking east, inside one degree tile.
    private static async Task WideSector(
        PbfMapSource map, IReadOnlyList<IElevationSource> sources, Action<string> say, CancellationToken ct)
    {
        var below = new GeoPoint(47.5, 9.15);
        Target[] targets =
        [
            .. Enumerable.Range(0, 200).Select(i =>
            {
                GeoPoint at = Geodesy.From(below, 30 + (i * 0.6), 2_000 + (i * 239)).Point;
                return new Target((ulong)i + 1, TargetType.Air, new TargetSize(20, 20, 5),
                [
                    new TargetState(
                        new GeoPosition(at.LatitudeDegrees, at.LongitudeDegrees, 1_500, VerticalReference.MeanSeaLevel),
                        new Velocity(0, 100, 0), default, 0),
                ]);
            }),
        ];
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3_000, VerticalReference.MeanSeaLevel),
            new Velocity(0, 0, 0), 0, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var scenes = new GeoSceneSource(map, sources) { Trace = say };
        var mti = new MtiRadar(new FixedTargets(targets), terrain: scenes) { Trace = say };
        TimedElevation[] elevation = [.. sources.OfType<TimedElevation>()];
        var request = new MtiRequest
        {
            Type = TargetType.Air,
            Radar = radar,
            Scan = Scan.Create(new Sector(90, 120, 0, 180, 0, 50_000), 2),
        };
        foreach (string time in new[] { "first", "second" })
        {
            foreach (TimedElevation source in elevation)
            {
                source.Total = new ElevationTotal();
            }

            long allocated = GC.GetTotalAllocatedBytes();
            int collections = GC.CollectionCount(2);
            TimeSpan processor = Process.GetCurrentProcess().TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            MtiScan scan = await mti.ScanAsync(request, ct);
            double seconds = clock.Elapsed.TotalSeconds;
            say(F($"MTI, 120 degrees to 50 km, {time} scan: {seconds:F2} s; {scan.Tracks.Count} of {targets.Length} targets seen"));
            say(F($"  processor time {(Process.GetCurrentProcess().TotalProcessorTime - processor).TotalSeconds:F1} s, allocated {(GC.GetTotalAllocatedBytes() - allocated) >> 20} MB, full collections {GC.CollectionCount(2) - collections}"));
            foreach (TimedElevation source in elevation)
            {
                ElevationTotal total = source.Total!;
                say(F($"  elevation from {source.Descriptor.Source.Id}: {total.Requests} requests ({total.Small} under 100 cells), {total.Cells} cells, {total.Seconds:F2} s summed"));
                source.Total = null;
            }
        }
    }

    private sealed class FixedTargets(Target[] targets) : ITargetSource
    {
        public IReadOnlyList<SeedUse> Seeds => [];

        public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct) =>
            ValueTask.FromResult(new SourceResult<Target>([.. targets], new CreditSet([]), []));
    }

    // The largest water request of the run, from the water tiles and from the tiles that hold everything,
    // each twice by a source that has no tile in memory yet.
    private static async Task Water(Func<PbfMapSource> source, GeoBounds bounds, Action<string> say, CancellationToken ct)
    {
        var answers = new List<string>();
        foreach (bool full in new[] { false, true })
        {
            PbfMapSource map = source();
            await map.PrepareAsync(ct);
            map.FullTilesOnly = full;
            map.Trace = say;
            long heap = GC.GetTotalMemory(true);
            foreach (string time in new[] { "first", "second" })
            {
                var clock = Stopwatch.StartNew();
                MapData data = await map.GetFeaturesAsync(bounds, MapLayers.Water, ct);
                say(F($"water request {Size(bounds)} from {(full ? "full" : "water")} tiles, {time} time: {clock.Elapsed.TotalSeconds:F2} s, {data.Water.Length} water body parts, {data.Ways.Length} lines"));
                answers.Add(System.Text.Json.JsonSerializer.Serialize(new
                {
                    data.Water, data.Ways, data.Coastlines, data.Buildings, data.Areas, data.Points, data.BridgeOutlines,
                }));
            }

            long grown = GC.GetTotalMemory(true) - heap;
            say(F($"  parsed tiles held: {map.HeldBytes >> 20} MB estimated, limit {map.TileCacheBytes >> 20} MB; managed heap grown by {grown >> 20} MB with them and both answers"));
            GC.KeepAlive(map);
        }

        say(F($"water answers identical apart from the notices: {answers.Distinct().Count() == 1}"));
    }

    // Decks that rise more than 10 percent at an end, and what their centre line passes over.
    private static void Bridges(Scene scene, MapData map, Action<string> say)
    {
        (double E, double N) Plane(GeoPoint p)
        {
            LocalPoint local = scene.Frame.ToLocal(
                new GeoPosition(p.LatitudeDegrees, p.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
            return (local.EastMetres, local.NorthMetres);
        }

        var kinds = new Dictionary<string, int>();
        int steep = 0;
        foreach (BridgeDeck deck in scene.Bridges)
        {
            ImmutableArray<DeckSection> sections = deck.Sections.Value;
            (double E, double N)[] line =
            [
                .. sections.Select(s =>
                    ((s.Left.EastMetres + (double)s.Right.EastMetres) / 2,
                    (s.Left.NorthMetres + (double)s.Right.NorthMetres) / 2)),
            ];

            // The slope over the first and the last 5 m.
            double Slope(IEnumerable<int> order)
            {
                int[] at = [.. order];
                double run = 0;
                for (int i = 1; i < at.Length; i++)
                {
                    double step = Math.Sqrt(Math.Pow(line[at[i]].E - line[at[i - 1]].E, 2)
                        + Math.Pow(line[at[i]].N - line[at[i - 1]].N, 2));
                    if (run + step >= 5 || i == at.Length - 1)
                    {
                        // The height 5 m from the end, or at the far end of a shorter deck.
                        double share = step > 0 ? Math.Min(1, (5 - run) / step) : 0;
                        double up = sections[at[i - 1]].UpMetres
                            + ((sections[at[i]].UpMetres - sections[at[i - 1]].UpMetres) * share);
                        double length = Math.Min(5, run + step);
                        return length > 0 ? (up - sections[at[0]].UpMetres) / length : 0;
                    }

                    run += step;
                }

                return 0;
            }

            double start = Slope(Enumerable.Range(0, line.Length));
            double end = Slope(Enumerable.Range(0, line.Length).Reverse());
            if (Math.Max(start, end) <= 0.1)
            {
                continue;
            }

            steep++;
            bool Meets(IReadOnlyList<GeoPoint> other)
            {
                (double E, double N)[] points = [.. other.Select(Plane)];
                return Enumerable.Range(1, line.Length - 1).Any(i =>
                    Enumerable.Range(1, points.Length - 1).Any(j => Cross(line[i - 1], line[i], points[j - 1], points[j])));
            }

            var under = new HashSet<string>();
            int layer = map.Ways.FirstOrDefault(w => w.Id.Value == deck.Id!.Value.Value)?.Layer ?? 1;
            foreach (MapWay way in map.Ways.Where(w => w.Layer < layer && !w.Tunnel))
            {
                bool counted = way.Kind != MapWayKind.Waterway || way.Class is "river" or "canal";
                if (counted && Meets(way.Line))
                {
                    under.Add(way.Bridge ? "another bridge" : way.Kind == MapWayKind.Waterway ? "river or canal line" : "way");
                }
            }

            foreach (WaterBody body in map.Water)
            {
                (double E, double N)[] ring = [.. body.Outline.Select(Plane)];
                (double E, double N) middle = line[line.Length / 2];
                bool over = Enumerable.Range(0, ring.Length).Count(i =>
                {
                    (double E, double N) a = ring[i], b = ring[(i + 1) % ring.Length];
                    return (a.N > middle.N) != (b.N > middle.N)
                        && middle.E < ((b.E - a.E) * (middle.N - a.N) / (b.N - a.N)) + a.E;
                }) % 2 == 1;
                if (over || Meets([.. body.Outline, body.Outline[0]]))
                {
                    double area = Math.Abs(Enumerable.Range(0, ring.Length).Sum(i =>
                        (ring[i].E * ring[(i + 1) % ring.Length].N) - (ring[(i + 1) % ring.Length].E * ring[i].N))) / 2;
                    under.Add(area < 1000 ? "water under 1000 m2" : "water of 1000 m2 or more");
                }
            }

            string kind = under.Count == 0 ? "nothing found" : string.Join(" + ", under.Order(StringComparer.Ordinal));
            kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
            say(F($"  steep deck {deck.Id!.Value.Value}: {start:P0} and {end:P0}, over {kind}"));
        }

        say(F($"decks: {scene.Bridges.Length}, rising more than 10 percent at an end: {steep}"));
        foreach ((string kind, int count) in kinds.OrderByDescending(k => k.Value))
        {
            say(F($"  over {kind}: {count}"));
        }
    }

    private static bool Cross((double E, double N) a, (double E, double N) b, (double E, double N) c, (double E, double N) d)
    {
        static double Side((double E, double N) p, (double E, double N) q, (double E, double N) r) =>
            ((q.E - p.E) * (r.N - p.N)) - ((q.N - p.N) * (r.E - p.E));

        return Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;
    }

    private sealed class TimedMap(PbfMapSource inner) : ISummarisedMapSource
    {
        public Action<string>? Say { get; set; }

        public GeoBounds? LargestWater { get; private set; }

        public SourceDescriptor Descriptor => inner.Descriptor;

        public ValueTask<AreaSummary> GetSummaryAsync(GeoBounds area, CancellationToken ct) =>
            ((ISummarisedMapSource)inner).GetSummaryAsync(area, ct);

        public async ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct)
        {
            static double Area(GeoBounds b) => (b.EastDegrees - b.WestDegrees) * (b.NorthDegrees - b.SouthDegrees);
            if (layers == MapLayers.Water && (LargestWater is not { } held || Area(bounds) > Area(held)))
            {
                LargestWater = bounds;
            }

            var clock = Stopwatch.StartNew();
            MapData data = await inner.GetFeaturesAsync(bounds, layers, ct);
            Say?.Invoke(F($"    map request {layers}, {Size(bounds)}: {clock.Elapsed.TotalSeconds:F2} s"));
            return data;
        }
    }

    private sealed class ElevationTotal
    {
        public int Requests;
        public int Small;
        public long Cells;
        public double Seconds;

        public void Add(int cells, double seconds)
        {
            lock (this)
            {
                Requests++;
                Small += cells < 100 ? 1 : 0;
                Cells += cells;
                Seconds += seconds;
            }
        }
    }

    private sealed class TimedElevation(IElevationSource inner, Action<string> say) : IElevationExtentSource, IElevationCoverageSource, IStampedElevation
    {
        public ValueTask<ElevationCoverage> CoverageAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct) =>
            ((IElevationCoverageSource)inner).CoverageAsync(bounds, spacingMetres, ct);

        public ValueTask<ElevationExtent?> GetExtentAsync(GeoBounds bounds, CancellationToken ct) =>
            ((IElevationExtentSource)inner).GetExtentAsync(bounds, ct);

        public Task<string> StampAsync(CancellationToken ct) => ((IStampedElevation)inner).StampAsync(ct);

        public ElevationDescriptor Descriptor => inner.Descriptor;

        // While set, requests are added up instead of written one by one.
        public ElevationTotal? Total { get; set; }

        public async ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            string asked = F($"    elevation request {Descriptor.Source.Id}, {Size(bounds)} at {spacingMetres} m");
            try
            {
                ElevationGrid grid = await inner.GetElevationAsync(bounds, spacingMetres, ct);
                if (Total is { } total)
                {
                    total.Add(grid.Heights.Length, clock.Elapsed.TotalSeconds);
                }
                else
                {
                    say(F($"{asked}: {grid.Heights.Length} cells, {clock.Elapsed.TotalSeconds:F2} s"));
                }

                return grid;
            }
            catch (DataUnavailableException)
            {
                say(F($"{asked}: no data, {clock.Elapsed.TotalSeconds:F2} s"));
                throw;
            }
        }
    }

    private static string Size(GeoBounds b) => F(
        $"{(b.EastDegrees - b.WestDegrees) * 75.2:F1} x {(b.NorthDegrees - b.SouthDegrees) * 111.2:F1} km");

    private static (IElevationSource Ground, IElevationSource Surface) Elevation(string data, string folder)
    {
        string ground = Directory.CreateDirectory(Path.Combine(folder, "ground")).FullName;
        foreach (string zip in Directory.EnumerateFiles(data, "dgm1_*.zip"))
        {
            using ZipArchive archive = ZipFile.OpenRead(zip);
            foreach (ZipArchiveEntry entry in archive.Entries.Where(e => e.Name.EndsWith(".xyz", StringComparison.Ordinal)))
            {
                entry.ExtractToFile(Path.Combine(ground, entry.Name), overwrite: true);
            }
        }

        string surface = Directory.CreateDirectory(Path.Combine(folder, "surface")).FullName;
        File.Copy(Path.Combine(data, Surface), Path.Combine(surface, Surface));
        return (
            new ElevationTileSource(ground, new ElevationDescriptor(
                Credit("dgm1"), ElevationKind.Ground, ElevationCrs.Utm(32, north: true), 1,
                new VerticalDatum("DHHN2016"), null)),
            new ElevationTileSource(surface, new ElevationDescriptor(
                Credit("glo30"), ElevationKind.Surface, ElevationCrs.Wgs84, 30, new VerticalDatum("EGM2008"), null)));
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

    private static SceneRequest Request(GeoBounds area, double detail) => new()
    {
        Frame = new LocalFrame(new GeoPosition(
            (area.SouthDegrees + area.NorthDegrees) / 2, (area.WestDegrees + area.EastDegrees) / 2,
            400, VerticalReference.MeanSeaLevel)),
        RequestedArea = SceneFootprint.FromQuad(new GeoQuad(
            new GeoPoint(area.SouthDegrees, area.WestDegrees), new GeoPoint(area.SouthDegrees, area.EastDegrees),
            new GeoPoint(area.NorthDegrees, area.EastDegrees), new GeoPoint(area.NorthDegrees, area.WestDegrees))),
        LoadedArea = area,
        SmallestDetailMetres = detail,
        Time = DateTimeOffset.UnixEpoch,
    };

    private static GeoBounds Grow(GeoBounds area, double degrees) => new(
        area.SouthDegrees - degrees, area.WestDegrees - degrees,
        area.NorthDegrees + degrees, area.EastDegrees + degrees);

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
