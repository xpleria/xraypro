using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World.Props;

namespace Xpleria.Xraypro.World.Tests.Props;

// Places are in metres east and north of a point, so that the expected distances follow from the input.
public sealed class PropSourceTests
{
    private const double MetresPerDegree = 111_320;

    private static double Normalize(double longitude) => longitude - (360 * Math.Floor((longitude + 180) / 360));

    private static GeoPoint At(double east, double north, double latitude = 48, double longitude = 9) => new(
        latitude + (north / MetresPerDegree),
        Normalize(longitude + (east / (MetresPerDegree * Math.Cos(double.DegreesToRadians(latitude))))));

    private static (double East, double North) Metres(GeoPoint point, double latitude = 48, double longitude = 9) => (
        Math.IEEERemainder(point.LongitudeDegrees - longitude, 360) * MetresPerDegree * Math.Cos(double.DegreesToRadians(latitude)),
        (point.LatitudeDegrees - latitude) * MetresPerDegree);

    private static GeoBounds Area(double west, double south, double east, double north, double longitude = 9) => new(
        At(west, south, 48, longitude).LatitudeDegrees, At(west, south, 48, longitude).LongitudeDegrees,
        At(east, north, 48, longitude).LatitudeDegrees, At(east, north, 48, longitude).LongitudeDegrees);

    private static ImmutableArray<GeoPoint> Box(double west, double south, double east, double north, double longitude = 9) =>
        [At(west, south, 48, longitude), At(east, south, 48, longitude), At(east, north, 48, longitude), At(west, north, 48, longitude)];

    private static MapArea Wood(string id, ImmutableArray<GeoPoint> ring) => new()
    {
        Id = new FeatureId(id), Kind = MapAreaKind.LandCover, Class = SurfaceClass.Tree,
        Area = new MapPolygon { Outer = ring },
    };

    private static MapArea Park(ImmutableArray<GeoPoint> ring) => new()
    {
        Id = new FeatureId("osm:way/park"), Kind = MapAreaKind.Parking, Class = SurfaceClass.Asphalt,
        Area = new MapPolygon { Outer = ring },
    };

    private static MapWay Road(string id, params GeoPoint[] line) => new()
    {
        Id = new FeatureId(id), Kind = MapWayKind.Road, Class = "residential", Line = [.. line],
    };

    // A road with a node every 100 m runs through a wood with a house and a pond; a car park lies beside it.
    private static MapData Town() => new()
    {
        Areas = [Wood("osm:way/wood", Box(-300, -300, 300, 300)), Park(Box(320, 20, 420, 100))],
        Ways = [Road("osm:way/road", [.. Enumerable.Range(-4, 10).Select(i => At(i * 100, 0))])],
        Buildings =
        [
            new MapBuilding { Id = new FeatureId("osm:way/house"), Area = new MapPolygon { Outer = Box(40, 40, 90, 80) } },
        ],
        Water = [new WaterBody(new FeatureId("osm:way/pond"), WaterKind.Standing, Box(-120, 50, -60, 120))],
        Points =
        [
            new MapPoint { Id = new FeatureId("osm:node/tree"), Kind = MapPointKind.Tree, Position = At(150, 150), HeightMetres = 17 },
            new MapPoint { Id = new FeatureId("osm:node/mill"), Kind = MapPointKind.WindTurbine, Position = At(160, 160) },
        ],
    };

