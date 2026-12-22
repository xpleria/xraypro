using System.Collections.Immutable;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class SceneContractTests
{
    private static readonly GeoPosition Origin = new(50, 9, 0, VerticalReference.MeanSeaLevel);
    private static readonly TerrainLayout Layout = new(0, 0, 1, 2, 2);
    private static readonly VerticalDatum Datum = new("test");

    // Counter-clockwise: east, then north.
    private static readonly ImmutableArray<PlanePoint> Square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];

    private static Solid Building(string id, ImmutableArray<PlanePoint>? outline = null,
        ImmutableArray<ImmutableArray<PlanePoint>>? holes = null) => new(
        new FeatureId(id), outline ?? Square, holes ?? [], 0, 0,
        new Sourced<float>(5, ValueOrigin.Estimated, "height/1", "test", null),
        new Sourced<RoofShape>(RoofShape.Flat, ValueOrigin.Estimated, "height/1", "test", null), 0);

    private static SceneParts Parts() => new()
    {
        Frame = new LocalFrame(Origin),
        Terrain = GroundGrid.Create(Layout, [0, 0, 0, 0], Datum),
        Credits = CreditSet.None,
    };

    private static void Refused(string field, Action action) =>
        Assert.Equal(field, Assert.Throws<InvalidRequestException>(action).Field);

    [Fact]
    public void SolidsAreOrderedByIdentityAndCopied()
    {
        SceneParts parts = Parts();
        parts.Solids.Add(Building("b"));
        parts.Solids.Add(Building("B"));
        parts.Solids.Add(Building("a"));
        Scene scene = Scene.Create(parts);
        parts.Solids.Clear();
        Assert.Equal(["B", "a", "b"], scene.Solids.Select(solid => solid.Id.Value));
    }

    [Fact]
    public void SolidsWithoutOwnIdentityOrWithWrongOutlinesAreRefused()
    {
        ImmutableArray<PlanePoint> clockwise = [.. Square.Reverse()];
        ImmutableArray<PlanePoint> closed = Square.Add(Square[0]);
        foreach (Solid[] solids in new Solid[][]
        {
            [Building("a"), Building("a")],
            [Building("")],
            [Building("a", clockwise)],
            [Building("a", closed)],
            [Building("a", holes: [Square])],
        })
        {
            SceneParts parts = Parts();
            foreach (Solid solid in solids)
            {
                parts.Solids.Add(solid);
            }

            Refused("Solids", () => Scene.Create(parts));
        }

        SceneParts holed = Parts();
        holed.Solids.Add(Building("a", holes: [clockwise]));
        Assert.Single(Scene.Create(holed).Solids);
    }

    [Fact]
    public void ImpossiblePartsAreRefused()
    {
        SceneParts surface = Parts();
        surface.Terrain = SurfaceGrid.Create(Layout, [0, 0, 0, 0], Datum);
        surface.Solids.Add(Building("a"));
        Refused("Terrain", () => Scene.Create(surface));

        SceneParts noCredits = Parts();
        noCredits.Credits = null;
        Refused("Credits", () => Scene.Create(noCredits));

        Refused("Heights", () => GroundGrid.Create(Layout, [0, 0, 0, float.PositiveInfinity], Datum));
        Refused("Heights", () => GroundGrid.Create(Layout, [0, 0, 0], Datum));
        Assert.True(float.IsNaN(GroundGrid.Create(Layout, [0, 0, 0, float.NaN], Datum).Heights.Span[3]));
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
