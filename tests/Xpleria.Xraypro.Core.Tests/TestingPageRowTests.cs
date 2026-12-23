using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Xpleria.Xraypro.Core.Tests;

/// <summary>Rows of the design page "Testing" for requests, geodesy and scenes. Expected values are the page's or
/// follow from geometry.</summary>
public sealed class TestingPageRowTests
{
    private static readonly DateTimeOffset Time = DateTimeOffset.UnixEpoch;

    private static PlatformState Radar(double latitude, double longitude, double height, double? heading = null) => new(
        new GeoPosition(latitude, longitude, height, VerticalReference.MeanSeaLevel), null, heading, Time);

    [Fact]
    public void APointDueEastLiesAbeamOfTheStraightPath()
    {
        PlatformState radar = Radar(50, 9, 10000);
        GeoPoint point = Geodesy.From(radar.Position.Point, 90, 100000).Point;
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs
            {
                CentrePoint = point, SwathWidthMetres = 1000,
                CentreDirectionDegrees = 90, DirectionReference = DirectionReference.TrueNorth,
            },
            radar, 0).Value;

        // The path through the radar with the reported direction, seen in the flat frame at the area's centre: the
        // centre lies abeam if the radar is off it by less than one pixel of 1 m along that direction.
        LocalPoint from = new LocalFrame(
            new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel))
            .ToLocal(radar.Position);
        double path = double.DegreesToRadians(area.Series.Geometry.PathDirectionDegrees);
        double along = (from.EastMetres * Math.Sin(path)) + (from.NorthMetres * Math.Cos(path));
        Assert.InRange(along, -1, 1);
    }

    [Fact]
    public void EastwardOnTheEquatorTheEarthFallsAwayByItsOwnRadius()
    {
        var frame = new LocalFrame(new GeoPosition(0, 0, 0, VerticalReference.MeanSeaLevel));
        GeoPoint point = Geodesy.From(new GeoPoint(0, 0), 90, 100000).Point;
        LocalPoint local = frame.ToLocal(
            new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));

        // Along the equator the radius is 6,378,137 m: R (1 - cos(100 km / R)) = 783.9 m.
        Assert.InRange(local.UpMetres, -784.9, -782.9);
    }

    [Fact]
    public void ChangingTheListsAfterCreateChangesNothingInASurfaceScene()
    {
        Notice[] notices = [new("one", "first")];
        SeedUse[] seeds = [new("props", 1)];
        PlanePoint[] outline = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        var datum = new VerticalDatum("test");
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = SurfaceGrid.Create(new TerrainLayout(0, 0, 1, 2, 2), [0, 0, 0, 0], datum),
            Credits = CreditSet.None,
            Report = new SceneReport
            {
                Terrain = new TerrainOrigin("test", "1", null),
                BuildingHeights = new HeightShares(0, 0, 0, 0),
                FilledMarginShare = 0,
                Seeds = ImmutableCollectionsMarshal.AsImmutableArray(seeds),
                Notices = ImmutableCollectionsMarshal.AsImmutableArray(notices),
            },
        };
        parts.Surfaces.Add(new SurfacePatch
        {
            Class = SurfaceClass.Asphalt, OutlineOrigin = ValueOrigin.Tagged,
            Outline = ImmutableCollectionsMarshal.AsImmutableArray(outline),
        });
        Scene scene = Scene.Create(parts);

        notices[0] = new("two", "second");
        seeds[0] = new("world", 2);
        outline[0] = new(-5, -5);
        parts.Surfaces.Clear();
        parts.Solids.Add(new Solid
        {
            Outline = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)], Holes = [], BaseUpMetres = 0,
            TopUpMetres = new(5f, ValueOrigin.Estimated, "height/1", "test", null),
            Roof = new(RoofShape.Flat, ValueOrigin.Estimated, "height/1", "test", null),
            RoofHeightMetres = new(0f, ValueOrigin.Estimated, "height/1", "test", null),
        });

        Assert.Empty(scene.Solids);
        Assert.Equal(new PlanePoint(0, 0), Assert.Single(scene.Surfaces).Outline[0]);
        Assert.Equal("one", Assert.Single(scene.Report.Notices).Code);
        Assert.Equal(new SeedUse("props", 1), Assert.Single(scene.Report.Seeds));

        // With the building in the list the same parts are refused.
        parts.Surfaces.Clear();
        Assert.Equal(nameof(parts.Terrain), Assert.Throws<InvalidRequestException>(() => Scene.Create(parts)).Field);
    }

    [Theory]
    [InlineData(DirectionReference.TrueNorth, 10)]
    [InlineData(DirectionReference.AircraftNose, 100)]
    public void OnlyADirectionFromTheNoseTurnsWithTheHeading(DirectionReference reference, double azimuth)
    {
        Scan scan = RequestConvention.Default.ToScan(
            new ScanInputs
            {
                CentreDirectionDegrees = 10, DirectionReference = reference, SectorAngleDegrees = 60,
                SectorBeamWidthDegrees = 10, MaximumRangeMetres = 1000,
            },
            new ScanDefaults(0, null),
            Radar(50, 9, 3000, heading: 90)).Value;
        Assert.Equal(azimuth, scan.Sector.CentreAzimuthDegrees, 9);
    }

    [Fact]
    public void ASectorAcrossNorthHasItsSpokesAndItsAreaThere()
    {
        var radar = new GeoPoint(50, 9);
        Scan scan = Scan.Create(new Sector(350, 40, 0, 10, 0, 1000), 10);

        // From 330 to 10 degrees in four beams of 10 degrees; each spoke lies in the middle of its beam.
        double[] spokes = [.. Enumerable.Range(0, scan.SpokeCount).Select(scan.SpokeAzimuthDegrees)];
        Assert.Equal(4, spokes.Length);
        foreach ((double expected, double spoke) in new double[] { 335, 345, 355, 5 }.Zip(spokes))
        {
            Assert.Equal(expected, spoke, 9);
        }

        SceneFootprint area = SceneFootprint.FromSector(radar, scan.Sector, 1000);
        foreach (double inside in new double[] { 331, 345, 0, 9 })
        {
            Assert.True(area.Contains(Geodesy.From(radar, inside, 500).Point), $"{inside} degrees");
        }

        foreach (double outside in new double[] { 328, 12, 90, 180, 270 })
        {
            Assert.False(area.Contains(Geodesy.From(radar, outside, 500).Point), $"{outside} degrees");
        }
    }

    [Fact]
    public void ThePolygonsRectangleIsTheSmallestOneInItsOrientation()
    {
        // Places are given along the picture's axes: right points to 120 degrees, up to 30 degrees.
        var middle = new GeoPoint(50, 9);
        GeoPoint At(double right, double up)
        {
            double bearing = 30 + double.RadiansToDegrees(Math.Atan2(right, up));
            return Geodesy.From(middle, (bearing + 360) % 360, Math.Sqrt((right * right) + (up * up))).Point;
        }

        // Each side of the rectangle is touched by one corner: right from -60 to 80, up from -30 to 40.
        var polygon = new GeoQuad(At(-60, 0), At(0, 40), At(80, 10), At(10, -30));
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { Polygon = polygon, OrientationDegrees = 30 }, Radar(50, 8.86, 3000), 0).Value;

        Assert.Equal(30, area.OrientationDegrees);
        Assert.Equal(140, area.WidthMetres, 0.1);
        Assert.Equal(70, area.LengthMetres, 0.1);
        GeoPoint[] expected = [At(-60, 40), At(80, 40), At(80, -30), At(-60, -30)];
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.InRange(Geodesy.Between(expected[i], area.Corners.Corners[i]).DistanceMetres, 0, 0.1);
        }

        Assert.InRange(Geodesy.Between(At(10, 5), area.Centre).DistanceMetres, 0, 0.1);
    }
}
