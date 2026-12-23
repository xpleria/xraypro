using System.Collections.Concurrent;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Sar;
using Xunit;

namespace Xpleria.Xraypro.World.Tests;

// Milestone M6: an image and an MTI scan of the same moment show the same vehicles. The scan alone tells where the image
// must show a vehicle: its shadow where the plot is, its echo displaced by the measured speed.
public sealed class MilestoneM6Tests
{
    private const double Flight = 100;
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly GeoPoint Middle = new(48, 9);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnImageShowsTheVehiclesOfTheScanWhereItsPlotsSayTheyAre()
    {
        var world = new Recorder(new RadarWorld(
            new WorldOptions { Seed = 3, GroundTargetsPerSquareKilometre = 1, RouteTimeout = TimeSpan.FromMinutes(5) },
            new MilestoneM3Tests.Map()));

        // A vehicle that drives towards the radar or away from it. The aircraft is then put abeam of it.
        SourceResult<Target> near = await world.GetTargetsAsync(
            new TargetQuery(Around(Middle, 0.02), TargetType.Ground, [Noon], null), Token);
        Target chosen = near.Items.OrderBy(target => target.Id)
            .First(target => Math.Abs(target.States[0].Velocity.EastMetresPerSecond) is > 5 and < 20);
        GeoPoint place = chosen.States[0].Position.Point;
        GeoPoint below = Geodesy.From(place, 270, 10_000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            new Velocity(0, Flight, 0), null, Noon);

        world.Found.Clear();
        MtiScan scan = await new MtiRadar(
            world, options: new MtiOptions { Ground = new MtiProfile(1, 0, 0, 0), ProfileName = "exact", ExposeTargetIds = true })
            .ScanAsync(
                new MtiRequest { Radar = radar, Type = TargetType.Ground, Scan = Scan.Create(new Sector(0, 360, 0, 180, 0, 20_000), 2) },
                Token);
        Plot plot = Assert.Single(scan.Plots, plot => plot.TargetId == chosen.Id);
        Dictionary<ulong, TargetState> scanned = world.Found.SelectMany(found => found.Items).ToDictionary(t => t.Id, t => t.States[0]);

        // The rule of the design page, from the plot alone. An approaching vehicle appears displaced with the flight.
        var frame = new LocalFrame(radar.Position);
        LocalPoint there = frame.ToLocal(plot.Position);
        double ahead = plot.SlantRangeMetres * plot.LineOfSightSpeedMetresPerSecond / Flight;
        double across = Math.Sqrt(
            (plot.SlantRangeMetres * plot.SlantRangeMetres) - (ahead * ahead) - (there.UpMetres * there.UpMetres));
        GeoPoint echo = frame.ToGeographic(new LocalPoint(across, there.NorthMetres + ahead, there.UpMetres)).Point;
        Assert.True(Math.Abs(ahead) > 500);

        SarSeries series = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = place, SwathWidthMetres = 60 }, radar, 0).Value.Series;
        world.Found.Clear();

        // The vehicle is far outside the scene of this image.
        (double distance, double change) = await Difference(world, series, echo);
        Assert.InRange(distance, 0, 5);
        Assert.True(change > 0);

        // And here is only its shadow, which begins at the vehicle.
        (distance, change) = await Difference(world, series, plot.Position.Point);
        Assert.InRange(distance, 0, 10);
        Assert.True(change < 0);

        // Both products were given the same vehicles in the same states.
        Target[] drawn = [.. world.Found.SelectMany(found => found.Items).Where(target => scanned.ContainsKey(target.Id))];
        Assert.Contains(drawn, target => target.Id == chosen.Id);
        Assert.True(drawn.Select(target => target.Id).Distinct().Count() > 5);
        Assert.All(drawn, target => Assert.Contains(scanned[target.Id], target.States));
    }

    // Distance of the middle of all that changed from the middle of the image, and by how much the echo changed.
    private static async Task<(double Distance, double Change)> Difference(ITargetSource world, SarSeries series, GeoPoint centre)
    {
        var request = new SarRequest
        {
            Area = RequestConvention.Default.ToSarArea(new SarInputs { CentrePoint = centre, SwathWidthMetres = 60 }, series).Value,
            PixelSpacingMetres = 0.5, ResolutionMetres = 0, ExposureSeconds = 0.2,
        };
        var options = new SarOptions { Speckle = false, NoiseFloorDecibels = null };
        var level = new FixedSceneSource(Scene.Create(new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(
                series.Geometry.Anchor.LatitudeDegrees, series.Geometry.Anchor.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel)),
            Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-15_000, -15_000, 30_000, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
        }));
        SarImage without = await new SarImager(level, options: options).RenderAsync(request, Token);
        SarImage with = await new SarImager(level, options: options, targets: world).RenderAsync(request, Token);

        PixelPosition middle = with.Grid.ToPixel(centre);
        (double rows, double columns, double weight, double change) = (0, 0, 0, 0);
        for (int i = 0; i < with.Intensity.Length; i++)
        {
            double difference = with.Intensity.Span[i] - without.Intensity.Span[i];
            double size = Math.Abs(difference);
            rows += size * ((i / with.Grid.Columns) + 0.5 - middle.Row);
            columns += size * ((i % with.Grid.Columns) + 0.5 - middle.Column);
            (weight, change) = (weight + size, change + difference);
        }

        Assert.True(weight > 0, "nothing changed");
        return (Math.Sqrt((rows * rows) + (columns * columns)) / weight * 0.5, change);
    }

    private static GeoBounds Around(GeoPoint point, double degrees) => new(
        point.LatitudeDegrees - degrees, point.LongitudeDegrees - degrees,
        point.LatitudeDegrees + degrees, point.LongitudeDegrees + degrees);

    /// <summary>Keeps what the products were given.</summary>
    private sealed class Recorder(ITargetSource inner) : ITargetSource
    {
        public ConcurrentQueue<SourceResult<Target>> Found { get; } = new();

        public IReadOnlyList<SeedUse> Seeds => inner.Seeds;

        public async ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct)
        {
            SourceResult<Target> found = await inner.GetTargetsAsync(query, ct);
            Found.Enqueue(found);
            return found;
        }
    }
}
