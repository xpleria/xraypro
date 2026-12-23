using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Tests.Imaging;

namespace Xpleria.Xraypro.Sar.Tests.Moving;

/// <summary>Whole images with a source of vehicles, and without one.</summary>
public sealed class VehicleSourceTests
{
    private const string NotDrawn = "sar.moving-not-drawn";

    private static readonly GeoPoint Centre = new(50, 9);
    private static readonly PlatformState Flying = SarImagerTests.Radar(3000, 3000, new Velocity(0, 100, 0));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Identity on one machine only, so no stored picture can be compared.
    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task WithoutVehiclesASourceChangesNoBit(double? orientation)
    {
        SarRequest request = Request(orientation);
        var alone = new SarImagerTests.Country();
        var beside = new SarImagerTests.Country();

        SarImage without = await new SarImager(alone).RenderAsync(request, Token);
        SarImage with = await new SarImager(beside, targets: new Vehicles()).RenderAsync(request, Token);

        Assert.Equal(alone.Asked, beside.Asked);
        Assert.Equal(alone.Given, beside.Given);
        AssertSamePicture(without, with);
        Assert.Equal([NotDrawn], Codes(without));
        Assert.Empty(with.Info.Notices);
    }

    [Theory]
    [InlineData(null, 12)]
    [InlineData(20.0, 20)]
    public async Task AWaitingVehicleGivesTheSamePixelsAsAParkedCar(double? ownHeight, double standsAt)
    {
        var car = new Prop
        {
            Kind = PropKind.Car, Position = Centre, BaseHeightMetres = standsAt, OrientationDegrees = 30,
            LengthMetres = 16.5, WidthMetres = 2.55, HeightMetres = 4, SizeOrigin = ValueOrigin.Estimated,
        };

        SarImage parked = await new SarImager(Level(car)).RenderAsync(Request(), Token);
        SarImage waiting = await new SarImager(Level(), targets: new Vehicles(Waiting(1, 4, ownHeight)))
            .RenderAsync(Request(), Token);
        SarImage empty = await new SarImager(Level()).RenderAsync(Request(), Token);

        AssertSamePicture(parked, waiting);
        Assert.False(empty.Intensity.Span.SequenceEqual(waiting.Intensity.Span));
        Assert.Empty(waiting.Info.Notices);
    }

    [Fact]
    public async Task AWaitingVehicleBesideTheTerrainIsLeftOut()
    {
        Target far = Waiting(1, 4, null, Geodesy.From(Centre, 90, 2000).Point);

        SarImage with = await new SarImager(Level(), targets: new Vehicles(far)).RenderAsync(Request(), Token);
        SarImage without = await new SarImager(Level()).RenderAsync(Request(), Token);

        AssertSamePicture(without, with);
    }

