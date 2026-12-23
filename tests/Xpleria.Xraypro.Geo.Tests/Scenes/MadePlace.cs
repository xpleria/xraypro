using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// Parts of a made-up place around 48 N, 9 E, in metres east and north of that point.
internal static class MadePlace
{
    private const double MetresPerDegree = 111_320;

    public static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly double EastPerDegree = MetresPerDegree * Math.Cos(double.DegreesToRadians(48));

    public static GeoPoint At(double east, double north) => new(48 + (north / MetresPerDegree), 9 + (east / EastPerDegree));

    public static (double East, double North) Metres(GeoPoint point) => (
        (point.LongitudeDegrees - 9) * EastPerDegree, (point.LatitudeDegrees - 48) * MetresPerDegree);

    public static ImmutableArray<GeoPoint> Box(double west, double south, double east, double north) =>
        [At(west, south), At(east, south), At(east, north), At(west, north)];

    public static MapBuilding Building(string id, double height, ImmutableArray<GeoPoint> outline) => new()
    {
        Id = new FeatureId(id), Area = new MapPolygon { Outer = outline }, Type = "house", HeightMetres = height,
    };

    // A radar 3 km up, 10 km from the point in the direction given.
    public static PlatformState Radar(double from)
    {
        GeoPoint below = Geodesy.From(At(0, 0), from, 10_000).Point;
        return new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3_000, VerticalReference.MeanSeaLevel),
            null, null, Noon);
    }

    public static DataCredit Credit(string id, string version = "1") => new()
    {
        SourceId = id,
        AttributionText = $"Text of {id}",
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = version,
        Duties = LicenceDuties.Attribution,
    };

    public sealed class MadeMap(string id, MapData data) : IMapSource
    {
        public SourceDescriptor Descriptor { get; } = new(Credit(id));

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct)
        {
            bool Has(MapLayers layer) => (layers & layer) != 0;
            return ValueTask.FromResult(new MapData
            {
                Buildings = Has(MapLayers.Buildings) ? data.Buildings : [],
                Ways = Has(MapLayers.Roads) ? data.Ways : [],
                Water = Has(MapLayers.Water) ? data.Water : [],
                Areas = [.. data.Areas.Where(a => Has(a.Kind == MapAreaKind.Parking ? MapLayers.Parking : MapLayers.LandCover))],
                Credits = new CreditSet([Descriptor.Credit]),
            });
        }
    }

    // Heights by metres east and north; NaN is no data. The cells lie on the same lattice for every request.
    public sealed class Ground(
        DataCredit credit, Func<double, double, double> height, ElevationKind kind = ElevationKind.Ground) : IElevationSource
    {
        private const double Cell = 0.00005;

        public ElevationDescriptor Descriptor { get; } = new(
            new SourceDescriptor(credit), kind, ElevationCrs.Wgs84, 4, new VerticalDatum("test"), null);

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            long west = (long)Math.Floor(bounds.WestDegrees / Cell) - 1, south = (long)Math.Floor(bounds.SouthDegrees / Cell) - 1;
            int columns = (int)(Math.Ceiling(bounds.EastDegrees / Cell) - west) + 2;
            int rows = (int)(Math.Ceiling(bounds.NorthDegrees / Cell) - south) + 2;
            var heights = new float[columns * rows];
            for (int i = 0; i < heights.Length; i++)
            {
                (double east, double north) = Metres(new GeoPoint(
                    (south + (i / columns) + 0.5) * Cell, (west + (i % columns) + 0.5) * Cell));
                heights[i] = (float)height(east, north);
            }

            return ValueTask.FromResult(new ElevationGrid(
                Descriptor, (west + 0.5) * Cell, (south + 0.5) * Cell, Cell, Cell, columns, rows, heights));
        }
    }

    // Passes everything on and keeps the scenes, so that a test sees what an image was made from.
    public sealed class Kept(ISceneSource inner) : ISceneSource
    {
        public List<(SceneRequest Request, Scene Scene)> Scenes { get; } = [];

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) =>
            inner.GetTerrainAsync(request, ct);

        public async ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            Scene scene = await inner.GetSceneAsync(request, ct);
            Scenes.Add((request, scene));
            return scene;
        }

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            inner.GetHeightExtentAsync(request, ct);
    }
}
