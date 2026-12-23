using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tests.Imaging;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>Rows of the design page "Testing" for markers in an image. Expected places follow from geometry.</summary>
public sealed class TestingPageRowTests
{
    private static readonly GeoPoint Target = new(50, 9);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static PlatformState Radar(double azimuthFromTarget, double distance, double height)
    {
        GeoPoint below = Geodesy.From(Target, azimuthFromTarget, distance).Point;
        return new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, height, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
    }

    private static SarRequest Request(PlatformState radar, GeoPoint centre, double? orientation)
    {
        SarSeries series = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Target, SwathWidthMetres = 60 }, radar, 0).Value.Series;
        return new SarRequest
        {
            Area = RequestConvention.Default.ToSarArea(
                new SarInputs { CentrePoint = centre, SwathWidthMetres = 80, OrientationDegrees = orientation }, series).Value,
            PixelSpacingMetres = 0.5,
        };
    }

    // Ground at sea level, curved or as a flat plane, and on it a plate of 6 x 6 m of the given height.
    private static Task<SarImage> Render(SarRequest request, GeoPoint place, double? plate, bool flat = false)
    {
        var frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));
        LocalPoint local = frame.ToLocal(
            new GeoPosition(place.LatitudeDegrees, place.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        const double Spacing = 20;
        const int Corners = 41;
        double west = (Math.Round(local.EastMetres / Spacing) * Spacing) - (20 * Spacing);
        double south = (Math.Round(local.NorthMetres / Spacing) * Spacing) - (20 * Spacing);
        var builder = new TerrainGridBuilder(new TerrainLayout(west, south, Spacing, Corners, Corners), new VerticalDatum("test"));
        for (int y = 0; y < Corners; y++)
        {
            for (int x = 0; x < Corners; x++)
            {
                (double east, double north) = (west + (x * Spacing), south + (y * Spacing));
                builder.Set(x, y, flat ? 0 : (float)(-((east * east) + (north * north)) / (2 * 6371000.0)));
            }
        }

        var parts = new SceneParts { Frame = frame, Terrain = builder.ToGround(), Credits = CreditSet.None };
        if (plate is double height)
        {
            (float x, float y) = ((float)local.EastMetres, (float)local.NorthMetres);
            float up = flat ? 0 : (float)local.UpMetres;
            parts.Solids.Add(
                LineTracerTests.Box(x - 3, x + 3, y - 3, y + 3, up + (float)height) with { BaseUpMetres = up - 1 });
        }

        // Without the corner between the plate and the ground, which would draw the middle towards the radar.
        return new SarImager(new FixedSceneSource(Scene.Create(parts)), options: SarImagerTests.Plain with { MaxReflectionMetres = 0 })
            .RenderAsync(request, Token);
    }

    // The middle of what the plate changes, in pixels.
    private static (double Row, double Column) Marker(SarImage with, SarImage without)
    {
        (double weight, double row, double column) = (0, 0, 0);
        for (int i = 0; i < with.Mask.Length; i++)
        {
            double change = Math.Abs(with.Intensity.Span[i] - without.Intensity.Span[i]);
            if (change > 0.05 * without.Intensity.Span[i])
            {
                weight += change;
                row += change * ((i / with.Grid.Columns) + 0.5);
                column += change * ((i % with.Grid.Columns) + 0.5);
            }
        }

        Assert.True(weight > 0);
        return (row / weight, column / weight);
    }

    private static double Turn(double a, double b) => Math.IEEERemainder(a - b, 360);

    private static (double East, double North) Offset(GeoPoint from, GeoPoint to)
    {
        GroundPath path = Geodesy.Between(from, to);
        (double sine, double cosine) = Math.SinCos(double.DegreesToRadians(path.StartAzimuthDegrees));
        return (path.DistanceMetres * sine, path.DistanceMetres * cosine);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(45.0)]
    [InlineData(null)]
    public async Task AMarkerStandsWhereTheCornersPutItAndItsShadowPointsAway(double? orientation)
    {
        // The radar looks towards 30 degrees, so the image's own orientation is 30 - 90 = -60 degrees.
        PlatformState radar = Radar(210, 10000, 10000);
        GeoPoint place = Geodesy.From(Target, 70, 15).Point;
        SarRequest request = Request(radar, Target, orientation);
        SarImage with = await Render(request, place, 0.2);
        SarImage without = await Render(request, place, null);
        (double row, double column) = Marker(with, without);

        // Corners: upper left, upper right, lower right, lower left.
        var corners = with.Grid.Corners.Corners;
        (double East, double North) across = Offset(corners[0], corners[1]), down = Offset(corners[0], corners[3]);
        (double East, double North) at = Offset(corners[0], place);
        double bearing = double.RadiansToDegrees(Math.Atan2(across.East, across.North));
        Assert.Equal(0, Turn(bearing, (orientation ?? -60) + 90), 0.1);
        double expectedColumn = ((at.East * across.East) + (at.North * across.North))
            / ((across.East * across.East) + (across.North * across.North)) * with.Grid.Columns;
        double expectedRow = ((at.East * down.East) + (at.North * down.North))
            / ((down.East * down.East) + (down.North * down.North)) * with.Grid.Rows;
        Assert.InRange(row - expectedRow, -1, 1);
        Assert.InRange(column - expectedColumn, -1, 1);

        // A block of 10 m throws a shadow of 10 m; its middle lies beyond the block as seen from the radar.
        SarImage tall = await Render(request, place, 10);
        (double count, double shadowRow, double shadowColumn) = (0, 0, 0);
        for (int i = 0; i < tall.Mask.Length; i++)
        {
            if (tall.Mask.Span[i] == (byte)SarPixelState.Shadow)
            {
                count++;
                shadowRow += (i / tall.Grid.Columns) + 0.5;
                shadowColumn += (i % tall.Grid.Columns) + 0.5;
            }
        }

        Assert.True(count > 0);
        double right = shadowColumn / count / tall.Grid.Columns, below = shadowRow / count / tall.Grid.Rows;
        double east = (right * across.East) + (below * down.East) - at.East;
        double north = (right * across.North) + (below * down.North) - at.North;
        Assert.Equal(0, Turn(double.RadiansToDegrees(Math.Atan2(east, north)), 30), 5.0);
    }

    // A source that lacks data only in the border for the resolution filter does not cover the area, because the
    // border belongs to the requested area.
    [Fact]
    public async Task TheBorderForTheResolutionFilterBelongsToTheRequestedArea()
    {
        const double Resolution = 8;
        var source = new Spy(new SarImagerTests.Country());

        // The radar looks east; the image is 80 m wide and long around the target.
        SarRequest request = Request(Radar(270, 3000, 3000), Target, null) with { ResolutionMetres = Resolution };
        await new SarImager(source).RenderAsync(request, Token);

        SceneFootprint requested = source.Requested!;
        foreach (double azimuth in new double[] { 0, 90, 180, 270 })
        {
            Assert.True(requested.Contains(Geodesy.From(Target, azimuth, 40 + Resolution).Point), $"{azimuth} degrees");
            Assert.False(requested.Contains(Geodesy.From(Target, azimuth, 200).Point), $"{azimuth} degrees");
        }
    }

    private sealed class Spy(ISceneSource inner) : ISceneSource
    {
        public SceneFootprint? Requested { get; private set; }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) =>
            inner.GetTerrainAsync(request, ct);

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            inner.GetHeightExtentAsync(request, ct);

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            Requested = request.RequestedArea;
            return inner.GetSceneAsync(request, ct);
        }
    }

    [Fact]
    public async Task WithAFlatReferencePlaneTheFarMarkerMisses()
    {
        // 13.8 km from the anchor the ground lies 15 m below the anchor's plane. A world that is as flat as that
        // plane puts the plate 15 m too high, and at 45 degrees it then appears 15 m nearer to the radar.
        GeoPoint place = Geodesy.From(Target, 5, 13800).Point;
        SarRequest request = Request(Radar(270, 10000, 10000), place, null);
        SarImage with = await Render(request, place, 0.2, flat: true);
        SarImage without = await Render(request, place, null, flat: true);
        (_, double column) = Marker(with, without);
        double missMetres = (column - with.Grid.ToPixel(place).Column) * 0.5;
        Assert.InRange(missMetres, -20, -10);
    }
}
