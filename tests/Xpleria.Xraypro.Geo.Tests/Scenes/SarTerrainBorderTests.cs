using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Sar;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// Radar images on both sides of the place where the detailed terrain ends, with the terrain as the scene source of this
// library chooses it.
public sealed class SarTerrainBorderTests
{
    // West of this longitude there is detailed ground at 400 m, and everywhere coarse ground at 420 m.
    private const double Border = 9;

    private static readonly GeoPoint Middle = new(48, Border);
    private static readonly GeoPoint West = Geodesy.From(Middle, 270, 120).Point;
    private static readonly GeoPoint East = Geodesy.From(Middle, 90, 120).Point;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutASeriesTheImageBeyondTheBorderSaysThatItsTerrainIsAnother()
    {
        SarImager imager = Imager();
        Resolved<SarArea> west = await imager.ResolveAsync(Square(West), Radar(), Token);
        Resolved<SarArea> east = await imager.ResolveAsync(Square(East), Radar(), Token);

        Assert.Equal("fine", west.Value.Series.Scene.Terrain!.SourceId);
        Assert.Equal(400, west.Value.Series.Geometry.ReferenceHeightMetres, 0.01);
        Assert.DoesNotContain(west.Notices, IsFallback);
        Assert.Equal("coarse", east.Value.Series.Scene.Terrain!.SourceId);
        Assert.Equal(420, east.Value.Series.Geometry.ReferenceHeightMetres, 0.01);
        Assert.Single(east.Notices, IsFallback);

        // The finished images say the same, for someone who sees only them.
        SarImage fine = await imager.RenderAsync(Request(west.Value), Token);
        SarImage coarse = await imager.RenderAsync(Request(east.Value), Token);
        Assert.DoesNotContain(fine.Info.Notices, IsFallback);
        Assert.Contains(fine.Info.Credits, credit => credit.SourceId == "fine");
        Assert.DoesNotContain(fine.Info.Credits, credit => credit.SourceId == "coarse");
        Assert.Single(coarse.Info.Notices, IsFallback);
        Assert.Contains(coarse.Info.Credits, credit => credit.SourceId == "coarse");
        Assert.DoesNotContain(coarse.Info.Credits, credit => credit.SourceId == "fine");
    }

    [Fact]
    public async Task ASeriesDoesNotCrossTheBorderToAnotherTerrain()
    {
        SarImager imager = Imager();
        SarSeries series = (await imager.ResolveAsync(Square(West), Radar(), Token)).Value.Series;
        DataUnavailableException refused = await Assert.ThrowsAsync<DataUnavailableException>(
            () => imager.ResolveAsync(Square(East), series, Token));
        Assert.Contains("fine does not cover the requested area", refused.Message, StringComparison.Ordinal);

        // Away from the border the series goes on.
        GeoPoint next = Geodesy.From(West, 270, 200).Point;
        Assert.Same(series, (await imager.ResolveAsync(Square(next), series, Token)).Value.Series);
    }

    [Fact]
    public async Task ASeriesOnTheCoarseTerrainKeepsItWhereThereIsABetterOne()
    {
        SarImager imager = Imager();
        SarSeries series = (await imager.ResolveAsync(Square(East), Radar(), Token)).Value.Series;
        Resolved<SarArea> west = await imager.ResolveAsync(Square(West), series, Token);
        Assert.Same(series, west.Value.Series);
        Assert.Single(west.Notices, IsFallback);

        SarImage image = await imager.RenderAsync(Request(west.Value), Token);
        Assert.Contains(image.Info.Credits, credit => credit.SourceId == "coarse");
        Assert.DoesNotContain(image.Info.Credits, credit => credit.SourceId == "fine");
    }

    private static bool IsFallback(Notice notice) => notice.Code == "terrain.fallback";

    private static SarImager Imager() => new(new GeoSceneSource(
        new NoMap(), [new Ground("fine", 0.00005, 4, 400, Border), new Ground("coarse", 0.0004, 30, 420, double.PositiveInfinity)]));

    private static SarInputs Square(GeoPoint centre) =>
        new() { CentrePoint = centre, SwathWidthMetres = 200, AlongTrackLengthMetres = 200 };

    private static SarRequest Request(SarArea area) => new() { Area = area, PixelSpacingMetres = 2 };

    private static PlatformState Radar()
    {
        GeoPoint below = Geodesy.From(Middle, 270, 10_000).Point;
        return new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3_000, VerticalReference.MeanSeaLevel),
            null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
    }

    private static SourceDescriptor Made(string id) => new(new DataCredit
    {
        SourceId = id,
        AttributionText = "Test data",
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    private sealed class NoMap : IMapSource
    {
        public SourceDescriptor Descriptor { get; } = Made("map");

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct) =>
            ValueTask.FromResult(new MapData { Credits = new CreditSet([]) });
    }

    // Level ground up to a longitude, without data beyond it. The cells lie on the same lattice for every request.
    private sealed class Ground(string id, double cell, double spacing, float height, double endsEast) : IElevationSource
    {
        public ElevationDescriptor Descriptor { get; } = new(
            Made(id), ElevationKind.Ground, ElevationCrs.Wgs84, spacing, new VerticalDatum("test"), null);

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            long west = (long)Math.Floor(bounds.WestDegrees / cell) - 1;
            long south = (long)Math.Floor(bounds.SouthDegrees / cell) - 1;
            int columns = (int)(Math.Ceiling(bounds.EastDegrees / cell) - west) + 2;
            int rows = (int)(Math.Ceiling(bounds.NorthDegrees / cell) - south) + 2;
            var heights = new float[columns * rows];
            for (int i = 0; i < heights.Length; i++)
            {
                heights[i] = (west + (i % columns) + 0.5) * cell < endsEast ? height : float.NaN;
            }

            return ValueTask.FromResult(new ElevationGrid(
                Descriptor, (west + 0.5) * cell, (south + 0.5) * cell, cell, cell, columns, rows, heights));
        }
    }
}
