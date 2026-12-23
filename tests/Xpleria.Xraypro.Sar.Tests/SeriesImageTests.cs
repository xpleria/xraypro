using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tests.Imaging;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>Images that share one geometry, side by side and turned.</summary>
public sealed class SeriesImageTests
{
    // Promised for the same place in two images of a series.
    private const double Tolerance = 0.001;

    private static readonly GeoPoint Target = new(50, 9);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static PlatformState Radar(double distance, double height)
    {
        GeoPoint below = Geodesy.From(Target, 270, distance).Point;
        return new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, height, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
    }

    private static SarSeries Series(double distance = 3000, double height = 3000) => RequestConvention.Default.ToSarArea(
        new SarInputs { CentrePoint = Target, SwathWidthMetres = 60 }, Radar(distance, height), 0).Value.Series;

    private static SarRequest Request(
        SarSeries series, GeoPoint centre, double width, double length, double? orientation, double spacing = 0.5) => new()
        {
            Area = RequestConvention.Default.ToSarArea(
                new SarInputs
                {
                    CentrePoint = centre, SwathWidthMetres = width, AlongTrackLengthMetres = length, OrientationDegrees = orientation,
                },
                series).Value,
            PixelSpacingMetres = spacing,
        };

    /// <summary>Compares two images where they overlap and returns the number of pixels there.</summary>
    private static int Same(SarImage one, SarImage other)
    {
        (int compared, int values, int states, double worst) = Compare(one, other);
        Assert.True(
            values == 0 && states == 0, $"Of {compared} pixels {values} differ in value, at most by {worst}, and {states} in state.");
        return compared;
    }

    private static (int Compared, int Values, int States, double Worst) Compare(SarImage one, SarImage other)
    {
        PixelPosition shift = other.Grid.ToPixel(one.Grid.ToGeographic(new PixelPosition(0, 0)));
        (int down, int right) = ((int)Math.Round(shift.Row), (int)Math.Round(shift.Column));
        Assert.Equal(down, shift.Row, 3);
        Assert.Equal(right, shift.Column, 3);
        (int compared, int values, int states) = (0, 0, 0);
        double worst = 0;
        for (int row = Math.Max(0, -down); row < one.Grid.Rows && row + down < other.Grid.Rows; row++)
        {
            for (int column = Math.Max(0, -right); column < one.Grid.Columns && column + right < other.Grid.Columns; column++)
            {
                int a = (row * one.Grid.Columns) + column;
                int b = ((row + down) * other.Grid.Columns) + column + right;
                double off = Off(one.Intensity.Span[a], other.Intensity.Span[b]);
                worst = Math.Max(worst, off);
                values += off > Tolerance ? 1 : 0;
                states += one.Mask.Span[a] != other.Mask.Span[b] ? 1 : 0;
                compared++;
            }
        }

        return (compared, values, states, worst);
    }

    // Relative, but a value near 0 beside bright ones may keep a trace of the rounding.
    private static double Off(double a, double b) => Math.Abs(a - b) / Math.Max(1e-3, Math.Max(Math.Abs(a), Math.Abs(b)));

    [Theory]
    [InlineData(null, 0.5)]
    [InlineData(null, 0.3)]
    [InlineData(30.0, 0.5)]
    [InlineData(135.0, 0.3)]
    public async Task ImagesOfASeriesAreTheSameWhereTheyMeet(double? orientation, double spacing)
    {
        SarSeries series = Series();
        var imager = new SarImager(new SarImagerTests.Country());
        SarImage first = await imager.RenderAsync(Request(series, Target, 60, 60, orientation, spacing), Token);
        double up = first.Grid.OrientationDegrees;
        int pixels = first.Grid.Rows;
        Assert.Equal((int)Math.Round(60 / spacing), pixels);

        foreach (double direction in new[] { up, up + 90 })
        {
            // A square that touches the first one, one that overlaps it by 20 m, and one image over both squares.
            bool upwards = direction == up;
            SarImage next = await imager.RenderAsync(Request(series, Away(60), 60, 60, orientation, spacing), Token);
            SarImage close = await imager.RenderAsync(Request(series, Away(40.2), 60, 60, orientation, spacing), Token);
            SarImage both = await imager.RenderAsync(
                Request(series, Away(30), upwards ? 60 : 120, upwards ? 120 : 60, orientation, spacing), Token);
            Assert.Equal(2 * pixels * pixels, both.Mask.Length);
            Assert.Equal(pixels * pixels, Same(first, both));
            Assert.Equal(pixels * pixels, Same(next, both));
            Assert.InRange(Same(first, close), pixels * pixels * 0.32, pixels * pixels * 0.35);
            Assert.InRange(both.Mask.Span.Count((byte)SarPixelState.Lit), both.Mask.Length / 10, both.Mask.Length * 99 / 100);

            GeoPoint Away(double metres) => Geodesy.From(Target, direction, metres).Point;
        }
    }

