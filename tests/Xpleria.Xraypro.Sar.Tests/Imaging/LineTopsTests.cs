using System.Numerics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

public sealed class LineTopsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Uneven ground, so that nearly every line has a height of its own.
    private static double Ground(double east, double north) => (3 * Math.Sin(east / 9) * Math.Cos(north / 13)) + (0.02 * north);

    private static ImageFrame Narrowed(SceneMesh mesh, ImageFrame frame, double lower = 0)
    {
        double[] tops = [.. LineTops.Of(mesh, frame, Token).Select(top => Math.Max(mesh.LowestMetres, top - lower))];
        int border = frame.BorderRows * ImageFrame.Density;
        return frame with
        {
            Tops = tops,
            Sections = [.. tops.Select((top, i) => (0, SceneMargins.Section(
                frame, i - border, frame.StartAcrossMetres, frame.StartAcrossMetres + frame.WidthMetres, mesh.LowestMetres, top).End))],
        };
    }

    [Theory]
    [InlineData(90, 4)]
    [InlineData(37, 4)]
    [InlineData(200, 0.4)]
    [InlineData(301.5, 20)]
    public void NoLineCrossesAHigherPlace(double look, double cell)
    {
        ImageFrame frame = LineTracerTests.Frame with { LookDirectionDegrees = look, ReflectionMetres = 20 };
        SceneMesh mesh = LineTracerTests.Mesh(
            cell, Ground, LineTracerTests.Box(-20, 0, -10, 10, 20), LineTracerTests.Box(5, 11, 12, 18, 300));
        double[] tops = LineTops.Of(mesh, frame, Token);
        int border = frame.BorderRows * ImageFrame.Density;
        Assert.Equal(frame.Lines + (2 * border), tops.Length);
        (double sine, double cosine) = Math.SinCos(look * Math.PI / 180);

        // The heights where each plane cuts an edge of a triangle; the greatest of a plane lies on one.
        var crossed = new double[tops.Length];
        Array.Fill(crossed, double.NegativeInfinity);
        foreach ((Vector3 a, Vector3 b) in Edges(mesh))
        {
            (double from, double to) = ((a.X * cosine) - (a.Y * sine), (b.X * cosine) - (b.Y * sine));
            (double first, double step) = (frame.Line(-border).Along, frame.LineSpacingMetres);
            int start = (int)Math.Max(0, Math.Ceiling((Math.Min(from, to) - first) / step));
            for (int i = start; i < tops.Length && first + (i * step) <= Math.Max(from, to); i++)
            {
                double share = from == to ? 0 : (first + (i * step) - from) / (to - from);
                crossed[i] = Math.Max(crossed[i], Math.Max(a.Z + (share * (b.Z - a.Z)), from == to ? b.Z : double.NegativeInfinity));
            }
        }

        for (int i = 0; i < tops.Length; i++)
        {
            Assert.True(tops[i] >= crossed[i] - 1e-4, $"line {i}: {tops[i]} m, but {crossed[i]} m is there");
        }

        // The mast is 6 m wide, so it reaches at most its diagonal and the line on each side.
        int high = tops.Count(top => top > 100);
        Assert.InRange(high, 6 / frame.LineSpacingMetres, (6 * Math.Sqrt(2) / frame.LineSpacingMetres) + 3);
        // The path is about 100 m long, so coarse terrain has only a few heights there.
        Assert.True(tops.Distinct().Count() > (cell < 10 ? 10 : 3));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(37)]
    public async Task EveryPixelStaysTheSame(double look)
    {
        // One mast stands in the image, one behind it and one beside it.
        SceneMesh mesh = LineTracerTests.Mesh(
            Ground, LineTracerTests.Box(-20, 0, -10, 10, 20), LineTracerTests.Box(5, 11, 12, 18, 700),
            LineTracerTests.Box(190, 196, -22, -16, 1200), LineTracerTests.Box(20, 26, 90, 96, 1500));
        ImageFrame usual = SceneMargins.Aim(
            LineTracerTests.Frame with { LookDirectionDegrees = look, Columns = 200, ReflectionMetres = 40 },
            mesh.LowestMetres, mesh.HighestMetres, ct: Token);
        (RowSums expected, LineTracer all) = await LineTracerTests.Render(mesh, usual);
        (RowSums actual, LineTracer fewer) = await LineTracerTests.Render(mesh, Narrowed(mesh, usual));
        Assert.Equal(0, Different(expected, actual));
        Assert.True(fewer.Rays < all.Rays / 2, $"{fewer.Rays} of {all.Rays} rays");

        // Heights that are too small are noticed.
        (RowSums wrong, _) = await LineTracerTests.Render(mesh, Narrowed(mesh, usual, lower: 600));
        Assert.True(Different(expected, wrong) > 0);
    }

    [Theory]
    [InlineData(39)]
    [InlineData(44)]
    [InlineData(51)]
    [InlineData(136)]
    public async Task AVeryDistantRadarLosesNoShadow(double look)
    {
        // The radar is 250 km away and 28.8 km up, a small deck 1.7 km in front of it. The rays begin at the radar, where
        // the numbers of a float are 16 mm apart, and the lines are 5 mm apart. In these directions a ray beside the deck is
        // shifted onto it.
        ImageFrame frame = LineTracerTests.Frame with
        {
            LookDirectionDegrees = look, RadarAcrossMetres = -250_000, RadarHeightMetres = 28_800,
            StartAcrossMetres = 0, StartAlongMetres = -0.4, Columns = 10, Rows = 80, SpacingMetres = 0.01,
        };
        (double sine, double cosine) = Math.SinCos(look * Math.PI / 180);
        PlanePoint At(double across, double along) =>
            new((float)((across * sine) + (along * cosine)), (float)((across * cosine) - (along * sine)));
        Solid box = LineTracerTests.Box(0, 1, 0, 1, 28_600);
        SceneMesh mesh = LineTracerTests.Mesh((_, _) => 0, box with
        {
            Outline = [At(-248_300, 0.2), At(-248_200, 0.2), At(-248_200, -0.2), At(-248_300, -0.2)],
            UndersideUpMetres = box.TopUpMetres with { Value = 28_500 },
        });
        (RowSums expected, _) = await LineTracerTests.Render(mesh, frame);
        (RowSums actual, _) = await LineTracerTests.Render(mesh, Narrowed(mesh, frame));
        int lit = Enumerable.Range(0, frame.Rows).Count(row => expected.IsLit(row, 5));
        Assert.InRange(lit, 20, 60);
        Assert.Equal(0, Different(expected, actual));
    }

    [Theory]
    [InlineData(null, RangeProjection.Ground)]
    [InlineData(25.0, RangeProjection.Ground)]
    [InlineData(null, RangeProjection.Slant)]
    public async Task APlacedImageIsTheSameAndAMastElsewhereCostsNothing(double? orientation, RangeProjection projection)
    {
        var target = new GeoPoint(50, 9);
        GeoPoint below = Geodesy.From(target, 270, 10_000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs
            {
                CentrePoint = target, SwathWidthMetres = 80, AlongTrackLengthMetres = 80, OrientationDegrees = orientation,
            }, radar, 0).Value;
        ImagePlacement placement = ImagePlacement.Create(area, 0.5, projection);
        Solid box = LineTracerTests.Box(-20, 0, -10, 10, 20);
        SceneMesh mast = LineTracerTests.Mesh(Ground, box, LineTracerTests.Box(5, 11, 12, 18, 700));
        SceneMesh beside = LineTracerTests.Mesh(Ground, box, LineTracerTests.Box(0, 6, 300, 306, 1500));
        SceneMesh none = LineTracerTests.Mesh(Ground, box);

        (float[] expected, byte[] states, long all) = await Picture(mast, null);
        (float[] actual, byte[] sameStates, long fewer) = await Picture(mast, 0);
        Assert.Equal(expected, actual);
        Assert.Equal(states, sameStates);
        Assert.True(fewer < all, $"{fewer} of {all} rays");

        // Heights that are too small are noticed.
        Assert.NotEqual(expected, (await Picture(mast, 600)).Values);

        (float[] without, byte[] plainStates, long plain) = await Picture(none, 0);
        (float[] with, byte[] besideStates, long same) = await Picture(beside, 0);
        Assert.Equal(without, with);
        Assert.Equal(plainStates, besideStates);
        Assert.Equal(plain, same);

        Task<(float[] Values, byte[] States, long Rays)> Picture(SceneMesh mesh, double? lower) =>
            LineTopsTests.Picture(placement, mesh, lower);
    }

    // The scene is made of float numbers, which are 1 mm apart there, and the Earth has fallen by 15 m. An image in the
    // direction of the path has its lines far away, one behind the first has its rays there.
    [Theory]
    [InlineData(0, null)]
    [InlineData(90, null)]
    [InlineData(150, null)]
    [InlineData(60, 25.0)]
    public async Task AnImageFarFromTheAnchorIsTheSame(double bearing, double? orientation)
    {
        var anchor = new GeoPoint(50, 9);
        GeoPoint below = Geodesy.From(anchor, 270, 10_000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
        GeoPoint target = Geodesy.From(anchor, bearing, 13_900).Point;
        SarInputs At(GeoPoint centre) => new()
        {
            CentrePoint = centre, SwathWidthMetres = 80, AlongTrackLengthMetres = 80, OrientationDegrees = orientation,
        };
        SarSeries series = RequestConvention.Default.ToSarArea(At(anchor), radar, 0).Value.Series;
        SarArea area = RequestConvention.Default.ToSarArea(At(target), series).Value;
        ImagePlacement placement = ImagePlacement.Create(area, 0.5, RangeProjection.Ground);

        var frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));
        LocalPoint middle = frame.ToLocal(
            new GeoPosition(target.LatitudeDegrees, target.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        Assert.InRange(middle.UpMetres, -16, -14);
        var layout = new TerrainLayout(Math.Round(middle.EastMetres) - 400, Math.Round(middle.NorthMetres) - 400, 4, 201, 201);
        var builder = new TerrainGridBuilder(layout, new VerticalDatum("test"));
        for (int row = 0; row < layout.Rows; row++)
        {
            for (int column = 0; column < layout.Columns; column++)
            {
                (double east, double north) = ((column * 4) - 400, (row * 4) - 400);
                builder.Set(column, row, (float)(middle.UpMetres + Ground(east, north)));
            }
        }

        var parts = new SceneParts { Frame = frame, Terrain = builder.ToGround(), Credits = CreditSet.None };
        parts.Solids.Add(Box(-20, 0, -10, 10, 20));
        parts.Solids.Add(Box(5, 11, 12, 18, 700));
        SceneMesh mesh = SceneMesh.Create(Scene.Create(parts), 0.5, Token);

        (float[] expected, byte[] states, long all) = await Picture(placement, mesh, null);
        (float[] actual, byte[] sameStates, long fewer) = await Picture(placement, mesh, 0);
        Assert.Contains(expected, value => value > 0);
        Assert.Equal(expected, actual);
        Assert.Equal(states, sameStates);
        Assert.True(fewer < all, $"{fewer} of {all} rays");

        // Heights that are too small are noticed.
        Assert.NotEqual(expected, (await Picture(placement, mesh, 600)).Values);

        Solid Box(float west, float east, float south, float north, float top)
        {
            (float x, float y, float up) = ((float)middle.EastMetres, (float)middle.NorthMetres, (float)middle.UpMetres);
            return LineTracerTests.Box(x + west, x + east, y + south, y + north, up + top) with { BaseUpMetres = up - 5 };
        }
    }

    // The finished pixels. The radar's grid around a turned picture has corners that the picture does not use, and
    // they may differ. The heights per line are made smaller by some metres; null means one height for all.
    private static async Task<(float[] Values, byte[] States, long Rays)> Picture(
        ImagePlacement placement, SceneMesh mesh, double? lower)
    {
        ImageFrame frame = placement.ToFrame(mesh.LowestMetres, mesh.HighestMetres, 40, lower is double metres
            ? aimed => [.. LineTops.Of(mesh, aimed, Token).Select(top => Math.Max(mesh.LowestMetres, top - metres))]
            : null);
        (RowSums sums, LineTracer tracer) = await LineTracerTests.Render(mesh, frame);
        IPixelRows rows = sums;
        if (placement.IsTurned)
        {
            var turned = new TurnedImage(placement.Grid, frame);
            turned.Take(sums, 0, frame.Rows);
            turned.Complete();
            rows = turned;
        }

        (int height, int width) = (placement.Grid.Rows, placement.Grid.Columns);
        var values = new float[height * width];
        var marks = new byte[values.Length];
        for (int row = 0; row < height; row++)
        {
            rows.Read(row, values.AsSpan(row * width, width), marks.AsSpan(row * width, width));
        }

        return (values, marks, tracer.Rays);
    }

    private static int Different(RowSums one, RowSums other)
    {
        Assert.Equal((one.Rows, one.Columns), (other.Rows, other.Columns));
        int different = 0;
        for (int row = 0; row < one.Rows; row++)
        {
            for (int column = 0; column < one.Columns; column++)
            {
                different += one.Raw(row, column) == other.Raw(row, column) && one.IsLit(row, column) == other.IsLit(row, column) ? 0 : 1;
            }
        }

        return different;
    }

    private static IEnumerable<(Vector3 A, Vector3 B)> Edges(SceneMesh mesh)
    {
        Vector3[] vertices = mesh.Geometry.Vertices.ToArray();
        uint[] indices = mesh.Geometry.Indices.ToArray();
        for (int i = 0; i < indices.Length; i += 3)
        {
            (Vector3 a, Vector3 b, Vector3 c) = (vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]);
            yield return (a, b);
            yield return (b, c);
            yield return (c, a);
        }

        HeightField terrain = mesh.Geometry.Terrain!;
        float[] heights = terrain.Heights.ToArray();
        for (int row = 0; row < terrain.Rows; row++)
        {
            for (int column = 0; column < terrain.Columns; column++)
            {
                yield return (Corner(row, column), Corner(row, column + 1));
                yield return (Corner(row, column), Corner(row + 1, column));
                yield return (Corner(row, column), Corner(row + 1, column + 1));
            }
        }

        Vector3 Corner(int row, int column) => new(
            terrain.Origin.X + (column * terrain.Spacing), terrain.Origin.Y + (row * terrain.Spacing),
            heights[(row * (terrain.Columns + 1)) + column]);
    }
}
