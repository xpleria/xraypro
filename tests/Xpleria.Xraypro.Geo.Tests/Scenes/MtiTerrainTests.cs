using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Mti;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// MTI masking with the terrain as the scene source of this library gives it.
public sealed class MtiTerrainTests
{
    private static readonly GeoPoint Below = new(48, 9);

    private static readonly SourceDescriptor Made = new(new DataCredit
    {
        SourceId = "made-up",
        AttributionText = "Test data",
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    // The ridge ends 60 km out, where the falling line of sight is lowest above it.
    // Radar at 3,000 m, the top of the target at 1,010 m, 100 km apart. At 60 km the straight line is at
    // 1,806 m; over an Earth of 4/3 x 6,371 km it is lower by 60 km x 40 km / (2 x 8,495 km) = 141 m: 1,665 m.
    [Theory]
    [InlineData(1_655, true)]
    [InlineData(1_675, false)]
    public async Task ARidgeFarAwayHidesAtTheHeightThatGeometryGives(double ridge, bool seen)
    {
        double ridgeLatitude = Geodesy.From(Below, 0, 60_000).Point.LatitudeDegrees;
        var scene = new GeoSceneSource(
            new NoMap(), [new Ridge((_, latitude) => latitude > ridgeLatitude - 0.01 && latitude <= ridgeLatitude ? ridge : 0)]);
        GeoPoint at = Geodesy.From(Below, 0, 100_000).Point;
        var target = new Target(1, TargetType.Ground, new TargetSize(20, 20, 10),
        [
            new TargetState(
                new GeoPosition(at.LatitudeDegrees, at.LongitudeDegrees, 1_000, VerticalReference.MeanSeaLevel),
                new Velocity(0, -30, 0), default, 180),
        ]);
        var request = new MtiRequest
        {
            Type = TargetType.Ground,
            Radar = new PlatformState(
                new GeoPosition(48, 9, 3_000, VerticalReference.MeanSeaLevel), new Velocity(0, 0, 0), 0,
                new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero)),
            Scan = Scan.Create(new Sector(0, 4, 0, 180, 0, 110_000), 2),
        };

        MtiScan scan = await new MtiRadar(new One(target), terrain: scene)
            .ScanAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(seen ? 1 : 0, scan.Tracks.Count);
    }

    private sealed class One(Target target) : ITargetSource
    {
        public IReadOnlyList<SeedUse> Seeds => [];

        public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct) =>
            ValueTask.FromResult(new SourceResult<Target>([target], new CreditSet([]), []));
    }

    private sealed class NoMap : IMapSource
    {
        public SourceDescriptor Descriptor => Made;

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct) =>
            ValueTask.FromResult(new MapData { Credits = new CreditSet([]) });
    }

    // Heights by longitude and latitude, in cells of 0.002 degrees.
    private sealed class Ridge(Func<double, double, double> height) : IElevationSource
    {
        private const double Cell = 0.002;

        public ElevationDescriptor Descriptor { get; } = new(
            Made, ElevationKind.Ground, ElevationCrs.Wgs84, 200, new VerticalDatum("test"), null);

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            long west = (long)Math.Floor(bounds.WestDegrees / Cell) - 1;
            long south = (long)Math.Floor(bounds.SouthDegrees / Cell) - 1;
            int columns = (int)(Math.Ceiling(bounds.EastDegrees / Cell) - west) + 2;
            int rows = (int)(Math.Ceiling(bounds.NorthDegrees / Cell) - south) + 2;
            var heights = new float[columns * rows];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    heights[(row * columns) + column] =
                        (float)height((west + column + 0.5) * Cell, (south + row + 0.5) * Cell);
                }
            }

            return ValueTask.FromResult(new ElevationGrid(
                Descriptor, (west + 0.5) * Cell, (south + 0.5) * Cell, Cell, Cell, columns, rows, heights));
        }
    }
}