    [Theory]
    [InlineData(200, RangeProjection.Ground)]
    [InlineData(600, RangeProjection.Ground)]
    [InlineData(1200, RangeProjection.Ground)]
    [InlineData(1200, RangeProjection.Slant)]
    public async Task AMastBesideTheImageChangesNoBit(float top, RangeProjection projection)
    {
        // The mast is in neither image and casts no shadow into it, but it raises the highest place of the scene.
        SarRequest request = Request(Series(), Target, 120, 120, null, 0.3) with { Projection = projection };
        SarImage without = await Render(null);
        SarImage with = await Render(top);
        (int compared, int values, int states, double worst) = Compare(without, with);
        Assert.True(
            without.Intensity.Span.SequenceEqual(with.Intensity.Span) && without.Mask.Span.SequenceEqual(with.Mask.Span),
            $"Of {compared} pixels {values} differ in value by more than promised, at most by {worst}, and {states} in state.");

        Task<SarImage> Render(float? mast) =>
            new SarImager(new SarImagerTests.Country(0, 1200) { MastTopMetres = mast }).RenderAsync(request, Token);
    }

    [Fact]
    public async Task ImagesInSlantRangeAreTheSameWhereTheyOverlap()
    {
        SarSeries series = Series();
        var imager = new SarImager(new SarImagerTests.Country());
        SarImage first = await Render(Target, 60);
        SarImage both = await Render(Geodesy.From(Target, 90, 30).Point, 140);
        Assert.Equal(first.Mask.Length, Same(first, both));

        Task<SarImage> Render(GeoPoint centre, double width) => imager.RenderAsync(
            Request(series, centre, width, 60, null, 0.3) with { Projection = RangeProjection.Slant }, Token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task NeitherTheOrderNorOtherRequestsChangeABit(double? orientation)
    {
        SarSeries series = Series();
        SarRequest one = Request(series, Target, 60, 60, orientation);
        SarRequest two = Request(series, Geodesy.From(Target, 0, 60).Point, 60, 60, orientation);
        var imager = new SarImager(new SarImagerTests.Country());
        SarImage[] forwards = [await imager.RenderAsync(one, Token), await imager.RenderAsync(two, Token)];
        SarImage[] backwards = [await imager.RenderAsync(two, Token), await imager.RenderAsync(one, Token)];

        // The same imager for both at once. Neither goes on with its scene before the other has asked for its own.
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int asked = 0;
        var shared = new SarImager(new Meeting(new SarImagerTests.Country(), () =>
        {
            if (Interlocked.Increment(ref asked) == 2)
            {
                both.SetResult();
            }

            return both.Task;
        }), options: new SarOptions { MaxConcurrentImages = 2 });
        SarImage[] together = await Task.WhenAll(shared.RenderAsync(one, Token), shared.RenderAsync(two, Token));
        Equal(forwards[0], backwards[1]);
        Equal(forwards[1], backwards[0]);
        Equal(forwards[0], together[0]);
        Equal(forwards[1], together[1]);

        static void Equal(SarImage a, SarImage b)
        {
            Assert.True(a.Intensity.Span.SequenceEqual(b.Intensity.Span));
            Assert.True(a.Mask.Span.SequenceEqual(b.Mask.Span));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(161.7)]
    [InlineData(300)]
    public async Task ATurnedPictureShowsWhatTheRadarsOwnGridShowsThere(double orientation)
    {
        // The filter and the speckle belong to the finished picture, so they are left out here.
        SarSeries series = Series();
        var imager = new SarImager(new SarImagerTests.Country(), options: SarImagerTests.Plain);
        SarImage plain = await imager.RenderAsync(Request(series, Target, 120, 120, null) with { ResolutionMetres = 0 }, Token);
        SarImage turned = await imager.RenderAsync(Request(series, Target, 70, 60, orientation) with { ResolutionMetres = 0 }, Token);
        Assert.Equal((120, 140), (turned.Grid.Rows, turned.Grid.Columns));
        Assert.Equal(orientation, turned.Placement.OrientationDegrees);
        Assert.Equal(plain.Placement.LookDirectionDegrees, turned.Placement.LookDirectionDegrees);
        (int values, int states) = (0, 0);
        double worst = 0;
        for (int row = 0; row < turned.Grid.Rows; row++)
        {
            for (int column = 0; column < turned.Grid.Columns; column++)
            {
                // The same place on the ground, found by way of its latitude and longitude.
                PixelPosition place = plain.Grid.ToPixel(turned.Grid.ToGeographic(new PixelPosition(row + 0.5, column + 0.5)));
                (double y, double x) = (place.Row - 0.5, place.Column - 0.5);
                (int upper, int left) = ((int)Math.Floor(y), (int)Math.Floor(x));
                (double down, double right) = (y - upper, x - left);
                double expected = (At(0, 0) * (1 - down) * (1 - right)) + (At(0, 1) * (1 - down) * right)
                    + (At(1, 0) * down * (1 - right)) + (At(1, 1) * down * right);
                double greatest = Math.Max(Math.Max(At(0, 0), At(0, 1)), Math.Max(At(1, 0), At(1, 1)));
                int index = (row * turned.Grid.Columns) + column;
                double off = Math.Abs(expected - turned.Intensity.Span[index]) / Math.Max(1e-3, greatest);
                worst = Math.Max(worst, off);
                values += off > Tolerance ? 1 : 0;

                // On the line between two pixels either is the nearest.
                bool clear = Math.Abs(down - 0.5) > 0.001 && Math.Abs(right - 0.5) > 0.001;
                byte state = plain.Mask.Span[((int)place.Row * plain.Grid.Columns) + (int)place.Column];
                states += clear && state != turned.Mask.Span[index] ? 1 : 0;

                double At(int below, int beside) => plain.Intensity.Span[((upper + below) * plain.Grid.Columns) + left + beside];
            }
        }

        Assert.True(values == 0 && states == 0, $"{values} values differ, at most by {worst}, and {states} states.");
        Assert.InRange(turned.Mask.Span.Count((byte)SarPixelState.Shadow), 1, turned.Mask.Length - 1);
    }

    [Fact]
    public async Task ATurnedPolygonLeavesTheRestOfThePictureEmpty()
    {
        GeoPoint On(double azimuth, double distance) => Geodesy.From(Target, azimuth, distance).Point;
        var polygon = new GeoQuad(On(0, 40), On(80, 35), On(190, 38), On(260, 30));
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { Polygon = polygon, OrientationDegrees = 30 }, Series()).Value;
        SarImage image = await new SarImager(new SarImagerTests.Country())
            .RenderAsync(new SarRequest { Area = area, PixelSpacingMetres = 0.5 }, Token);
        int inside = 0;
        for (int i = 0; i < image.Mask.Length; i++)
        {
            var centre = new PixelPosition((i / image.Grid.Columns) + 0.5, (i % image.Grid.Columns) + 0.5);
            bool outside = !polygon.Contains(image.Grid.ToGeographic(centre));
            Assert.Equal(outside, image.Mask.Span[i] == (byte)SarPixelState.Outside);
            Assert.True(image.Mask.Span[i] <= (byte)SarPixelState.Outside);
            Assert.True(!outside || image.Intensity.Span[i] == 0);
            inside += outside ? 0 : 1;
        }

        Assert.InRange(inside, image.Mask.Length * 3 / 10, image.Mask.Length * 9 / 10);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(0, 45.0)]
    [InlineData(13800, null)]
    [InlineData(13800, 45.0)]
    public async Task AMarkerStandsAtItsPlaceOnTheCurvedEarth(double away, double? orientation)
    {
        // 13.8 km from the anchor the ground lies 15 m below the anchor's plane.
        GeoPoint place = Geodesy.From(Target, 5, away).Point;
        var frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));
        LocalPoint local = frame.ToLocal(new GeoPosition(place.LatitudeDegrees, place.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        Assert.True(away == 0 || local.UpMetres < -14);
        SarRequest request = Request(Series(10000, 10000), place, 80, 60, orientation);
        SarImage with = await Render(true);
        SarImage without = await Render(false);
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
        PixelPosition expected = with.Grid.ToPixel(place);
        Assert.InRange((row / weight) - expected.Row, -1, 1);
        Assert.InRange((column / weight) - expected.Column, -1, 1);

        Task<SarImage> Render(bool marker)
        {
            // Ground at sea level, and on it a plate of 6 x 6 m that is 0.2 m high.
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
                    builder.Set(x, y, (float)(-((east * east) + (north * north)) / (2 * 6371000.0)));
                }
            }

            var parts = new SceneParts { Frame = frame, Terrain = builder.ToGround(), Credits = CreditSet.None };
            if (marker)
            {
                (float x, float y, float up) = ((float)local.EastMetres, (float)local.NorthMetres, (float)local.UpMetres);
                parts.Solids.Add(LineTracerTests.Box(x - 3, x + 3, y - 3, y + 3, up + 0.2f) with { BaseUpMetres = up - 1 });
            }

            // Without the corner between the plate and the ground, which would draw the middle towards the radar.
            return new SarImager(
                new FixedSceneSource(Scene.Create(parts)), options: SarImagerTests.Plain with { MaxReflectionMetres = 0 })
                .RenderAsync(request, Token);
        }
    }

