using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Moving;

namespace Xpleria.Xraypro.Sar.Tests.Moving;

public sealed class FoundVehiclesTests
{
    private static readonly Exposure Exposure = Exposure.Of(2);
    private static readonly GeoBounds Area = GeoBounds.From([new GeoPoint(49.9, 8.9), new GeoPoint(50.1, 9.1)]);
    private static readonly PlatformState Radar = SarImagerTests.Radar(10_000, 3000);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryMomentOfTheExposureIsAskedFor()
    {
        var source = new Listed();

        await FoundVehicles.FindAsync(source, Area, Radar, Exposure, Token);

        Assert.Equal(TargetType.Ground, source.Asked!.Type);
        Assert.Equal(17, source.Asked.Times.Count);
        Assert.Equal(Radar.Time - TimeSpan.FromSeconds(1), source.Asked.Times[0]);
        Assert.Equal(Radar.Time, source.Asked.Times[8]);
        Assert.Equal(Radar.Time + TimeSpan.FromSeconds(1), source.Asked.Times[16]);
    }

    [Fact]
    public async Task OnlyAVehicleThatStandsStillAllTheTimeIsWaiting()
    {
        Target stops = Vehicle(3, i => i < 16 ? 0.5 : 0);
        Target creeps = Vehicle(2, _ => 0, i => i * 1e-7);

        FoundVehicles found = await FoundVehicles.FindAsync(
            new Listed(stops, Vehicle(4, _ => 0), creeps, Vehicle(1, _ => 10)), Area, Radar, Exposure, Token);

        Assert.Equal([4UL], found.Waiting.Select(v => v.Id));
        Assert.Equal([1UL, 2UL, 3UL], found.Moving.Select(v => v.Id));
    }

    [Fact]
    public async Task TheRegionOfTheAircraftLimitsTheVehicles()
    {
        var source = new Listed(Vehicle(1, _ => 0), Vehicle(2, _ => 10));

        FoundVehicles near = await FoundVehicles.FindAsync(
            source, Area, Radar with { RegionRadiusMetres = 9_000 }, Exposure, Token);
        FoundVehicles far = await FoundVehicles.FindAsync(
            source, Area, Radar with { RegionRadiusMetres = 11_000 }, Exposure, Token);

        Assert.Equal((0, 0), (near.Waiting.Length, near.Moving.Length));
        Assert.Equal((1, 1), (far.Waiting.Length, far.Moving.Length));
    }

    [Fact]
    public async Task TheRegionCountsAtTheCentreTime()
    {
        Exposure exposure = Exposure.Of(15.5);
        var source = new Listed();
        await FoundVehicles.FindAsync(source, Area, Radar, exposure, Token);
        IReadOnlyList<DateTimeOffset> times = source.Asked!.Times;

        // One degree of longitude, 72 km, lies far outside the region.
        Target insideThen = Vehicle(1, _ => 10, i => times[i] == Radar.Time ? 0 : 1, times.Count);
        Target outsideThen = Vehicle(2, _ => 10, i => times[i] == Radar.Time ? 1 : 0, times.Count);
        FoundVehicles found = await FoundVehicles.FindAsync(
            new Listed(insideThen, outsideThen), Area, Radar with { RegionRadiusMetres = 11_000 }, exposure, Token);

        Assert.Equal([1UL], found.Moving.Select(v => v.Id));
        Assert.Empty(found.Waiting);
    }

    [Fact]
    public async Task ASourceThatLeavesOutMomentsIsRefused()
    {
        Target vehicle = Vehicle(1, _ => 0);
        var source = new Listed(vehicle with { States = [vehicle.States[0]] });

        await Assert.ThrowsAsync<InvalidRequestException>(
            () => FoundVehicles.FindAsync(source, Area, Radar, Exposure, Token));
    }

    // At the target point, with a speed to the east for each moment.
    private static Target Vehicle(ulong id, Func<int, double> speed, Func<int, double>? moved = null, int moments = 17) => new(
        id, TargetType.Ground, new TargetSize(4.5, 1.8, 1.5),
        [.. Enumerable.Range(0, moments).Select(i => new TargetState(
            new GeoPosition(50, 9 + (moved?.Invoke(i) ?? 0), 0, VerticalReference.MeanSeaLevel),
            new Velocity(speed(i), 0, 0), new Acceleration(0, 0, 0), 90))])
    {
        StandsOnGround = true,
    };

    private sealed class Listed(params Target[] targets) : ITargetSource
    {
        public TargetQuery? Asked { get; private set; }

        public IReadOnlyList<SeedUse> Seeds => [];

        public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct)
        {
            Asked = query;
            return new(new SourceResult<Target>([.. targets], CreditSet.None, []));
        }
    }
}
