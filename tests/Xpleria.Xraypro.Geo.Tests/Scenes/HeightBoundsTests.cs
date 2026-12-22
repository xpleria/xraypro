using System.Collections.Immutable;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// Positions are in steps of 0.001 degrees from 48 N, 9 E. A step is about 111 m north and 75 m east.
public sealed class HeightBoundsTests : IDisposable
{
    private const double Step = 0.001;

    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static GeoPoint At(double east, double north) => new(48 + (north * Step), 9 + (east * Step));

    private static GeoBounds Area(double east, double north, double width, double height) => new(
        48 + (north * Step), 9 + (east * Step), 48 + ((north + height) * Step), 9 + ((east + width) * Step));

    private static SourceDescriptor Source(string id) => new(new DataCredit
    {
        SourceId = id,
        AttributionText = "Test data",
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    // Gives heights only, so that the bounds come from grids.
    private sealed class Ground(Func<double, double, double> height) : IElevationSource
    {
        private const double Cell = 0.0001;

        public ElevationDescriptor Descriptor { get; } = new(
            Source("ground"), ElevationKind.Ground, ElevationCrs.Wgs84, 8, new VerticalDatum("test"), null);

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            long west = (long)Math.Floor(bounds.WestDegrees / Cell) - 1, south = (long)Math.Floor(bounds.SouthDegrees / Cell) - 1;
            int columns = (int)(Math.Ceiling(bounds.EastDegrees / Cell) - west) + 2;
            int rows = (int)(Math.Ceiling(bounds.NorthDegrees / Cell) - south) + 2;
            var heights = new float[columns * rows];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    double x = (west + column + 0.5) * Cell, y = (south + row + 0.5) * Cell;
                    heights[(row * columns) + column] = (float)height((x - 9) / Step, (y - 48) / Step);
                }
            }

            return ValueTask.FromResult(new ElevationGrid(
                Descriptor, (west + 0.5) * Cell, (south + 0.5) * Cell, Cell, Cell, columns, rows, heights));
        }
    }

    private sealed class Masts(params Prop[] props) : IPropExtentSource
    {
        public IReadOnlyList<SeedUse> Seeds => [];

        public ValueTask<SourceResult<Prop>> GetPropsAsync(GeoBounds area, CancellationToken ct) =>
            ValueTask.FromResult(new SourceResult<Prop>(
                [.. props.Where(p => p.Position.LatitudeDegrees >= area.SouthDegrees && p.Position.LatitudeDegrees <= area.NorthDegrees
                    && p.Position.LongitudeDegrees >= area.WestDegrees && p.Position.LongitudeDegrees <= area.EastDegrees)], new CreditSet([Source("props").Credit]), []));

        public ValueTask<PropExtent> GetExtentAsync(GeoBounds area, CancellationToken ct) =>
            ValueTask.FromResult(new PropExtent(
                props.Max(p => p.HeightMetres), props.Max(p => p.BaseHeightMetres + p.HeightMetres)));
    }

    // A lake from step 30 to step 120 east, with its lowest shore at the far end; a bridge that leaves the
    // houses and ends far north of them; and houses of several heights.
    private string Extract()
    {
        string path = Path.Combine(_folder, "extract.osm.pbf");
        using FileStream stream = File.Create(path);
        var target = new PBFOsmStreamTarget(stream);
        target.Initialize();
        var nodes = new List<GeoPoint>();
        var ways = new List<Way>();
        void Line(bool closed, long[]? shared, TagsCollection tags, params GeoPoint[] points)
        {
            var ids = new List<long>(shared ?? []);
            foreach (GeoPoint point in points)
            {
                nodes.Add(point);
                ids.Add(nodes.Count);
            }

            if (closed)
            {
                ids.Add(ids[0]);
            }

            ways.Add(new Way { Id = ways.Count + 1, Nodes = [.. ids], Tags = tags });
        }

        Line(true, null, new TagsCollection(new Tag("natural", "water")),
            At(30, 5), At(75, 5), At(120, 5), At(120, 15), At(30, 15));
        Line(false, null, new TagsCollection(new Tag("highway", "residential"), new Tag("bridge", "yes"), new Tag("layer", "1")),
            At(10, 8), At(10, 12), At(10, 45));
        for (int i = 0; i < 12; i++)
        {
            double east = 2 + (i * 2), north = 3 + (i * 7 % 17);
            Line(true, null, new TagsCollection(new Tag("building", "yes"), new Tag("height", $"{4 + (i * 3)}")),
                At(east, north), At(east + 0.3, north), At(east + 0.3, north + 0.2), At(east, north + 0.2));
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            target.AddNode(new Node { Id = i + 1, Latitude = nodes[i].LatitudeDegrees, Longitude = nodes[i].LongitudeDegrees });
        }

        foreach (Way way in ways)
        {
            target.AddWay(way);
        }

        target.Flush();
        target.Close();
        return path;
    }

    // Hills, a hollow at the far end of the lake and a high bank where the bridge ends.
    private static double Terrain(double x, double y)
    {
        double height = 500 + (8 * Math.Sin(x / 3) * Math.Cos(y / 4));
        if (x > 100)
        {
            height -= 40;
        }

        return y > 40 ? height + 60 : height;
    }

    private static Prop Mast(double east, double north, double high, double foot) => new()
    {
        Kind = PropKind.Tree,
        Position = At(east, north),
        LengthMetres = 1,
        WidthMetres = 1,
        HeightMetres = high,
        SizeOrigin = ValueOrigin.Tagged,
        OrientationDegrees = 0,
        BaseHeightMetres = foot,
    };

    private static SceneRequest Request(GeoBounds area)
    {
        GeoPoint a = new(area.SouthDegrees, area.WestDegrees), b = new(area.SouthDegrees, area.EastDegrees);
        GeoPoint c = new(area.NorthDegrees, area.EastDegrees), d = new(area.NorthDegrees, area.WestDegrees);
        return new SceneRequest
        {
            Frame = new LocalFrame(new GeoPosition(
                (area.SouthDegrees + area.NorthDegrees) / 2, (area.WestDegrees + area.EastDegrees) / 2,
                0, VerticalReference.MeanSeaLevel)),
            RequestedArea = SceneFootprint.FromQuad(new GeoQuad(a, b, c, d)),
            LoadedArea = area,
            SmallestDetailMetres = 8,
            Time = DateTimeOffset.UnixEpoch,
        };
    }

    [Fact]
    public async Task TheBoundsAreNeverNarrowerThanTheLoadedScene()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var map = new PbfMapSource(Extract(), Source("map"));
        var scenes = new GeoSceneSource(map, [new Ground(Terrain)], props: new Masts(Mast(6, 6, 30, 700), Mast(20, 10, 90, 500)));
        var random = new Random(1);
        for (int i = 0; i < 12; i++)
        {
            SceneRequest request = Request(Area(random.NextDouble() * 34, random.NextDouble() * 18, 3 + (random.NextDouble() * 6), 3 + (random.NextDouble() * 6)));
            HeightExtent extent = await scenes.GetHeightExtentAsync(request, ct);
            Scene scene = await scenes.GetSceneAsync(request, ct);
            double Level(double east, double north, double up) =>
                scene.Frame.ToGeographic(new LocalPoint(east, north, up)).HeightMetres;

            TerrainLayout layout = scene.Terrain.Layout;
            for (int row = 0; row < layout.Rows; row++)
            {
                for (int column = 0; column < layout.Columns; column++)
                {
                    float up = scene.Terrain.Heights.Span[(row * layout.Columns) + column];
                    if (float.IsFinite(up))
                    {
                        double height = Level(
                            layout.WestMetres + (column * layout.SpacingMetres), layout.SouthMetres + (row * layout.SpacingMetres), up);
                        Assert.InRange(height, extent.LowestGroundMetres - 0.01, extent.HighestGroundMetres + 0.01);
                    }
                }
            }

            foreach (Solid solid in scene.Solids)
            {
                Assert.All(solid.Outline, p => Assert.True(Level(p.EastMetres, p.NorthMetres, solid.TopUpMetres.Value) <= extent.HighestTopMetres + 0.01));
            }

            foreach (DeckSection section in scene.Bridges.SelectMany(deck => deck.Sections.Value))
            {
                Assert.True(Level(section.Left.EastMetres, section.Left.NorthMetres, section.UpMetres) <= extent.HighestTopMetres + 0.01);
            }

            Assert.All(scene.Props, p => Assert.True(p.BaseHeightMetres!.Value + p.HeightMetres <= extent.HighestTopMetres + 0.01));
        }
    }

    [Fact]
    public async Task TheGroundOfAFarShoreAndOfAFarBridgeEndCountsAndAPropByItsOwnBase()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var map = new PbfMapSource(Extract(), Source("map"));

        // At the near end of the lake: the hollow is 3 km away.
        HeightExtent shore = await new GeoSceneSource(map, [new Ground(Terrain)])
            .GetHeightExtentAsync(Request(Area(32, 8, 3, 3)), ct);
        Assert.True(shore.LowestGroundMetres <= 500 - 40);

        // At the south end of the bridge: the high bank is 4 km away.
        HeightExtent bridge = await new GeoSceneSource(map, [new Ground(Terrain)])
            .GetHeightExtentAsync(Request(Area(9, 8, 2, 2)), ct);
        Assert.True(bridge.HighestGroundMetres >= 560);

        // Away from both, neither counts.
        HeightExtent apart = await new GeoSceneSource(map, [new Ground(Terrain)])
            .GetHeightExtentAsync(Request(Area(65, 27, 2, 2)), ct);
        Assert.InRange(apart.LowestGroundMetres, 491, 509);
        Assert.InRange(apart.HighestGroundMetres, 491, 509);

        HeightExtent mast = await new GeoSceneSource(map, [new Ground(Terrain)], props: new Masts(Mast(66, 28, 30, 900)))
            .GetHeightExtentAsync(Request(Area(65, 27, 2, 2)), ct);
        Assert.True(mast.HighestTopMetres >= 930);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoMapObjectIsReadForTheBounds(bool cached)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = Extract();
        string? cache = cached ? Path.Combine(_folder, "cache") : null;
        int parsed = 0;
        var map = new PbfMapSource(file, Source("map"), cache) { TileParsed = () => Interlocked.Increment(ref parsed) };
        SceneRequest request = Request(Area(0, 0, 40, 20));

        HeightExtent first = await new GeoSceneSource(map, [new Ground(Terrain)]).GetHeightExtentAsync(request, ct);
        HeightExtent again = await new GeoSceneSource(new PbfMapSource(file, Source("map"), cache), [new Ground(Terrain)])
            .GetHeightExtentAsync(request, ct);

        Assert.Equal(0, parsed);
        Assert.Equal(first, again);
    }

    // Gives heights only, and has none for places east of step 100.
    private sealed class Holed : IElevationSource
    {
        private readonly Ground _inner = new(Terrain);

        public int Refused { get; private set; }

        public ElevationDescriptor Descriptor => _inner.Descriptor;

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            if (bounds.WestDegrees > 9 + (60 * Step) && bounds.EastDegrees < 9 + (80 * Step))
            {
                Refused++;
                throw new DataUnavailableException("ground", "no data here.", false);
            }

            return _inner.GetElevationAsync(bounds, spacingMetres, ct);
        }
    }

    [Fact]
    public async Task ABlockWithoutDataDoesNotEndTheSearch()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var ground = new Holed();

        // The hollow at the far end of the lake lies beyond the blocks that are refused.
        HeightExtent extent = await new GeoSceneSource(new PbfMapSource(Extract(), Source("map")), [ground])
            .GetHeightExtentAsync(Request(Area(32, 8, 3, 3)), ct);

        Assert.True(ground.Refused > 0);
        Assert.True(extent.LowestGroundMetres <= 500 - 40);
    }

    [Fact]
    public async Task AHouseAtALimitOfAreaIsNotAboveTheBounds()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        SceneRequest request = Request(Area(0, 0, 4, 4));

        // Squares of about 397 to 403 square metres, measured in the frame of the scene.
        for (int i = 0; i <= 12; i++)
        {
            double side = Math.Sqrt(397 + (i * 0.5));
            string path = Path.Combine(_folder, $"house{i}.osm.pbf");
            using (FileStream stream = File.Create(path))
            {
                var target = new PBFOsmStreamTarget(stream);
                target.Initialize();
                (double East, double North)[] corners = [(0, 0), (side, 0), (side, side), (0, side)];
                for (int corner = 0; corner < 4; corner++)
                {
                    GeoPosition at = request.Frame.ToGeographic(new LocalPoint(corners[corner].East, corners[corner].North, 0));
                    target.AddNode(new Node { Id = corner + 1, Latitude = at.LatitudeDegrees, Longitude = at.LongitudeDegrees });
                }

                target.AddWay(new Way { Id = 1, Nodes = [1, 2, 3, 4, 1], Tags = new TagsCollection(new Tag("building", "yes")) });
                target.Flush();
                target.Close();
            }

            var scenes = new GeoSceneSource(new PbfMapSource(path, Source("map")), [new Ground((_, _) => 500)]);
            HeightExtent extent = await scenes.GetHeightExtentAsync(request, ct);
            Scene scene = await scenes.GetSceneAsync(request, ct);
            Solid house = Assert.Single(scene.Solids);
            double top = scene.Frame.ToGeographic(new LocalPoint(
                house.Outline[0].EastMetres, house.Outline[0].NorthMetres, house.TopUpMetres.Value)).HeightMetres;
            Assert.True(top <= extent.HighestTopMetres + 0.01, $"{side * side} m2: {top} above {extent.HighestTopMetres}");
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(40)]
    [InlineData(-1)]
    public async Task ADamagedSummaryIsBuiltFromTheTilesAgain(int keep)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = Extract(), cache = Path.Combine(_folder, "cache");
        SceneRequest request = Request(Area(32, 8, 3, 3));
        HeightExtent expected = await new GeoSceneSource(new PbfMapSource(file, Source("map"), cache), [new Ground(Terrain)])
            .GetHeightExtentAsync(request, ct);
        string summary = Assert.Single(Directory.GetFiles(cache, "summary.bin", SearchOption.AllDirectories));
        byte[] whole = File.ReadAllBytes(summary);
        File.WriteAllBytes(summary, whole[..(keep < 0 ? whole.Length - 8 : keep)]);

        HeightExtent after = await new GeoSceneSource(new PbfMapSource(file, Source("map"), cache), [new Ground(Terrain)])
            .GetHeightExtentAsync(request, ct);

        Assert.Equal(expected, after);
        Assert.Equal(whole.Length, new FileInfo(summary).Length);
    }

    private void Write(int raise)
    {
        // 2 km by 2 km in steps of 100 m, one high cell.
        var lines = new System.Text.StringBuilder();
        for (int row = 0; row < 20; row++)
        {
            for (int column = 0; column < 20; column++)
            {
                int height = row == 15 && column == 15 ? 700 + raise : 400 + column;
                lines.Append(System.Globalization.CultureInfo.InvariantCulture, $"{500000 + (column * 100)} {5300000 + (row * 100)} {height}\n");
            }
        }

        string tiles = Directory.CreateDirectory(Path.Combine(_folder, "tiles")).FullName;
        string path = Path.Combine(tiles, "a.xyz");
        File.WriteAllText(path, lines.ToString());
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(raise));
    }

    private ElevationTileSource Tiles() => new(
        Path.Combine(_folder, "tiles"),
        new ElevationDescriptor(Source("a"), ElevationKind.Ground, ElevationCrs.Utm(32, north: true), 100, new VerticalDatum("test"), null),
        new ElevationCacheOptions(Path.Combine(_folder, "elevation")));

    [Fact]
    public async Task StoredExtremesAreTheFreshOnesAndAChangedFileGivesNewOnes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Write(0);
        var bounds = new GeoBounds(47.7, 8.8, 48.0, 9.2);

        ElevationExtent? fresh = await Tiles().GetExtentAsync(bounds, ct);
        Assert.Equal(new ElevationExtent(400, 700), fresh);
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "elevation"), "*.extent", SearchOption.AllDirectories));
        Assert.Equal(fresh, await Tiles().GetExtentAsync(bounds, ct));

        Write(50);
        Assert.Equal(new ElevationExtent(400, 750), await Tiles().GetExtentAsync(bounds, ct));
        Assert.Null(await Tiles().GetExtentAsync(new GeoBounds(10, 9, 10.1, 9.1), ct));
    }
}
