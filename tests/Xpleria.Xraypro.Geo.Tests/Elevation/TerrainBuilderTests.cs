using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

/// <summary>Synthetic 1 m XYZ tiles in UTM 32: heights at pixel centres, missing points left out.</summary>
public sealed class TerrainBuilderTests : IDisposable
{
    private const double East = 533000;
    private const double North = 5276000;
    private const int Size = 400;

    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private readonly TransverseMercator _utm = TransverseMercator.Wgs84Utm(32, north: true);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task CornersLieAtWholeSpacingsAndFollowTheGeometry()
    {
        ElevationTileSource source = Source("a", (x, y) => 400);
        LocalFrame frame = Frame(200, 200, 400);
        TerrainBuildResult result = await Build(source, Request(frame, 100, 100, 300, 300));

        TerrainLayout layout = result.Terrain.Terrain.Layout;
        Assert.Equal(1, layout.SpacingMetres);
        Assert.Equal(Math.Round(layout.WestMetres), layout.WestMetres);
        Assert.Equal(Math.Round(layout.SouthMetres), layout.SouthMetres);
        Assert.IsType<GroundGrid>(result.Terrain.Terrain);
        Assert.Same(frame, result.Terrain.Frame);

        // Level ground seen from a tangent plane drops by distance squared over twice the earth radius.
        for (int row = 0; row < layout.Rows; row += 37)
        {
            for (int column = 0; column < layout.Columns; column += 37)
            {
                double e = layout.WestMetres + column, n = layout.SouthMetres + row;
                Assert.Equal(
                    -((e * e) + (n * n)) / (2 * 6_380_000), result.Terrain.Terrain.Heights.Span[(row * layout.Columns) + column],
                    0.001);
            }
        }

        Assert.Equal("a", result.Terrain.Origin!.SourceId);
        DataCredit credit = Assert.Single(result.Terrain.Credits);
        Assert.NotNull(credit.DatasetUrl);
        Assert.Contains("resampled", credit.ChangeNote, StringComparison.Ordinal);
        Assert.Equal(0, result.FilledMarginShare);
    }

    [Fact]
    public async Task TheSameCornerHasTheSameBitsForDifferentAreas()
    {
        // A sloping ground with a lake, a river without data and a hole at x 240 to 243.
        static double? Ground(int x, int y) =>
            (x is >= 240 and < 243 && y is >= 150 and < 153) || (y is >= 60 and < 70)
                ? null
                : 400 + (0.01 * x) + (0.02 * y) + (0.3 * Math.Sin(x * y));
        ElevationTileSource source = Source("a", Ground);
        WaterBody[] water =
        [
            Water("lake", WaterKind.Standing, 200, 220, 260, 280),
            Water("river", WaterKind.River, -50, 60, 450, 70),
        ];
        LocalFrame frame = Frame(200, 200, 400);
        TerrainBuildResult small = await Build(source, Request(frame, 150, 50, 241, 240), water);
        TerrainBuildResult large = await Build(
            Source("a", Ground), Request(frame, 20, 20, 380, 380), [.. water.AsEnumerable().Reverse()]);

        TerrainLayout a = small.Terrain.Terrain.Layout, b = large.Terrain.Terrain.Layout;
        int dx = (int)Math.Round(a.WestMetres - b.WestMetres);
        int dy = (int)Math.Round(a.SouthMetres - b.SouthMetres);
        for (int row = 0; row < a.Rows; row++)
        {
            for (int column = 0; column < a.Columns; column++)
            {
                Assert.Equal(
                    BitConverter.SingleToInt32Bits(large.Terrain.Terrain.Heights.Span[((row + dy) * b.Columns) + column + dx]),
                    BitConverter.SingleToInt32Bits(small.Terrain.Terrain.Heights.Span[(row * a.Columns) + column]));
            }
        }
    }

