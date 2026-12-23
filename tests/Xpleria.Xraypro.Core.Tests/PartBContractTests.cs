using System.Text.Json;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class PartBContractTests
{
    private static readonly DateTimeOffset Time = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly PlatformState Radar = new(new GeoPosition(0, 0, 3000, VerticalReference.MeanSeaLevel), new Velocity(0, 100, 0), 0, Time);
    private static readonly ScanDefaults Defaults = new(0, 10);
    private static readonly ScanInputs ScanInput = new() { CentreDirectionDegrees = 0, DirectionReference = DirectionReference.TrueNorth, SectorAngleDegrees = 60, SectorBeamWidthDegrees = 10, MaximumRangeMetres = 10000 };
    private static readonly GeoPoint East = Geodesy.From(new GeoPoint(0, 0), 90, 5000).Point;
    private static readonly SarInputs PointInput = new() { CentrePoint = East, SwathWidthMetres = 1000 };
    private static RequestConvention Convention => RequestConvention.Default;

    private static void Refused(string field, Action action) => Assert.Equal(field, Assert.Throws<InvalidRequestException>(action).Field);

    [Fact]
    public void ScanRequiredInputsAndReferencesAreChecked()
    {
        Refused("CentreDirectionDegrees", () => Convention.ToScan(ScanInput with { CentreDirectionDegrees = null, SectorAngleDegrees = 360 }, Defaults, Radar));
        Refused("DirectionReference", () => Convention.ToScan(ScanInput with { DirectionReference = null }, Defaults, Radar));
        Refused("DirectionReference", () => Convention.ToScan(ScanInput with { DirectionReference = DirectionReference.AircraftNose }, Defaults, Radar with { HeadingDegrees = null }));
        Refused("SectorAngleDegrees", () => Convention.ToScan(ScanInput with { SectorAngleDegrees = null }, Defaults, Radar));
        Refused("SectorBeamWidthDegrees", () => Convention.ToScan(ScanInput with { SectorBeamWidthDegrees = null }, Defaults, Radar));
        Refused("MaximumRangeMetres", () => Convention.ToScan(ScanInput with { MaximumRangeMetres = null }, Defaults, Radar));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(361)]
    public void ScanAnglesOutsideOpeningRangeAreRefused(double angle)
    {
        Refused("SectorAngleDegrees", () => Convention.ToScan(ScanInput with { SectorAngleDegrees = angle }, Defaults, Radar));
        Refused("SectorBeamWidthDegrees", () => Convention.ToScan(ScanInput with { SectorBeamWidthDegrees = angle }, Defaults, Radar));
    }

    // The slant range from 3,000 m up to a region's edge 4,000 m away: 5,000 m on a flat Earth. On a sphere of 6,371 km the
    // square of the 4,000 m grows by the part 3,000 / 6,371,000, and the curve takes 0.5 from it: the root of 25,007,533.6.
    private const double EdgeOf4000 = 5000.7533;

    [Fact]
    public void ScanDefaultsClippingSpokesAndElevation()
    {
        var result = Convention.ToScan(ScanInput with { CentreDirectionDegrees = -10, SectorBeamWidthDegrees = 90, MaximumRangeMetres = 20000 }, Defaults, Radar with { RegionRadiusMetres = 4000 });
        Assert.Equal(350, result.Value.Sector.CentreAzimuthDegrees);
        Assert.Equal(1, result.Value.SpokeCount);
        Assert.Equal(0, result.Value.Sector.MinimumRangeMetres);
        Assert.Equal(EdgeOf4000, result.Value.Sector.MaximumRangeMetres, 4);
        Assert.Equal(10, result.Value.Sector.ElevationOpeningDegrees);
        Assert.Contains(result.Notices, n => n.Code == "beam.wider-than-sector");
        Assert.Contains(result.Notices, n => n.Code == "input.defaulted");
        Assert.Contains(result.Notices, n => n.Code == "range.clipped-to-region");
        Refused("MinimumRangeMetres", () => Convention.ToScan(ScanInput with { MinimumRangeMetres = 10000 }, Defaults, Radar));
        Refused("CentreElevationDegrees", () => Convention.ToScan(ScanInput with { CentreElevationDegrees = 89, ElevationOpeningDegrees = 4 }, Defaults, Radar));
        Refused("CentreElevationDegrees", () => Convention.ToScan(ScanInput with { CentreElevationDegrees = -89, ElevationOpeningDegrees = 4 }, Defaults, Radar));
        var circle = Convention.ToScan(ScanInput with { SectorAngleDegrees = 360, SectorBeamWidthDegrees = 90, CentreDirectionDegrees = 30 }, Defaults, Radar).Value;
        Assert.Equal(4, circle.SpokeCount);
        Assert.Equal(30, circle.SpokeAzimuthDegrees(0));
        Assert.Equal(300, circle.SpokeAzimuthDegrees(3));
    }

    [Fact]
    public void RegionUsesGroundNotSlantDistance()
    {
        PlatformState radar = Radar with { RegionRadiusMetres = 4000 };
        Assert.True(radar.IsInRegion(Geodesy.From(new GeoPoint(0, 0), 90, 3500).Point));
        Assert.False(radar.IsInRegion(Geodesy.From(new GeoPoint(0, 0), 90, 4500).Point));
        var scan = Convention.ToScan(ScanInput with { MaximumRangeMetres = null }, Defaults, radar).Value;
        Assert.Equal(EdgeOf4000, scan.Sector.MaximumRangeMetres, 4);
    }

    [Fact]
    public void SarMissingAndImpossibleInputs()
    {
        Refused("SlantRangeMetres", () => Convention.ToSarArea(new SarInputs(), Radar, 0));
        Refused("CentreDirectionDegrees", () => Convention.ToSarArea(new SarInputs { SlantRangeMetres = 5000 }, Radar, 0));
        Refused("DirectionReference", () => Convention.ToSarArea(new SarInputs { SlantRangeMetres = 5000, CentreDirectionDegrees = 90 }, Radar, 0));
        Refused("SwathWidthMetres", () => Convention.ToSarArea(PointInput with { SwathWidthMetres = null }, Radar, 0));
        Refused("SwathWidthMetres", () => Convention.ToSarArea(PointInput with { SwathWidthMetres = 0 }, Radar, 0));
        Refused("AlongTrackLengthMetres", () => Convention.ToSarArea(PointInput with { AlongTrackLengthMetres = 0 }, Radar, 0));
        Refused("SlantRangeMetres", () => Convention.ToSarArea(new SarInputs { SlantRangeMetres = 2000, CentreDirectionDegrees = 90, DirectionReference = DirectionReference.TrueNorth, SwathWidthMetres = 100 }, Radar, 0));
        Refused("CentrePoint", () => Convention.ToSarArea(PointInput with { CentrePoint = Geodesy.From(new GeoPoint(0, 0), 90, 200).Point }, Radar, 0));
        Refused("DirectionReference", () => Convention.ToSarArea(PointInput with { CentreDirectionDegrees = 0, DirectionReference = DirectionReference.AircraftNose }, Radar with { HeadingDegrees = null }, 0));
    }

    [Fact]
    public void PointWinsOverImpossibleSlantRangeAndReportsDifference()
    {
        var area = Convention.ToSarArea(PointInput with { SlantRangeMetres = -1, CentreDirectionDegrees = 100, DirectionReference = DirectionReference.TrueNorth }, Radar, 0).Value;
        Assert.Equal(East, area.Centre);
        Assert.Equal(1000, area.LengthMetres);
        Assert.Equal(-1, area.RequestedSlantRangeMetres);
        Assert.Equal(-1 - area.SlantRangeMetres, area.SlantRangeDifferenceMetres!.Value, 8);
        Assert.InRange(area.DirectionDifferenceDegrees!.Value, 9.99, 10.01);
        Assert.InRange(area.OrientationDegrees, 0, 0.001);
    }

    [Fact]
    public void SlantRangeAndPolygonPlaceAreaAndAcceptOrientation()
    {
        var slant = Convention.ToSarArea(new SarInputs { SlantRangeMetres = 6000, CentreDirectionDegrees = 90, DirectionReference = DirectionReference.TrueNorth, SwathWidthMetres = 500, OrientationDegrees = 30 }, Radar, 0).Value;
        Assert.Equal(30, slant.OrientationDegrees);
        Assert.Equal(90, slant.LookDirectionDegrees);
        Assert.InRange(Geodesy.Between(new GeoPoint(0, 0), slant.Centre).DistanceMetres, 5100, 5300);
        var polygon = new GeoQuad(new GeoPoint(-0.002, 0.04), new GeoPoint(-0.002, 0.05), new GeoPoint(0.002, 0.05), new GeoPoint(0.002, 0.04));
        var area = Convention.ToSarArea(new SarInputs { Polygon = polygon, OrientationDegrees = 20 }, Radar, 0).Value;
        Assert.Same(polygon, area.Polygon);
        Assert.Equal(20, area.OrientationDegrees);
        Refused("CentrePoint", () => Convention.ToSarArea(new SarInputs { Polygon = polygon, CentrePoint = East }, Radar, 0));
    }

    [Fact]
    public void SeriesPreservesGeometryAndRefusesNewDirectionOrRange()
    {
        var first = Convention.ToSarArea(PointInput, Radar, 123).Value;
        var series = first.Series;
        var next = Convention.ToSarArea(PointInput, series).Value;
        Assert.Same(series, next.Series);
        Assert.Equal(123, next.Series.Geometry.ReferenceHeightMetres);
        Assert.Equal(first.Series.Geometry.Anchor, next.Series.Geometry.Anchor);
        Refused("SlantRangeMetres", () => Convention.ToSarArea(PointInput with { SlantRangeMetres = 5000 }, series));
        Refused("CentreDirectionDegrees", () => Convention.ToSarArea(PointInput with { CentreDirectionDegrees = 90 }, series));
        Refused("CentrePoint", () => Convention.ToSarArea(new SarInputs { SwathWidthMetres = 10 }, series));
        var far = Geodesy.From(series.Geometry.Anchor, 90, 15000).Point;
        Refused("CentrePoint", () => Convention.ToSarArea(PointInput with { CentrePoint = far }, series));
    }

    [Fact]
    public void UnknownVelocityDefaultsToLookingRightAndWithSceneOnlyChangesScene()
    {
        var area = Convention.ToSarArea(PointInput, Radar with { Velocity = null }, 0).Value;
        Assert.Null(area.Series.Geometry.PathSpeedMetresPerSecond);
        Assert.True(area.Series.Geometry.LooksRight);
        var settings = new SceneSettings { Profiles = ["rules/1"] };
        var changed = area.WithScene(settings);
        Assert.Same(settings, changed.Series.Scene);
        Assert.Equal(area.Series.Geometry, changed.Series.Geometry);
        Assert.Equal(area.Centre, changed.Centre);
        Assert.Same(area.Corners, changed.Corners);
        Assert.Equal(area.OrientationDegrees, changed.OrientationDegrees);
        Assert.Equal(area.LookDirectionDegrees, changed.LookDirectionDegrees);
        Assert.Equal(area.SlantRangeMetres, changed.SlantRangeMetres);
        Assert.Equal(area.WidthMetres, changed.WidthMetres);
        Assert.Equal(area.LengthMetres, changed.LengthMetres);
    }

    [Theory]
    [InlineData(9.481, 0x2fa5efbau, 0x307f0838u)]
    [InlineData(180, 0xaaf5d336u, 0x611608f4u)]
    [InlineData(-180, 0xaaf5d336u, 0x611608f4u)]
    [InlineData(189.5, 0x614f6de4u, 0x8110ad43u)]
    [InlineData(-170.5, 0x614f6de4u, 0x8110ad43u)]
    public void MeasurementKeyReferenceVectors(double longitude, uint first, uint second) =>
        Assert.Equal(new PhiloxKey(first, second), RandomKeys.ForMeasurement(42, "speckle", new GeoPosition(47.651, longitude, 3000, VerticalReference.MeanSeaLevel), Time));

    [Fact]
    public void GeodesicAzimuthsAndAntimeridianAreCanonical()
    {
        var polar = Geodesy.Between(new GeoPoint(80, 0), new GeoPoint(80, 180));
        Assert.InRange(polar.StartAzimuthDegrees, 0, Math.BitDecrement(360));
        Assert.InRange(polar.EndAzimuthDegrees, 0, Math.BitDecrement(360));
        var tiny = Geodesy.Between(new GeoPoint(10, 0), new GeoPoint(11, -1e-17));
        Assert.InRange(tiny.StartAzimuthDegrees, 0, Math.BitDecrement(360));
        Assert.InRange(Geodesy.From(new GeoPoint(10, 0), -1e-15, 1000).EndAzimuthDegrees, 0, Math.BitDecrement(360));
        Assert.Equal(-180, Geodesy.From(new GeoPoint(0, 180), 0, 0).Point.LongitudeDegrees);
        var frame = new LocalFrame(new GeoPosition(0, 180, 0, VerticalReference.MeanSeaLevel));
        Assert.Equal(-180, frame.ToGeographic(new LocalPoint(0, 0, 0)).LongitudeDegrees);
        Refused("point", () => frame.ToGeographic(new LocalPoint(double.NaN, 0, 0)));
        var end = Geodesy.From(new GeoPoint(90, 0), 180, 1000).Point;
        Assert.InRange(Geodesy.Between(new GeoPoint(90, 0), end).DistanceMetres, 999.99, 1000.01);
    }

    [Fact]
    public void LocalDirectionsPolarAndVerticalReference()
    {
        var origin = new GeoPosition(50, 0, 0, VerticalReference.MeanSeaLevel);
        Assert.Equal(new GeoPoint(50, 0), origin.Point);
        var frame = new LocalFrame(origin);
        var at = Geodesy.From(origin.Point, 90, 100000).Point;
        var vector = frame.ToLocalDirection(at, new LocalVector(1, 0, 0));
        Assert.InRange(Math.Abs(vector.North), 0.015, 0.025);
        var back = frame.ToGeographicDirection(at, vector);
        Assert.Equal(1, back.East, 10);
        Assert.Equal(0, back.North, 10);
        var polar = PolarPoint.Between(new LocalPoint(1, 2, 3), new LocalPoint(4, 6, 15));
        Assert.Equal(13, polar.RangeMetres, 10);
        Assert.Equal(36.869897645844, polar.AzimuthDegrees, 9);
        Refused("origin", () => new LocalFrame(origin with { Reference = default }));
    }

    [Fact]
    public void CreditSetDeduplicatesUnionsAndRoundTrips()
    {
        var original = new DataCredit { SourceId = "map", AttributionText = "Map contributors", LicenceName = "L", LicenceUrl = new Uri("https://example.org/licence"), DatasetVersion = "1", Duties = LicenceDuties.Attribution | LicenceDuties.NoteChanges };
        var changed = original with { ChangeNote = "edited" };
        var other = original with { SourceId = "elevation", AttributionText = "Elevation" };
        var set = new CreditSet([original, original, changed]).Union(new CreditSet([other]));
        Assert.Equal(2, set.Count);
        Assert.Contains(set, c => c.SourceId == "map" && c.ChangeNote == "edited");
        Assert.Equal("Elevation; Map contributors (changed: edited)", set.ToDisplayText());
        var copy = JsonSerializer.Deserialize<CreditSet>(JsonSerializer.Serialize(set));
        Assert.NotNull(copy);
        Assert.Equal(set.ToArray(), copy.ToArray());
    }

    [Fact]
    public void SeriesAndTargetRoundTripAsJson()
    {
        var area = Convention.ToSarArea(PointInput, Radar, 25).Value.WithScene(new SceneSettings { Terrain = new TerrainOrigin("elevation", "1", "ground"), Profiles = ["rules/1", "rules/2"], DataVersions = [new DataVersion("map", "2")] });
        var copy = JsonSerializer.Deserialize<SarSeries>(JsonSerializer.Serialize(area.Series));
        Assert.NotNull(copy);
        Assert.Equal(area.Series.Geometry, copy.Geometry);
        Assert.Equal(area.Series.Scene.Terrain, copy.Scene.Terrain);
        Assert.Equal(area.Series.Scene.Profiles.ToArray(), copy.Scene.Profiles.ToArray());
        Assert.Equal(area.Series.Scene.DataVersions.ToArray(), copy.Scene.DataVersions.ToArray());
        var target = new Target(ulong.MaxValue, TargetType.Air, new TargetSize(1, 2, 3), []);
        string json = JsonSerializer.Serialize(target);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.String, document.RootElement.GetProperty("Id").ValueKind);
        Assert.Equal(ulong.MaxValue, JsonSerializer.Deserialize<Target>(json)!.Id);
    }

    [Theory]
    [InlineData(100, true, 0)]
    [InlineData(-100, false, 180)]
    public void PathSideFollowsCourse(double northSpeed, bool right, double path)
    {
        var area = Convention.ToSarArea(PointInput, Radar with { Velocity = new Velocity(0, northSpeed, 0) }, 0).Value;
        Assert.Equal(right, area.Series.Geometry.LooksRight);
        Assert.Equal(path, area.Series.Geometry.PathDirectionDegrees, 6);
        Assert.Equal(100, area.Series.Geometry.PathSpeedMetresPerSecond);
    }

    [Fact]
    public void CornerLimitIsMeasuredToCornersNotCentre()
    {
        var first = Convention.ToSarArea(PointInput, Radar, 0).Value;
        var nearLimit = Geodesy.From(first.Series.Geometry.Anchor, 90, 13900).Point;
        Refused("CentrePoint", () => Convention.ToSarArea(PointInput with { CentrePoint = nearLimit, SwathWidthMetres = 1000 }, first.Series));
    }

    [Fact]
    public void SceneScanAndSarAreaHaveNoOrdinaryPublicSetters()
    {
        foreach (Type type in new[] { typeof(Scene), typeof(Scan), typeof(SarArea) })
        {
            foreach (var property in type.GetProperties())
            {
                var setter = property.SetMethod;
                Assert.True(setter is null || !setter.IsPublic || setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)), $"{type.Name}.{property.Name} is mutable");
            }
        }
    }

    [Fact]
    public void SceneCopiesPartsAndTerrainCopiesArraysAndBuilderCannotBeReused()
    {
        var layout = new TerrainLayout(0, 0, 1, 2, 2);
        var datum = new VerticalDatum("test");
        float[] heights = [1, 2, 3, 4];
        var grid = GroundGrid.Create(layout, heights, datum);
        heights[0] = 100;
        Assert.Equal(1, grid.Heights.Span[0]);
        var builder = new TerrainGridBuilder(layout, datum);
        builder.Set(0, 0, 7);
        var built = builder.ToGround();
        Assert.Throws<InvalidOperationException>(() => builder.Set(0, 0, 9));
        Assert.Throws<InvalidOperationException>(() => builder.ToGround());
        Assert.Equal(7, built.Heights.Span[0]);
        var parts = new SceneParts { Frame = new LocalFrame(Radar.Position), Terrain = grid, Credits = CreditSet.None };
        parts.Props.Add(new Prop
        {
            Kind = PropKind.Tree, Position = East, LengthMetres = 1, WidthMetres = 1, HeightMetres = 2,
            SizeOrigin = ValueOrigin.Estimated, OrientationDegrees = 0, BaseHeightMetres = 0,
        });
        var scene = Scene.Create(parts);
        parts.Props.Clear();
        Assert.Single(scene.Props);
        Assert.Equal(1, scene.Terrain.Heights.Span[0]);
    }
}