    private sealed class Map(MapData data) : IMapSource
    {
        public SourceDescriptor Descriptor { get; } = new(new DataCredit
        {
            SourceId = "map",
            AttributionText = "Test data",
            LicenceName = "test",
            LicenceUrl = new Uri("https://example.org/licence"),
            DatasetUrl = new Uri("https://example.org/data"),
            DatasetVersion = "1",
            Duties = LicenceDuties.Attribution,
        });

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct) =>
            ValueTask.FromResult(data);
    }

    private static async Task<SourceResult<Prop>> Ask(PropSource source, GeoBounds area) =>
        await source.GetPropsAsync(area, TestContext.Current.CancellationToken);

    private static HashSet<(PropKind, double, double, double)> Set(IEnumerable<Prop> props) =>
        [.. props.Select(p => (p.Kind, p.Position.LatitudeDegrees, p.Position.LongitudeDegrees, p.HeightMetres))];

    [Fact]
    public async Task TwoOverlappingAreasHoldTheSamePropsWhereTheyMeetAlsoWithCutCells()
    {
        var source = new PropSource(7, new Map(Town()));
        GeoBounds first = Area(-250, -250, 133, 171), second = Area(-37, -59, 500, 260);
        SourceResult<Prop> a = await Ask(source, first), b = await Ask(source, second);

        HashSet<(PropKind, double, double, double)> inFirst = Set(a.Items.Where(p => second.Contains(p.Position)));
        Assert.NotEmpty(inFirst);
        Assert.True(inFirst.SetEquals(Set(b.Items.Where(p => first.Contains(p.Position)))));
        Assert.All(a.Items, p => Assert.True(first.Contains(p.Position)));
        Assert.Equal(a.Items.Length, Set(a.Items).Count);
        Assert.Equal(Set(a.Items), Set((await Ask(new PropSource(7, new Map(Town())), first)).Items));
        Assert.Equal([new SeedUse("props", 7)], source.Seeds);
    }

    [Fact]
    public async Task PropsStandWhereTheyMayStand()
    {
        SourceResult<Prop> result = await Ask(new PropSource(7, new Map(Town())), Area(-500, -500, 700, 500));
        Prop[] cars = [.. result.Items.Where(p => p.Kind == PropKind.Car)];
        Prop[] trees = [.. result.Items.Where(p => p.Kind == PropKind.Tree)];
        Assert.NotEmpty(trees);
        Assert.Contains(cars, c => Metres(c.Position).East > 320);
        Assert.Contains(cars, c => Math.Abs(Metres(c.Position).North) < 6);
        Assert.DoesNotContain(result.Items, p => p.Kind is PropKind.WindTurbine or PropKind.Windmill);
        Assert.Single(trees, t => t.HeightMetres == 17 && t.SizeOrigin == ValueOrigin.Tagged);

        foreach (Prop prop in result.Items)
        {
            (double east, double north) = Metres(prop.Position);
            Assert.False(east is > 40 and < 90 && north is > 40 and < 80, "in the house");
            Assert.False(east is > -120 and < -60 && north is > 50 and < 120, "in the pond");

            // Half the carriageway of a residential road is 2.75 m.
            Assert.False(east is > -400 and < 500 && Math.Abs(north) < 2.7, "on the road");
        }

        foreach (Prop car in cars)
        {
            (double east, double north) = Metres(car.Position);
            for (int i = -4; i < 6; i++)
            {
                double dx = east - (i * 100);
                Assert.True(Math.Sqrt((dx * dx) + (north * north)) >= 9.9, "at a road node");
            }
        }
    }

    [Fact]
    public async Task AnotherSeedGivesOtherPlacesAndOverlappingWoodsDoNotDouble()
    {
        GeoBounds area = Area(-200, -200, 200, 200);
        MapData wood = new() { Areas = [Wood("osm:way/a", Box(-300, -300, 300, 300))] };
        MapData twice = new() { Areas = [Wood("osm:way/b", Box(-300, -300, 300, 300)), .. wood.Areas] };

        HashSet<(PropKind, double, double, double)> one = Set((await Ask(new PropSource(1, new Map(wood)), area)).Items);
        Assert.False(one.Overlaps(Set((await Ask(new PropSource(2, new Map(wood)), area)).Items)));
        Assert.True(one.SetEquals(Set((await Ask(new PropSource(1, new Map(twice)), area)).Items)));

        // 400 m by 400 m hold 16 cells of 144 places, of which 8 in 10 are taken.
        Assert.InRange(one.Count, 1600, 2100);
    }

    [Fact]
    public async Task AnAreaAcrossThe180DegreeMeridianHoldsTheSamePropsAsItsHalves()
    {
        var source = new PropSource(3, new Map(new MapData { Areas = [Wood("osm:way/w", Box(-300, -300, 300, 300, 180))] }));
        GeoBounds across = Area(-200, -100, 200, 100, 180);
        Assert.True(across.WestDegrees > across.EastDegrees);

        SourceResult<Prop> whole = await Ask(source, across);
        SourceResult<Prop> west = await Ask(source, new GeoBounds(across.SouthDegrees, across.WestDegrees, across.NorthDegrees, 180));
        SourceResult<Prop> east = await Ask(source, new GeoBounds(across.SouthDegrees, -180, across.NorthDegrees, across.EastDegrees));

        Assert.NotEmpty(west.Items);
        Assert.NotEmpty(east.Items);
        Assert.True(Set(whole.Items).SetEquals(Set(west.Items.Concat(east.Items))));
    }

    [Fact]
    public async Task BeyondTheLimitTheWoodIsThinnedEvenly()
    {
        var map = new Map(Town());
        GeoBounds area = Area(-300, -300, 500, 300);
        SourceResult<Prop> all = await Ask(new PropSource(7, map), area);
        int cars = all.Items.Count(p => p.Kind == PropKind.Car);
        int limit = cars + ((all.Items.Length - cars) / 3);

        var source = new PropSource(7, map) { MaxProps = limit };
        SourceResult<Prop> thin = await Ask(source, area);

        Assert.True(thin.Items.Length <= limit);
        Assert.True(thin.Items.Length > limit / 2);
        Assert.Equal(cars, thin.Items.Count(p => p.Kind == PropKind.Car));
        Assert.True(Set(all.Items).IsSupersetOf(Set(thin.Items)));
        Assert.Equal(Set(thin.Items), Set((await Ask(source, area)).Items));
        Assert.Contains("1 in 4 of the woodland trees", Assert.Single(thin.Notices, n => n.Code == "props.limit").Text, StringComparison.Ordinal);

        // Each quarter of the wood keeps about a quarter of its trees.
        foreach ((bool east, bool north) in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            int Count(IEnumerable<Prop> items) => items.Count(p => p.Kind == PropKind.Tree
                && Metres(p.Position).East > 0 == east && Metres(p.Position).North > 0 == north);
            Assert.InRange(Count(thin.Items) / (double)Count(all.Items), 0.18, 0.32);
        }
    }

    [Fact]
    public async Task BeyondTheLimitOfCarsNoWoodlandTreeIsKept()
    {
        var map = new Map(Town());
        SourceResult<Prop> thin = await Ask(new PropSource(7, map) { MaxProps = 10 }, Area(-300, -300, 500, 300));

        Assert.InRange(thin.Items.Length, 1, 10);
        Assert.DoesNotContain(thin.Items, p => p.Kind == PropKind.Tree && p.HeightMetres != 17);
        Assert.Contains("no woodland trees", Assert.Single(thin.Notices).Text, StringComparison.Ordinal);
    }

    // A ring of many points whose radius goes in and out, so that it has many bays.
    private static ImmutableArray<GeoPoint> Jagged(double east, double north, double radius, int count) =>
    [
        .. Enumerable.Range(0, count).Select(i =>
        {
            double turn = 2 * Math.PI * i / count, r = radius * (1 + (0.2 * Math.Sin(37 * turn)) + (i % 2 * 0.001));
            return At(east + (r * Math.Cos(turn)), north + (r * Math.Sin(turn)));
        }),
    ];

    [Fact]
    public void OutlinesByCellAgreeWithTheDirectCalculation()
    {
        ImmutableArray<GeoPoint> ring = Jagged(0, 0, 400, 50_000), island = Jagged(100, 50, 80, 500);
        GeoBounds area = Area(-600, -600, 600, 600);
        var cells = new Cells<int>(area);
        cells.Add(1, [ring, island], true, 10);

        var random = new Random(5);
        for (int n = 0; n < 1_500; n++)
        {
            GeoPoint at = At((random.NextDouble() * 1100) - 550, (random.NextDouble() * 1100) - 550);
            bool inside = false;
            double nearest = double.PositiveInfinity;
            var here = Near.Of(at);
            foreach (ImmutableArray<GeoPoint> line in new[] { ring, island })
            {
                (double x, double y) = here.To(line[^1]);
                foreach (GeoPoint point in line)
                {
                    (double toX, double toY) = here.To(point);
                    if ((y > 0) != (toY > 0) && x - (y * (toX - x) / (toY - y)) > 0)
                    {
                        inside = !inside;
                    }

                    double dx = toX - x, dy = toY - y;
                    double along = Math.Clamp(-((x * dx) + (y * dy)) / Math.Max((dx * dx) + (dy * dy), 1e-12), 0, 1);
                    nearest = Math.Min(nearest, Math.Sqrt(Math.Pow(x + (along * dx), 2) + Math.Pow(y + (along * dy), 2)));
                    (x, y) = (toX, toY);
                }
            }

            Piece<int>? piece = cells.At(at).SingleOrDefault();
            Assert.Equal(inside, piece?.Inside(at) ?? false);
            Assert.Equal(nearest < 10, piece is not null && piece.Distance(at) < 10);
        }
    }

    [Fact]
    public async Task AWoodAndALakeWithVeryLongOutlinesHoldTrees()
    {
        MapData data = new()
        {
            Areas = [Wood("osm:way/w", Jagged(0, 0, 300, 50_000))],
            Water = [new WaterBody(new FeatureId("osm:way/l"), WaterKind.Standing, Jagged(0, 0, 100, 50_000))],
        };

        SourceResult<Prop> trees = await Ask(new PropSource(7, new Map(data)), Area(-500, -500, 500, 500));

        Assert.NotEmpty(trees.Items);
        Assert.All(trees.Items, p =>
        {
            (double east, double north) = Metres(p.Position);
            Assert.InRange(Math.Sqrt((east * east) + (north * north)), 80, 362);
        });
    }

    [Fact]
    public async Task TwoRequestsAtOnceAgreeAndTheExtentHolds()
    {
        var map = new Map(Town());
        var source = new PropSource(7, map);
        SourceResult<Prop>[] both = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Task.Run(() => Ask(source, Area(-300, -300, 300, 300)))));
        Assert.All(both, r => Assert.Equal(Set(both[0].Items), Set(r.Items)));
        Assert.DoesNotContain(both[0].Notices, n => n.Code == "props.limit");

        PropExtent extent = await source.GetExtentAsync(Area(-300, -300, 300, 300), TestContext.Current.CancellationToken);
        Assert.All(both[0].Items, p => Assert.True(p.HeightMetres <= extent.GreatestHeightMetres));
    }
}