    [Fact]
    public async Task ALakeTakesTheTenthPercentileOfItsShoreAndIslandsAreLand()
    {
        // The western strip of the shore, a quarter of it, is 1 m lower; the lake's own values are noise.
        ElevationTileSource source = Source("a", (x, y) =>
            x is >= 100 and < 300 && y is >= 100 and < 300 ? (x is >= 180 and < 220 && y is >= 180 and < 220 ? 405 : 390)
            : x < 100 ? 399 : 400);
        var lake = new WaterBody(
            new FeatureId("lake"), WaterKind.Standing, Ring(100, 100, 300, 300), [Ring(180, 180, 220, 220)]);
        LocalFrame frame = Frame(200, 200, 399);
        TerrainBuildResult result = await Build(source, Request(frame, 120, 120, 280, 280), lake);

        Assert.Equal(399, Above(frame, result, 140, 140), 0.01);
        Assert.Equal(405, Above(frame, result, 200, 200), 0.01);
        Assert.Contains(result.Terrain.Notices, notice => notice.Code == "water.level-estimated");
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task AGapOfAtMostFiveMetresIsFilled(int width, bool covered)
    {
        ElevationTileSource source = Source("a", (x, y) =>
            x >= 200 && x < 200 + width && y >= 180 && y < 220 ? null : 400 + (0.1 * x));
        LocalFrame frame = Frame(200, 200, 420);
        SceneRequest request = Request(frame, 150, 150, 250, 250);

        if (covered)
        {
            TerrainBuildResult result = await Build(source, request);

            // Linear between the ends, so the slope goes on; the sample at x + 0.5 is 400 + 0.1 x.
            Assert.Equal(420.15, Above(frame, result, 202, 200), 0.02);
        }
        else
        {
            var error = await Assert.ThrowsAsync<DataUnavailableException>(() => Build(source, request));
            Assert.Contains("does not cover", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task WaterWithALevelEndsAGap()
    {
        // 2 m without data between the last land cell and the shore of the lake.
        ElevationTileSource source = Source("a", (x, y) => x is >= 198 and < 260 ? null : 400);
        LocalFrame frame = Frame(200, 200, 400);
        TerrainBuildResult result = await Build(
            source, Request(frame, 150, 150, 250, 250), Water("lake", WaterKind.Standing, 200, 100, 300, 300));

        Assert.Equal(400, Above(frame, result, 199, 200), 0.01);
        Assert.Equal(400, Above(frame, result, 230, 200), 0.01);
    }

    [Fact]
    public async Task ARiverWithoutDataFollowsItsBanks()
    {
        ElevationTileSource source = Source("a", (x, y) => y is >= 190 and < 210 ? null : y < 190 ? 400 : 402);
        LocalFrame frame = Frame(200, 200, 401);
        TerrainBuildResult result = await Build(
            source, Request(frame, 150, 150, 250, 250), Water("river", WaterKind.River, -50, 190, 450, 210));

        // Nearer the lower bank is lower; the middle lies between.
        double low = Above(frame, result, 200, 191), middle = Above(frame, result, 200, 200), high = Above(frame, result, 200, 208);
        Assert.True(low < middle && middle < high, $"{low} {middle} {high}");
        Assert.InRange(middle, 400.5, 401.5);
    }

    [Fact]
    public async Task MissingDataInTheMarginIsFilledAndCounted()
    {
        ElevationTileSource source = Source("a", (x, y) => x >= 300 ? null : 400);
        LocalFrame frame = Frame(200, 200, 400);
        TerrainBuildResult result = await Build(source, Request(frame, 100, 100, 250, 300, loadedEast: 350));

        Assert.Equal(400, Above(frame, result, 340, 200), 0.01);

        // Of the margin, the strip east of 300 m is about 50 of 100 m in width beside a margin of 100 m.
        Assert.InRange(result.FilledMarginShare, 0.4, 0.6);
        Assert.Contains(result.Terrain.Notices, notice => notice.Code == "terrain.margin-filled");
        Assert.Contains("gaps filled", Assert.Single(result.Terrain.Credits).ChangeNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheNextSourceTakesOverWholeAndDatumsDoNotMix()
    {
        ElevationTileSource holed = Source("a", (x, y) => x is >= 180 and < 220 ? null : 400);
        ElevationTileSource other = Source("b", (x, y) => 500, datum: new VerticalDatum("other"));
        LocalFrame frame = Frame(200, 200, 400);
        var builder = new TerrainBuilder([holed, other]);
        TerrainBuildResult result = await builder.BuildAsync(
            Request(frame, 100, 100, 300, 300), [], TestContext.Current.CancellationToken);

        Assert.Equal("b", result.Terrain.Origin!.SourceId);
        Assert.Equal("other", result.Terrain.Terrain.Datum.Name);
        Assert.Equal(500, Above(frame, result, 110, 200), 0.01);
        Assert.Contains(result.Terrain.Notices, notice => notice.Code == "terrain.fallback");
    }

    [Fact]
    public async Task ASourceWithoutFilesThereIsPassedOverBeforeItIsAskedForHeights()
    {
        // 400 m of fine tiles and a scene of 50 km, whose window the fine source refuses for its size.
        var fine = new Counted(Source("a", (x, y) => 400));
        LocalFrame frame = Frame(200, 200, 400);
        SceneRequest request = Request(frame, -25_000, -25_000, 25_000, 25_000, detail: 50);
        var builder = new TerrainBuilder([fine, new Flat("b", 500)]);
        TerrainBuildResult result = await builder.BuildAsync(request, [], TestContext.Current.CancellationToken);

        Assert.Equal("b", result.Terrain.Origin!.SourceId);
        Assert.Contains(result.Terrain.Notices, notice => notice.Code == "terrain.fallback");
        Assert.Equal(0, fine.Requests);

        // A required source that does not cover is unavailable, however large the request is.
        await Assert.ThrowsAsync<DataUnavailableException>(async () => await builder.BuildAsync(
            Request(frame, -25_000, -25_000, 25_000, 25_000, detail: 50, required: "a"), [],
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fine.Requests);
    }

    [Fact]
    public async Task MissingDataOnlyUnderAMappedLakeKeepsTheFirstSource()
    {
        ElevationTileSource fine = Source("a", (x, y) => x is >= 100 and < 300 && y is >= 100 and < 300 ? null : 400);
        LocalFrame frame = Frame(200, 200, 400);
        var builder = new TerrainBuilder([fine, new Flat("b", 500)]);
        TerrainBuildResult result = await builder.BuildAsync(
            Request(frame, 50, 50, 350, 350), [Water("lake", WaterKind.Standing, 99, 99, 301, 301)],
            TestContext.Current.CancellationToken);

        Assert.Equal("a", result.Terrain.Origin!.SourceId);
    }

    // Design page "Testing": a lake without data whose shore has none either, up to the given distance.
    [Theory]
    [InlineData(30, true)]
    [InlineData(240, false)]
    public async Task ALakeWithoutShoreDataTakesItsLevelFromTheWiderSearch(int bare, bool found)
    {
        // The lake covers 10 to 100 m; land values start the given distance east of it.
        ElevationTileSource source = Source("a", (x, y) => x >= 100 + bare ? 397 : null);
        LocalFrame frame = Frame(60, 200, 400);
        SceneRequest request = Request(frame, 30, 180, 80, 220);
        WaterBody lake = Water("lake", WaterKind.Standing, 10, 150, 100, 250);

        if (found)
        {
            TerrainBuildResult result = await Build(source, request, lake);
            Assert.Equal(397, Above(frame, result, 40, 200), 0.01);
            Assert.Equal(397, Above(frame, result, 70, 190), 0.01);
        }
        else
        {
            var error = await Assert.ThrowsAsync<DataUnavailableException>(() => Build(source, request, lake));
            Assert.Contains("does not cover", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ALakeWithoutDataInTheFirstSourceIsFlatAtItsShore()
    {
        ElevationTileSource fine = Source("a", (x, y) => x is >= 100 and < 300 && y is >= 100 and < 300 ? null : 400);
        LocalFrame frame = Frame(200, 200, 400);
        var builder = new TerrainBuilder([fine, new Flat("b", 500)]);
        TerrainBuildResult result = await builder.BuildAsync(
            Request(frame, 50, 50, 350, 350), [Water("lake", WaterKind.Standing, 99, 99, 301, 301)],
            TestContext.Current.CancellationToken);

        Assert.Equal("a", result.Terrain.Origin!.SourceId);
        foreach ((double x, double y) in new[] { (105.0, 105.0), (200.0, 200.0), (290.0, 130.0), (150.0, 290.0), (295.0, 295.0) })
        {
            Assert.Equal(400, Above(frame, result, x, y), 0.01);
        }
    }

    private sealed class Counted(ElevationTileSource inner) : IElevationCoverageSource
    {
        public int Requests { get; private set; }

        public ElevationDescriptor Descriptor => inner.Descriptor;

        public ValueTask<ElevationCoverage> CoverageAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct) =>
            ((IElevationCoverageSource)inner).CoverageAsync(bounds, spacingMetres, ct);

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            Requests++;
            return inner.GetElevationAsync(bounds, spacingMetres, ct);
        }
    }

    // One height everywhere, in cells of 0.001 degrees.
    private sealed class Flat(string id, float height, double spacing = 100) : IElevationSource
    {
        public ElevationDescriptor Descriptor { get; } =
            TerrainBuilderTests.Descriptor(id, ElevationKind.Ground, null) with
            {
                Crs = ElevationCrs.Wgs84, NativeSpacingMetres = spacing,
            };

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            const double Cell = 0.001;
            double west = (Math.Floor(bounds.WestDegrees / Cell) - 2) * Cell;
            double south = (Math.Floor(bounds.SouthDegrees / Cell) - 2) * Cell;
            int columns = (int)((bounds.EastDegrees - west) / Cell) + 3;
            int rows = (int)((bounds.NorthDegrees - south) / Cell) + 3;
            float[] heights = new float[columns * rows];
            Array.Fill(heights, height);
            return new(new ElevationGrid(Descriptor, west, south, Cell, Cell, columns, rows, heights.AsSpan()));
        }
    }

    [Fact]
    public async Task ASurfaceModelNeedsThePolicyThatKeepsIt()
    {
        ElevationTileSource surface = Source("s", (x, y) => 400, ElevationKind.Surface);
        LocalFrame frame = Frame(200, 200, 400);

        var error = await Assert.ThrowsAsync<DataUnavailableException>(
            () => Build(surface, Request(frame, 150, 150, 250, 250)));
        Assert.Contains("ground/2", error.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<DataUnavailableException>(
            () => Build(surface, Request(frame, 150, 150, 250, 250, policy: SurfaceModelPolicy.Refuse)));
        TerrainBuildResult kept = await Build(
            surface, Request(frame, 150, 150, 250, 250, policy: SurfaceModelPolicy.UseWithoutObjects));
        Assert.IsType<SurfaceGrid>(kept.Terrain.Terrain);
    }

    [Fact]
    public async Task ACoarseRequestAveragesFixedBlocksAndTheCacheKeepsTheBits()
    {
        ElevationTileSource source = Source("a", (x, y) => 400 + x, cache: Path.Combine(_folder, "cache"));
        GeoBounds bounds = GeoBounds.From(Ring(100, 100, 140, 140));
        ElevationGrid grid = await source.GetElevationAsync(bounds, 4, TestContext.Current.CancellationToken);

        Assert.Equal(4, grid.SpacingX);
        // Block edges at whole multiples of 4 m; the first block centre is 2 m from such a multiple.
        Assert.Equal(2, ((grid.WestX % 4) + 4) % 4, 1e-6);
        int column = (int)((East + 122 - grid.WestX) / 4), row = (int)((North + 122 - grid.SouthY) / 4);
        Assert.Equal(400 + 122 - 0.5, grid.At(column, row), 1e-3);

        var again = new ElevationTileSource(
            Path.Combine(_folder, "a"), source.Descriptor, new ElevationCacheOptions(Path.Combine(_folder, "cache")));
        ElevationGrid cached = await again.GetElevationAsync(bounds, 4, TestContext.Current.CancellationToken);
        Assert.Equal(grid.Heights.ToArray(), cached.Heights.ToArray());
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_folder, "cache"), "*.credit.json", SearchOption.AllDirectories));
    }

    [Fact]
    public void ACreditWithoutDatasetUrlIsRefused()
    {
        ElevationDescriptor descriptor = Descriptor("a", ElevationKind.Ground, null);
        Assert.Throws<InvalidRequestException>(() => new ElevationTileSource(
            _folder, descriptor with { Source = new SourceDescriptor(descriptor.Source.Credit with { DatasetUrl = null }) }));
    }

    [Theory]
    [InlineData(179.9995)]
    [InlineData(-179.996)]
    public async Task WaterAndBlocksAtTheAntimeridianGiveTheSameCorners(double centre)
    {
        // Degrees, 0.0001 degrees apart, one file on each side of the 180 degree meridian.
        const double Step = 0.0001;
        string folder = Directory.CreateDirectory(Path.Combine(_folder, "d")).FullName;
        foreach ((string name, double west) in new[] { ("east.xyz", 179.99), ("west.xyz", -180.0) })
        {
            var text = new StringBuilder();
            for (int y = 0; y < 100; y++)
            {
                for (int x = 0; x < 100; x++)
                {
                    text.Append(CultureInfo.InvariantCulture,
                        $"{west + ((x + 0.5) * Step):F5} {(y + 0.5) * Step:F5} {10 + (x % 7) + (y % 3):F1}\n");
                }
            }

            File.WriteAllText(Path.Combine(folder, name), text.ToString());
        }

        var source = new ElevationTileSource(
            folder,
            Descriptor("d", ElevationKind.Ground, null) with { Crs = ElevationCrs.Wgs84, NativeSpacingMetres = 11 });
        var frame = new LocalFrame(new GeoPosition(0.005, centre, 0, VerticalReference.MeanSeaLevel));
        static double Wrap(double longitude) => Math.IEEERemainder(longitude, 360);
        var lake = new WaterBody(
            new FeatureId("lake"), WaterKind.Standing,
            [new(0.004, -179.9995), new(0.006, -179.9995), new(0.006, -179.9985), new(0.004, -179.9985)]);
        SceneRequest Area(double half, double loaded) => new()
        {
            Frame = frame,
            RequestedArea = SceneFootprint.FromQuad(new GeoQuad(
                new(0.005 - half, Wrap(centre - half)), new(0.005 - half, Wrap(centre + half)),
                new(0.005 + half, Wrap(centre + half)), new(0.005 + half, Wrap(centre - half)))),
            LoadedArea = new GeoBounds(0.005 - loaded, Wrap(centre - loaded), 0.005 + loaded, Wrap(centre + loaded)),
            SmallestDetailMetres = 70,
            Time = DateTimeOffset.UnixEpoch,
        };

        TerrainBuildResult small = await Build(source, Area(0.0015, 0.002), lake);
        TerrainBuildResult large = await Build(source, Area(0.0015, 0.008), lake);
        TerrainLayout a = small.Terrain.Terrain.Layout, b = large.Terrain.Terrain.Layout;
        int dx = (int)Math.Round((a.WestMetres - b.WestMetres) / a.SpacingMetres);
        int dy = (int)Math.Round((a.SouthMetres - b.SouthMetres) / a.SpacingMetres);
        for (int row = 0; row < a.Rows; row++)
        {
            for (int column = 0; column < a.Columns; column++)
            {
                Assert.Equal(
                    large.Terrain.Terrain.Heights.Span[((row + dy) * b.Columns) + column + dx],
                    small.Terrain.Terrain.Heights.Span[(row * a.Columns) + column]);
            }
        }
    }

    [Fact]
    public async Task AnEmptyFirstSourceFallsBack()
    {
        string empty = Directory.CreateDirectory(Path.Combine(_folder, "empty")).FullName;
        var builder = new TerrainBuilder(
            [new ElevationTileSource(empty, Descriptor("a", ElevationKind.Ground, null)), Source("b", (x, y) => 400)]);
        LocalFrame frame = Frame(200, 200, 400);
        TerrainBuildResult result = await builder.BuildAsync(
            Request(frame, 150, 150, 250, 250), [], TestContext.Current.CancellationToken);

        Assert.Equal("b", result.Terrain.Origin!.SourceId);
    }

    [Fact]
    public async Task ATileChangedUnderARunningSourceIsRefused()
    {
        ElevationTileSource source = Source("a", (x, y) => 400);
        var other = new ElevationTileSource(
            Path.Combine(_folder, "a"), source.Descriptor, new ElevationCacheOptions(MemoryLimitBytes: 0));
        GeoBounds bounds = GeoBounds.From(Ring(100, 100, 140, 140));
        await other.GetElevationAsync(bounds, 1, TestContext.Current.CancellationToken);
        File.AppendAllText(Path.Combine(_folder, "a", "tile.xyz"), "533400.50 5276000.50 1\n");

        await Assert.ThrowsAsync<DataUnavailableException>(
            async () => await other.GetElevationAsync(bounds, 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WaterFarToTheEastDoesNotCoverLandInUtm()
    {
        ElevationTileSource source = Source("a", (x, y) => 400);
        LocalFrame frame = Frame(100, 200, 400);
        TerrainBuildResult result = await Build(
            source, Request(frame, 50, 150, 150, 250, loadedEast: 390),
            Water("lake", WaterKind.Standing, 340, 150, 380, 250));

        Assert.Equal(400, Above(frame, result, 100, 200), 0.01);
    }

    [Fact]
    public async Task TheSeaLiesAtZeroBesideALakeAndTheLakeKeepsItsOwnLevel()
    {
        // Land 3 m, the source says 30 m below zero on the sea, the lake's own values are noise.
        ElevationTileSource source = Source("a", (x, y) => x >= 250 ? -30 : x >= 150 && y is >= 100 and < 300 ? 90 : 3);
        LocalFrame frame = Frame(200, 200, 0);
        TerrainBuildResult result = await Build(
            source, Request(frame, 50, 50, 350, 350),
            Water("a sea", WaterKind.Sea, 250, -50, 450, 450), Water("lake", WaterKind.Standing, 150, 100, 250, 300));

        Assert.Equal(0, Above(frame, result, 300, 200), 0.01);
        Assert.Equal(3, Above(frame, result, 200, 200), 0.01);
        Assert.Equal(3, Above(frame, result, 80, 200), 0.01);
        Notice notice = Assert.Single(result.Terrain.Notices, n => n.Code == "water.level-estimated");
        Assert.Contains("height 0", notice.Text, StringComparison.Ordinal);
        Assert.Contains("shore", notice.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AtARiverMouthTheRiverKeepsItsHeightsAndTheSeaNeedsNoData()
    {
        // The river falls through the land at y 190 to 210 and reaches 20 m into the sea; the sea has no data.
        ElevationTileSource source = Source("a", (x, y) => x >= 270 ? null : y is >= 190 and < 210 ? 0.5 : 4);
        LocalFrame frame = Frame(200, 200, 0);
        TerrainBuildResult result = await Build(
            source, Request(frame, 50, 50, 350, 350),
            Water("a sea", WaterKind.Sea, 250, -50, 450, 450), Water("river", WaterKind.River, -50, 190, 270, 210));

        Assert.Equal(0.5, Above(frame, result, 150, 200), 0.01);
        Assert.Equal(0.5, Above(frame, result, 260, 200), 0.01);
        Assert.Equal(0, Above(frame, result, 260, 100), 0.01);
        Assert.Equal(0, Above(frame, result, 320, 200), 0.01);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACoastalLakeHasOneLevelFromLittleAndFromMuchSea(bool cached)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ElevationTileSource source = Source("a", (x, y) => x >= 220 ? 5 : x is >= 100 and < 200 && y is >= 100 and < 300 ? 390 : 400);
        Directory.CreateDirectory(_folder);
        string extract = Path.Combine(_folder, "coast.osm.pbf");
        using (FileStream stream = File.Create(extract))
        {
            var target = new PBFOsmStreamTarget(stream);
            target.Initialize();

            // A coast that runs clockwise has the sea inside: 20 m east of the lake and 30 km on.
            GeoPoint[] corners = [Place(220, -30_000), Place(220, 30_000), Place(30_000, 30_000), Place(30_000, -30_000)];
            for (int i = 0; i < corners.Length; i++)
            {
                target.AddNode(new Node { Id = i + 1, Latitude = corners[i].LatitudeDegrees, Longitude = corners[i].LongitudeDegrees });
            }

            target.AddWay(new Way
            {
                Id = 1, Nodes = [1, 2, 3, 4, 1], Tags = new TagsCollection(new Tag("natural", "coastline")),
            });
            target.Flush();
            target.Close();
        }

        var map = new PbfMapSource(
            extract,
            new SourceDescriptor(new DataCredit
            {
                SourceId = "test-map",
                AttributionText = "Test data",
                LicenceName = "test",
                LicenceUrl = new Uri("https://example.org/licence"),
                DatasetUrl = new Uri("https://example.org/data"),
                DatasetVersion = "1",
                Duties = LicenceDuties.Attribution,
            }),
            cached ? Path.Combine(_folder, "map-cache") : null);
        MapData little = await map.GetFeaturesAsync(GeoBounds.From(Ring(50, 50, 250, 350)), MapLayers.Water, ct);
        MapData much = await map.GetFeaturesAsync(GeoBounds.From(Ring(50, 50, 29_000, 25_000)), MapLayers.Water, ct);

        Assert.All(little.Water, body => Assert.Equal(WaterKind.Sea, body.Kind));
        Assert.True(much.Water.Length > little.Water.Length);
        Assert.All(little.Water, body => Assert.Equal(
            body.Outline, much.Water.Single(other => other.Id == body.Id).Outline));

        var lake = new WaterBody(new FeatureId("lake"), WaterKind.Standing, Ring(100, 100, 200, 300));
        LocalFrame frame = Frame(150, 200, 400);
        SceneRequest request = Request(frame, 110, 110, 210, 290);
        TerrainBuildResult first = await Build(source, request, [lake, .. little.Water]);
        TerrainBuildResult second = await Build(source, request, [lake, .. much.Water]);

        Assert.Equal(400, Above(frame, first, 150, 200), 0.01);
        Assert.Equal(first.Terrain.Terrain.Heights.ToArray(), second.Terrain.Terrain.Heights.ToArray());
    }

    [Fact]
    public async Task ANeighbouringLakeIsNotShore()
    {
        // The second lake lies against the first one and has noise far below the land.
        ElevationTileSource source = Source("a", (x, y) => y is < 100 or >= 300 ? 400 : x is >= 200 and < 260 ? 5 : x is >= 100 and < 200 ? 390 : 400);
        LocalFrame frame = Frame(150, 200, 400);
        TerrainBuildResult result = await Build(
            source, Request(frame, 110, 120, 190, 280),
            Water("first", WaterKind.Standing, 100, 100, 200, 300), Water("second", WaterKind.Standing, 200, 100, 260, 300));

        Assert.Equal(400, Above(frame, result, 150, 200), 0.01);
    }

    [Fact]
    public async Task OverlappingTilesCountEachCellOnce()
    {
        // A quarter of the block of 4 m has data; a second copy of the file must not make it half.
        ElevationTileSource source = Source("a", (x, y) => x is >= 120 and < 124 && y == 120 ? 400 : y < 100 ? 400 : null);
        string folder = Path.Combine(_folder, "a");
        File.Copy(Path.Combine(folder, "tile.xyz"), Path.Combine(folder, "copy.xyz"));
        ElevationGrid grid = await source.GetElevationAsync(
            GeoBounds.From(Ring(110, 90, 130, 130)), 4, TestContext.Current.CancellationToken);

        int column = (int)((East + 122 - grid.WestX) / 4), row = (int)((North + 122 - grid.SouthY) / 4);
        Assert.True(float.IsNaN(grid.At(column, row)));
    }

    [Fact]
    public async Task ASourceWithoutASingleHeightBetweenTheCornersDoesNotCover()
    {
        ElevationTileSource source = Source("a", (x, y) => x < 10 ? 400 : null);
        LocalFrame frame = Frame(200, 200, 400);

        await Assert.ThrowsAsync<DataUnavailableException>(
            () => Build(source, Request(frame, 200.1, 200.1, 200.9, 200.9)));
    }

    [Fact]
    public async Task AnEmptyFineSourceDoesNotBlockAWideRequest()
    {
        string empty = Directory.CreateDirectory(Path.Combine(_folder, "none")).FullName;
        var source = new ElevationTileSource(empty, Descriptor("a", ElevationKind.Ground, null));

        ElevationGrid grid = await source.GetElevationAsync(
            new GeoBounds(47, 9, 47.5, 9.5), 100, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(grid.Heights.ToArray(), float.IsFinite);
    }

    [Fact]
    public async Task ACancelledRequestThrowsEvenWithoutATileToRead()
    {
        ElevationTileSource source = Source("a", (x, y) => 400);
        GeoBounds bounds = GeoBounds.From(Ring(100, 100, 140, 140));
        await source.GetElevationAsync(bounds, 1, TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await source.GetElevationAsync(new GeoBounds(0, 0, 0.001, 0.001), 1, new CancellationToken(true)));
    }

    [Fact]
    public async Task TheSameColumnOnBothSidesOfTheSeamCountsOnce()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_folder, "seam")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.xyz"), "179.999 0 0\n180 0 0\n179.999 0.001 0\n180 0.001 0\n");
        File.WriteAllText(Path.Combine(folder, "b.xyz"), "-180 0 100\n-179.999 0 100\n-180 0.001 100\n-179.999 0.001 100\n");
        var source = new ElevationTileSource(
            folder,
            Descriptor("d", ElevationKind.Ground, null) with { Crs = ElevationCrs.Wgs84, NativeSpacingMetres = 110 });

        ElevationGrid grid = await source.GetElevationAsync(
            new GeoBounds(0, 179.9995, 0.001, -179.9995), 1, TestContext.Current.CancellationToken);

        int column = (int)Math.Round((180 - grid.WestX) / grid.SpacingX);
        column = column < 0 ? column + 360_000 : column;
        int row = (int)Math.Round(-grid.SouthY / grid.SpacingY);
        Assert.Equal(0, grid.At(column, row));
    }

    private static Task<TerrainBuildResult> Build(
        IElevationSource source, SceneRequest request, params WaterBody[] water) =>
        new TerrainBuilder([source]).BuildAsync(request, water, TestContext.Current.CancellationToken).AsTask();

    [Fact]
    public async Task AStoredWaterLevelIsUsedUntilAnElevationFileChanges()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ElevationTileSource first = Source("a", (x, y) => 400);
        string store = Path.Combine(_folder, "store");
        WaterBody[] lake = [Water("lake", WaterKind.Standing, 100, 100, 300, 300)];
        GeoBounds area = GeoBounds.From(Ring(100, 100, 300, 300));

        async Task<double> Level() => Assert.Single(await new TerrainBuilder(
            [new ElevationTileSource(Path.Combine(_folder, "a"), first.Descriptor)]) { LevelFolder = store }
            .WaterLevelsAsync(
                new ElevationTileSource(Path.Combine(_folder, "a"), first.Descriptor), lake, area, ct));

        Assert.Equal(400, await Level(), 1e-3);
        string stored = Assert.Single(Directory.GetFiles(store, "*.txt", SearchOption.AllDirectories));
        File.WriteAllText(stored, "123.5");
        Assert.Equal(123.5, await Level());

        string tile = Assert.Single(Directory.GetFiles(Path.Combine(_folder, "a")));
        File.SetLastWriteTimeUtc(tile, File.GetLastWriteTimeUtc(tile).AddSeconds(5));
        Assert.Equal(400, await Level(), 1e-3);

        // A damaged file is found again and replaced.
        foreach (string file in Directory.GetFiles(store, "*.txt", SearchOption.AllDirectories))
        {
            File.WriteAllText(file, "half");
        }

        Assert.Equal(400, await Level(), 1e-3);
    }

    [Fact]
    public async Task FoldersWithEqualFilesDoNotShareAStoredWaterLevel()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ElevationDescriptor descriptor = Source("a", (x, y) => 400).Descriptor;
        Source("b", (x, y) => 500);
        string first = Path.Combine(_folder, "a", "tile.xyz"), second = Path.Combine(_folder, "b", "tile.xyz");
        File.SetLastWriteTimeUtc(second, File.GetLastWriteTimeUtc(first));
        Assert.Equal(new FileInfo(first).Length, new FileInfo(second).Length);
        WaterBody[] lake = [Water("lake", WaterKind.Standing, 100, 100, 300, 300)];
        GeoBounds area = GeoBounds.From(Ring(100, 100, 300, 300));

        async Task<double> Level(string folder)
        {
            var source = new ElevationTileSource(Path.Combine(_folder, folder), descriptor);
            return Assert.Single(await new TerrainBuilder([source]) { LevelFolder = Path.Combine(_folder, "store") }
                .WaterLevelsAsync(source, lake, area, ct));
        }

        Assert.Equal(400, await Level("a"), 1e-3);
        Assert.Equal(500, await Level("b"), 1e-3);
    }

    // Blocks of 30 m start 10 m east of the tile's corner: the one from 190 m has data in a third
    // of its cells only, and lies between the last land block and the lake.
    [Fact]
    public async Task OneCellOfACoarseAnswerIsAGapOnAShore()
    {
        ElevationTileSource source = Source("a", (x, y) => x < 200 ? 400 : null);
        LocalFrame frame = Frame(200, 200, 400);
        SceneRequest request = Request(frame, 100, 100, 300, 300, detail: 30);

        TerrainBuildResult result = await Build(
            source, request, Water("lake", WaterKind.Standing, 218, 10, 390, 390));

        Assert.Equal(400, Above(frame, result, 210, 210), 0.01);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public async Task TheSameBitsForAnyNumberOfThreads(double detail)
    {
        ElevationTileSource source = Source(
            "a", (x, y) => x is > 150 and < 153 || y is > 300 and < 303 ? null : x < 200 ? 400 + (y % 17) : 390);
        LocalFrame frame = Frame(200, 200, 400);
        SceneRequest request = Request(frame, 100, 100, 300, 300, detail: detail);
        WaterBody lake = Water("lake", WaterKind.Standing, 210, 100, 280, 280);

        byte[] one = await Bits(1);
        byte[] many = await Bits(16);

        Assert.Equal(one, many);

        async Task<byte[]> Bits(int threads)
        {
            var builder = new TerrainBuilder([source]) { Threads = threads };
            TerrainBuildResult result = await builder.BuildAsync(request, [lake], CancellationToken.None);
            return MemoryMarshal.AsBytes(result.Terrain.Terrain.Heights.Span).ToArray();
        }
    }

    // The nodes of 20 x 20 km are some 100,000 blocks. Only those of the rows in work may be held.
    [Theory]
    [InlineData(30, 1, 25_000)]
    [InlineData(50, 0, 0)]
    public async Task NodesAreLetGoWhileTheGridIsBuilt(double detail, long least, long greatest)
    {
        var lines = new List<string>();
        var builder = new TerrainBuilder([new Flat("a", 400, 30)]) { Threads = 4, Trace = lines.Add };
        SceneRequest request = Request(Frame(200, 200, 400), -10_000, -10_000, 10_000, 10_000, detail: detail);

        await builder.BuildAsync(request, [], TestContext.Current.CancellationToken);

        string[] words = Assert.Single(lines, line => line.Contains("node blocks", StringComparison.Ordinal))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(long.Parse(words[2], CultureInfo.InvariantCulture), least, greatest);
        Assert.Equal("0", words[5]);
    }

    [Theory]
    [InlineData(64L << 20)]
    [InlineData(0L)]
    public async Task KeptWaterServesTheSameWaterOnly(long limit)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ElevationTileSource source = Source("a", (x, y) => x < 200 ? 400 + (y % 17) : 390);
        LocalFrame frame = Frame(200, 200, 400);
        SceneRequest request = Request(frame, 100, 100, 300, 300);
        WaterBody lake = Water("lake", WaterKind.Standing, 210, 100, 280, 280);
        WaterBody moved = Water("lake", WaterKind.Standing, 110, 100, 180, 280);
        var builder = new TerrainBuilder([source]) { MaxCachedWaterBytes = limit };

        static byte[] Bits(TerrainBuildResult result) =>
            MemoryMarshal.AsBytes(result.Terrain.Terrain.Heights.Span).ToArray();

        byte[] first = Bits(await builder.BuildAsync(request, [lake], ct));
        Assert.Equal(limit > 0, builder.CachedWaterBytes > 0);
        Assert.True(builder.CachedWaterBytes <= limit);
        Assert.Equal(first, Bits(await builder.BuildAsync(request, [lake], ct)));
        byte[] changed = Bits(await builder.BuildAsync(request, [moved], ct));

        Assert.NotEqual(first, changed);
        Assert.Equal(Bits(await Build(source, request, moved)), changed);
    }

    [Theory]
    [InlineData(64L << 20, false)]
    [InlineData(0L, true)]
    public async Task NoWaterLevelIsKeptWithALimitOfZero(long limit, bool again)
    {
        var source = new Counting(new Flat("a", 400, 30));
        var builder = new TerrainBuilder([source]) { MaxCachedWaterBytes = limit };

        await LevelOf(builder, source, 0);
        int asked = source.Asked;
        await LevelOf(builder, source, 0);

        Assert.True(asked > 0);
        Assert.Equal(again ? 2 * asked : asked, source.Asked);
        Assert.Equal(limit == 0, builder.CachedWaterBytes == 0);
    }

    [Fact]
    public async Task WaterLevelsCountTowardsTheLimitAndTheOldestGoFirst()
    {
        var source = new Counting(new Flat("a", 400, 30));
        var builder = new TerrainBuilder([source]) { MaxCachedWaterBytes = 20_000 };
        for (int i = 0; i < 100; i++)
        {
            await LevelOf(builder, source, i);
            Assert.InRange(builder.CachedWaterBytes, 1, 20_000);
        }

        int asked = source.Asked;
        await LevelOf(builder, source, 99);
        Assert.Equal(asked, source.Asked);
        await LevelOf(builder, source, 0);
        Assert.True(source.Asked > asked);
    }

    private async Task LevelOf(TerrainBuilder builder, IElevationSource source, int lake)
    {
        double west = 500 * lake;
        Assert.Equal(400, Assert.Single(await builder.WaterLevelsAsync(
            source, [Water($"lake{lake}", WaterKind.Standing, west, 0, west + 200, 200)],
            GeoBounds.From(Ring(west, 0, west + 200, 200)), TestContext.Current.CancellationToken)), 1e-3);
    }

    private sealed class Counting(IElevationSource inner) : IElevationSource
    {
        public int Asked { get; private set; }

        public ElevationDescriptor Descriptor => inner.Descriptor;

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            Asked++;
            return inner.GetElevationAsync(bounds, spacingMetres, ct);
        }
    }

    // Overlapping lakes, an island, a piece of sea, and a grid across the longitude 180.
    [Theory]
    [InlineData(10)]
    [InlineData(179.9)]
    public void TheWaterIndexAnswersAsTheWholeListDoes(double west)
    {
        const int columns = 203, rows = 117;
        const double step = 0.001;
        ElevationDescriptor descriptor = Descriptor("a", ElevationKind.Ground, null);
        var plane = new SourcePlane(descriptor.Crs);
        var grid = ElevationGrid.Take(descriptor, west, 50, step, step, columns, rows, new float[columns * rows]);
        GeoPoint[] Box(double left, double bottom, double right, double top) =>
        [
            .. new[] { (left, bottom), (right, bottom), (right, top), (left, top) }.Select(p => new GeoPoint(
                50 + (p.Item2 * step), Math.IEEERemainder(west + (p.Item1 * step), 360))),
        ];
        (WaterShape, double?)[] water =
        [
            (new WaterShape(new WaterBody(new FeatureId("a"), WaterKind.Standing, Box(10, 10, 90, 60), [Box(30, 20, 50, 40)]), plane), 1),
            (new WaterShape(new WaterBody(new FeatureId("b"), WaterKind.Standing, Box(35, 25, 130, 80)), plane), 2),
            (new WaterShape(new WaterBody(new FeatureId("c"), WaterKind.River, Box(100.4, 0, 100.6, 116)), plane), null),
            (new WaterShape(new WaterBody(new FeatureId("sea"), WaterKind.Sea, Box(80, -20, 300, 200)), plane), 0),
        ];
        var filler = new CellFiller(grid, plane, water);
        var lattice = Lattice.Of(grid);
        string? First(double x, double y) => water.FirstOrDefault(w => w.Item1.Contains(x, y)).Item1?.Body.Id.Value;

        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                Assert.Equal(First(lattice.X(column), lattice.Y(row)), filler.Water(column, row)?.Item1.Body.Id.Value);
                double x = lattice.X(column) + (0.45 * step), y = lattice.Y(row) + (0.55 * step);
                Assert.Equal(First(x, y) is not null, filler.OnWater(x, y));
            }
        }
    }

    // The conversion is good to 0.5 mm: a corner on the last centre with data may come out beside it.
    [Fact]
    public void ACentreThePlaceMayNotReachNeitherSpoilsNorMarks()
    {
        var descriptor = Descriptor("a", ElevationKind.Ground, null) with { Crs = ElevationCrs.Utm(32, true) };
        var grid = ElevationGrid.Take(descriptor, 500000, 5300000, 1, 1, 2, 2, [400, float.NaN, 402, float.NaN]);
        var filler = new CellFiller(grid, new SourcePlane(descriptor.Crs), []);
        var lattice = Lattice.Of(grid);

        (double height, CellState state) = TerrainBuilder.Sample(grid, lattice, filler, 500000.0003, 5300000.5, 0.5e-3);

        Assert.Equal(401, height, 0.01);
        Assert.Equal(CellState.Source, state);
    }

    private static ElevationDescriptor Descriptor(string id, ElevationKind kind, VerticalDatum? datum) => new(
        new SourceDescriptor(new DataCredit
        {
            SourceId = id,
            AttributionText = "Synthetic heights",
            LicenceName = "CC0",
            LicenceUrl = new Uri("https://example.org/licence"),
            DatasetUrl = new Uri("https://example.org/data"),
            DatasetVersion = "1",
            Duties = LicenceDuties.Attribution,
        }),
        kind, ElevationCrs.Utm(32, north: true), 1,
        datum ?? new VerticalDatum("synthetic"), null);

    // Heights by metres east and north of the tile's south-west corner; null leaves the point out.
    private ElevationTileSource Source(
        string id, Func<int, int, double?> height, ElevationKind kind = ElevationKind.Ground, VerticalDatum? datum = null,
        string? cache = null)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_folder, id)).FullName;
        var text = new StringBuilder();
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                if (height(x, y) is double value)
                {
                    text.Append(CultureInfo.InvariantCulture, $"{East + x + 0.5:F2} {North + y + 0.5:F2} {value:F3}\n");
                }
            }
        }