    // The country's ground reaches 16 m and its towers 60 m.
    [Theory]
    [InlineData(4, null, 1)]
    [InlineData(100, null, 2)]
    [InlineData(4, 50.0, 1)]
    [InlineData(4, 200.0, 2)]
    public async Task AVehicleHigherThanExpectedWidensTheScene(double height, double? ownHeight, int times)
    {
        var plain = new SarImagerTests.Country();
        var country = new SarImagerTests.Country();
        var source = new Vehicles(Waiting(1, height, ownHeight));

        await new SarImager(plain).RenderAsync(Request(), Token);
        await new SarImager(country, targets: source).RenderAsync(Request(), Token);

        Assert.Equal(times, source.Asked.Count);
        Assert.Equal(source.Asked[^1].Area, country.Given);
        if (times == 1)
        {
            Assert.Equal(plain.Given, country.Given);
        }
        else
        {
            Assert.True(country.Given!.Value.WestDegrees < plain.Given!.Value.WestDegrees);
            Assert.True(country.Given.Value.EastDegrees > plain.Given.Value.EastDegrees);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task AWaitingVehicleWithoutAUsableSizeIsRefused(double height)
    {
        var imager = new SarImager(Level(), targets: new Vehicles(Waiting(1, height, null)));

        await Assert.ThrowsAsync<InvalidRequestException>(() => imager.RenderAsync(Request(), Token));
    }

    [Fact]
    public async Task WithoutASourceTheExposureIsCheckedAndNotStated()
    {
        var imager = new SarImager(Level());

        SarImage image = await imager.RenderAsync(Request() with { ExposureSeconds = 2 }, Token);

        Assert.Null(image.ExposureSeconds);
        Notice notice = Assert.Single(image.Info.Notices);
        Assert.Equal(NotDrawn, notice.Code);
        Assert.Contains("no source of vehicles", notice.Text, StringComparison.Ordinal);
        foreach (double seconds in new[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            SarRequest wrong = Request() with { ExposureSeconds = seconds };
            await Assert.ThrowsAsync<InvalidRequestException>(() => imager.RenderAsync(wrong, Token));
            Assert.Throws<InvalidRequestException>(() => imager.Estimate(wrong));
        }
    }

    // Calculated: 0.031 m * 4,243 m / (2 * 100 m/s * 0.75 m).
    [Theory]
    [InlineData(null, 0.877)]
    [InlineData(2.0, 2)]
    [InlineData(40.0, 32)]
    public async Task TheExposureUsedIsStated(double? asked, double used)
    {
        var source = new Vehicles();
        var sink = new Heading();
        var imager = new SarImager(Level(), targets: source);
        SarRequest request = Request() with { ExposureSeconds = asked };

        SarImage image = await imager.RenderAsync(request, Token);
        await imager.RenderAsync(request, sink, Token);

        Assert.Equal(used, image.ExposureSeconds!.Value, 0.001);
        Assert.Equal(image.ExposureSeconds, sink.Header!.ExposureSeconds);
        IReadOnlyList<DateTimeOffset> times = source.Asked[0].Times;
        Assert.Equal(image.ExposureSeconds.Value, (times[^1] - times[0]).TotalSeconds, 1e-6);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(19.9, false)]
    [InlineData(20.1, true)]
    public async Task ASlowAircraftShowsNoMovingVehicles(double? speed, bool canShow)
    {
        PlatformState radar = SarImagerTests.Radar(3000, 3000, speed is double north ? new Velocity(0, north, 0) : null);

        SarImage image = await new SarImager(Level(), targets: new Vehicles())
            .RenderAsync(Request(radar: radar), Token);

        Assert.Equal(canShow, image.ExposureSeconds is not null);
        Assert.Equal(canShow ? [] : [NotDrawn], Codes(image));
        Assert.All(image.Info.Notices, notice => Assert.Contains("too slow", notice.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMovingVehicleIsReportedAsMissing()
    {
        Target waiting = Waiting(1, 4, null);
        Target moving = waiting with
        {
            Id = 2, States = [.. waiting.States.Select(state => state with { Velocity = new Velocity(10, 0, 0) })],
        };

        SarImage image = await new SarImager(Level(), targets: new Vehicles(moving)).RenderAsync(Request(), Token);

        Assert.Equal([NotDrawn], Codes(image));
        AssertSamePicture(await new SarImager(Level()).RenderAsync(Request(), Token), image);
    }

    [Fact]
    public async Task TheImageNamesWhatTheVehiclesComeFrom()
    {
        var source = new Vehicles { Notices = [new Notice("test.roads", "Few roads.")] };

        SarImage image = await new SarImager(Level(), targets: source).RenderAsync(Request(), Token);

        Assert.Equal(["test.roads"], Codes(image));
        Assert.Equal(["roads"], image.Info.Credits.Select(credit => credit.SourceId));
        Assert.Contains(new SeedUse("vehicles", 7), image.Info.Seeds);
    }

    [Fact]
    public async Task TheWavelengthChangesTheExposureAndNothingElse()
    {
        SarImage usual = await With(new SarOptions());
        SarImage twice = await With(new SarOptions { WavelengthMetres = 0.062 });

        Assert.Equal(2 * usual.ExposureSeconds!.Value, twice.ExposureSeconds!.Value, 1e-9);
        AssertSamePicture(usual, twice);
        foreach (double wrong in new[] { 0, -0.03, double.NaN, double.PositiveInfinity })
        {
            Assert.Throws<InvalidRequestException>(
                () => new SarImager(Level(), options: new SarOptions { WavelengthMetres = wrong }));
        }

        static Task<SarImage> With(SarOptions options) =>
            new SarImager(Level(), options: options, targets: new Vehicles()).RenderAsync(Request(), Token);
    }

    private static SarRequest Request(double? orientation = null, PlatformState? radar = null) => new()
    {
        Area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Centre, SwathWidthMetres = 60, OrientationDegrees = orientation }, radar ?? Flying, 0).Value,
        PixelSpacingMetres = 0.5,
    };

    private static void AssertSamePicture(SarImage expected, SarImage actual)
    {
        Assert.True(expected.Intensity.Span.SequenceEqual(actual.Intensity.Span));
        Assert.True(expected.Mask.Span.SequenceEqual(actual.Mask.Span));
    }

    private static string[] Codes(SarImage image) => [.. image.Info.Notices.Select(notice => notice.Code)];

    // Level ground 12 m above the sea.
    private static FixedSceneSource Level(params Prop[] props)
    {
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)), Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-300, -300, 600, 2, 2), [12, 12, 12, 12], new VerticalDatum("test")),
        };
        foreach (Prop prop in props)
        {
            parts.Props.Add(prop);
        }

        return new FixedSceneSource(Scene.Create(parts));
    }

    // The states are filled in for the moments asked for.
    private static Target Waiting(ulong id, double height, double? ownHeight, GeoPoint? at = null) => new(
        id, TargetType.Ground, new TargetSize(16.5, 2.55, height),
        [
            new TargetState(
                new GeoPosition(
                    (at ?? Centre).LatitudeDegrees, (at ?? Centre).LongitudeDegrees, ownHeight ?? 0,
                    VerticalReference.MeanSeaLevel),
                new Velocity(0, 0, 0), new Acceleration(0, 0, 0), 30),
        ])
    {
        StandsOnGround = ownHeight is null,
    };

    private sealed class Vehicles(params Target[] targets) : ITargetSource
    {
        public List<TargetQuery> Asked { get; } = [];

        public Notice[] Notices { get; init; } = [];

        public IReadOnlyList<SeedUse> Seeds => [new SeedUse("vehicles", 7)];

        public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct)
        {
            Asked.Add(query);
            var credits = new CreditSet([new DataCredit
            {
                SourceId = "roads", AttributionText = "Roads", LicenceName = "Test licence", DatasetVersion = "1",
                LicenceUrl = new Uri("https://example.org/licence"), Duties = LicenceDuties.Attribution,
            }]);
            return new(new SourceResult<Target>(
                [.. targets.Select(target => target with { States = [.. query.Times.Select(_ => target.States[0])] })],
                credits, [.. Notices]));
        }
    }

    private sealed class Heading : ISarImageSink
    {
        public SarImageHeader? Header { get; private set; }

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
        {
            Header = header;
            return default;
        }

        public ValueTask WriteRowsAsync(
            int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct) => default;

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct) => default;

        public ValueTask AbortAsync(Exception reason) => default;
    }
}
