using System.Text.Json;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class MergeListTests
{
    private static PlatformState Radar(double latitude = 50, double? region = null) => new(
        new GeoPosition(latitude, 9, 3000, VerticalReference.MeanSeaLevel), null, null, DateTimeOffset.UnixEpoch)
    { RegionRadiusMetres = region };

    private static void Refused(string field, SarInputs inputs, PlatformState radar) => Assert.Equal(
        field, Assert.Throws<InvalidRequestException>(() => RequestConvention.Default.ToSarArea(inputs, radar, 0)).Field);

    [Fact]
    public void ARefusedRectangleNamesWhatPlacedIt()
    {
        PlatformState radar = Radar(latitude: 84.95);
        Refused("CentrePoint", new SarInputs { CentrePoint = new(84.99, 9), SwathWidthMetres = 5000 }, radar);
        Refused("SlantRangeMetres", new SarInputs
        {
            SlantRangeMetres = 5400, SwathWidthMetres = 3000,
            CentreDirectionDegrees = 0, DirectionReference = DirectionReference.TrueNorth,
        }, radar);
        Refused("Polygon", new SarInputs
        {
            Polygon = new GeoQuad(new(84.98, 9), new(84.999, 9), new(84.999, 9.4), new(84.98, 9.4)),
            OrientationDegrees = 45,
        }, radar);
    }

    [Theory]
    [InlineData(0.0005)]
    [InlineData(1e300)]
    public void AnImpossibleSideNamesTheSide(double side)
    {
        var inputs = new SarInputs { CentrePoint = new(50, 9.1), SwathWidthMetres = side, AlongTrackLengthMetres = 500 };
        Refused("SwathWidthMetres", inputs, Radar());
        Refused("AlongTrackLengthMetres", inputs with { SwathWidthMetres = 500, AlongTrackLengthMetres = side }, Radar());
    }

    [Fact]
    public void TheSlantRangeOfAPolygonIsTheSameFirstAndInItsSeries()
    {
        // Uneven, so the centre of the rectangle lies well along the path from the polygon's own centre.
        var inputs = new SarInputs
        {
            Polygon = new GeoQuad(new(50.00, 9.10), new(50.005, 9.10), new(50.06, 9.12), new(50.00, 9.12)),
        };
        SarArea first = RequestConvention.Default.ToSarArea(inputs, Radar(), 0).Value;
        SarArea again = RequestConvention.Default.ToSarArea(inputs, first.Series).Value;
        Assert.True(Geodesy.Between(first.Centre, first.Series.Geometry.Anchor).DistanceMetres > 500);
        Assert.Equal(first.SlantRangeMetres, again.SlantRangeMetres, 6);
    }

    [Fact]
    public void AnAreaOutsideTheRegionIsRefused() => Refused(
        "CentrePoint", new SarInputs { CentrePoint = new(50, 9.1), SwathWidthMetres = 500 }, Radar(region: 6000));

    [Fact]
    public async Task AFixedSceneAnswersWithItsOwnFrame()
    {
        var origin = new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel);
        var frame = new LocalFrame(origin);
        Scene scene = Scene.Create(new SceneParts
        {
            Frame = frame,
            Terrain = GroundGrid.Create(new TerrainLayout(0, 0, 1, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
            Credits = CreditSet.None,
        });
        var request = new SceneRequest
        {
            Frame = new LocalFrame(origin with { LatitudeDegrees = 51 }),
            RequestedArea = SceneFootprint.FromQuad(new(new(50, 9), new(50, 9.001), new(50.001, 9.001), new(50.001, 9))),
            LoadedArea = new GeoBounds(49, 8, 51, 10),
            SmallestDetailMetres = 1,
            Time = DateTimeOffset.UnixEpoch,
        };
        TerrainResult result = await new FixedSceneSource(scene).GetTerrainAsync(request, TestContext.Current.CancellationToken);
        Assert.Same(frame, result.Frame);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 400)]
    [InlineData(13000, 0)]
    [InlineData(-60000, 250)]
    public async Task TheBoundsOfAFixedSceneHoldEveryHeightAboveTheSea(double away, double origin)
    {
        // Heights in a frame count from its plane. At 13 km that lies 13 m above the curved Earth, at 60 km 283 m.
        var frame = new LocalFrame(new GeoPosition(50, 9, origin, VerticalReference.MeanSeaLevel));
        var layout = new TerrainLayout(away, 0, 10, 21, 21);
        float[] heights = [.. Enumerable.Range(0, 441).Select(i => (float)(5 * Math.Sin(i)))];
        heights[7] = float.NaN;
        double Sea(double east, double north, double up) => frame.ToGeographic(new LocalPoint(east, north, up)).HeightMetres;
        double[] ground = [.. Enumerable.Range(0, 441).Where(i => i != 7)
            .Select(i => Sea(away + (i % 21 * 10), i / 21 * 10, heights[i]))];
        static Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "test", "test", null);
        float x = (float)away;

        HeightExtent bare = await Extent(_ => { });
        Assert.InRange(ground.Min() - bare.LowestGroundMetres, 0, 0.001 + (away * away * 2e-9));
        Assert.InRange(bare.HighestGroundMetres - ground.Max(), 0, 0.001 + (away * away * 2e-9));
        Assert.Equal(bare.HighestGroundMetres, bare.HighestTopMetres);

        // Each kind of object in turn is the highest.
        await Tops(Sea(away + 50, 50, 40), parts => parts.Solids.Add(new Solid
        {
            Outline = [new(x, 0), new(x + 50, 0), new(x + 50, 50), new(x, 50)], BaseUpMetres = 0, TopUpMetres = From(40f),
            Roof = From(RoofShape.Flat), RoofHeightMetres = From(0f),
        }));
        await Tops(Sea(away + 90, 5, 30), parts => parts.Bridges.Add(new BridgeDeck
        {
            Class = SurfaceClass.Asphalt, ThicknessMetres = From(1f),
            Sections = From<System.Collections.Immutable.ImmutableArray<DeckSection>>(
                [new(new(x, 5), new(x, 0), 20), new(new(x + 90, 5), new(x + 90, 0), 30)]),
        }));
        await Tops(bare.HighestGroundMetres + 12, parts => parts.Surfaces.Add(new SurfacePatch
        {
            Class = SurfaceClass.BuiltUp, MeanObjectHeightMetres = 12, OutlineOrigin = ValueOrigin.Estimated,
            Outline = [new(x, 0), new(x + 50, 0), new(x + 50, 50)],
        }));
        GeoPosition foot = frame.ToGeographic(new LocalPoint(away + 100, 100, 2));
        await Tops(Sea(away + 100 + (Math.Sign(away) * 40), 100, 152), parts => parts.Props.Add(new Prop
        {
            Kind = PropKind.WindTurbine, Position = foot.Point, BaseHeightMetres = foot.HeightMetres, HeightMetres = 150,
            LengthMetres = 10, WidthMetres = 80, SizeOrigin = ValueOrigin.Estimated, OrientationDegrees = 0,
        }));

        async Task Tops(double top, Action<SceneParts> add)
        {
            HeightExtent extent = await Extent(add);
            Assert.Equal(bare.LowestGroundMetres, extent.LowestGroundMetres);
            Assert.Equal(bare.HighestGroundMetres, extent.HighestGroundMetres);
            Assert.InRange(extent.HighestTopMetres - top, 0, 0.5 + (away * away * 2e-9));
        }

        async Task<HeightExtent> Extent(Action<SceneParts> add)
        {
            var parts = new SceneParts
            {
                Frame = frame, Terrain = GroundGrid.Create(layout, heights, new VerticalDatum("test")), Credits = CreditSet.None,
            };
            add(parts);
            return await new FixedSceneSource(Scene.Create(parts)).GetHeightExtentAsync(Anywhere(frame), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ASceneWithoutAnyHeightHasNoBounds()
    {
        var frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));
        var source = new FixedSceneSource(Scene.Create(new SceneParts
        {
            Frame = frame, Credits = CreditSet.None,
            Terrain = GroundGrid.Create(
                new TerrainLayout(0, 0, 1, 2, 2), [float.NaN, float.NaN, float.NaN, float.NaN], new VerticalDatum("test")),
        }));
        await Assert.ThrowsAsync<DataUnavailableException>(
            async () => await source.GetHeightExtentAsync(Anywhere(frame), TestContext.Current.CancellationToken));
    }

    private static SceneRequest Anywhere(LocalFrame frame) => new()
    {
        Frame = frame,
        RequestedArea = SceneFootprint.FromQuad(new(new(50, 9), new(50, 9.001), new(50.001, 9.001), new(50.001, 9))),
        LoadedArea = new GeoBounds(49, 8, 51, 10),
        SmallestDetailMetres = 1,
        Time = DateTimeOffset.UnixEpoch,
    };

    [Fact]
    public void APolygonSurvivesJsonAndABadOneIsRefused()
    {
        var quad = new GeoQuad(new(50, 9), new(50, 9.01), new(50.01, 9.01), new(50.01, 9));
        var inputs = new SarInputs { Polygon = quad };
        SarInputs read = JsonSerializer.Deserialize<SarInputs>(JsonSerializer.Serialize(inputs))!;
        Assert.Equal(quad.Corners.AsEnumerable(), read.Polygon!.Corners);

        string crossed = JsonSerializer.Serialize(new GeoPoint[] { new(50, 9), new(50.01, 9.01), new(50, 9.01), new(50.01, 9) });
        Assert.Equal("Corners", Assert.Throws<InvalidRequestException>(() => JsonSerializer.Deserialize<GeoQuad>(crossed)).Field);
    }
}