        File.WriteAllText(Path.Combine(folder, "tile.xyz"), text.ToString());
        return new ElevationTileSource(
            folder, Descriptor(id, kind, datum), cache is null ? null : new ElevationCacheOptions(cache));
    }

    private GeoPoint Place(double x, double y)
    {
        (double latitude, double longitude) = _utm.Inverse(East + x, North + y);
        return new GeoPoint(latitude, longitude);
    }

    private GeoPoint[] Ring(double west, double south, double east, double north) =>
        [Place(west, south), Place(east, south), Place(east, north), Place(west, north)];

    private WaterBody Water(string id, WaterKind kind, double west, double south, double east, double north) =>
        new(new FeatureId(id), kind, Ring(west, south, east, north));

    private LocalFrame Frame(double x, double y, double height)
    {
        GeoPoint point = Place(x, y);
        return new LocalFrame(new GeoPosition(
            point.LatitudeDegrees, point.LongitudeDegrees, height, VerticalReference.MeanSeaLevel));
    }

    private SceneRequest Request(
        LocalFrame frame, double west, double south, double east, double north, double? loadedEast = null,
        SurfaceModelPolicy? policy = null, double detail = 0.5, string? required = null) => new()
        {
            Frame = frame,
            RequestedArea = SceneFootprint.FromQuad(new GeoQuad(
                Place(west, south), Place(east, south), Place(east, north), Place(west, north))),
            LoadedArea = GeoBounds.From(Ring(west, south, loadedEast ?? east, north)),
            SmallestDetailMetres = detail,
            Time = DateTimeOffset.UnixEpoch,
            SurfacePolicy = policy,
            RequiredElevationSource = required,
        };

    // Height above the sea of the corner nearest to the place x, y.
    private double Above(LocalFrame frame, TerrainBuildResult result, double x, double y)
    {
        GeoPoint place = Place(x, y);
        LocalPoint at = frame.ToLocal(new GeoPosition(
            place.LatitudeDegrees, place.LongitudeDegrees, 400, VerticalReference.MeanSeaLevel));
        TerrainLayout layout = result.Terrain.Terrain.Layout;
        int column = (int)Math.Round((at.EastMetres - layout.WestMetres) / layout.SpacingMetres);
        int row = (int)Math.Round((at.NorthMetres - layout.SouthMetres) / layout.SpacingMetres);
        double up = result.Terrain.Terrain.Heights.Span[(row * layout.Columns) + column];
        return frame.ToGeographic(new LocalPoint(
            layout.WestMetres + (column * layout.SpacingMetres),
            layout.SouthMetres + (row * layout.SpacingMetres), up)).HeightMetres;
    }
}
