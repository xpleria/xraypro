using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.World;
using static Xpleria.Xraypro.Geo.Tests.Scenes.MadePlace;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// Whoever has only the product still learns whose data are in it, and what else had an influence.
public sealed class ProductCreditTests
{
    private const string Adapted = "Contains changed heights of the test office";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Ground Heights() => new(
        Credit("ground") with { AdaptedAttributionText = Adapted }, (_, _) => 400);

    private sealed class Trees : IPropSource
    {
        public IReadOnlyList<SeedUse> Seeds => [new SeedUse("trees of the test", 42)];

        public ValueTask<SourceResult<Prop>> GetPropsAsync(GeoBounds area, CancellationToken ct)
        {
            ImmutableArray<Prop> props =
            [
                new Prop
                {
                    Kind = PropKind.Tree, Position = At(0, 0), LengthMetres = 5, WidthMetres = 5, HeightMetres = 12,
                    SizeOrigin = ValueOrigin.Estimated, OrientationDegrees = 0,
                },
            ];
            return ValueTask.FromResult(new SourceResult<Prop>(
                props, new CreditSet([Credit("trees")]), [new Notice("trees.test", "the trees are made up")]));
        }
    }

    [Fact]
    public async Task TheSeedTheCreditAndTheNoticeOfPropsReachTheImage()
    {
        var imager = new SarImager(new GeoSceneSource(new MadeMap("map", new MapData()), [Heights()], props: new Trees()));
        Resolved<SarArea> area = await imager.ResolveAsync(
            new SarInputs { CentrePoint = At(0, 0), SwathWidthMetres = 100, AlongTrackLengthMetres = 100 }, Radar(270), Token);
        ProductInfo info = (await imager.RenderAsync(
            new SarRequest { Area = area.Value, PixelSpacingMetres = 1 }, Token)).Info;

        Assert.Contains(new SeedUse("trees of the test", 42), info.Seeds);
        Assert.Contains(info.Credits, c => c.SourceId == "trees");
        Assert.Contains(new Notice("trees.test", "the trees are made up"), info.Notices);
    }

    [Fact]
    public async Task AScanOfVehiclesCarriesTheCreditsOfItsRoadsAndItsTerrain()
    {
        MapWay[] roads =
        [
            .. Enumerable.Range(-8, 17).Select(i => new MapWay
            {
                Id = new FeatureId(FormattableString.Invariant($"osm:way/{i + 9}")), Kind = MapWayKind.Road, Class = "residential",
                Line = [.. Enumerable.Range(-16, 33).Select(n => At(n * 250, i * 500))],
            }),
        ];
        var world = new RadarWorld(
            new WorldOptions { Seed = 3, GroundTargetsPerSquareKilometre = 0.5, RouteTimeout = TimeSpan.FromMinutes(5) },
            new MadeMap("roads", new MapData { Ways = [.. roads] }));
        var terrain = new GeoSceneSource(new MadeMap("map", new MapData()), [Heights()]);
        MtiScan scan = await Scan(new MtiRadar(world, terrain: terrain));

        Assert.NotEmpty(scan.Plots);
        Assert.Contains(scan.Info.Credits, c => c.SourceId == "roads");
        Assert.Contains(scan.Info.Credits, c => c.SourceId == "ground");

        // The heights were resampled, so the publisher's text for changed data stands in place of the usual one.
        string text = scan.Info.Credits.ToDisplayText();
        Assert.Contains("Text of roads", text, StringComparison.Ordinal);
        Assert.Contains(Adapted, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Text of ground", text, StringComparison.Ordinal);
        Assert.Equal("Text of ground", new CreditSet([Heights().Descriptor.Source.Credit]).ToDisplayText());
    }

    [Fact]
    public async Task WithoutAMapAScanOfVehiclesIsEmptyAndSaysWhy()
    {
        MtiScan scan = await Scan(new MtiRadar(new RadarWorld(new WorldOptions { Seed = 3 })));

        Assert.Empty(scan.Plots);
        Assert.Contains(scan.Info.Notices, n => n.Code == "roads.unavailable");
        Assert.Empty(scan.Info.Credits);
    }

    private static async Task<MtiScan> Scan(MtiRadar radar) => await radar.ScanAsync(
        new MtiRequest
        {
            Type = TargetType.Ground, Radar = Radar(270),
            Scan = Core.Scan.Create(new Sector(0, 360, 0, 180, 0, 20_000), 2),
        },
        Token);
}
