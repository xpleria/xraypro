using System.Collections.Immutable;
using System.Globalization;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class SceneContractTests
{
    private static readonly GeoPosition Origin = new(50, 9, 0, VerticalReference.MeanSeaLevel);
    private static readonly TerrainLayout Layout = new(0, 0, 1, 2, 2);
    private static readonly VerticalDatum Datum = new("test");

    // Counter-clockwise: east, then north.
    private static readonly ImmutableArray<PlanePoint> Square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];

    private static Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "height/1", "test", null);

    private static Solid Building(string id, ImmutableArray<PlanePoint>? outline = null,
        ImmutableArray<ImmutableArray<PlanePoint>>? holes = null) => new()
    {
        Id = new FeatureId(id),
        Outline = outline ?? Square,
        Holes = holes ?? [],
        BaseUpMetres = 0,
        TopUpMetres = From(5f),
        Roof = From(RoofShape.Flat),
        RoofHeightMetres = From(0f),
    };

    private static SurfacePatch Patch(SurfaceClass material = SurfaceClass.Asphalt, float? objects = null) => new()
    {
        Class = material, Outline = Square, OutlineOrigin = ValueOrigin.Tagged, MeanObjectHeightMetres = objects,
    };

    private static BridgeDeck Deck() => new()
    {
        Class = SurfaceClass.Asphalt,
        Sections = From(ImmutableArray.Create(
            new DeckSection(new(0, 1), new(0, 0), 3), new DeckSection(new(9, 1), new(9, 0), 4))),
        ThicknessMetres = From(1f),
    };

    private static Prop Car() => new()
    {
        Kind = PropKind.Car, Position = new(50, 9), LengthMetres = 4, WidthMetres = 2, HeightMetres = 1.5,
        SizeOrigin = ValueOrigin.Estimated, OrientationDegrees = 0, BaseHeightMetres = 100,
    };

    private static SceneParts Parts() => new()
    {
        Frame = new LocalFrame(Origin),
        Terrain = GroundGrid.Create(Layout, [0, 0, 0, 0], Datum),
        Credits = CreditSet.None,
    };

    private static void Refused(string field, Action action) =>
        Assert.Equal(field, Assert.Throws<InvalidRequestException>(action).Field);

    private static void RefusedPart<T>(string field, Func<SceneParts, IList<T>> list, params T[] items)
    {
        foreach (T item in items)
        {
            SceneParts parts = Parts();
            list(parts).Add(item);
            Refused(field, () => Scene.Create(parts));
        }
    }

    [Fact]
    public void SceneKeepsTheGivenOrderAndIdentityMayBeMissing()
    {
        SceneParts parts = Parts();
        parts.Solids.Add(Building("b"));
        parts.Solids.Add(Building("a") with { Id = null });
        parts.Solids.Add(Building("B"));
        Scene scene = Scene.Create(parts);
        parts.Solids.Clear();
        Assert.Equal(["b", null, "B"], scene.Solids.Select(solid => solid.Id?.Value));
    }

    [Fact]
    public void ListsAreCopiedAtEveryLevel()
    {
        PlanePoint[] outline = [.. Square];
        PlanePoint[] hole = [new(1, 1), new(1, 2), new(2, 2)];
        DeckSection[] sections = [.. Deck().Sections.Value];
        ImmutableArray<PlanePoint> borrowedOutline = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(outline);
        ImmutableArray<PlanePoint> borrowedHole = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(hole);
        ImmutableArray<DeckSection> borrowedSections = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(sections);

        SceneParts parts = Parts();
        parts.Solids.Add(Building("a", borrowedOutline, [borrowedHole]));
        parts.Surfaces.Add(Patch() with { Outline = borrowedOutline, Holes = [borrowedHole] });
        parts.Bridges.Add(Deck() with { Sections = From(borrowedSections) });
        Scene scene = Scene.Create(parts);
        outline[0] = new(-100, -100);
        hole[0] = new(-100, -100);
        sections[0] = default;

        Assert.Equal(Square[0], scene.Solids[0].Outline[0]);
        Assert.Equal(new PlanePoint(1, 1), scene.Solids[0].Holes[0][0]);
        Assert.Equal(Square[0], scene.Surfaces[0].Outline[0]);
        Assert.Equal(new PlanePoint(1, 1), scene.Surfaces[0].Holes[0][0]);
        Assert.Equal(3, scene.Bridges[0].Sections.Value[0].UpMetres);
    }

    [Fact]
    public void SolidsThatDoNotFitTogetherAreRefused()
    {
        ImmutableArray<PlanePoint> clockwise = [.. Square.Reverse()];
        Solid good = Building("a");
        RefusedPart("Solids", parts => parts.Solids,
            Building("a", clockwise),
            Building("a", Square.Add(Square[0])),
            Building("a", holes: [Square]),
            good with { Id = new FeatureId("") },
            good with { UndersideUpMetres = From(-1f) },
            good with { UndersideUpMetres = From(5f) },
            good with { TopUpMetres = From(0f) },
            good with { Roof = From(RoofShape.Gabled), RoofHeightMetres = From(-1f) },
            good with { Roof = From(RoofShape.Gabled), RoofHeightMetres = From(6f) },
            good with { RoofHeightMetres = From(1f) },
            good with { Roof = From((RoofShape)0) },
            good with { TopUpMetres = From(5f) with { Origin = 0 } },
            good with { RoofDirectionDegrees = double.NaN });

        SceneParts holed = Parts();
        holed.Solids.Add(Building("a", holes: [clockwise]) with
        {
            UndersideUpMetres = From(2f), Roof = From(RoofShape.Gabled), RoofHeightMetres = From(3f),
        });
        Assert.Single(Scene.Create(holed).Solids);
    }

    [Fact]
    public void ARefusedRoofIsNamedWithItsNumbers()
    {
        Solid high = Building("way/7") with { Roof = From(RoofShape.Gabled), RoofHeightMetres = From(6.5f) };
        Assert.EndsWith("the Gabled roof of way/7 is 6.5 m high, the top at 5 m, the base at 0 m.", Message(high), StringComparison.Ordinal);
        Assert.EndsWith(
            "the Gabled roof is 6.5 m high, the top at 5 m, the underside at 1.25 m.",
            Message(high with { Id = null, UndersideUpMetres = From(1.25f) }), StringComparison.Ordinal);

        static string Message(Solid solid)
        {
            CultureInfo before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            try
            {
                SceneParts parts = Parts();
                parts.Solids.Add(solid);
                return Assert.Throws<InvalidRequestException>(() => Scene.Create(parts)).Message;
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }
    }

    [Fact]
    public void BridgesSurfacesAndPropsThatDoNotFitTogetherAreRefused()
    {
        RefusedPart("Bridges", parts => parts.Bridges,
            Deck() with { ThicknessMetres = From(0f) },
            Deck() with { Class = (SurfaceClass)200 },
            Deck() with { Sections = From(ImmutableArray.Create(Deck().Sections.Value[0])) },
            Deck() with { Sections = From(default(ImmutableArray<DeckSection>)) });
        RefusedPart("Surfaces", parts => parts.Surfaces,
            Patch() with { Outline = [.. Square.Reverse()] },
            Patch() with { Outline = Square.Add(Square[0]) },
            Patch() with { Holes = [Square] },
            Patch(SurfaceClass.BuiltUp),
            Patch(SurfaceClass.Asphalt, 3),
            Patch((SurfaceClass)200),
            Patch() with { OutlineOrigin = 0 });
        RefusedPart("Props", parts => parts.Props,
            Car() with { LengthMetres = 0 },
            Car() with { WidthMetres = -1 },
            Car() with { HeightMetres = 0 },
            Car() with { BaseHeightMetres = null },
            Car() with { Kind = 0 },
            Car() with { SizeOrigin = 0 });

        SceneParts good = Parts();
        good.Bridges.Add(Deck());
        good.Surfaces.Add(Patch(SurfaceClass.BuiltUp, 6));
        good.Props.Add(Car());
        Assert.Single(Scene.Create(good).Props);
    }

    [Fact]
    public void SurfaceModelRefusesWhatWouldCountTwice()
    {
        SceneParts solid = Parts();
        solid.Terrain = SurfaceGrid.Create(Layout, [0, 0, 0, 0], Datum);
        solid.Solids.Add(Building("a"));
        Refused("Terrain", () => Scene.Create(solid));

        SceneParts builtUp = Parts();
        builtUp.Terrain = SurfaceGrid.Create(Layout, [0, 0, 0, 0], Datum);
        builtUp.Surfaces.Add(Patch(SurfaceClass.BuiltUp, 6));
        Refused("Surfaces", () => Scene.Create(builtUp));

        // The town itself may be there, as a material without a height of its own.
        SceneParts town = Parts();
        town.Terrain = SurfaceGrid.Create(Layout, [0, 0, 0, 0], Datum);
        town.Surfaces.Add(Patch(SurfaceClass.BuiltUp));
        Assert.Null(Assert.Single(Scene.Create(town).Surfaces).MeanObjectHeightMetres);
    }

    [Fact]
    public void MissingPartsAndImpossibleGridsAreRefused()
    {
        SceneParts noCredits = Parts();
        noCredits.Credits = null;
        Refused("Credits", () => Scene.Create(noCredits));

        Refused("Heights", () => GroundGrid.Create(Layout, [0, 0, 0, float.PositiveInfinity], Datum));
        Refused("Heights", () => GroundGrid.Create(Layout, [0, 0, 0], Datum));
        Assert.True(float.IsNaN(GroundGrid.Create(Layout, [0, 0, 0, float.NaN], Datum).Heights.Span[3]));
    }

    [Fact]
    public void LookDirectionCountsAtTheAreaAndTheDifferenceAtTheRadar()
    {
        // Design page "Testing": a point 100 km due east at 50 degrees north.
        var radar = new PlatformState(Origin with { HeightMetres = 10000 }, null, null, DateTimeOffset.UnixEpoch);
        GeoPoint point = Geodesy.From(radar.Position.Point, 90, 100000).Point;
        var inputs = new SarInputs
        {
            CentrePoint = point, SwathWidthMetres = 1000,
            CentreDirectionDegrees = 90, DirectionReference = DirectionReference.TrueNorth,
        };
        SarArea area = RequestConvention.Default.ToSarArea(inputs, radar, 0).Value;
        Assert.Equal(91.07, area.LookDirectionDegrees, 2);
        Assert.Equal(1.07, area.OrientationDegrees, 2);
        Assert.Equal(1.07, area.Series.Geometry.PathDirectionDegrees, 2);
        Assert.Equal(0, area.DirectionDifferenceDegrees!.Value, 6);

        // A second image of the series looks the same way, counted from north at the anchor.
        SarArea next = RequestConvention.Default.ToSarArea(
            new SarInputs
            {
                CentrePoint = Geodesy.From(point, area.Series.Geometry.PathDirectionDegrees, 3000).Point,
                SwathWidthMetres = 1000,
            },
            area.Series).Value;
        Assert.Equal(area.LookDirectionDegrees, next.LookDirectionDegrees);
        Assert.Equal(area.OrientationDegrees, next.OrientationDegrees);
        // Abeam on the straight path: 100 km across, 10 km down.
        Assert.InRange(next.SlantRangeMetres - area.SlantRangeMetres, -5, 5);
    }

    [Fact]
    public void RadarBelowTheGroundAndNegativeStoredSpeedAreRefused()
    {
        var radar = new PlatformState(Origin with { HeightMetres = 3000 }, new Velocity(0, 100, 0), null, DateTimeOffset.UnixEpoch);
        var inputs = new SarInputs { CentrePoint = new(50, 9.1), SwathWidthMetres = 500 };
        Refused("radar", () => RequestConvention.Default.ToSarArea(inputs, radar, 3001));
        SarSeries series = RequestConvention.Default.ToSarArea(inputs, radar, 0).Value.Series;
        Refused("series", () => RequestConvention.Default.ToSarArea(
            inputs, series with { Geometry = series.Geometry with { PathSpeedMetresPerSecond = -1 } }));
    }

    [Fact]
    public void TheFarSideOfTheEarthIsOutsideAndTheMeridianHasTwoNames()
    {
        var quad = new GeoQuad(new(0, 0), new(0, 0.01), new(0.01, 0.01), new(0.01, 0));
        Assert.True(quad.Contains(new(0.005, 0.005)));
        Assert.False(quad.Contains(new(0.005, 179.995)));
        Refused("Corners", () => new GeoQuad(new(0, 180), new(0, -180), new(0.01, -179.99), new(0.01, 179.99)));
        Assert.True(new GeoBounds(-1, 170, 1, 180).Contains(new(0, 180)));
        Assert.True(new GeoBounds(-1, 170, 1, 180).Contains(new(0, -180)));
    }

    [Fact]
    public void ChangedCreditWinsAlsoUnderAnotherLicenceLabel()
    {
        var credit = new DataCredit
        {
            SourceId = "map", DatasetVersion = "1", AttributionText = "A", LicenceName = "Short",
            LicenceUrl = new Uri("https://example.org/l"), Duties = LicenceDuties.Attribution,
        };
        var set = new CreditSet([credit, credit with { LicenceName = "Long name", ChangeNote = "cut" }]);
        Assert.Equal("cut", Assert.Single(set).ChangeNote);
    }

    [Fact]
    public void BoundsAroundPointsTakeTheShortWayAcrossTheAntimeridian()
    {
        GeoBounds across = GeoBounds.From([new(10, 179), new(-5, -178), new(0, 180)]);
        Assert.Equal(new GeoBounds(-5, 179, 10, -178), across);
        Assert.True(across.Contains(new GeoPoint(0, -179)));
        Assert.False(across.Contains(new GeoPoint(0, 0)));
        Assert.Equal(new GeoBounds(1, 2, 3, 4), GeoBounds.From([new(1, 4), new(3, 2)]));
        Refused("points", () => GeoBounds.From([]));
    }

    [Fact]
    public void RadiusOfCurvatureMatchesTheEllipsoidAtTheEquator()
    {
        // WGS 84: the meridian radius at the equator is b^2 / a, the prime vertical radius is a.
        const double A = 6378137.0;
        const double B = 6356752.314245;
        Assert.Equal(B * B / A, Geodesy.RadiusOfCurvatureMetres(new GeoPoint(0, 0), 0), 3);
        Assert.Equal(A, Geodesy.RadiusOfCurvatureMetres(new GeoPoint(0, 0), 90), 3);
        // At a pole every direction has a^2 / b.
        Assert.Equal(A * A / B, Geodesy.RadiusOfCurvatureMetres(new GeoPoint(90, 0), 37), 3);
    }

    [Fact]
    public void GroundSpeedIsUnknownWithoutAVelocity()
    {
        var radar = new PlatformState(Origin, new Velocity(30, 40, 5), null, DateTimeOffset.UnixEpoch);
        Assert.Equal(50, radar.GroundSpeedMetresPerSecond);
        Assert.Null((radar with { Velocity = null }).GroundSpeedMetresPerSecond);
    }

    [Fact]
    public void AnchorOfAPolygonIsThePolygonsCentre()
    {
        var radar = new PlatformState(Origin with { HeightMetres = 3000 }, null, null, DateTimeOffset.UnixEpoch);
        // A triangle-like area, turned: its centre is not the centre of the rectangle around it.
        var polygon = new GeoQuad(new(50.05, 9), new(50.06, 9), new(50.06, 9.001), new(50.05, 9.02));
        SarArea area = RequestConvention.Default.ToSarArea(new SarInputs { Polygon = polygon }, radar, 0).Value;
        Assert.Equal(polygon.Centre, area.Series.Geometry.Anchor);
        Assert.NotEqual(polygon.Centre, area.Centre);
    }

    [Fact]
    public void OrientationElevationAndNearestRangeAtTheirLimits()
    {
        var radar = new PlatformState(Origin with { HeightMetres = 3000 }, null, null, DateTimeOffset.UnixEpoch);
        var inputs = new SarInputs { CentrePoint = new(50.05, 9), SwathWidthMetres = 500, OrientationDegrees = -90 };
        SarArea area = RequestConvention.Default.ToSarArea(inputs, radar, 0).Value;
        Assert.Equal(270, area.OrientationDegrees);
        Assert.Equal(270, area.RequestedOrientationDegrees);
        Refused("OrientationDegrees", () => RequestConvention.Default.ToSarArea(
            inputs with { OrientationDegrees = double.NaN }, radar, 0));

        var scan = new ScanInputs
        {
            CentreDirectionDegrees = 0,
            DirectionReference = DirectionReference.TrueNorth,
            SectorAngleDegrees = 60,
            SectorBeamWidthDegrees = 10,
            MaximumRangeMetres = 1000,
            CentreElevationDegrees = 0,
            ElevationOpeningDegrees = 180,
        };
        var defaults = new ScanDefaults(0, null);
        Assert.Equal(180, RequestConvention.Default.ToScan(scan, defaults, radar).Value.Sector.ElevationOpeningDegrees);
        Refused("CentreDirectionDegrees", () => RequestConvention.Default.ToScan(
            scan with { CentreDirectionDegrees = double.PositiveInfinity }, defaults, radar));
        Refused("MinimumRangeMetres", () => RequestConvention.Default.ToScan(
            scan with { MinimumRangeMetres = -1 }, defaults, radar));
    }
}
