using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

/// <summary>
/// A measuring run over the real data of the test place, not a check. It runs only where XRAYPRO_DATA
/// names the data folder and XRAYPRO_MEASURE names the file for the figures.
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
            var map = new PbfMapSource(
                Path.Combine(data!, Extract), Credit("osm"), Path.Combine(folder, "map"));
            var clock = Stopwatch.StartNew();
            await map.GetFeaturesAsync(Place, MapLayers.All, ct);
            using (Process process = Process.GetCurrentProcess())
            {
                Say(F($"first sort with its first request: {clock.Elapsed.TotalSeconds:F1} s, peak working set of the test process {process.PeakWorkingSet64 >> 20} MB"));
            }

            string sorted = Directory.GetDirectories(Path.Combine(folder, "map")).Single();
            FileInfo[] tiles = [.. new DirectoryInfo(sorted).EnumerateFiles("*.pbf")];
            long largeBytes = tiles.FirstOrDefault(tile => tile.Name == "large.pbf")?.Length ?? 0;
            Say(F($"sorted tiles: {tiles.Length} files, {tiles.Sum(tile => tile.Length)} bytes total, large tile {largeBytes} bytes, large water tile {tiles.FirstOrDefault(tile => tile.Name == "w-large.pbf")?.Length ?? 0} bytes"));

            clock.Restart();
            MapData place = await map.GetFeaturesAsync(Place, MapLayers.All, ct);
            Say(F($"same request again: {clock.Elapsed.TotalSeconds:F2} s"));
            clock.Restart();
            await map.GetFeaturesAsync(new GeoBounds(47.70, 9.55, 47.72, 9.59), MapLayers.All, ct);
            Say(F($"request elsewhere: {clock.Elapsed.TotalSeconds:F2} s"));

            Lake(place, Say);
            StepThree(place, Say);

            (IElevationSource ground, IElevationSource surface) = Elevation(data!, folder);
            var scenes = new GeoSceneSource(map, [ground, surface]);

            // 3 and 4. The test block: 1 km square around the town hall.
            SceneRequest block = Request(new GeoBounds(47.6465, 9.4743, 47.6555, 9.4877), 1);
            clock.Restart();
            Scene scene = await scenes.GetSceneAsync(block, ct);
            Say(F($"test block, GetSceneAsync: {clock.Elapsed.TotalSeconds:F2} s"));
            clock.Restart();
            await scenes.GetHeightExtentAsync(block, ct);
            Say(F($"test block, GetHeightExtentAsync: {clock.Elapsed.TotalSeconds:F2} s"));
            Say(F($"test block, terrain from {scene.Report.Terrain.SourceId}, heights {scene.Report.BuildingHeights}"));
            foreach (Notice notice in scene.Report.Notices)
            {
                Say(F($"  notice {notice.Code}: {notice.Text}"));
            }

            // 5. The bridges of the whole test place.
            Scene wide = await scenes.GetSceneAsync(Request(Place, 4), ct);
            Say(F($"test place, terrain from {wide.Report.Terrain.SourceId}"));
            foreach (Notice notice in wide.Report.Notices.Where(n => n.Code.Contains("bridge", StringComparison.Ordinal)))
            {
                Say(F($"  notice {notice.Code}: {notice.Text}"));
            }

            Bridges(wide, await map.GetFeaturesAsync(Grow(Place, 0.01), MapLayers.All, ct), Say);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 2. Whether "Obersee" lies wholly inside Lake Constance, by the rule the terrain uses.
    private static void Lake(MapData place, Action<string> say)
    {
        var plane = new SourcePlane(ElevationCrs.Utm(32, north: true));
        WaterShape[] Parts(string id) =>
            [.. place.Water.Where(w => w.Id.Value == id).Select(w => new WaterShape(w, plane))];
        WaterShape[] lake = Parts("osm:relation/1156846"), part = Parts("osm:relation/3168629");
        say(F($"Lake Constance: {lake.Length} part(s), Obersee: {part.Length} part(s), wholly inside: {part.Length > 0 && part.All(p => lake.Any(l => l.Holds(p)))}"));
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