    /// <summary>A source whose scenes come only after a meeting.</summary>
    private sealed class Meeting(ISceneSource inner, Func<Task> meet) : ISceneSource
    {
        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) => inner.GetTerrainAsync(request, ct);

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            inner.GetHeightExtentAsync(request, ct);

        public async ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            await meet().WaitAsync(ct);
            return await inner.GetSceneAsync(request, ct);
        }
    }

    [Theory]
    [InlineData(45)]
    [InlineData(-45)]
    [InlineData(135)]
    public void ExactlyBetweenTwoPixelsAllPicturesChooseTheSame(double turn)
    {
        // Turned by 45 degrees against the view, the pixels on a diagonal through the anchor have their centres exactly
        // between two of the radar's grid. The states there must not depend on where a picture starts.
        SarSeries series = Series();
        double orientation = Request(series, Target, 60, 60, null).Area.LookDirectionDegrees + turn;
        (ImageGrid first, byte[] one) = Turn(Target);
        (ImageGrid second, byte[] other) = Turn(Geodesy.From(Target, 70, 23.4).Point);
        PixelPosition shift = second.ToPixel(first.ToGeographic(new PixelPosition(0, 0)));
        (int down, int right) = ((int)Math.Round(shift.Row), (int)Math.Round(shift.Column));
        (int compared, int different) = (0, 0);
        for (int row = Math.Max(0, -down); row < first.Rows && row + down < second.Rows; row++)
        {
            for (int column = Math.Max(0, -right); column < first.Columns && column + right < second.Columns; column++)
            {
                compared++;
                different += one[(row * first.Columns) + column] != other[((row + down) * second.Columns) + column + right] ? 1 : 0;
            }
        }

        Assert.True(compared > 3000);
        Assert.InRange(Halfway(first), 100, 1000);
        Assert.Equal(0, different);

        int Halfway(ImageGrid grid)
        {
            (double sine, double cosine) = Math.SinCos(turn * Math.PI / 180);
            int found = 0;
            for (int i = 0; i < grid.Rows * grid.Columns; i++)
            {
                (double right, double down) = grid.ToPlane(new PixelPosition((i / grid.Columns) + 0.5, (i % grid.Columns) + 0.5));
                double along = ((right * cosine) - (down * sine)) / grid.PixelSpacingMetres;
                double across = ((right * sine) + (down * cosine)) / grid.PixelSpacingMetres;
                found += Math.Abs(along - Math.Round(along)) < 1e-6 || Math.Abs(across - Math.Round(across)) < 1e-6 ? 1 : 0;
            }

            return found;
        }

        (ImageGrid Grid, byte[] States) Turn(GeoPoint centre)
        {
            SarRequest request = Request(series, centre, 60, 60, orientation);
            ImagePlacement placement = ImagePlacement.Create(request.Area, 0.5, RangeProjection.Ground);
            ImageFrame frame = placement.ToFrame(0, 1);
            var image = new TurnedImage(placement.Grid, frame);
            image.Take(
                new Chequered((int)Math.Round(frame.StartAlongMetres / 0.5), (int)Math.Round(frame.StartAcrossMetres / 0.5), frame.Columns),
                0, frame.Rows);
            image.Complete();
            var states = new byte[placement.Grid.Rows * placement.Grid.Columns];
            for (int row = 0; row < placement.Grid.Rows; row++)
            {
                image.Read(row, new float[placement.Grid.Columns], states.AsSpan(row * placement.Grid.Columns, placement.Grid.Columns));
            }

            return (placement.Grid, states);
        }
    }

    /// <summary>Lit and dark pixels in turn, counted from the anchor.</summary>
    private sealed class Chequered(int firstRow, int firstColumn, int columns) : IPixelRows
    {
        public int Columns => columns;

        public void Read(int row, Span<float> values, Span<byte> states)
        {
            for (int column = 0; column < columns; column++)
            {
                values[column] = 1;
                states[column] = (byte)((row + firstRow + column + firstColumn) & 1);
            }
        }
    }
}
